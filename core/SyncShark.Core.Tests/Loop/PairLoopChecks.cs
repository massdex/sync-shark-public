using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.Harness;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

internal static class PairLoopChecks
{
    private sealed class Reader(FakeDropbox account, Func<string,CancellationToken,Task<RemotePage>>? delayedRead = null) : IRemoteReader
    {
        internal RequestCounters Calls {get;} = new();
        public string Provider => account.Provider;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => account.Clock;
        public Task<(string FolderId,string NamespaceId)> RootIdAsync(string root, CancellationToken ct) { Calls.Count(nameof(RootIdAsync)); return account.RootIdAsync(root, ct); }
        public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { Calls.Count(nameof(ReadOneAsync)); return account.ReadOneAsync(path, ct); }
        public IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) { Calls.Count(nameof(ListAsync)); return account.ListAsync(path, deleted, ct); }
        public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct) { Calls.Count(nameof(ContinueAsync)); return delayedRead?.Invoke(cursor, ct) ?? account.ContinueAsync(cursor, ct); }
        public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => account.WaitForChangeAsync(cursor, ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) => account.LastDeletionAsync(path, ct);
        internal Action? BeforeDownload { get; init; }
        public Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct) { Calls.Count(nameof(DownloadAsync)); BeforeDownload?.Invoke(); return account.DownloadAsync(path, rev, ct); }
        public IContentHash NewHash() => account.NewHash();
    }
    internal static async Task Replacement()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var path = Path.Combine(root, "item");
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = await RepairChecks.Bound(root, cloud);
        byte[] winner = [2, 3];
        File.WriteAllBytes(path, [1]);
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", winner);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        using var stop = new CancellationTokenSource();
        var records = 0;
        var log = new RepairChecks.Log(line => {
            // Deliver the gap observation after placement but before Record merges the download result.
            if (line.StartsWith("Effect	Download	", StringComparison.Ordinal))
                db.Observed.ApplyLocalAsync(pair.Id, [new("item", null)], null, default).GetAwaiter().GetResult();
            if (!line.StartsWith("Stage	RecordAsync	", StringComparison.Ordinal)) return;
            // First record: placement. Second: the attempted delete. Only then release the arrival.
            if (++records == 2 && cloud.Snapshot(pair.RemoteRoot).Entries.Length != 0)
                db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], null, default).GetAwaiter().GetResult();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reader = new Reader(cloud) { BeforeDownload = () => {
            // The observer has reached the old head, but not the replacement that is about to happen.
            volume.AttachAsync(pair, () => new(pair, DriveType.Fixed), volume.Head(), () => {}, () => {}, default).GetAwaiter().GetResult();
        } };
        var loop = new PairLoop(pair, db, volume, () => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
        var running = loop.RunAsync(stop.Token);
        try { while (!running.IsCompleted && loop.Status.Phase != PairPhase.Idle) await Task.Yield(); }
        finally {
            stop.Cancel();
            try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Convergence.RecycleBinReader.Clean(pc);
        }
        Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.SingleOrDefault()?.Facts == remote, "Replacement deleted the winning Dropbox revision");
        Check.Require(records >= 3 && File.ReadAllBytes(path).SequenceEqual(winner) && await db.Observed.NextDueAsync(pair.Id, default) == null,
            "Replacement arrival did not settle to the winner");
        // The stopped loop's last published phase is Idle, so only the pending request can make it non-idle.
        Check.Require(loop.Status.Phase == PairPhase.Idle, "Stopped loop did not end idle");
        loop.RequestRepair(); Check.Require(loop.Status.Phase != PairPhase.Idle, "Queued Repair reported idle");
    }
    public static async Task Run()
    {
        await Replacement();
        // Approved single-size incremental workload. Clean rows need no backing files: no inventory is requested.
        const int population = 960_000;
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var root = temp.CreateSubdirectory("pc").FullName;
            var cloud = new FakeDropbox(TimeProvider.System); bool disconnected = true;
            var reader = new Reader(cloud, (cursor, ct) => {
                if (disconnected) { disconnected = false; throw new IOException(); }
                return cloud.ContinueAsync(cursor, ct);
            });
            var pair = (await RepairChecks.Bound(root, cloud)) with { FirstSyncDone = false };
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            using var seed = db.Connect();
            using (var cmd = seed.Connection.CreateCommand())
            {
                cmd.CommandText = """
                    WITH RECURSIVE names(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM names WHERE n < $size)
                    INSERT INTO item(pair_id,key,path,local_exists,remote_exists,base_exists,dirty)
                    SELECT $pair,'CLEAN/'||n,'clean/'||n,1,1,1,0 FROM names;
                    CREATE TABLE unexpected_write(k TEXT);
                    CREATE TRIGGER clean_write AFTER UPDATE ON item WHEN old.key LIKE 'CLEAN/%'
                    BEGIN INSERT INTO unexpected_write VALUES(old.key); END;
                    CREATE TRIGGER clean_delete AFTER DELETE ON item WHEN old.key LIKE 'CLEAN/%'
                    BEGIN INSERT INTO unexpected_write VALUES(old.key); END;
                    """;
                cmd.Parameters.AddWithValue("$size", population); cmd.Parameters.AddWithValue("$pair", pair.Id); cmd.ExecuteNonQuery();
            }
            var log = new RepairChecks.Log();
            await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
            await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new("export", new(false,"export-id","rev",null,RemoteFacts.NonDownloadable,0))], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
            cloud.User.CreateFolder(pair.RemoteRoot + "/changed");
            var timer = Stopwatch.StartNew(); using var stop = new CancellationTokenSource();
            var loop = new PairLoop(pair, db, volume, () => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
            var volumeTask = volume.RunAsync(stop.Token); var loopTask = loop.RunAsync(stop.Token);
            try
            {
                while (loop.Status.Phase != PairPhase.Idle || !Directory.Exists(Path.Combine(root, "changed")))
                {
                    if (loopTask.IsCompleted) await loopTask;
                    if (volumeTask.IsCompleted) await volumeTask;
                    await Task.Yield();
                }
                Check.Require(Directory.Exists(Path.Combine(root, "changed")), "Single remote change did not converge");
                Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] == 0 && reader.Calls[nameof(reader.RootIdAsync)] == 0, "Incremental work required inventory or per-item metadata");
                Check.Require(reader.Calls[nameof(reader.DownloadAsync)] == 0 && db.Pairs.VisibleNotice(pair.Id,"export") == null && await db.Observed.NextDueAsync(pair.Id,default) == null, "ExportOnly listing was downloaded, raised a notice or remained due");
                ObservedStore.Scope(seed, pair.Id);
                var trace = SqlTrace.Attach(seed.Connection);
                try
                {
                    // Trace this actual catalogue lookup; the triggers above also see writes from the loop's private connections.
                    using var query = seed.Connection.CreateCommand(); query.CommandText = Sql.Get(SqlKey.Due);
                    query.Parameters.AddWithValue("$p", pair.Id); query.Parameters.AddWithValue("$now", 0); query.Parameters.AddWithValue("$complete", true); query.Parameters.AddWithValue("$limit", 1);
                    using (var result = query.ExecuteReader()) Check.Require(!result.Read(), "Stable baseline or settled destination was dirty");
                    query.CommandText = "SELECT count(*) FROM unexpected_write";
                    Check.Require((long)query.ExecuteScalar()! == 0 && trace.TotalChanges == 0, "Incremental turn rewrote a clean baseline item");
                    query.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(SqlKey.Due);
                    using var plan = query.ExecuteReader(); bool indexed = false;
                    while (plan.Read()) indexed |= plan.GetString(3).Contains("item_due", StringComparison.Ordinal);
                    Check.Require(indexed && trace.Statements >= 2, "Due lookup did not use the dirty index or trace was inactive");
                    Console.WriteLine($"Incremental: {population} stable, 1 change, {timer.ElapsedMilliseconds} ms; metadata=0, clean writes=0, verification statements={trace.Statements}");
                }
                finally { trace.Detach(); }
            }
            finally
            {
                stop.Cancel();
                try { await Task.WhenAll(volumeTask, loopTask); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
        }
        finally { temp.Delete(true); }
    }
}
