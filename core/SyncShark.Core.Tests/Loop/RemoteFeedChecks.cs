using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

internal static class RemoteFeedChecks
{
    // The loop asks for the batch cutoff after sampling the completed feed cursor.
    private sealed class SnapshotClock : TimeProvider
    {
        internal Action? BeforeSnapshot;
        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Exchange(ref BeforeSnapshot, null)?.Invoke();
            return DateTimeOffset.UtcNow;
        }
    }

    internal static async Task<string> SeedSyncedFile(PairDef pair, FakeDropbox cloud, Db db, VolumeFeed volume, CancellationToken ct)
    {
        var path = Path.Combine(pair.LocalRoot, "old"); File.WriteAllBytes(path, [42]);
        var local = LocalStat.Read(path)!; var remote = cloud.User.Create(pair.RemoteRoot + "/old", [42]);
        var cursor = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyLocalAsync(pair.Id, [new("old", local)], volume.Head(), ct);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("old", remote)], cursor, ct);
        var row = db.Pairs.Find(pair.Id, PathNames.Key("old"))!;
        await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, local, remote, null, null, 0)], ct);
        return cursor;
    }

    public static async Task CursorRecheck()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var root = pair.LocalRoot;
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        var log = new RepairChecks.Log(); await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        var cursor = await SeedSyncedFile(pair, cloud, db, volume, ct);
        var tombstone = new TaskCompletionSource<PairActivitySlot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new PairLoopChecks.Reader(cloud, async (at, token) => {
            if (at != cursor) {
                tombstone.SetResult(PairActivitySlot.Current.Value!); // The old name committed; hold the arrival page.
                await Task.Delay(Timeout.Infinite, token);
            }
            return await cloud.ContinueAsync(at, token);
        });
        var clock = new SnapshotClock();
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        var running = Task.Run(() => loop.RunAsync(ct));
        try {
            while (loop.Status.Phase != PairPhase.Idle) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            Interlocked.Exchange(ref clock.BeforeSnapshot, () => {
                cloud.User.Move(pair.RemoteRoot + "/old", pair.RemoteRoot + "/new");
                tombstone.Task.Wait(ct); // Let the actual batch read the committed tombstone, not the old clean row.
            });
            loop.Wake();
            var slot = await tombstone.Task.WaitAsync(ct);
            while (true) {
                ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running;
                lock (slot) if (slot.Phase?.Kind == PairActivityKind.WaitForObservations) break;
                await Task.Yield();
            }
            Check.Require(reader.Calls[nameof(reader.Clock)] == 0 && File.Exists(Path.Combine(root, "old")), "Partial rename reached the planner as a local deletion");
        } finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { } }
    }

    // From the moment our move of a folder is done in Dropbox, its feed answers that nothing has changed, until Arrival lets it report the move.
    private sealed class LateReader(FakeDropbox account) : PairLoopChecks.Reader(account)
    {
        internal volatile bool Moved;
        internal readonly TaskCompletionSource Arrival = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) =>
            Moved && !Arrival.Task.IsCompleted ? Task.FromResult(new RemotePage([], cursor, false)) : base.ContinueAsync(cursor, ct, retry);
        public override async Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
        {
            if (Moved) await Arrival.Task.WaitAsync(ct);
            return await base.WaitForChangeAsync(cursor, ct);
        }
    }

    // A folder is moved on the PC and then as a whole in Dropbox, and the next answer of Dropbox does not name its file yet: the PC copy stays.
    // What Dropbox reports of the file afterwards, an edit and then a deletion, still arrives.
    public static async Task MoveReportedLate()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        var effects = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect", var op, var path, ..]) effects.Enqueue(op + " " + path); });
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        Directory.CreateDirectory(pc.At("pair/A")); File.WriteAllBytes(pc.At("pair/A/f"), [42]);
        var moved = pc.At("pair/B/f"); var remote = pair.RemoteRoot + "/B/f";
        var reader = new LateReader(cloud);
        var (loop, work, until) = RepairChecks.Start(pair, db, volume, cloud, log, TimeProvider.System, ct, reader);
        ItemRow? Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path));
        Task Settled(Func<bool> done) => until(() => done() && RepairChecks.Quiet(loop, db, pair, ct));
        try {
            await Settled(() => Row("A/f") is { Base: not null, Remote: not null });
            var original = Row("A/f")!.Remote!;
            effects.Clear(); cloud.BeforeMove = _ => reader.Moved = true;
            Directory.Move(pc.At("pair/A"), pc.At("pair/B"));
            await Settled(() => reader.Moved && Row("A/f") == null);
            Check.Require(File.Exists(moved), "The file left the PC before Dropbox reported it at its new place: " + string.Join(", ", effects));
            Check.Require(effects.SequenceEqual(["MoveRemote B"]), "The folder was not moved as a whole: " + string.Join(", ", effects));
            var edited = cloud.User.Edit(remote, [43]);
            reader.Arrival.SetResult();
            await Settled(() => Row("B/f") is { Base: { } saved } && saved.RemoteHash == edited.Hash);
            Check.Require(edited.Id == original.Id && File.ReadAllBytes(moved) is [43], "The edit made in Dropbox did not arrive");
            cloud.User.Delete(remote);
            await Settled(() => Row("B/f") == null);
            Check.Require(!File.Exists(moved), "The file deleted in Dropbox stayed on the PC");
        } finally { await RepairChecks.Stopped(work, stop); }
    }

    // The pair's own loop is in one long download while a left-out folder, which only Dropbox has, is renamed there and its old name is used again.
    public static async Task OldNameDuringLongTurn()
    {
        await using var f = await SyncedPair.Synced("beside");
        await f.Exclude("A");
        f.cloud.User.CreateFolder("/Parent/A");
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("A", await f.InDropbox("A"))], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
        using var release = new ManualResetEventSlim(); var downloading = false;
        // Like Dropbox, one page holds both names of a rename.
        var reader = new PairLoopChecks.Reader(f.cloud, async (cursor, token) =>
        {
            var page = await f.cloud.ContinueAsync(cursor, token);
            while (page.HasMore) { var next = await f.cloud.ContinueAsync(page.Cursor, token); page = next with { Entries = [.. page.Entries, .. next.Entries] }; }
            return page;
        }) { BeforeDownload = () => { Volatile.Write(ref downloading, true); release.Wait(Check.HangLimit); } };
        f.cloud.User.Create("/Parent/slow", [3]);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var (loop, work, until) = RepairChecks.Start(f.pair, f.db, volume, f.cloud, log, TimeProvider.System, stop.Token, reader);
        try
        {
            await until(() => Volatile.Read(ref downloading));
            f.cloud.User.Move("/Parent/A", "/Parent/C");
            await until(() => OldNameOfLeftOutCheck.Rules(f) is ["C"]);
            f.cloud.User.Create("/Parent/A/f", [7]);
            var end = f.cloud.Snapshot(f.pair.RemoteRoot).Cursor;
            await until(() => f.db.Observed.RemoteCursorAsync(f.pair.Id, default).Result == end);
            Check.Require(!release.IsSet && !File.Exists(f.At("slow")), "The long turn ended before the page was stored");
            release.Set();
            await until(() => RepairChecks.Quiet(loop, f.db, f.pair, stop.Token));
        }
        finally { release.Set(); await RepairChecks.Stopped(work, stop); }
        Check.Require(File.Exists(f.At("A/f")) && File.ReadAllBytes(f.At("A/f")) is [7], "What was made in Dropbox at the old name while the loop was busy is not on the PC");
        Check.Require(!Directory.Exists(f.At("C")), "The left-out folder came to the PC under its new name");
    }

    public static async Task Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var account = new FakeDropbox(TimeProvider.System);
            var pair = await RepairChecks.Bound(dir.FullName, account);
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            var scope = new PathScope(pair, DriveType.Fixed);
            const string folder = ".~archive", file = "~$draft";
            var folderFacts = account.User.CreateFolder("/Parent/" + folder);
            var fileFacts = account.User.Create("/Parent/" + file, [1]);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(folder, folderFacts), new(file, fileFacts)], null, default);
            var local = new LocalFacts(true, 1, 0, 0);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(folder, local)], null, default);
            var tracked = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Single();
            await db.Base.RecordAsync(pair.Id, [new(tracked, RecordKind.Synced, local, folderFacts, null, null, 0)], default);
            var cursor = account.Snapshot(pair.RemoteRoot).Cursor;
            account.User.Delete("/Parent/" + folder); account.User.Delete("/Parent/" + file);
            account.User.CreateFolder("/Parent/first"); account.User.CreateFolder("/Parent/second");
            using var stop = new CancellationTokenSource();
            int wakes=0; var slot=PairActivitySlot.Current.Value=new(()=>Interlocked.Increment(ref wakes)); bool sawScan=false;
            var pages=System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource>();
            var reader=new PairLoopChecks.Reader(account,async (at,ct)=>{
                var resume=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await pages.Writer.WriteAsync(resume,ct); await resume.Task.WaitAsync(ct); return await account.ContinueAsync(at,ct);
            });
            var feed=new RemoteFeed.RemoteFeed(pair,()=>scope,reader,db.Observed,new(1));
            var terminal = account.Snapshot(pair.RemoteRoot).Cursor;
            int afterRows=0;
            var run = feed.RunAsync(cursor, () => {
                lock(slot) { sawScan|=slot.RemoteReadToken!=0 && slot.ListingOrdinal>0; afterRows=wakes; }
                if (feed.CompletedCursor is { } published) Check.Require(published == terminal, "Published a partial Dropbox listing");
            }, stop.Token);
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                // Four changes after the cursor, one entry per fixture page. Inspect each page before it returns.
                for(int page=1;page<=4;page++) {
                    var resume=await pages.Reader.ReadAsync(timeout.Token);
                    Check.Require(wakes==afterRows+1 && slot.Read() is {Kind:PairActivityKind.CheckRemote} scan && scan.DropboxPage==page,"Displayed page did not publish once");
                    afterRows=wakes; resume.SetResult();
                }
                while (!feed.CaughtUp) { timeout.Token.ThrowIfCancellationRequested(); if (run.IsCompleted) await run; await Task.Yield(); }
                using var wait=new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while(true) { lock(slot) if(slot.RemoteReadToken==0) break; wait.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
                lock(slot) Check.Require(sawScan,"The drain had no active scan");
                Check.Require(feed.CompletedCursor == terminal && await db.Observed.RemoteCursorAsync(pair.Id, default) == terminal, "Terminal page cursor missing");
                var due = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch;
                Check.Require(due.Rows.Any(r => r.Path == folder && r.Local == local && r.Remote == null && r.Base?.IsFolder == true) && due.Rows.All(r => r.Path != file), "A kind-less tombstone must clear a tracked folder, not schedule an ignored file");
                Check.Require(due.Rows.Where(r => r.Path != folder).Select(r => r.Path).Order().SequenceEqual(new[]{"first", "second"}), "Paged feed lost a relative path");
            }
            finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) {} }
        }
        finally { dir.Delete(true); }
    }
}
