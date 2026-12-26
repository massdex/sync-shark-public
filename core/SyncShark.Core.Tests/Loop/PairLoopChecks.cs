using SyncShark.Core.Act;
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
    internal sealed class Reader(FakeDropbox account, Func<string,CancellationToken,Task<RemotePage>>? delayedRead = null) : IRemoteReader
    {
        internal RequestCounters Calls {get;} = new();
        public string Provider => account.Provider;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get { Calls.Count(nameof(Clock)); return account.Clock; } }
        public async Task<(string FolderId,string NamespaceId)> RootIdAsync(string root, CancellationToken ct)
        {
            Calls.Count(nameof(RootIdAsync));
            // The fake reports a missing folder as a directory error; Dropbox reports a stopped read.
            try { return await account.RootIdAsync(root, ct); }
            catch (DirectoryNotFoundException) { throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged)); }
        }
        public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { Calls.Count(nameof(ReadOneAsync)); return account.ReadOneAsync(path, ct); }
        internal Func<string,bool,CancellationToken,IAsyncEnumerable<RemotePage>>? Listing { get; init; }
        public IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) { Calls.Count(nameof(ListAsync)); return Listing?.Invoke(path, deleted, ct) ?? account.ListAsync(path, deleted, ct); }
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ChildrenAsync)); return account.ChildrenAsync(path, ct, retry); }
        public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ContinueAsync)); if (!retry) Calls.Count("OneShotContinue"); return delayedRead?.Invoke(cursor, ct) ?? account.ContinueAsync(cursor, ct, retry); }
        public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => account.WaitForChangeAsync(cursor, ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) { Calls.Count(nameof(LastDeletionAsync)); return account.LastDeletionAsync(path, ct); }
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
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Effect	Download	", StringComparison.Ordinal))
                db.Observed.ApplyLocalAsync(pair.Id, [new("item", null)], null, default).GetAwaiter().GetResult();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reader = new Reader(cloud);
        var actor = new SyncShark.Core.Act.Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,Convergence.PcUser.Device(),reader,cloud,SettingsParser.Load(),log,TimeProvider.System,()=>throw new InvalidOperationException());
        var before=DueBatch.Read(db, pair.Id,long.MaxValue,1,default).Batch.Rows.Single();
        await actor.RunAsync([new(Op.Download,before)],true,default);
        var gap=DueBatch.Read(db, pair.Id,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),1,default).Batch.Rows.Single();
        Check.Require(gap.Local==null && gap.Base!=null && gap.Remote==remote,"Missing intermediate absence");
        var decision=SyncShark.Core.Decide.Decider.For(new(gap,null,DateTimeOffset.UtcNow,null,false,null,reader.Clock,SettingsParser.Load().CaseRenameSuffix));
        Check.Require(decision.Op==Op.DeleteRemote && await actor.RunAsync([decision],false,default) && await db.Observed.NextDueAsync(pair.Id,default) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() && cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==remote,"A held delete changed the revision or scheduled a retry");
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],volume.Head(),default);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
        var running = loop.RunAsync(stop.Token);
        try { while (!running.IsCompleted && loop.Status.Phase != PairPhase.Idle) await Task.Yield(); }
        finally {
            stop.Cancel();
            try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.SingleOrDefault()?.Facts == remote, "Replacement deleted the winning Dropbox revision");
        Check.Require(File.ReadAllBytes(path).SequenceEqual(winner) && await db.Observed.NextDueAsync(pair.Id, default) == null,
            "Replacement arrival did not settle to the winner");
        // The stopped loop's last published phase is Idle, so only the pending request can make it non-idle.
        Check.Require(loop.Status.Phase == PairPhase.Idle, "Stopped loop did not end idle");
        loop.RequestRepair(); Check.Require(loop.Status.Phase != PairPhase.Idle, "Queued Repair reported idle");
    }
    private static async Task ReplacementHold()
    {
        using var pc=new Convergence.PcUser(); var root=Directory.CreateDirectory(pc.At("pair")).FullName;
        var path=Path.Combine(root,"item"); var cloud=new FakeDropbox(TimeProvider.System); var pair=await RepairChecks.Bound(root,cloud);
        File.WriteAllBytes(path,[1]); File.SetLastWriteTimeUtc(path,DateTime.UnixEpoch);
        var winner=cloud.User.Create(pair.RemoteRoot+"/item",[2,3]); await using var db=await Db.OpenAsync(pc.At("fixture.db"),default); await db.Pairs.AddAsync(pair,default);
        var log=new RepairChecks.Log(line=>{if(line.StartsWith("Effect	Download	",StringComparison.Ordinal)) db.Observed.ApplyLocalAsync(pair.Id,[new("item",null)],null,default).GetAwaiter().GetResult();});
        await using var volume=new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("item",winner)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        JournalPosition before=default!;
        var reader=new Reader(cloud){BeforeDownload=()=>{before=volume.Head();volume.AttachAsync(pair,()=>new(pair,DriveType.Fixed),before,()=>{},(_,_)=>{},default).GetAwaiter().GetResult();}};
        var loop=new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_=>(reader,cloud),SettingsParser.Load(),log,TimeProvider.System);
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var running=Task.Run(()=>loop.RunAsync(stop.Token)); Task? pump=null;
        try { while(reader.Calls[nameof(reader.Clock)]<2) { stop.Token.ThrowIfCancellationRequested();if(running.IsCompleted)await running;await Task.Yield(); }
            // A stale feed wake can cause one recheck. With no new observations, the provider must not be consulted repeatedly.
            var searches=reader.Calls[nameof(reader.Clock)];var sample=Stopwatch.StartNew();
            while(sample.ElapsedMilliseconds<300){Check.Require(reader.Calls[nameof(reader.Clock)]<=searches+1,"Held loop polled decisions without feed progress");if(running.IsCompleted)await running;await Task.Yield();}
            Check.Require(loop.Activity?.Kind==PairActivityKind.WaitForObservations,"Held local barrier must not look idle");
            Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==winner && await db.Observed.NextDueAsync(pair.Id,default) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),"Loop dropped or delayed held delete");
            await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],null,default); pump=volume.RunAsync(stop.Token);
            while(loop.Status.Phase!=PairPhase.Idle){stop.Token.ThrowIfCancellationRequested();if(running.IsCompleted)await running; await Task.Yield();}
            Check.Require(await db.Observed.NextDueAsync(pair.Id,default)==null && cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==winner && File.ReadAllBytes(path).SequenceEqual(new byte[]{2,3}),"Held turn did not settle from journal progress");
        } finally {stop.Cancel(); try{await running;}catch(OperationCanceledException)when(stop.IsCancellationRequested){} if(pump!=null)try{await pump;}catch(OperationCanceledException)when(stop.IsCancellationRequested){}}
    }
    // An unread item fails with its one notice and stays failed on its due back-off, starting no Repair; its next observed
    // change syncs it and clears the notice.
    private static async Task UnreadWaitsForChange()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName; var path = Path.Combine(root, "item");
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(root,cloud);
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        File.WriteAllBytes(path,[1]);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var log = RepairLog(out var repairs); await using var volume = new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalFacts.Unread(false,TextKey.SkipUnreadable))],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("item",remote)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try {
            // The first failure and one due retry on its back-off; a Repair ends the wait early so the check names it.
            while (repairs.IsEmpty && db.Pairs.Find(pair.Id, PathNames.Key("item"))?.Tries is not >= 2)
            {
                stop.Token.ThrowIfCancellationRequested(); if (running.IsCompleted) await running;
                if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
            }
            Check.Require(repairs.IsEmpty && db.Pairs.VisibleNotice(pair.Id, "item")?.LastError == nameof(TextKey.FailLocalUnreadable),
                "A due unread item started a Repair: ranges=" + string.Join(",", repairs));
            await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],null,default); loop.Signal(); // Its next change.
            while (loop.Status.Phase != PairPhase.Idle || await db.Observed.NextDueAsync(pair.Id,default) != null) { stop.Token.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            Check.Require(repairs.IsEmpty && db.Pairs.VisibleNotice(pair.Id, "item") == null && db.Pairs.Find(pair.Id, PathNames.Key("item"))?.Base != null,
                "The unread item's next change did not sync it and clear its notice: ranges=" + string.Join(",", repairs));
        } finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    private static async Task Settle(PairLoop loop, FakeTimeProvider clock, CancellationTokenSource stop, Task running, Func<bool> done)
    {
        while (!done() || loop.Status.Phase != PairPhase.Idle)
        {
            stop.Token.ThrowIfCancellationRequested(); if (running.IsCompleted) await running;
            if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
        }
    }
    // Retry All of two Dropbox-unreadable notices starts no Repair and keeps both notices until each item's next change, which downloads it.
    private static async Task RetriedUnreadWaitsForChange()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock); var (pair, cloud) = await RepairChecks.Bound(pc);
        var log = RepairLog(out var ranges);
        await using var db = await Db.OpenAsync(pc.At("items.db"), default, clock); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        string[] unread = ["x", "y"];
        var readable = unread.Select(name => new RemoteSeen(name, cloud.User.Create(pair.RemoteRoot + "/" + name, [3]))).ToArray();
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, readable.Select(r => r with { Facts = r.Facts! with { Size = -1 } }).ToArray(), cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        bool Downloaded() => unread.All(name => File.Exists(Path.Combine(pair.LocalRoot, name)));
        try
        {
            await Settle(loop, clock, stop, running, () => unread.All(name => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Tries > 0));
            foreach (var name in unread) Check.Require((await db.Pairs.RetryAsync(pair.Id, name, default)).Unread, "Retry did not report an unread item");
            loop.Signal(); // What a Retry does after it makes the row due.
            // Each fails again at once and once more on its due back-off; a Repair of either ends the wait early so the check names it.
            await Settle(loop, clock, stop, running, () => unread.Any(name => ranges.Contains(PathNames.Key(name))) || unread.All(name => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Tries >= 2));
            Check.Require(ranges.IsEmpty && reader.Calls[nameof(reader.ListAsync)] == 0 && !Downloaded() && unread.All(name => db.Pairs.VisibleNotice(pair.Id, name) != null),
                "A Retried Dropbox-unreadable item started a Repair or lost its notice before its next change: " + string.Join(",", ranges));
            await db.Observed.ApplyRemoteAsync(pair.Id, readable, null, default); loop.Signal(); // Each item's next change.
            await Settle(loop, clock, stop, running, Downloaded);
            Check.Require(unread.All(name => db.Pairs.VisibleNotice(pair.Id, name) == null), "The next change did not clear a Dropbox-unreadable notice");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    // A listing path that vanishes fails the session, which retries the same cursor on its back-off; it starts no Repair without proof of lost continuity.
    private static async Task VanishedListingStartsNoRepair(bool missingRoot)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock); var (pair, cloud) = await RepairChecks.Bound(pc);
        var stages = RepairLog(out var repairs);
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => { stages.Line(line); if (line.StartsWith("Failed\t", StringComparison.Ordinal)) failures.Enqueue(line); });
        await using var db = await Db.OpenAsync(pc.At("vanished.db"), default, clock); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        var saved = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
        if (missingRoot) cloud.User.Delete(pair.RemoteRoot);
        var cursors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reader = new Reader(cloud, (cursor, ct) => {
            cursors.Enqueue(cursor);
            return missingRoot || cursors.Count == 1 ? Task.FromException<RemotePage>(new FileNotFoundException()) : cloud.ContinueAsync(cursor, ct);
        });
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try
        {
            while (!running.IsCompleted && (cursors.Count < 2 || !missingRoot && loop.Status.Phase != PairPhase.Idle))
            {
                stop.Token.ThrowIfCancellationRequested();
                if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
            }
            if (running.IsCompleted) await running;
            Check.Require(reader.Calls[nameof(reader.RootIdAsync)] == 1, "A vanished listing did not verify the root once");
            if (missingRoot)
                Check.Require(running.IsCompletedSuccessfully && cursors.Count == 1 && db.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.FailRootChanged) &&
                    failures.SequenceEqual([LogLine.Of("Failed", "ReadDropboxFailed", pair.RemoteRoot, "RemoteReadStoppedException: " + Text.Get(TextKey.FailRootChanged), "Permanent")]),
                    "Missing Dropbox root did not stop with a root-change notice");
            else
                Check.Require(!running.IsCompleted && cursors.Take(2).SequenceEqual([saved, saved]), "Transient listing failure did not resume the saved cursor");
            Check.Require(repairs.IsEmpty && reader.Calls[nameof(reader.ListAsync)] == 0, "A vanished listing path started a Repair: ranges=" + string.Join(",", repairs));
            if (missingRoot) return;

            cloud.Faults.Add(new(nameof(cloud.ListAsync), 0, 1, FaultKind.ListingFailed));
            var resumed = cursors.Count;
            loop.RequestRepair();
            await Settle(loop, clock, stop, running, () => cursors.Count != resumed);
            Check.Require(repairs.Count == 2 && reader.Calls[nameof(reader.ListAsync)] == 2 && loop.Status.LastRepairEnd != null,
                "A failed requested Repair must retry once and complete after the listing recovers");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    private static async Task<(Reader Reader, string Saved, System.Collections.Concurrent.ConcurrentQueue<string> Cursors)>
        FailFirstContinue(
            PairDef pair, FakeDropbox cloud, Db db, ILocalObserver volume, byte[] content, IOException failure)
    {
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        var saved = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
        var cursors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reader = new Reader(cloud, async (cursor, ct) => {
            cursors.Enqueue(cursor);
            if (cursors.Count > 1) return await cloud.ContinueAsync(cursor, ct);
            await db.Observed.ForgetLocalCursorAsync(pair.Id, ct);
            cloud.User.Create(pair.RemoteRoot + "/later", content);
            throw failure;
        });
        return (reader, saved, cursors);
    }
    private static async Task MissingFeedPathKeepsDropboxCursor()
    {
        var clock = new FakeTimeProvider();
        using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        await using var db = await Db.OpenAsync(pc.At("feed.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        var log = RepairLog(out var walks);
        await using var volume = new VolumeFeed(root, db.Observed, log);
        byte[] content = [7];
        var (reader, saved, cursors) = await FailFirstContinue(pair, cloud, db, volume, content, new FileNotFoundException());
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock);
        using var stop = startStop;
        var pump = volume.RunAsync(stop.Token);
        try
        {
            var path = Path.Combine(root, "later");
            await Settle(loop, clock, stop, running, () => File.Exists(path));
            Check.Require(walks.SequenceEqual([""]) && reader.Calls[nameof(reader.RootIdAsync)] == 1 &&
                reader.Calls[nameof(reader.ListAsync)] == 0, "Expected one local walk and only the Dropbox root check");
            Check.Require(cursors.Take(2).SequenceEqual([saved, saved]) && File.ReadAllBytes(path).SequenceEqual(content),
                "The intact root did not resume the saved Dropbox cursor and download the change");
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(running, pump); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
    private static async Task MissingLocalCursorContinuesDropbox()
    {
        using var pc = new Convergence.PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var saved = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
        cloud.User.CreateFolder(pair.RemoteRoot + "/later");
        var log = RepairLog(out var repairs);
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        var continued = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(cloud, (cursor, ct) => { continued.TrySetResult(cursor); return cloud.ContinueAsync(cursor, ct); });
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, TimeProvider.System); using var stop = startStop;
        try
        {
            Check.Require(await continued.Task.WaitAsync(stop.Token) == saved && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                repairs.SequenceEqual([""]) && loop.Status.LastRepairEnd != null && await db.Observed.LocalCursorAsync(pair.Id, stop.Token) != null,
                "A missing PC position must complete a local walk and continue the saved Dropbox cursor without listing");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    private static async Task RootNoticeAfterRepair(string? expected, bool request = true, bool wrongRemote = false,
        bool missingLocal = false, string prior = nameof(TextKey.FailRootChanged))
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        if (wrongRemote) pair = pair with { Roots = pair.Roots! with { RemoteNamespaceId = "other" } };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        await db.Pairs.SetPairErrorAsync(pair.Id, prior, default);
        var clears = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = RepairLog(out _, clears);
        await using var volume = new JournalFree(new VolumeFeed(root, db.Observed, log), db.Observed, _ => { },
            () => throw LocalErrors.RootFailure(root, TextKey.LocalRootMissing)) { Walks = missingLocal ? 0 : 1 };
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        if (request) await db.Pairs.SetRepairOwedAsync(pair.Id, () => new(true, LogLine.Requested), false, default);
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try
        {
            if (wrongRemote) await running.WaitAsync(stop.Token);
            else if (missingLocal) await RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token)(() => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            else await Settle(loop, clock, stop, running, () => loop.Status.ObservationAttached);
            Check.Require(reader.Calls[nameof(reader.RootIdAsync)] == (request ? 1 : 0) &&
                (missingLocal || reader.Calls[nameof(reader.ListAsync)] == (request && !wrongRemote ? 1 : 0)) &&
                (loop.Status.LastRepairEnd != null) == !(wrongRemote || missingLocal), "Wrong whole-pair Repair scope or outcome");
            var actual = db.Pairs.Find(pair.Id)!.LastError;
            Check.Require(actual == expected, $"Repair left {actual ?? "no error"}, expected {expected ?? "no error"}");
            Check.Require(clears.SequenceEqual(expected == null ? [prior] : Array.Empty<string>()), "Wrong clear log after Repair");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }

    private static async Task ReturnedLocalRoot(string? prior)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        var clears = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var repairLog = RepairLog(out var repairs, clears);
        var waits = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            repairLog.Line(line);
            if (line.Split(LogLine.FieldSeparator) is ["Wait", nameof(PairLoop), ..]) waits.Enqueue(line);
        });
        await using var volume = new JournalFree(new VolumeFeed(root, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        if (prior != null) await db.Pairs.SetPairErrorAsync(pair.Id, prior, default);
        Directory.Move(root, pc.At("away"));
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try
        {
            var until = RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token);
            await until(() => loop.Activity?.Kind == PairActivityKind.WaitForRetry || running.IsCompleted);
            Check.Require(db.Pairs.Find(pair.Id)!.LastError == (prior ?? nameof(TextKey.LocalRootMissing)) && !running.IsCompleted,
                "The missing Windows root did not report a retryable stop");
            Directory.CreateDirectory(root);
            var firstWait = loop.Activity?.RetryAtUtc;
            await until(clock.AdvanceToNextTimer);
            await until(() => running.IsCompleted || loop.Activity?.RetryAtUtc is {} next && next != firstWait);
            Check.Require(!running.IsCompleted && !loop.Status.ObservationAttached && db.Pairs.Find(pair.Id)!.Roots == pair.Roots &&
                db.Pairs.Find(pair.Id)!.LastError == (prior ?? nameof(TextKey.RootLocalIdentityChanged)) && reader.Calls[nameof(reader.ContinueAsync)] == 0,
                "A substitute was accepted, stopped permanently or overwrote an unrelated error");
            Check.Require(waits.SequenceEqual(new[] { TextKey.LocalRootMissing, TextKey.RootLocalIdentityChanged }.Select(key =>
                LogLine.Of("Wait", nameof(PairLoop), root, Text.Get(key, (TextArg.Path, root)), nameof(Outcome.Transient)))),
                "Each local root stop must log one Wait line with its notice even when an unrelated error is kept");
            Directory.Move(root, pc.At("substitute"));
            Directory.Move(pc.At("away"), root);
            cloud.User.Create(pair.RemoteRoot + "/arrived", [7]);
            await Settle(loop, clock, stop, running, () => loop.Status.ObservationAttached);
            Check.Require(db.Pairs.Find(pair.Id)!.LastError == prior && File.ReadAllBytes(Path.Combine(root, "arrived")).SequenceEqual(new byte[] { 7 }) &&
                repairs.IsEmpty && reader.Calls[nameof(reader.ListAsync)] == 0 && db.Pairs.RepairOwed(pair.Id) == null,
                "Original root did not resume from the saved cursors without Repair");
            Check.Require(clears.SequenceEqual(prior == null ? [nameof(TextKey.RootLocalIdentityChanged)] : Array.Empty<string>()),
                "Attachment must log only the local notice it cleared");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }

    private static async Task ChangedLocalRootStopsUntilKeep(Func<RootIds, RootIds> substitute)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        var confirmed = pair.Roots!;
        pair = pair with { Roots = substitute(confirmed) };
        await using var db = await Db.OpenAsync(pc.At("root.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        var log = RepairLog(out var repairs);
        await using var volume = new JournalFree(new VolumeFeed(root, db.Observed, log), db.Observed, _ => { });
        var local = new LocalFacts(false, 1, 1, DateTime.UnixEpoch.Ticks);
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        var cursor = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", local)], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cursor, default);
        var key = PathNames.Key("item");
        await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, key)!, RecordKind.Synced, local, remote, null, null, 0)], default);
        var baseline = db.Pairs.Find(pair.Id, key)!.Base;
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try
        {
            while (!running.IsCompleted && loop.Activity?.Kind != PairActivityKind.WaitForRetry) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(!running.IsCompleted && repairs.IsEmpty && volume.Walks == 0 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                db.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.RootLocalIdentityChanged), "A changed root reached a walk or did not wait for the original");
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
        Check.Require(db.Pairs.Find(pair.Id)!.Roots == pair.Roots, "Windows rewrote the saved identity before Keep");
        await db.Pairs.AcceptRootsAsync(pair, confirmed, null, default);
        Check.Require(db.Pairs.Find(pair.Id) is { LastError: null } kept && kept.Roots == confirmed && baseline != null &&
            db.Pairs.Find(pair.Id, key)?.Base == baseline && await db.Observed.RemoteCursorAsync(pair.Id, default) == cursor &&
            await db.Observed.LocalCursorAsync(pair.Id, default) == volume.Head(), "Keep lost the confirmed root, agreement or cursors");
    }
    // A feed failure keeps the saved Dropbox cursor and lists nothing, even when the local walk must retry.
    private static async Task RootLossWithoutRequest()
    {
        var clock = new FakeTimeProvider();
        using var pc = new Convergence.PcUser(clock);
        var (_, cloud, pair) = await PairFixtureAsync(clock, pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        var log = RepairLog(out var repairs);
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { },
            () => throw new ChangedUnderneathException(pair.LocalRoot, new ItemFailedException(pair.LocalRoot, TextKey.LocalRootMissing, null)))
            { WalksEveryStart = false };
        byte[] content = [7];
        var (reader, saved, cursors) = await FailFirstContinue(pair, cloud, db, volume, content, new IOException());
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock);
        using var stop = startStop;
        try
        {
            var path = Path.Combine(pair.LocalRoot, "later");
            await Settle(loop, clock, stop, running, () => volume.Walks >= 2 && File.Exists(path));
            Check.Require(cursors.Take(2).SequenceEqual([saved, saved]) && File.ReadAllBytes(path).SequenceEqual(content),
                "The retried walk did not resume the saved Dropbox cursor and download the change");
            Check.Require(repairs.Count == 2 && reader.Calls[nameof(reader.RootIdAsync)] == 0 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                db.Pairs.RepairOwed(pair.Id) == null && db.Pairs.Find(pair.Id)!.LastError == null,
                "A Windows root stop queued another listing or kept a stale missing notice");
        }
        finally
        {
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    private static async Task GuardedPairError()
    {
        using var pc = new Convergence.PcUser(); var (pair, _) = await RepairChecks.Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        const string missing = nameof(TextKey.LocalRootMissing), changed = nameof(TextKey.RootLocalIdentityChanged);
        Task<bool> Replace(string? expected, string? value) => db.Pairs.TrySetPairErrorAsync(pair.Id, expected, value, default);
        Check.Require(await Replace(null, missing) && await Replace(missing, null) && await Replace(null, missing) &&
            await Replace(missing, changed) && db.Pairs.Find(pair.Id)!.LastError == changed, "Exact root notice transition failed");
        await db.Pairs.SetPairErrorAsync(pair.Id, nameof(TextKey.RootLocalAccessDenied), default);
        Check.Require(!await Replace(missing, null) && !await Replace(null, missing) && !await Replace(missing, changed) &&
            db.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.RootLocalAccessDenied), "Stale root update replaced another writer's reason");
    }

    private static async Task ObservationRecovery()
    {
        foreach (var (savedRemote, refusal) in new (bool, TextKey?)[] { (true, null), (false, null),
            (true, TextKey.FailRootChanged), (true, TextKey.LocalRootMissing) })
        {
            var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
            var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
            await using var db = await Db.OpenAsync(pc.At("walk.db"), default, clock);
            await db.Pairs.AddAsync(pair, default);
            var saved = cloud.Snapshot(pair.RemoteRoot).Cursor;
            if (savedRemote) await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
            var log = RepairLog(out var repairs);
            await using var volume = new JournalFree(new VolumeFeed(root, db.Observed, log), db.Observed, _ => { })
                { WalksEveryStart = refusal != null, Walks = refusal == null ? 0 : 1 };
            var reader = new Reader(cloud);
            var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
            try
            {
                if (refusal is {} cause)
                {
                    await Settle(loop, clock, stop, running, () => loop.Status.ObservationAttached);
                    volume.LoseObservation!(cause.ToString(), null);
                    while (!running.IsCompleted && repairs.Count == 1 && loop.Activity?.Kind != PairActivityKind.WaitForRetry)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                    var notice = cause == TextKey.FailRootChanged ? TextKey.RootLocalIdentityChanged : cause;
                    Check.Require(!loop.Status.ObservationAttached && repairs.Count == 1 && db.Pairs.Find(pair.Id)?.LastError == notice.ToString() &&
                        !running.IsCompleted, "Wrong root stop or retry");
                    await Settle(loop, clock, stop, running, () => repairs.Count == 2 && loop.Status.ObservationAttached);
                    Check.Require(db.Pairs.Find(pair.Id)?.LastError == null && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                        await db.Observed.RemoteCursorAsync(pair.Id, default) == saved,
                        "Root observation loss discarded the Dropbox cursor");
                    continue;
                }
                await Settle(loop, clock, stop, running, () => reader.Calls[nameof(reader.ContinueAsync)] > 0);
                Check.Require(volume.Walks == 2 && loop.Status.LastRepairEnd != null && reader.Calls[nameof(reader.ListAsync)] == (savedRemote ? 0 : 2),
                    $"Failed walk changed inventory scope: saved remote={savedRemote}, walks={volume.Walks}, lists={reader.Calls[nameof(reader.ListAsync)]}");
                if (!savedRemote) continue;
                loop.RequestRepair();
                await Settle(loop, clock, stop, running, () => repairs.Count == 3);
                Check.Require(reader.Calls[nameof(reader.ListAsync)] == 1, "Explicit Repair after local recovery must list Dropbox");
            }
            finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
        }
    }
    private static async Task DiskFullRetry()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        var first = cloud.User.Create(pair.RemoteRoot+"/first",[1]);
        var remote = cloud.User.Create(pair.RemoteRoot+"/item",[1,2]);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var effects = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect","Download",var path,_,_,..]) effects.Enqueue(path); });
        await using var volume = new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("first",first),new("item",remote)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        int attempts = 0;
        PairLoop loop = null!;
        var retryPhases = new List<PairPhase>();
        cloud.DuringDownload = () => {
            if (attempts >= 2) retryPhases.Add(loop.Status.Phase);
            if (++attempts is 2 or 3) throw new System.ComponentModel.Win32Exception(112);
        };
        loop = new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_=>(cloud,cloud),SettingsParser.Load(),log,clock);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var running = loop.RunAsync(stop.Token);
        try {
            for (int retry = 0; retry < 2; retry++)
                while (loop.Status.Phase != PairPhase.DiskFull || !clock.AdvanceToNextTimer()) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            while (loop.Status.Phase != PairPhase.Idle) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(retryPhases.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]), "Download retry cleared disk-full before it succeeded");
            Check.Require(effects.SequenceEqual(["first","item"]) && attempts == 4 && loop.Status.LastRepairEnd == null && File.ReadAllBytes(Path.Combine(root,"item")).SequenceEqual(new byte[]{1,2}),
                "Disk full must recover on the existing backoff without a Repair");
        } finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    private static async Task DiskFullRepairRetry()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        PairLoop loop = null!;
        var waits = new System.Collections.Concurrent.ConcurrentQueue<PairPhase>();
        var phases = new List<PairPhase>();
        var log = new RepairChecks.Log(line => {
            var fields = line.Split(LogLine.FieldSeparator);
            if (fields is ["Wait", nameof(PairLoop), ..]) waits.Enqueue(loop.Status.Phase);
            if (fields is ["Stage", nameof(TextKey.StageRepair), _, _, LogLine.InProgressOutcome]) phases.Add(loop.Status.Phase);
        });
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        cloud.Faults.Add(new(nameof(cloud.ListAsync), 0, 1, FaultKind.ListingFailed));
        var first = true;
        loop = new(pair, db, volume, Convergence.PcUser.Device(), _ => {
            if (first) { first = false; throw new System.ComponentModel.Win32Exception(112); }
            phases.Add(loop.Status.Phase);
            return (cloud, cloud);
        }, SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var run = loop.RunAsync(stop.Token);
        try {
            while (waits.IsEmpty || !clock.AdvanceToNextTimer()) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            while (waits.Count < 2) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(phases.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]) && waits.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]),
                "Repair retry cleared disk-full at entry or after an incomplete scan");
        } finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    internal static async Task<(PairDef Pair, FakeDropbox Cloud)> BoundPair(Convergence.PcUser pc)
    {
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        return (await RepairChecks.Bound(root, cloud), cloud);
    }

    private static async Task<(string Root, FakeDropbox Cloud, PairDef Pair)> PairFixtureAsync(FakeTimeProvider clock, Convergence.PcUser pc)
    {
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(clock);
        return (root, cloud, await RepairChecks.Bound(root, cloud));
    }

    internal static RepairChecks.Log RepairLog(out System.Collections.Concurrent.ConcurrentQueue<string> repairs,
        System.Collections.Concurrent.ConcurrentQueue<string>? clears = null)
    {
        var found = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            var fields = line.Split(LogLine.FieldSeparator);
            if (fields is ["Stage", nameof(TextKey.StageRepair), var range, _, LogLine.InProgressOutcome]) found.Enqueue(range);
            if (fields is ["Stage", nameof(TextKey.StageRootNoticeCleared), _, var notice, LogLine.EndedOutcome]) clears?.Enqueue(notice);
        });
        repairs = found;
        return log;
    }

    private static (PairLoop Loop, CancellationTokenSource Stop, Task Running) StartLoop(
        PairDef pair, Db db, ILocalObserver volume, Reader reader, FakeDropbox cloud, RepairChecks.Log log, TimeProvider clock)
    {
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => (reader, cloud), SettingsParser.Load(), log, clock);
        var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        return (loop, stop, loop.RunAsync(stop.Token));
    }

    internal static async Task BindingMatrix()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await BoundPair(pc);
        var root = pair.LocalRoot;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var refusals = new List<string>();
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Failed\t", StringComparison.Ordinal)) refusals.Add(line); });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        foreach (var eligible in new[] { false, true })
        foreach (var binding in new bool?[] { null, false, true })
        {
            var before = volume.Head();
            await db.Observed.ApplyLocalAsync(pair.Id, [], before, default);
            await db.Pairs.SetPairErrorAsync(pair.Id, null, default);
            using var stop = new CancellationTokenSource();
            var calls = new List<bool>();
            var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => {
                // Allow materialization, then stop at the entry to ordinary observation.
                if (eligible || binding != true || calls.Contains(false)) stop.Cancel();
                return (cloud, cloud);
            }, SettingsParser.Load(), log, TimeProvider.System, () => (eligible, binding), (bound, _) => {
                calls.Add(bound); return Task.CompletedTask;
            });
            try { await loop.RunAsync(stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            bool changed = eligible && binding == null || !eligible && binding == true;
            var cursor = await db.Observed.LocalCursorAsync(pair.Id, default);
            bool[] expected = binding == true && !eligible ? [true, false] : binding == true || changed ? [true] : [];
            Check.Require((changed ? cursor == null : cursor == before) && calls.SequenceEqual(expected) &&
                (await db.Pairs.ListAsync(default)).Single().LastError == (eligible && binding == false ? nameof(TextKey.OnlineOnlyForeignRoot) : null),
                $"Wrong transition or cursor: eligible={eligible}, binding={binding}");
        }
        Check.Require(refusals.SequenceEqual([LogLine.Of("Failed","RefuseRoot",root,Text.Get(TextKey.OnlineOnlyForeignRoot,(TextArg.Path,root)),"Permanent")]),
            "Root refusal lost its reason or invented an exception");
    }

    internal static async Task OnlineRecovery()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = (await RepairChecks.Bound(root, cloud)) with { Id = Guid.NewGuid().ToString("N") };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        int ancestorReads = 0;
        var log = new RepairChecks.Log(line => {
            if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(IObservedStore.PinnedAncestorAsync), _, var count, _])
                Interlocked.Add(ref ancestorReads, int.Parse(count, System.Globalization.CultureInfo.InvariantCulture));
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        using var read = db.Connect();
        string Remote(string name) => pair.RemoteRoot + "/" + name;
        ItemRow? Row(string name) => read.Find(pair.Id, PathNames.Key(name));
        // Last completed PC observation before Windows dropped the names, including Release before Record.
        foreach (var name in new[] { "reverted", "updated", "deleted" })
        {
            var first = cloud.User.Create(Remote(name), [1]);
            var local = new LocalFacts(false, 1, first.Size, DateTimeOffset.FromUnixTimeSeconds(first.Modified).Ticks,
                name == "updated" ? LocalFacts.Unpinned : FileAttributes.Offline);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], volume.Head(), default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, first)], null, default);
            await db.Base.RecordAsync(pair.Id, [new(Row(name)!, RecordKind.Synced, local, first, null, null, 0)], default);
        }
        var original = Row("reverted")!.Remote!;
        var stale = cloud.User.Edit(Remote("reverted"), [2]);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("reverted", stale)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reverted = cloud.User.Edit(Remote("reverted"), [1]);
        var updated = cloud.User.Edit(Remote("updated"), [2]);
        cloud.User.Delete(Remote("deleted"));
        var unchanged = cloud.Snapshot(pair.RemoteRoot).Cursor;
        cloud.Faults.Add(new(nameof(cloud.DeleteAsync), 0, 1, FaultKind.LostBeforeWrite));
        using var cut = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        long? connection = null;
        PairLoop? loop = null;
        loop = new(pair, db, volume, Convergence.PcUser.Device(), _ => (cloud, cloud), SettingsParser.Load(), log, TimeProvider.System,
            () => (true, CloudFiles.Binding(root, pair.Id)), (bound, _) => {
                Check.Require(bound, "Unexpected unbind");
                if (CloudFiles.Binding(root, pair.Id) == null)
                {
                    CloudFiles.Register(pair);
                    cut.Cancel(); // Crash after rebind but before observation.
                }
                else connection ??= CloudFiles.CfConnectSyncRoot(root, (request, path, version, at, length) =>
                    loop!.FetchAsync(request, Path.GetRelativePath(root, path), version, at, length, default).GetAwaiter().GetResult(), _ => {}, log);
                return Task.CompletedTask;
            });
        try
        {
            try { await loop.RunAsync(cut.Token); } catch (OperationCanceledException) when (cut.IsCancellationRequested) { }
            Check.Require(await db.Observed.LocalCursorAsync(pair.Id, default) == null && !File.Exists(Path.Combine(root, "reverted")), "Rebind cut lost the restore boundary");
            var pump = volume.RunAsync(stop.Token); var run = loop.RunAsync(stop.Token);
            async Task Until(Func<bool> done)
            {
                while (!done()) { stop.Token.ThrowIfCancellationRequested(); if (run.IsCompleted) await run; await Task.Yield(); }
            }
            bool ColdAt(string name, RemoteFacts expected) => Row(name) is { Local: {} local, Base: {} saved } &&
                LocalFacts.IsOnlineOnlyAttributes(local.Cloud) && saved.RemoteRev == expected.Rev && File.Exists(Path.Combine(root, name));
            try
            {
                await Until(() => loop.Status.Phase == PairPhase.Idle && ColdAt("reverted", reverted) && ColdAt("updated", updated) && Row("deleted") == null);
                Check.Require(!File.Exists(Path.Combine(root, "deleted")) && cloud.Snapshot(pair.RemoteRoot).Cursor == unchanged && cloud.Faults.PendingCount == 1,
                    "Repair wrote to Dropbox or kept the rebuilt tombstone");
                foreach (var (name, expected) in new[] { ("reverted", original), ("updated", updated) })
                {
                    using var handle = LocalNative.Open(Path.Combine(root, name), LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                    var (identity, disk) = CloudFiles.CfGetPlaceholderInfo(handle);
                    Check.Require(identity == (expected.Rev!, expected.Hash!, expected.Size) && disk == 0, $"{name}: observed {identity}, disk={disk}; expected {expected.Rev}, {expected.Hash}, {expected.Size}");
                }
                const string ignored="~$arrival"; var file=Path.Combine(root,ignored);
                File.WriteAllText(file,"resident");
                await volume.ReachedAsync(pair.Id,volume.Head()).WaitAsync(stop.Token);
                Check.Require(File.GetAttributes(file).HasFlag(LocalFacts.Excluded) && Row(ignored)==null,
                    "VolumeFeed must mark a new ignored item without publishing a sync row");
                // A real deletion while still bound must take the opposite path from a missing name during registration loss.
                cloud.Faults.Take(nameof(cloud.DeleteAsync), 0, 1);
                File.Delete(Path.Combine(root, "updated"));
                await Until(() => Row("updated") == null && !cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path == Remote("updated")));
                cloud.User.CreateFolder(Remote("folder"));
                await Until(() => Row("folder")?.Base?.IsFolder == true);
                loop.Pin("folder", false);
                await Until(() => Row("folder")?.Local?.Cloud.HasFlag(LocalFacts.Unpinned) == true);
                int readsBeforeArrival = Volatile.Read(ref ancestorReads);
                var inherited = cloud.User.Create(Remote("folder/child"), [3]);
                await Until(() => ColdAt("folder/child", inherited));
                Check.Require(Volatile.Read(ref ancestorReads) == readsBeforeArrival + 1, "Missing file under pushed folder did not cost one ancestor lookup");
                await loop.UpdateRulesAsync(r => r with { NewFilesOnlineOnly = true }, stop.Token);
                var arrival = cloud.User.Create(Remote("arrival"), [3]);
                await Until(() => ColdAt("arrival", arrival));
                Check.Require(Volatile.Read(ref ancestorReads) == readsBeforeArrival + 1, "New-files switch caused an unnecessary ancestor lookup");
                File.WriteAllBytes(Path.Combine(root, "local"), [4]);
                await Until(() => Row("local")?.Base?.RemoteRev != null);
                loop.Pin("local", false);
                await Until(() => Row("local")?.Local is {} local && LocalFacts.IsOnlineOnlyAttributes(local.Cloud));
            }
            finally { stop.Cancel(); try { await Task.WhenAll(run, pump); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
        }
        finally
        {
            if (connection is {} key) CloudFiles.CfDisconnectSyncRoot(key);
            if (CloudFiles.Binding(root, pair.Id) == true) CloudFiles.Unregister(pair.Id);
        }
    }

    private static async Task LateActivityCompletion() {
        using var pc=new Convergence.PcUser(); var root=Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud=new FakeDropbox(TimeProvider.System); var pair=await RepairChecks.Bound(root,cloud);
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),default); await db.Pairs.AddAsync(pair,default);
        var log=new RepairChecks.Log(); await using var volume=new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(30)); using var first=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? late=null;
        var oldEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newEntered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next=new PairActivityInfo(PairActivityKind.Download,ReadPath:"new");
        var reader=new Reader(cloud,async (_,ct)=>{
            if(late==null) {
                var old=PairActivitySlot.Show(new(PairActivityKind.Upload,ReadPath:"old"));
                late=Task.Run(async ()=>{ await release.Task; old!.Dispose(); using var last=PairActivitySlot.Show(new(PairActivityKind.Record)); });
                oldEntered.SetResult();
            } else { using var op=PairActivitySlot.Show(next); newEntered.SetResult(); await Task.Delay(Timeout.Infinite,ct); }
            await Task.Delay(Timeout.Infinite,ct); throw new InvalidOperationException();
        });
        var loop=new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_=>(reader,cloud),SettingsParser.Load(),log,TimeProvider.System);
        async Task Drain(Task task,CancellationTokenSource stop) { stop.Cancel(); try { await task; } catch(OperationCanceledException) when(stop.IsCancellationRequested) {} }
        var run=loop.RunAsync(first.Token);
        try {
            await oldEntered.Task.WaitAsync(deadline.Token); Check.Require(loop.Activity?.ReadPath=="old","First session failed to claim its file");
            await Drain(run,first); run=loop.RunAsync(deadline.Token); await newEntered.Task.WaitAsync(deadline.Token);
            release.SetResult(); await late!.WaitAsync(deadline.Token);
            Check.Require(loop.Activity==next,"Late completion displaced the replacement session's operation");
        } finally { release.TrySetResult(); first.Cancel(); await Drain(run,deadline); }
    }

    // A platform without a change journal: walks every start, keeps the changes it sees from the walk's start position in memory
    // and records them when attached; changes seen after that wait until the next attachment (a backlog). Its first walk fails.
    internal sealed class JournalFree(VolumeFeed walker, IObservedStore store, Action<string?> afterWalk, Action? beforeFault = null) : ILocalObserver
    {
        private readonly List<(ulong At, string Path, string Full)> kept = [];
        private ulong at; internal int Walks;
        internal Func<Func<PathScope>, CancellationToken, Task>? Attaching { get; init; }
        internal Action<string,int?>? LoseObservation { get; private set; }
        internal Action? Changed { get; private set; } internal int WholeWalks;
        public bool WalksEveryStart { get; init; } = true;
        public JournalPosition Head() { lock (kept) return new(0, at); }
        internal void Saw(string path, string full) { lock (kept) kept.Add((++at, path, full)); }
        public bool CaughtUp(string pairId, JournalPosition head) => true;
        public Task ReachedAsync(string pairId, JournalPosition head) => Task.CompletedTask;
        public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string,int?> repair, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            List<LocalSeen> seen; ulong recorded;
            lock (kept) { seen = kept.Where(k => k.At > start.NextUsn).Select(k => new LocalSeen(k.Path, LocalStat.Read(k.Full))).ToList(); recorded = at; }
            await store.ApplyLocalAsync(pair.Id, seen, new(start.JournalId, recorded), ct);
            LoseObservation = repair; Changed = changed;
            if (Attaching != null) await Attaching(scope, ct);
            if (seen.Count != 0) changed();
            return () => false;
        }
        public void Detach(string pairId) { }
        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;
        public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            if (Interlocked.Increment(ref Walks) == 1) { beforeFault?.Invoke(); throw new IOException("first walk fails"); }
            if (rangeRoot == null) Interlocked.Increment(ref WholeWalks);
            await foreach (var batch in walker.WalkAsync(pair, scope, rangeRoot, ct, owned, reconcile)) yield return batch;
            afterWalk(rangeRoot == null ? null : PathNames.Key(rangeRoot.Path));
        }
        public LocalSeen? ReadRangeRoot(PairDef pair, string rangeKey, bool owned, PathScope scope, Action<string,long,bool>? reconcile) => walker.ReadRangeRoot(pair, rangeKey, owned, scope, reconcile);
        public ValueTask DisposeAsync() => walker.DisposeAsync();
    }
    // Every start walks; a failed walk continues the Dropbox cursor, an unread item and its Retry start no walk while other changes still
    // record, and a save made after a walk (start or Sync again range) or held in the backlog still syncs.
    private static async Task WalkEveryStart()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (root, cloud, pair) = await PairFixtureAsync(clock, pc);
        File.WriteAllBytes(Path.Combine(root, "local"), [1]); Directory.CreateDirectory(Path.Combine(root, "dir"));
        File.WriteAllBytes(Path.Combine(root, "dir", "a"), [4]); File.WriteAllBytes(Path.Combine(root, "dir", "b"), [5]);
        var remote = cloud.User.Create(pair.RemoteRoot + "/remote", [2]);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("remote", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var scoped = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var causes = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            var fields = line.Split(LogLine.FieldSeparator);
            if (fields is ["Stage", nameof(TextKey.StageRepair), var range, _, LogLine.InProgressOutcome] && range.Length != 0) scoped.Enqueue(range);
            if (fields is ["Stage", nameof(PairLoop.RequestRepair), _, var cause, _]) causes.Enqueue(cause);
        });
        JournalFree volume = null!; var syncAgain = false;
        void Save(string? range)
        {
            var name = range == null ? "saved" : syncAgain && range == PathNames.Key("dir") ? "dir/late" : null; var full = name == null ? null : Path.Combine(root, name);
            if (full == null || File.Exists(full)) return;
            File.WriteAllBytes(full, [3]); volume.Saw(name!, full);
        }
        await using var observer = volume = new JournalFree(new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log), db.Observed, Save);
        var reader = new Reader(cloud);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => { lock (volume) return (reader, cloud); }, SettingsParser.Load(), log, clock);
        bool Uploaded(string name) => cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/" + name, StringComparison.Ordinal));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var running = loop.RunAsync(stop.Token);
        async Task Settle(int walks)
        {
            while (loop.Status.Phase != PairPhase.Idle || volume.Walks < walks || db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Any(r => !r.Scanned) || await db.Observed.NextDueAsync(pair.Id, default) != null)
            {
                if (running.IsCompleted) await running; stop.Token.ThrowIfCancellationRequested();
                if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
            }
        }
        try
        {
            await Settle(2);
            Check.Require(Uploaded("saved"), "A save made after the start walk passed its folder was missed");
            Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ContinueAsync)] > 0, "Start without a journal listed Dropbox instead of continuing its cursor after a failed walk");
            // An unread local item fails with its notice, then again on its due back-off and on a Retry: no walk, which on Android would stop
            // recording (ChangeObserver Walking), and no Dropbox read. Another change still records and syncs meanwhile.
            var reads = reader.Calls[nameof(reader.ReadOneAsync)]; var walks = volume.Walks; var key = PathNames.Key("local"); var repairs = scoped.Count;
            bool Unread() => db.Pairs.Find(pair.Id, key)?.Local?.Size == -1;
            async Task Failed(int tries)
            {
                while (volume.Walks == walks && scoped.Count == repairs && Unread() && (db.Pairs.Find(pair.Id, key)?.Tries ?? 0) < tries)
                {
                    if (running.IsCompleted) await running; stop.Token.ThrowIfCancellationRequested();
                    if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
                }
                Check.Require(volume.Walks == walks && scoped.Count == repairs && Unread() && reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] == reads && db.Pairs.VisibleNotice(pair.Id, "local") != null,
                    $"An unread item without a journal started a Repair: walks {walks} -> {volume.Walks}, scoped {string.Join(",", scoped)}, reads {reads} -> {reader.Calls[nameof(reader.ReadOneAsync)]}");
            }
            await db.Observed.ApplyLocalAsync(pair.Id, [new("local", LocalFacts.Unread(false))], null, default); volume.Changed!();
            await Failed(2);
            Check.Require((await db.Pairs.RetryAsync(pair.Id, "local", default)).Unread, "Retry did not report the unread item");
            loop.Signal(); // What a Retry does after it makes the row due.
            await Failed(1);
            var other = Path.Combine(root, "other"); File.WriteAllBytes(other, [7]);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("other", LocalStat.Read(other))], null, default); volume.Changed!(); // Recorded as Android records it.
            while (!Uploaded("other")) { if (running.IsCompleted) await running; stop.Token.ThrowIfCancellationRequested(); if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield(); }
            Check.Require(volume.Walks == walks && db.Pairs.VisibleNotice(pair.Id, "local") != null, "An unrelated change while an item was unread walked or cleared the item");
            await db.Observed.ApplyLocalAsync(pair.Id, [new("local", LocalStat.Read(Path.Combine(root, "local")))], null, default); volume.Changed!(); // Its next change.
            await Settle(walks);
            Check.Require(volume.Walks == walks && db.Pairs.VisibleNotice(pair.Id, "local") == null && Uploaded("local"), "The unread item's next change did not sync it and clear its notice");
            var sibling = Path.Combine(root, "sibling"); File.WriteAllBytes(sibling, [6]); volume.Saw("sibling", sibling); // Seen, not yet recorded.
            PairRules? rules = null;
            walks = volume.Walks + 1; syncAgain = true;
            await db.Pairs.SetRulesAsync(pair.Id, r => rules = r with { FirstSyncs = [new("dir", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
            loop.RulesSaved(rules!); // Save > Sync again on a watched folder.
            await Settle(walks);
            Check.Require(Uploaded("late"), "A save made after a Sync again walk passed its folder was missed");
            Check.Require(Uploaded("sibling"), "Sync again dropped a change outside its folder that observation had seen but not yet recorded");
            long lists;
            lock (volume) // Hold the next session at provider lookup until the lost attachment is sampled.
            {
                Check.Require(!running.IsCompleted && loop.Status.ObservationAttached, "A live attached watcher was not reported");
                // Sample before the loss: its cancellation can run the next start inline on this thread, which re-enters this lock.
                walks = volume.Walks + 1; causes.Clear(); lists = reader.Calls[nameof(reader.ListAsync)];
                volume.LoseObservation!(nameof(JournalFree.LoseObservation),null);
                Check.Require(!running.IsCompleted && !loop.Status.ObservationAttached, "A live runner reported its cancelled watcher as attached");
            }
            await Settle(walks);
            // The restart's walk names the lost observation as its cause, and still continues the Dropbox cursor.
            Check.Require(causes.TryPeek(out var lost) && lost == Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, nameof(JournalFree.LoseObservation)), (TextArg.Value, "")) &&
                reader.Calls[nameof(reader.ListAsync)] == lists, "A lost observation without a journal did not log its cause before the next start walk: " + string.Join(" | ", causes) + "; lists " + lists + " -> " + reader.Calls[nameof(reader.ListAsync)]);
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
        Check.Require(Uploaded("local") && File.ReadAllBytes(Path.Combine(root, "remote")).SequenceEqual(new byte[] { 2 }), "Start without a journal did not walk and settle both sides");
    }
    public static async Task Run()
    {
        await RootNoticeChecks.Run();
        await GuardedPairError();
        await RootNoticeAfterRepair(nameof(TextKey.FailRootChanged), wrongRemote: true);
        await RootNoticeAfterRepair(nameof(TextKey.FailRootChanged), request: false);
        await RootNoticeAfterRepair(nameof(TextKey.PairNotSyncing), prior: nameof(TextKey.PairNotSyncing));
        await RootNoticeAfterRepair(nameof(TextKey.FailRootChanged), missingLocal: true);
        await ReturnedLocalRoot(null);
        await ReturnedLocalRoot(nameof(TextKey.FailRootChanged));
        await RootNoticeAfterRepair(null);
        await RootLossWithoutRequest();
        await ChangedLocalRootStopsUntilKeep(id => id with { VolumeSerial = id.VolumeSerial ^ 1 });
        await ChangedLocalRootStopsUntilKeep(id => id with { LocalRootFileId = "1" + id.LocalRootFileId });
        await ChangedLocalRootStopsUntilKeep(id => id with { LocalRootFileId = id.LocalRootFileId + "0" });
        await RepairOwedChecks.Run();
        await MissingLocalCursorContinuesDropbox();
        await MissingFeedPathKeepsDropboxCursor();
        await ObservationRecovery();
        await WalkEveryStart();
        await LateActivityCompletion();
        await UnreadWaitsForChange();
        await RetriedUnreadWaitsForChange();
        await VanishedListingStartsNoRepair(missingRoot: true);
        await VanishedListingStartsNoRepair(missingRoot: false);
        await DiskFullRetry();
        await DiskFullRepairRetry();
        await BindingMatrix();
        await OnlineRecovery();
        await Replacement();
        await ReplacementHold();
        await FolderMoveBoundaryCheck.Run();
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
            // A pending first sync now repairs its range at every session start, so the incremental workload runs after first sync.
            var pair = await RepairChecks.Bound(root, cloud);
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
            var timer = Stopwatch.StartNew();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
            var volumeTask = volume.RunAsync(stop.Token); var loopTask = loop.RunAsync(stop.Token);
            try
            {
                var until = RepairChecks.Until(volumeTask, loopTask, stop.Token);
                await until(() => loop.Status.Phase == PairPhase.Idle && Directory.Exists(Path.Combine(root, "changed")));
                Check.Require(Directory.Exists(Path.Combine(root, "changed")), "Single remote change did not converge");
                Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] == 0 && reader.Calls[nameof(reader.RootIdAsync)] == 0, "Incremental work required inventory or per-item metadata");
                Check.Require(reader.Calls[nameof(reader.DownloadAsync)] == 0 && db.Pairs.VisibleNotice(pair.Id,"export") == null && await db.Observed.NextDueAsync(pair.Id,default) == null, "ExportOnly listing was downloaded, raised a notice or remained due");
                DueBatch.SetMoveReadiness(seed, pair.Id, db.NowMs, default, ObservedStore.Scope(seed, pair.Id));
                var trace = SqlTrace.Attach(seed.Connection);
                try
                {
                    // Trace this actual catalogue lookup; the triggers above also see writes from the loop's private connections.
                    using var query = seed.Connection.CreateCommand(); query.CommandText = Sql.Get(SqlKey.Due);
                    query.Parameters.AddWithValue("$p", pair.Id); query.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); query.Parameters.AddWithValue("$complete", true); query.Parameters.AddWithValue("$limit", 1);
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
