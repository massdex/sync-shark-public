using SyncShark.Core.Act;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Harness;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Loop;

internal static class PairLoopChecks
{
    /// <summary>Reads all changes after a cursor as one page, as Dropbox gives them; the fake account gives them one by one.</summary>
    internal static Func<string, CancellationToken, Task<RemotePage>> WholeChange(FakeDropbox cloud) => async (cursor, token) =>
    {
        var page = await cloud.ContinueAsync(cursor, token);
        while (page.HasMore) { var next = await cloud.ContinueAsync(page.Cursor, token); page = next with { Entries = [.. page.Entries, .. next.Entries] }; }
        return page;
    };

    internal class Reader(FakeDropbox account, Func<string,CancellationToken,Task<RemotePage>>? delayedRead = null) : IRemoteReader
    {
        internal const string OneShotContinue = "OneShotContinue";
        internal RequestCounters Calls {get;} = new();
        public string Provider => account.Provider;
        public IRemoteReader ForObserver() => this;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get { Calls.Count(nameof(Clock)); return account.Clock; } }
        public async Task<(string FolderId,string NamespaceId)> RootIdAsync(string root, CancellationToken ct)
        {
            Calls.Count(nameof(RootIdAsync));
            // The fake reports a missing folder as a directory error; Dropbox reports a stopped read.
            try { return await account.RootIdAsync(root, ct); }
            catch (DirectoryNotFoundException) { throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged)); }
        }
        public virtual Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { Calls.Count(nameof(ReadOneAsync)); return account.ReadOneAsync(path, ct); }
        internal Func<string,bool,CancellationToken,IAsyncEnumerable<RemotePage>>? Listing { get; init; }
        public virtual IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) { Calls.Count(nameof(ListAsync)); return Listing?.Invoke(path, deleted, ct) ?? account.ListAsync(path, deleted, ct); }
        internal Func<string,bool,CancellationToken,IAsyncEnumerable<RemotePage>>? Children { get; init; }
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ChildrenAsync)); return Children?.Invoke(path, retry, ct) ?? account.ChildrenAsync(path, ct, retry); }
        public virtual Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ContinueAsync)); if (!retry) Calls.Count(OneShotContinue); return delayedRead?.Invoke(cursor, ct) ?? account.ContinueAsync(cursor, ct, retry); }
        public virtual Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => account.WaitForChangeAsync(cursor, ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) { Calls.Count(nameof(LastDeletionAsync)); return account.LastDeletionAsync(path, ct); }
        internal Action? BeforeDownload { get; init; }
        /// <summary>Fails a download that has been counted, or holds it up.</summary>
        internal volatile Func<CancellationToken, Task>? BeforeDownloadAsync;
        public virtual async Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct)
        {
            Calls.Count(nameof(DownloadAsync)); BeforeDownload?.Invoke();
            if (BeforeDownloadAsync is { } before) await before(ct);
            return await account.DownloadAsync(path, rev, ct);
        }
        public IContentHash NewHash() => account.NewHash();
    }
    internal static async Task Replacement()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var root = pair.LocalRoot;
        var path = Path.Combine(root, "item");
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
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, TimeProvider.System);
        var running = loop.RunAsync(stop.Token);
        try { await RepairChecks.Until("the replacement settled", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.Idle); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.SingleOrDefault()?.Facts == remote, "Replacement deleted the winning Dropbox revision");
        Check.Require(File.ReadAllBytes(path).SequenceEqual(winner) && await db.Observed.NextDueAsync(pair.Id, default) == null,
            "Replacement arrival did not settle to the winner");
        // The stopped loop's last published phase is Idle, so only the pending request can make it non-idle.
        Check.Require(loop.Status.Phase == PairPhase.Idle, "Stopped loop did not end idle");
        loop.RequestRepair(); Check.Require(loop.Status.Phase != PairPhase.Idle, "Queued Repair reported idle");
    }
    // A delete that the PC journal has not caught up with is held: the loop then waits for an event and neither looks again by itself nor sets
    // itself a time to. The journal's progress releases it.
    private static async Task ReplacementHold()
    {
        var clock=new FakeTimeProvider(); using var pc=new Convergence.PcUser(clock); var (pair,cloud)=await RepairChecks.Bound(pc,clock);
        var root=pair.LocalRoot; var path=Path.Combine(root,"item");
        File.WriteAllBytes(path,[1]); File.SetLastWriteTimeUtc(path,DateTime.UnixEpoch);
        var winner=cloud.User.Create(pair.RemoteRoot+"/item",[2,3]); await using var db=await Db.OpenAsync(pc.At("fixture.db"),default,clock); await db.Pairs.AddAsync(pair,default);
        var log=new RepairChecks.Log(line=>{if(line.StartsWith("Effect	Download	",StringComparison.Ordinal)) db.Observed.ApplyLocalAsync(pair.Id,[new("item",null)],null,default).GetAwaiter().GetResult();});
        await using var volume=new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("item",winner)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        JournalPosition before=default!;
        var reader=new Reader(cloud){BeforeDownload=()=>{before=volume.Head();volume.AttachAsync(pair,()=>new(pair,DriveType.Fixed),before,()=>{},(_,_)=>{},default).GetAwaiter().GetResult();}};
        var loop=new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_ => new((reader, cloud)),SettingsParser.Load(),log,clock);
        using var stop=new CancellationTokenSource(); var running=Task.Run(()=>loop.RunAsync(stop.Token)); Task? pump=null;
        try { await RepairChecks.Until("the delete was held for the PC journal",Task.CompletedTask,running,stop.Token,()=>loop.Activity is {Kind:PairActivityKind.WaitForObservations,ReadSide:Side.Local});
            // A stale feed wake can cause one recheck. With no new observations, the provider must not be consulted repeatedly.
            var searches=reader.Calls[nameof(reader.Clock)];
            Check.Require(!clock.AdvanceToNextTimer(),"Held loop set itself a time to look again");
            Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==winner && await db.Observed.NextDueAsync(pair.Id,default) <= clock.GetUtcNow().ToUnixTimeMilliseconds(),"Loop dropped or delayed held delete");
            await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],null,default);
            Check.Require(reader.Calls[nameof(reader.Clock)]<=searches+1,"Held loop polled decisions without feed progress");
            pump=volume.RunAsync(stop.Token);
            await RepairChecks.Until("the held turn settled",pump,running,stop.Token,()=>loop.Status.Phase==PairPhase.Idle);
            Check.Require(await db.Observed.NextDueAsync(pair.Id,default)==null && cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==winner && File.ReadAllBytes(path).SequenceEqual(new byte[]{2,3}),"Held turn did not settle from journal progress");
        } finally {await RepairChecks.Stopped(pump==null ? running : Task.WhenAll(running,pump),stop);}
    }
    // A file that cannot be read fails with its one notice and stays failed on its due back-off, starting no Repair; its next observed
    // change, or without one the next try after it can be read again, syncs it and clears the notice.
    private static async Task UnreadIsTriedAgain(bool changed)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot; var path = Path.Combine(root, "item");
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        File.WriteAllBytes(path,[1]);
        var rights = AclFixture.Deny(path, AclFixture.MetadataAccess);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var log = RepairLog(out var repairs); await using var volume = new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalFacts.Unread(false,TextKey.SkipUnreadable))],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("item",remote)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try {
            // The first failure and one due retry on its back-off; a Repair ends the wait early so the check names it.
            await Comes(loop, clock, stop, running, "the unread item failed twice", () => !repairs.IsEmpty || db.Pairs.Find(pair.Id, PathNames.Key("item"))?.Tries >= 2);
            Check.Require(repairs.IsEmpty && db.Pairs.VisibleNotice(pair.Id, "item")?.LastError == nameof(TextKey.FailLocalUnreadable),
                "A due unread item started a Repair: ranges=" + string.Join(",", repairs));
            AclFixture.Restore(path, rights);
            if (changed) { await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],null,default); loop.Signal(); } // Its next change.
            await Comes(loop, clock, stop, running, "the unread item was synced, changed=" + changed,
                async () => loop.Status.Phase == PairPhase.Idle && await db.Observed.NextDueAsync(pair.Id,default) == null);
            Check.Require(repairs.IsEmpty && db.Pairs.VisibleNotice(pair.Id, "item") == null && db.Pairs.Find(pair.Id, PathNames.Key("item"))?.Base != null,
                "The unread item was not synced or kept its notice: changed=" + changed + ", ranges=" + string.Join(",", repairs));
        } finally { await RepairChecks.Stopped(running, stop); }
    }
    // Waits while the running loop comes to a state, ending each of its retry waits at once.
    private static Task Comes(PairLoop loop, FakeTimeProvider clock, CancellationTokenSource stop, Task running, string awaited, Func<Task<bool>> done) => Check.Within(awaited, async ct =>
    {
        while (!await done())
        {
            ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running;
            if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || !clock.AdvanceToNextTimer()) await Task.Yield();
        }
    }, stop.Token, () => $"phase {loop.Status.Phase}, activity {loop.Activity?.Kind}");
    internal static Task Comes(PairLoop loop, FakeTimeProvider clock, CancellationTokenSource stop, Task running, string awaited, Func<bool> done) =>
        Comes(loop, clock, stop, running, awaited, () => Task.FromResult(done()));
    private static Task Settle(PairLoop loop, FakeTimeProvider clock, CancellationTokenSource stop, Task running, string awaited, Func<bool> done) =>
        Comes(loop, clock, stop, running, awaited, () => done() && loop.Status.Phase == PairPhase.Idle);
    // Two Dropbox-unreadable items that are due again without a press start no Repair and keep both notices until each item's next change, which downloads it.
    private static async Task UnreadWaitsForChange()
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
            await Settle(loop, clock, stop, running, "both unread items failed", () => unread.All(name => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Tries > 0));
            foreach (var name in unread) Check.Require((await db.Pairs.RetryAsync(pair.Id, name, default)).Unread != null, "Retry did not report an unread item");
            loop.Signal(); // The rows are due; no press asked the loop for a scan.
            // Each fails again at once and once more on its due back-off; a Repair of either ends the wait early so the check names it.
            await Settle(loop, clock, stop, running, "both retried items failed again", () => unread.Any(name => ranges.Contains(PathNames.Key(name))) || unread.All(name => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Tries >= 2));
            Check.Require(ranges.IsEmpty && reader.Calls[nameof(reader.ListAsync)] == 0 && !Downloaded() && unread.All(name => db.Pairs.VisibleNotice(pair.Id, name) != null),
                "A due Dropbox-unreadable item started a Repair or lost its notice before its next change: " + string.Join(",", ranges));
            await db.Observed.ApplyRemoteAsync(pair.Id, readable, null, default); loop.Signal(); // Each item's next change.
            await Settle(loop, clock, stop, running, "both items were downloaded", Downloaded);
            Check.Require(unread.All(name => db.Pairs.VisibleNotice(pair.Id, name) == null), "The next change did not clear a Dropbox-unreadable notice");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }
    private static Task TwinsWaitForRename() => WithClock(async (clock, _, pair, cloud, db) =>
    {
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { FirstSyncs = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Scanned: true)] }, default);
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        var other = cloud.User.CreateFolder(pair.RemoteRoot + "/other");
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        var twins = new[] { "A", "a" }.Select(id => new RemoteSeen(RelativePaths.RefusedSpelling("twin", id),
            new(false, id, null, null, RemoteFacts.NonDownloadable, 0))).ToArray();
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("twin", new(false, twins[0].Path, null, null, -1, 0)), .. twins, new("other", other)],
            cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var (loop, startStop, running) = StartLoop(pair, db, volume, new Reader(cloud), cloud, log, clock); using var stop = startStop;
        PairRules Rules() => db.Pairs.Find(pair.Id)!.Rules;
        try
        {
            await Settle(loop, clock, stop, running, "the twins waited", () => db.Pairs.Find(pair.Id, PathNames.Key("twin"))?.Tries > 0);
            Check.Require(Rules() is { FirstSynced: true, FirstSyncs.Count: 0 } && await db.Observed.NextDueAsync(pair.Id, default) == long.MaxValue,
                "The twins held the first sync open or scheduled a retry");
            PressedRetryCheck.PassMonth(clock);
            PairRules? saved = null;
            await db.Pairs.SetRulesAsync(pair.Id, r => saved = r with { Removals = [new("other", Side.Remote)] }, default);
            loop.RulesSaved(saved!);
            await Settle(loop, clock, stop, running, "the unrelated untick completed", () => Rules() is { Exclusions: [{ Path: "other", Kept: Kept.Local }], Removals.Count: 0 });
            Check.Require(twins.All(t => db.Pairs.Find(pair.Id, PathNames.Key(t.Path))?.Remote == t.Facts), "A waiting item lost its ID");
            Check.Require(await db.Notices.NoticesAsync(pair.Id, default).ToArrayAsync() is
                [{ Path: "twin", Error: nameof(TextKey.FailNameForbidden), Argument: "twin", Tries: 1, NextTryMs: long.MaxValue }],
                "The twins did not keep one names notice at their real path");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    });
    // The store names a waiting file only when no other item has a next try; an item that waits for a change has none.
    private static async Task OnlyOneWaitingFileHasAName()
    {
        using var pc = new Convergence.PcUser(); var (pair, _) = await RepairChecks.Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("items.db"), default); await db.Pairs.AddAsync(pair, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("a", new LocalFacts(false, 1, 1, 1)), new("b", new LocalFacts(false, 2, 1, 1)), new("dir", new LocalFacts(true, 3, 0, 1))], null, default);
        const long now = 1000, change = long.MaxValue;
        foreach (var (a, b, dir, due, file) in new (long, long, long, long, string?)[] {
            (5000, change, change, 5000, "a"), (change, 5000, change, 5000, "b"),
            (5000, 5000, change, 5000, null), // Both names of a refused rename wait until one time.
            (5000, 7000, change, 5000, null), (5000, change, 7000, 5000, null), (change, change, 5000, 5000, null), (change, change, change, change, null) })
        {
            foreach (var (path, next) in new[] { ("a", a), ("b", b), ("dir", dir) })
            {
                var row = db.Pairs.Find(pair.Id, PathNames.Key(path))!;
                await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Failed, row.Local, null, null, nameof(TextKey.FailLocalInUse), next)], default);
            }
            var (batch, nextDueMs) = DueBatch.Read(db, pair.Id, now, int.MaxValue, default);
            Check.Require(batch.Rows.Count == 0 && nextDueMs == due && batch.WaitingFile == file, $"a={a}, b={b}, dir={dir}: read {nextDueMs} for {batch.WaitingFile ?? "no file"}");
        }
    }
    // The wait for the next try names its file while that is the only one; a second file or an unread journal end leaves only the time.
    private static async Task OneRefusedFileIsNamed()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock); var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        var log = RepairLog(out var repairs);
        await using var db = await Db.OpenAsync(pc.At("items.db"), default, clock); await db.Pairs.AddAsync(pair, default);
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        RemoteSeen Seen(string name) => new(name, cloud.User.Create(pair.RemoteRoot + "/" + name, [3]));
        RemoteSeen Unread(RemoteSeen seen) => seen with { Facts = seen.Facts! with { Size = -1 } };
        RemoteSeen x = Seen("x"), y = Seen("y");
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [Unread(x)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var (loop, startStop, running) = StartLoop(pair, db, volume, new Reader(cloud), cloud, log, clock); using var stop = startStop;
        // The store is asked first: the wait read after it is then the one that follows the asked change.
        async Task<PairActivityInfo> Wait(string awaited, Func<bool> stored)
        {
            PairActivityInfo? seen = null;
            await Comes(loop, clock, stop, running, awaited, () => stored() && (seen = loop.Activity)?.Kind == PairActivityKind.WaitForRetry);
            return seen!;
        }
        bool Failed(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Tries > 0;
        bool Synced(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Base != null;
        async Task Change(RemoteSeen seen) { await db.Observed.ApplyRemoteAsync(pair.Id, [seen], null, default); loop.Signal(); }
        try
        {
            var one = await Wait("one file waits for its next try", () => Failed("x"));
            Check.Require(one is { ReadPath: "x", IsFolder: false, RetryAtUtc: not null, WaitReason: null }, "The one waiting file was not named: " + one);
            await Change(Unread(y));
            var two = await Wait("two files wait for their next try", () => Failed("y"));
            Check.Require(two is { ReadPath: null, IsFolder: null, RetryAtUtc: not null }, "One of two waiting files was named: " + two);
            await Change(y);
            var left = await Wait("one file is left", () => Synced("y"));
            Check.Require(left is { ReadPath: "x", IsFolder: false }, "The file left waiting was not named: " + left);
            volume.EndUnread = true; loop.Signal();
            PairActivityInfo? unread = null;
            await Comes(loop, clock, stop, running, "the journal end could not be read", () => (unread = loop.Activity)?.WaitReason != null);
            Check.Require(unread is { Kind: PairActivityKind.WaitForRetry, ReadPath: null, IsFolder: null }, "A wait of the whole pair named a file: " + unread);
            volume.EndUnread = false;
            await Change(x);
            await Comes(loop, clock, stop, running, "nothing waits any more", () => Synced("x") && loop.Activity?.Kind == PairActivityKind.Idle);
            Check.Require(loop.Activity is { ReadPath: null, IsFolder: null } && repairs.IsEmpty, "The name stayed after the retry, or a refused file started a Repair");
        }
        finally { await RepairChecks.Stopped(running, stop); }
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
        var cursors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reader = new Reader(cloud, (cursor, ct) => {
            cursors.Enqueue(cursor);
            if (missingRoot && cursors.Count == 1) cloud.User.Delete(pair.RemoteRoot);
            return missingRoot || cursors.Count == 1 ? Task.FromException<RemotePage>(new FileNotFoundException()) : cloud.ContinueAsync(cursor, ct);
        });
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try
        {
            await Comes(loop, clock, stop, running, "the vanished listing was read again or stopped the pair",
                () => running.IsCompleted || cursors.Count >= 2 && (missingRoot || loop.Status.Phase == PairPhase.Idle));
            if (running.IsCompleted) await running;
            Check.Require(reader.Calls[nameof(reader.RootIdAsync)] == 2, "The start and a vanished listing did not verify the root once each");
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
            await Settle(loop, clock, stop, running, "the requested Repair ended and Dropbox was read again", () => cursors.Count != resumed);
            Check.Require(repairs.Count == 2 && reader.Calls[nameof(reader.ListAsync)] == 2 && loop.Status.LastRepairEnd != null,
                "A failed requested Repair must retry once and complete after the listing recovers");
        }
        finally { await RepairChecks.Stopped(running, stop); }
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
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
            await Settle(loop, clock, stop, running, "the later file was downloaded", () => File.Exists(path));
            Check.Require(walks.SequenceEqual([""]) && reader.Calls[nameof(reader.RootIdAsync)] == 2 &&
                reader.Calls[nameof(reader.ListAsync)] == 0, "Expected one local walk and only the Dropbox root checks of the start and the missing path");
            Check.Require(cursors.Take(2).SequenceEqual([saved, saved]) && File.ReadAllBytes(path).SequenceEqual(content),
                "The intact root did not resume the saved Dropbox cursor and download the change");
        }
        finally { await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); }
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
            Check.Require(await Host.HostWaits.Comes("the Dropbox cursor was continued", continued.Task, running) == saved && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                repairs.SequenceEqual([""]) && loop.Status.LastRepairEnd != null && await db.Observed.LocalCursorAsync(pair.Id, stop.Token) != null,
                "A missing PC position must complete a local walk and continue the saved Dropbox cursor without listing");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }
    private static async Task RootNoticeAfterRepair(string? expected, bool request = true, bool wrongRemote = false,
        bool missingLocal = false, string prior = nameof(TextKey.FailRootChanged))
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
        if (wrongRemote) pair = pair with { Roots = pair.Roots! with { RemoteRootId = "other" } };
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
            if (wrongRemote) await Check.Within("the pair stopped", ct => running.WaitAsync(ct));
            else if (missingLocal) await RepairChecks.Until("the missing folder is looked for again later", volume.RunAsync(stop.Token), running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            else await Settle(loop, clock, stop, running, "the pair was observed", () => loop.Status.ObservationAttached);
            Check.Require(reader.Calls[nameof(reader.RootIdAsync)] == (request && !wrongRemote ? 2 : 1) &&
                (missingLocal || reader.Calls[nameof(reader.ListAsync)] == (request && !wrongRemote ? 1 : 0)) &&
                (loop.Status.LastRepairEnd != null) == !(wrongRemote || missingLocal), "Wrong whole-pair Repair scope or outcome");
            var actual = db.Pairs.Find(pair.Id)!.LastError;
            Check.Require(actual == expected, $"Repair left {actual ?? "no error"}, expected {expected ?? "no error"}");
            Check.Require(clears.SequenceEqual(expected == null ? [prior] : Array.Empty<string>()), "Wrong clear log after Repair");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    private static async Task ReturnedLocalRoot(string? prior)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
            var pump = volume.RunAsync(stop.Token);
            await RepairChecks.Until("the missing folder stopped the session", pump, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry || running.IsCompleted);
            Check.Require(db.Pairs.Find(pair.Id)!.LastError == (prior ?? nameof(TextKey.LocalRootMissing)) && !running.IsCompleted,
                "The missing Windows root did not report a retryable stop");
            Directory.CreateDirectory(root);
            var firstWait = loop.Activity?.RetryAtUtc;
            await RepairChecks.Until("the retry had its time", pump, running, stop.Token, clock.AdvanceToNextTimer);
            await RepairChecks.Until("the substitute folder stopped the session", pump, running, stop.Token, () => running.IsCompleted || loop.Activity?.RetryAtUtc is {} next && next != firstWait);
            Check.Require(!running.IsCompleted && !loop.Status.ObservationAttached && db.Pairs.Find(pair.Id)!.Roots == pair.Roots &&
                db.Pairs.Find(pair.Id)!.LastError == (prior ?? nameof(TextKey.RootLocalIdentityChanged)) && reader.Calls[nameof(reader.ContinueAsync)] == 0,
                "A substitute was accepted, stopped permanently or overwrote an unrelated error");
            Check.Require(waits.SequenceEqual(new[] { TextKey.LocalRootMissing, TextKey.RootLocalIdentityChanged }.Select(key =>
                LogLine.Of("Wait", nameof(PairLoop), root, Text.Get(key, (TextArg.Path, root)), nameof(Outcome.Transient)))),
                "Each local root stop must log one Wait line with its notice even when an unrelated error is kept");
            Directory.Move(root, pc.At("substitute"));
            Directory.Move(pc.At("away"), root);
            cloud.User.Create(pair.RemoteRoot + "/arrived", [7]);
            await Settle(loop, clock, stop, running, "the pair was observed", () => loop.Status.ObservationAttached);
            Check.Require(db.Pairs.Find(pair.Id)!.LastError == prior && File.ReadAllBytes(Path.Combine(root, "arrived")).SequenceEqual(new byte[] { 7 }) &&
                repairs.IsEmpty && reader.Calls[nameof(reader.ListAsync)] == 0 && db.Pairs.RepairOwed(pair.Id) == null,
                "Original root did not resume from the saved cursors without Repair");
            Check.Require(clears.SequenceEqual(prior == null ? [nameof(TextKey.RootLocalIdentityChanged)] : Array.Empty<string>()),
                "Attachment must log only the local notice it cleared");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    private static async Task ChangedLocalRootStopsUntilKeep(Func<RootIds, RootIds> substitute)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
            await RepairChecks.Until("the changed root stopped the session", Task.CompletedTask, running, stop.Token, () => running.IsCompleted || loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(!running.IsCompleted && repairs.IsEmpty && volume.Walks == 0 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                db.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.RootLocalIdentityChanged), "A changed root reached a walk or did not wait for the original");
        }
        finally { await RepairChecks.Stopped(running, stop); }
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
        var log = RepairLog(out var repairs);
        using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        await using var db = await RepairChecks.Stored(pc, pair, clock);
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
            await Settle(loop, clock, stop, running, "the retried walk ended and the later file was downloaded", () => volume.Walks >= 2 && File.Exists(path));
            Check.Require(cursors.Take(2).SequenceEqual([saved, saved]) && File.ReadAllBytes(path).SequenceEqual(content),
                "The retried walk did not resume the saved Dropbox cursor and download the change");
            Check.Require(repairs.Count == 2 && reader.Calls[nameof(reader.RootIdAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                db.Pairs.RepairOwed(pair.Id) == null && db.Pairs.Find(pair.Id)!.LastError == null,
                "A Windows root stop queued another listing or kept a stale missing notice");
        }
        finally { await RepairChecks.Stopped(running, stop); }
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
            var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
                    await Settle(loop, clock, stop, running, "the pair was observed", () => loop.Status.ObservationAttached);
                    volume.LoseObservation!(cause.ToString(), null);
                    await RepairChecks.Until("the lost observation stopped the session", Task.CompletedTask, running, stop.Token,
                        () => running.IsCompleted || repairs.Count != 1 || loop.Activity?.Kind == PairActivityKind.WaitForRetry);
                    var notice = cause == TextKey.FailRootChanged ? TextKey.RootLocalIdentityChanged : cause;
                    Check.Require(!loop.Status.ObservationAttached && repairs.Count == 1 && db.Pairs.Find(pair.Id)?.LastError == notice.ToString() &&
                        !running.IsCompleted, "Wrong root stop or retry");
                    await Settle(loop, clock, stop, running, "the pair was observed again", () => repairs.Count == 2 && loop.Status.ObservationAttached);
                    Check.Require(db.Pairs.Find(pair.Id)?.LastError == null && reader.Calls[nameof(reader.ListAsync)] == 0 &&
                        await db.Observed.RemoteCursorAsync(pair.Id, default) == saved,
                        "Root observation loss discarded the Dropbox cursor");
                    continue;
                }
                await Settle(loop, clock, stop, running, "the Dropbox cursor was continued", () => reader.Calls[nameof(reader.ContinueAsync)] > 0);
                Check.Require(volume.Walks == 2 && loop.Status.LastRepairEnd != null && reader.Calls[nameof(reader.ListAsync)] == (savedRemote ? 0 : 2),
                    $"Failed walk changed inventory scope: saved remote={savedRemote}, walks={volume.Walks}, lists={reader.Calls[nameof(reader.ListAsync)]}");
                if (!savedRemote) continue;
                loop.RequestRepair();
                await Settle(loop, clock, stop, running, "the requested Repair ended", () => repairs.Count == 3);
                Check.Require(reader.Calls[nameof(reader.ListAsync)] == 1, "Explicit Repair after local recovery must list Dropbox");
            }
            finally { await RepairChecks.Stopped(running, stop); }
        }
    }
    private sealed class ActivityLog(Func<string, Exception?> append) : ILog
    {
        public Exception? LastFailure { get; private set; }
        public void Line(string text) => LastFailure = append(text);
    }

    // Linux ENOSPC as reported by a phone, not a Windows disk-full HRESULT.
    private sealed class PhoneStorage : PortableNames, ILocalFiles
    {
        internal const int NoSpace = 28;
        public bool IsDiskFull(Exception error) => error is IOException { HResult: NoSpace };
    }

    internal static Task ActivityWrites() => Check.All(
        new(nameof(ActivityAtOpening), ActivityAtOpening), new(nameof(ActivityAfterScan), ActivityAfterScan),
        new(nameof(ConfirmedUploads), () => ConfirmedUploads(false)), new(nameof(ConfirmedUploads) + "AfterProbe", () => ConfirmedUploads(true)));

    internal static async Task WithClock(Func<FakeTimeProvider, Convergence.PcUser, PairDef, FakeDropbox, Db, Task> check, Func<FakeTimeProvider, FakeDropbox>? account = null)
    {
        var clock = new FakeTimeProvider();
        using var pc = new Convergence.PcUser(clock);
        var cloud = account?.Invoke(clock) ?? new(clock);
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
        await using var db = await RepairChecks.Stored(pc, pair, clock);
        await check(clock, pc, pair, cloud, db);
    }

    private static readonly string Answer = Text.Get(TextKey.ProviderFailure, (TextArg.Name, "files/list_folder"), (TextArg.Count, "500"), (TextArg.Message, "internal_error"));

    // Home shows the reason of the wait: a sentence of ours, or the general one in the place of a technical text, which the log keeps.
    private static Task WaitSays(Action fail, string? sentence) => WithClock(async (clock, _, pair, cloud, db) =>
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(lines.Enqueue);
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { });
        Exception? thrown = null;
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ =>
        {
            try { fail(); }
            catch (Exception e)
            {
                thrown = e;
                throw;
            }
            return new((cloud, cloud));
        }, SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var running = loop.RunAsync(stop.Token);
        try
        {
            await RepairChecks.Until("the session waits for its next try", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(loop.Activity?.WaitReason == (sentence ?? Text.Get(TextKey.RequestFailed)), "Home shows: " + loop.Activity?.WaitReason);
            Check.Require(lines.Any(line => line.Contains(LogLine.EscapeField(thrown!.Message), StringComparison.Ordinal)), "The log lost: " + thrown?.Message);
        }
        finally { await RepairChecks.Stopped(running, stop); }
    });

    private sealed class WatchedReader(FakeDropbox account, Action atEnd) : Reader(account)
    {
        public override async Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct)
        {
            await using var body = await base.DownloadAsync(path, rev, ct);
            using var copy = new MemoryStream();
            await body.CopyToAsync(copy, ct);
            return new Body(copy.ToArray(), atEnd);
        }

        private sealed class Body(byte[] bytes, Action atEnd) : MemoryStream(bytes)
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
            {
                if (Position == Length) atEnd();
                return base.ReadAsync(buffer, ct);
            }
        }
    }

    // A download gives Home the bytes it has written, as an upload does.
    private static Task DownloadTellsItsBytes() => WithClock(async (clock, _, pair, cloud, db) =>
    {
        cloud.User.Create(pair.RemoteRoot + "/new", [1, 2, 3]);
        var log = RepairLog(out var _);
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { Walks = 1, WalksEveryStart = false };
        PairLoop? loop = null;
        PairActivityInfo? seen = null;
        var reader = new WatchedReader(cloud, () => seen ??= loop!.Activity);
        loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var running = loop.RunAsync(stop.Token);
        try { await Comes(loop, clock, stop, running, "the file arrived", () => db.Pairs.Find(pair.Id, PathNames.Key("new"))?.Base != null); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(seen is { Kind: PairActivityKind.Download, BytesDone: 3, BytesTotal: 3 }, "A download did not tell its bytes: " + seen);
    });

    private static Task ActivityAtOpening() => WithClock(async (clock, _, pair, cloud, db) =>
    {
        var denied = new IOException("phone log", PhoneStorage.NoSpace);
        int calls = 0, probes = 0;
        var log = new ActivityLog(line => {
            if (line.StartsWith("Wait\tActivity\t", StringComparison.Ordinal)) probes++;
            return denied;
        });
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { });
        var loop = new PairLoop(pair, db, volume, new PhoneStorage(), _ => { calls++; return new((cloud, cloud)); }, SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit); var running = loop.RunAsync(stop.Token);
        try {
            await RepairChecks.Until("refused binding and probe", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(calls == 0 && probes == 1 && volume.Walks == 0 && loop.Status.Phase == PairPhase.DiskFull &&
                loop.Activity?.WaitReason == Text.Get(TextKey.FailLocalNoSpace), "A refused Activity write reached the provider or lost the device's full-volume reason");
        } finally { await RepairChecks.Stopped(running, stop); }
    });

    private static async Task ActivityAfterScan()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        File.WriteAllText(Path.Combine(pair.LocalRoot, "local"), "body");
        await using var db = await RepairChecks.Stored(pc, pair, clock);
        var refused = new UnauthorizedAccessException("private path"); bool scanning = false;
        var log = new ActivityLog(line => {
            if (line.StartsWith("Stage\tStageRepair\t", StringComparison.Ordinal)) scanning = true;
            return scanning ? refused : null;
        });
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { Walks = 1, WalksEveryStart = false };
        var reader = new Reader(cloud);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit); var running = loop.RunAsync(stop.Token);
        try {
            await RepairChecks.Until("Activity failed after a completed scan", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(loop.Status.LastRepairEnd != null && loop.Activity?.WaitReason == Text.Get(TextKey.WaitActivityWrite) &&
                db.Pairs.Find(pair.Id, PathNames.Key("local"))?.Local != null && cloud.Snapshot(pair.RemoteRoot).Entries.Length == 0,
                "The first turn sent a file or showed the raw append error");
            scanning = false;
            await Comes(loop, clock, stop, running, "the saved cursors resumed", () => loop.Status.Phase == PairPhase.Idle);
            Check.Require(volume.WholeWalks == 1 && reader.Calls[nameof(reader.ListAsync)] == 1 && db.Pairs.RepairOwed(pair.Id) == null &&
                db.Pairs.Find(pair.Id, PathNames.Key("local"))?.Base?.RemoteRev != null, "Recovery skipped the upload or started a second scan");
        } finally { await RepairChecks.Stopped(running, stop); }
    }

    private static Task ConfirmedUploads(bool probe) => WithClock(async (clock, _, pair, cloud, db) =>
    {
        var refused = new UnauthorizedAccessException("private path");
        int probes = 0, effects = 0, waits = 0, records = 0;
        var log = new ActivityLog(line => {
            if (line.StartsWith("Wait\tActivity\t", StringComparison.Ordinal)) { probes++; return null; }
            if (line.StartsWith("Wait\tPairLoop\t", StringComparison.Ordinal)) waits++;
            if (line.StartsWith("Stage\tRecordAsync\t", StringComparison.Ordinal)) records++;
            if (line.StartsWith("Effect\tUpload\t", StringComparison.Ordinal)) return ++effects % cloud.UploadBatchMaximum == 1 ? refused : null;
            return probe && line.StartsWith("Issue\tStartBindingAsync\t", StringComparison.Ordinal) ? refused : null;
        });
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        foreach (var name in new[] { "a", "b", "c", "d", "e" }) {
            var path = Path.Combine(pair.LocalRoot, name); File.WriteAllText(path, name);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(path))], volume.Head(), default);
        }
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var settings = SettingsParser.Load();
        settings = settings with { Backoff = settings.Backoff with { BackoffJitter = 0 } };
        var reader = new ExclusionLoopChecks.GatedReader(cloud) { FeedHold = new() };
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), settings, log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit); var running = loop.RunAsync(stop.Token);
        try {
            TimeSpan previous = default;
            for (int attempt = 1; attempt <= (probe ? 2 : 1); attempt++) {
                var count = attempt * cloud.UploadBatchMaximum;
                await RepairChecks.Until("one wait after the confirmed group", Task.CompletedTask, running, stop.Token,
                    () => effects >= count && loop.Activity?.Kind == PairActivityKind.WaitForRetry);
                var delay = loop.Activity!.RetryAtUtc!.Value - clock.GetUtcNow();
                var sent = cloud.Snapshot(pair.RemoteRoot).Entries;
                Check.Require(delay > previous && delay == settings.Backoff.RetryDelay(attempt) && waits == attempt && probes == (probe ? attempt : 0) &&
                    loop.Activity?.WaitReason == Text.Get(TextKey.WaitActivityWrite) && records == attempt && effects == count && sent.Length == count &&
                    sent.All(e => db.Pairs.Find(pair.Id, PathNames.Key(PathNames.Name(e.Path)))?.Base?.RemoteRev == e.Facts!.Rev),
                    $"Attempt {attempt}: {effects} effects, {records} records, {waits} waits, {probes} probes, delay {delay}");
                previous = delay;
                if (probe && attempt == 1) await RepairChecks.Until("the first retry", Task.CompletedTask, running, stop.Token, clock.AdvanceToNextTimer);
            }
        } finally { await RepairChecks.Stopped(running, stop); }
    }, clock => new(clock) { UploadBatchMaximum = 2 });

    private static async Task DiskFullRetry()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
        loop = new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_ => new((cloud, cloud)),SettingsParser.Load(),log,clock);
        using var stop = new CancellationTokenSource(); var running = loop.RunAsync(stop.Token);
        try {
            for (int retry = 0; retry < 2; retry++)
                await RepairChecks.Until("the full disk set a time to try again", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.DiskFull && clock.AdvanceToNextTimer());
            await RepairChecks.Until("the download went through", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.Idle);
            Check.Require(retryPhases.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]), "Download retry cleared disk-full before it succeeded");
            Check.Require(effects.SequenceEqual(["first","item"]) && attempts == 4 && loop.Status.LastRepairEnd == null && File.ReadAllBytes(Path.Combine(root,"item")).SequenceEqual(new byte[]{1,2}),
                "Disk full must recover on the existing backoff without a Repair");
        } finally { await RepairChecks.Stopped(running, stop); }
    }
    private static Task DiskFullRepairRetry() => WithClock(async (clock, _, pair, cloud, db) =>
    {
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
            return new((cloud, cloud));
        }, SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(); var run = loop.RunAsync(stop.Token);
        try {
            await RepairChecks.Until("the full disk set a time to try again", Task.CompletedTask, run, stop.Token, () => !waits.IsEmpty && clock.AdvanceToNextTimer());
            await RepairChecks.Until("the incomplete scan stopped the session", Task.CompletedTask, run, stop.Token, () => waits.Count >= 2);
            Check.Require(phases.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]) && waits.SequenceEqual([PairPhase.DiskFull, PairPhase.DiskFull]),
                "Repair retry cleared disk-full at entry or after an incomplete scan");
        } finally { await RepairChecks.Stopped(run, stop); }
    });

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
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        var stop = new CancellationTokenSource();
        return (loop, stop, loop.RunAsync(stop.Token));
    }

    internal static async Task BindingMatrix()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var root = pair.LocalRoot;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var refusals = new List<string>();
        var openings = new List<string>();
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Failed\t", StringComparison.Ordinal)) refusals.Add(line);
            if (line.StartsWith("Issue\tStartBindingAsync\t", StringComparison.Ordinal)) openings.Add(line);
        });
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
                return new((cloud, cloud));
            }, SettingsParser.Load(), log, TimeProvider.System, () => (eligible, binding), (bound, _) => {
                calls.Add(bound); return Task.CompletedTask;
            });
            try { await Check.Within($"the start ended: eligible={eligible}, binding={binding}", loop.RunAsync, stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            bool changed = eligible && binding == null || !eligible && binding == true;
            var cursor = await db.Observed.LocalCursorAsync(pair.Id, default);
            bool[] expected = binding == true && !eligible ? [true, false] : binding == true || changed ? [true] : [];
            Check.Require((changed ? cursor == null : cursor == before) && calls.SequenceEqual(expected) &&
                (await db.Pairs.ListAsync(default)).Single().LastError == (eligible && binding == false ? nameof(TextKey.OnlineOnlyForeignRoot) : null),
                $"Wrong transition or cursor: eligible={eligible}, binding={binding}");
        }
        Check.Require(refusals.SequenceEqual([LogLine.Of("Failed","RefuseRoot",root,Text.Get(TextKey.OnlineOnlyForeignRoot,(TextArg.Path,root)),"Permanent")]),
            "Root refusal lost its reason or invented an exception");
        // Whether Windows had the registration, and what was done: one line for each opening, without the folder's name.
        Check.Require(openings.SequenceEqual(new[] { ("Unused", "missing"), ("Unused", "foreign"), ("Unregister", "found"),
            ("Register", "missing"), ("RefuseRoot", "foreign"), ("Connect", "found") }
            .Select(o => LogLine.Of("Issue", "StartBindingAsync", "", o.Item2, o.Item1))), "Wrong registration lines: " + string.Join("|", openings));
    }

    internal static async Task OnlineRecovery()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc); var root = pair.LocalRoot;
        pair = pair with { Id = Guid.NewGuid().ToString("N"), Rules = new([], IgnoreRule.Defaults) };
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
        using var cut = new CancellationTokenSource();
        using var stop = new CancellationTokenSource();
        long? connection = null;
        PairLoop? loop = null;
        loop = new(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, TimeProvider.System,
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
            try { await Check.Within("the root was registered again", loop.RunAsync, cut.Token); } catch (OperationCanceledException) when (cut.IsCancellationRequested) { }
            Check.Require(await db.Observed.LocalCursorAsync(pair.Id, default) == null && !File.Exists(Path.Combine(root, "reverted")), "Rebind cut lost the restore boundary");
            var pump = volume.RunAsync(stop.Token); var run = loop.RunAsync(stop.Token);
            Task Until(string awaited, Func<bool> done) => RepairChecks.Until(awaited, pump, run, stop.Token, done);
            bool ColdAt(string name, RemoteFacts expected) => Row(name) is { Local: {} local, Base: {} saved } &&
                LocalFacts.IsOnlineOnlyAttributes(local.Cloud) && saved.RemoteRev == expected.Rev && File.Exists(Path.Combine(root, name));
            try
            {
                await Until("the names Windows dropped were restored", () => loop.Status.Phase == PairPhase.Idle && ColdAt("reverted", reverted) && ColdAt("updated", updated) && Row("deleted") == null);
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
                await Host.HostWaits.Comes("the journal was read up to the new file",volume.ReachedAsync(pair.Id,volume.Head()),pump);
                Check.Require(File.GetAttributes(file).HasFlag(LocalFacts.Excluded) && Row(ignored)==null,
                    "VolumeFeed must mark a new ignored item without publishing a sync row");
                // A real deletion while still bound must take the opposite path from a missing name during registration loss.
                cloud.Faults.Take(nameof(cloud.DeleteAsync), 0, 1);
                File.Delete(Path.Combine(root, "updated"));
                await Until("the deletion reached Dropbox", () => Row("updated") == null && !cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path == Remote("updated")));
                cloud.User.CreateFolder(Remote("folder"));
                await Until("the new folder was recorded", () => Row("folder")?.Base?.IsFolder == true);
                loop.Pin("folder", false);
                await Until("the folder's pin was observed", () => Row("folder")?.Local?.Cloud.HasFlag(LocalFacts.Unpinned) == true);
                int readsBeforeArrival = Volatile.Read(ref ancestorReads);
                var inherited = cloud.User.Create(Remote("folder/child"), [3]);
                await Until("the child arrived online-only", () => ColdAt("folder/child", inherited));
                Check.Require(Volatile.Read(ref ancestorReads) == readsBeforeArrival + 1, "Missing file under pushed folder did not cost one ancestor lookup");
                await loop.UpdateRulesAsync(r => r with { NewFilesOnlineOnly = true }, stop.Token);
                var arrival = cloud.User.Create(Remote("arrival"), [3]);
                await Until("the new file arrived online-only", () => ColdAt("arrival", arrival));
                Check.Require(Volatile.Read(ref ancestorReads) == readsBeforeArrival + 1, "New-files switch caused an unnecessary ancestor lookup");
                File.WriteAllBytes(Path.Combine(root, "local"), [4]);
                await Until("the new local file was uploaded", () => Row("local")?.Base?.RemoteRev != null);
                loop.Pin("local", false);
                await Until("the uploaded file was freed", () => Row("local")?.Local is {} local && LocalFacts.IsOnlineOnlyAttributes(local.Cloud));
            }
            finally { await RepairChecks.Stopped(Task.WhenAll(run, pump), stop); }
        }
        finally
        {
            if (connection is {} key) CloudFiles.CfDisconnectSyncRoot(key);
            if (CloudFiles.Binding(root, pair.Id) == true) CloudFiles.Unregister(pair.Id);
        }
    }

    // Two cold files, both hydrating in the same group. Only the first one's effect line fails.
    private static async Task SerialPointers()
    {
        using var pc = new Convergence.PcUser(); var (seed, cloud) = await RepairChecks.Bound(pc);
        var pair = seed with { Id = Guid.NewGuid().ToString("N") };
        await using var db = await RepairChecks.Stored(pc, pair);
        var reader = new Reader(cloud); using var stop = new CancellationTokenSource();
        var log = new ActivityLog(line => line.StartsWith("Effect\tDownload\t", StringComparison.Ordinal) ? new IOException() : null);
        var actor = new Actor(pair, () => new(pair), db.Observed, db.Base, Convergence.PcUser.Device(), reader, cloud,
            SettingsParser.Load(), log, TimeProvider.System, () => { }, activityFailed: _ => stop.Cancel());
        CloudFiles.Register(pair);
        try {
            var connection = CloudFiles.CfConnectSyncRoot(pair.LocalRoot, (request, path, version, at, length) =>
                actor.FetchAsync(request, Path.GetRelativePath(pair.LocalRoot, path), version, at, length, default).GetAwaiter().GetResult(), _ => { }, log);
            try {
                var steps = new List<Step>();
                foreach (var name in new[] { "first", "second" }) {
                    var remote = cloud.User.Create(pair.RemoteRoot + "/" + name, [1]);
                    CloudFiles.CfCreatePlaceholders(pair.LocalRoot, name, (remote.Rev!, remote.Hash!, remote.Size), DateTimeOffset.FromUnixTimeSeconds(remote.Modified));
                    await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
                    await db.Observed.ApplyLocalAsync(pair.Id, [LocalStat.Read(pair, name)], null, default);
                    steps.Add(new(Op.Download, db.Pairs.Find(pair.Id, PathNames.Key(name))!));
                }
                try { await actor.RunAsync(steps, true, stop.Token, true); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                Check.Require(stop.IsCancellationRequested && log.LastFailure is IOException && reader.Calls[nameof(reader.DownloadAsync)] == 1 &&
                    db.Pairs.Find(pair.Id, steps[0].Row.Key)?.Base?.RemoteRev == steps[0].Row.Remote!.Rev && LocalFacts.IsPointer(LocalStat.Read(pair, "second").Facts),
                    "A lost hydration line allowed another fetch or lost the first record");
            } finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        } finally { CloudFiles.Unregister(pair.Id); }
    }

    private static async Task LateActivityCompletion() {
        using var pc=new Convergence.PcUser(); var (pair,cloud)=await RepairChecks.Bound(pc);
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),default); await db.Pairs.AddAsync(pair,default);
        var log=new RepairChecks.Log(); await using var volume=new VolumeFeed(pair.LocalRoot,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        using var first=new CancellationTokenSource(); using var second=new CancellationTokenSource();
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
        var loop=new PairLoop(pair,db,volume, Convergence.PcUser.Device(),_ => new((reader, cloud)),SettingsParser.Load(),log,TimeProvider.System);
        var run=loop.RunAsync(first.Token);
        try {
            await Host.HostWaits.Comes("the first session read Dropbox",oldEntered.Task,run); Check.Require(loop.Activity?.ReadPath=="old","First session failed to claim its file");
            await RepairChecks.Stopped(run,first); run=loop.RunAsync(second.Token); await Host.HostWaits.Comes("the replacement session read Dropbox",newEntered.Task,run);
            release.SetResult(); await Host.HostWaits.Comes("the first session's work ended",late!);
            Check.Require(loop.Activity==next,"Late completion displaced the replacement session's operation");
        } finally { release.TrySetResult(); first.Cancel(); await RepairChecks.Stopped(run,second); }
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
        internal volatile bool EndUnread;
        public JournalPosition Head() { if (EndUnread) throw new IOException("the journal end cannot be read"); lock (kept) return new(0, at); }
        internal void Saw(string path, string full) { lock (kept) kept.Add((++at, path, full)); }
        public bool CaughtUp(string pairId, JournalPosition head) => true;
        public Task ReachedAsync(string pairId, JournalPosition head) => Task.CompletedTask;
        public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string,int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string,long,bool>? reconcile = null)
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
        var (pair, cloud) = await RepairChecks.Bound(pc, clock); var root = pair.LocalRoot;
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
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => { lock (volume) return new((reader, cloud)); }, SettingsParser.Load(), log, clock);
        bool Uploaded(string name) => cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/" + name, StringComparison.Ordinal));
        using var stop = new CancellationTokenSource(); var running = loop.RunAsync(stop.Token);
        Task Settle(string awaited, int walks) => Comes(loop, clock, stop, running, awaited, async () =>
            loop.Status.Phase == PairPhase.Idle && volume.Walks >= walks && db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.All(r => r.Scanned) && await db.Observed.NextDueAsync(pair.Id, default) == null);
        try
        {
            await Settle("the start walk was tried again and both sides settled", 2);
            Check.Require(Uploaded("saved"), "A save made after the start walk passed its folder was missed");
            Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ContinueAsync)] > 0, "Start without a journal listed Dropbox instead of continuing its cursor after a failed walk");
            // An unread local item fails with its notice, then again on its due back-off and on a Retry: no walk, which on Android would stop
            // recording (ChangeObserver Walking), and no Dropbox read. Another change still records and syncs meanwhile.
            var reads = reader.Calls[nameof(reader.ReadOneAsync)]; var walks = volume.Walks; var key = PathNames.Key("local"); var repairs = scoped.Count;
            bool Unread() => db.Pairs.Find(pair.Id, key)?.Local?.Size == -1;
            async Task Failed(int tries)
            {
                await Comes(loop, clock, stop, running, $"the unread item's try {tries} failed", () => volume.Walks != walks || scoped.Count != repairs || !Unread() || db.Pairs.Find(pair.Id, key)?.Tries >= tries);
                Check.Require(volume.Walks == walks && scoped.Count == repairs && Unread() && reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] == reads && db.Pairs.VisibleNotice(pair.Id, "local") != null,
                    $"An unread item without a journal started a Repair: walks {walks} -> {volume.Walks}, scoped {string.Join(",", scoped)}, reads {reads} -> {reader.Calls[nameof(reader.ReadOneAsync)]}");
            }
            var rights = AclFixture.Deny(Path.Combine(root, "local"), AclFixture.MetadataAccess);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("local", LocalFacts.Unread(false))], null, default); volume.Changed!();
            await Failed(2);
            Check.Require(await db.Pairs.RetryAsync(pair.Id, "local", default) is (true, null), "A Retry asked for a scan of an unread file of this device");
            loop.Signal(); // What a Retry does after it makes the row due.
            await Failed(1);
            var other = Path.Combine(root, "other"); File.WriteAllBytes(other, [7]);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("other", LocalStat.Read(other))], null, default); volume.Changed!(); // Recorded as Android records it.
            await Comes(loop, clock, stop, running, "the other change was uploaded", () => Uploaded("other"));
            Check.Require(volume.Walks == walks && db.Pairs.VisibleNotice(pair.Id, "local") != null, "An unrelated change while an item was unread walked or cleared the item");
            AclFixture.Restore(Path.Combine(root, "local"), rights);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("local", LocalStat.Read(Path.Combine(root, "local")))], null, default); volume.Changed!(); // Its next change.
            await Settle("the unread item's next change settled", walks);
            Check.Require(volume.Walks == walks && db.Pairs.VisibleNotice(pair.Id, "local") == null && Uploaded("local"), "The unread item's next change did not sync it and clear its notice");
            var sibling = Path.Combine(root, "sibling"); File.WriteAllBytes(sibling, [6]); volume.Saw("sibling", sibling); // Seen, not yet recorded.
            PairRules? rules = null;
            walks = volume.Walks + 1; syncAgain = true;
            await db.Pairs.SetRulesAsync(pair.Id, r => rules = r with { FirstSyncs = [new("dir", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
            loop.RulesSaved(rules!); // Save > Sync again on a watched folder.
            await Comes(loop, clock, stop, running, "the save made during the walk was recorded", () => db.Pairs.Find(pair.Id, PathNames.Key("dir/late"))?.Local != null); // The folder counts as scanned just before that.
            await Settle("Sync again settled", walks);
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
            await Settle("the start after the lost observation settled", walks);
            // The restart's walk names the lost observation as its cause, and still continues the Dropbox cursor.
            Check.Require(causes.TryPeek(out var lost) && lost == Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, nameof(JournalFree.LoseObservation)), (TextArg.Value, "")) &&
                reader.Calls[nameof(reader.ListAsync)] == lists, "A lost observation without a journal did not log its cause before the next start walk: " + string.Join(" | ", causes) + "; lists " + lists + " -> " + reader.Calls[nameof(reader.ListAsync)]);
        }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(Uploaded("local") && File.ReadAllBytes(Path.Combine(root, "remote")).SequenceEqual(new byte[] { 2 }), "Start without a journal did not walk and settle both sides");
    }
    // During a first sync a start walks the PC alone, and a file is there that only Dropbox had before. One that is the same counts as synced, so an edit of it
    // goes up, also one with an older date. One that is different is left to the choice of the first sync.
    private static Task FoundByWalkOfPcAlone(FirstRunPolicy differs, bool same) => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        byte[] listed = [1, 2], edited = [3, 3, 3];
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", listed);
        var modified = DateTimeOffset.FromUnixTimeSeconds(remote.Modified).UtcDateTime;
        var path = pc.At("pair/item");
        void Save(byte[] content, DateTime time)
        {
            File.WriteAllBytes(path, content);
            File.SetLastWriteTimeUtc(path, time);
        }
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
        {
            Walks = 1,
            // Before the first turn after the walk.
            Attaching = async (_, ct) =>
            {
                if (!same) return;
                Save(edited, modified.AddDays(-1));
                await db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], null, ct);
            }
        };
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { FirstSyncs = [new("", differs, OneSidePolicy.KeepEverything, Scanned: true)] }, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        if (same) Save(listed, modified);
        else Save(edited, modified.AddDays(-1));
        var reader = new Reader(cloud);
        var loop = new PairLoop(pair, db, volume, pc.Files, _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try { await Settle(loop, clock, stop, running, "the first sync ended", () => db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(volume.WholeWalks == 1 && reader.Calls[nameof(reader.ListAsync)] == 0, "The start did not walk the PC alone");
        var facts = (await cloud.ReadOneAsync(pair.RemoteRoot + "/item", default)).Facts!;
        using var sent = new MemoryStream();
        await using (var body = await cloud.DownloadAsync(pair.RemoteRoot + "/item", facts.Rev!, default)) await body.CopyToAsync(sent);
        var winner = same ? edited : listed;
        string[] binned = same ? [] : [SyncShark.Cases.Tests.Convergence.VersionLedger.Id(edited)];
        Check.Require(File.ReadAllBytes(path).SequenceEqual(winner) && sent.ToArray().SequenceEqual(winner) && pc.RecoveredVersions().SequenceEqual(binned),
            $"PC [{string.Join(",", File.ReadAllBytes(path))}], Dropbox [{string.Join(",", sent.ToArray())}], bin {pc.RecoveredVersions().Count()}");
    });
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void RefuseRead() => throw new UnauthorizedAccessException("private path");
    // The app's log keeps the kind of the first cause and the method it came from, once for the session that failed and without any error's text. A stop adds nothing.
    private static Task FailedSessionIsExplained() => WithClock(async (clock, _, pair, cloud, db) =>
    {
        var told = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var opened = 0;
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ =>
        {
            if (++opened != 1) return new((cloud, cloud));
            try { RefuseRead(); }
            catch (UnauthorizedAccessException e) { throw new IOException("the read failed", e); }
            throw new InvalidOperationException();
        }, SettingsParser.Load(), log, clock, appLog: new RepairChecks.Log(told.Enqueue));
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try { await Settle(loop, clock, stop, running, "the next session was idle", () => opened == 2); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(told.SequenceEqual([LogLine.Of("Issue", "SessionFailed", "", $"{pair.Id} {nameof(PairLoopChecks)} {nameof(RefuseRead)}", nameof(UnauthorizedAccessException))]),
            "The app's log of a failed session: " + string.Join(" | ", told));
    });
    // A completed parent page cannot authorise either Match exactly winner while the child's listing is incomplete.
    private static async Task InterruptedTickedFolder(FirstRunPolicy winner)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        var range = new FirstSyncRange("Top", winner, OneSidePolicy.MatchExactly);
        pair = pair with { Rules = new([new("Top/left")], [], FirstSyncs: [range], FirstSynced: true) };
        Directory.CreateDirectory(pc.At("pair/Top/Keep")); File.WriteAllBytes(pc.At("pair/Top/Keep/local"), [1]);
        var file = cloud.User.Create("/Parent/Top/Keep/remote", [2]); cloud.User.CreateFolder("/Parent/Top/left");
        await using var db = await RepairChecks.Stored(pc, pair, clock); var log = RepairLog(out var starts);
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false, Walks = 1 };
        var cursor = cloud.Snapshot(pair.RemoteRoot).Cursor;
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cursor, default);
        cloud.Faults.Add(new(nameof(cloud.ListAsync), 0, 1, FaultKind.ListingFailed));
        var reader = new Reader(cloud);
        var (loop, startStop, running) = StartLoop(pair, db, volume, reader, cloud, log, clock); using var stop = startStop;
        try { await RepairChecks.Until("the incomplete child failed the scan", Task.CompletedTask, running, stop.Token, () => loop.Activity?.WaitReason != null); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(starts.SequenceEqual([range.Path]) && reader.Calls[nameof(reader.ChildrenAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 1 &&
            db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.SequenceEqual([range]) && await db.Observed.RemoteCursorAsync(pair.Id, default) == cursor &&
            new[] { "Top", "Top/Keep", "Top/Keep/local", "Top/Keep/remote" }.All(path => db.Pairs.Find(pair.Id, PathNames.Key(path)) == null) &&
            File.ReadAllBytes(pc.At("pair/Top/Keep/local")).SequenceEqual(new byte[] { 1 }) && (await cloud.ReadOneAsync("/Parent/Top/Keep/remote", default)).Facts == file,
            $"A partial scan changed records, position or files with {winner}");
    }

    private enum SecondRename { Done, Refused, Paused, Cancelled }

    // New capitals take two renames in Dropbox. The group holds the feed's lock once around both, and however they end the feed then asks and stores again.
    private static async Task CapitalsHoldTheFeed(int folders, SecondRename second)
    {
        const string seen = "seen";
        var rename = folders == 1 ? DropboxProtocol.Move : DropboxProtocol.MoveBatch;
        var clock = new FakeTimeProvider();
        using var pc = new Convergence.PcUser(clock);
        var (pair, _) = await RepairChecks.Bound(pc, clock);
        await using var db = await RepairChecks.Stored(pc, pair, clock);
        using var storing = new SemaphoreSlim(1);
        using var changes = new SemaphoreSlim(0);
        using var turn = new CancellationTokenSource();
        using var stop = new CancellationTokenSource();
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var open = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Task? next = null;
        DropboxProvider account = null!;
        static Dictionary<string, object> Folder(string path) => new() { [".tag"] = "folder", ["id"] = "id:" + PathNames.Name(path), ["path_display"] = path };
        static Task<HttpResponseMessage> Json(object reply) => Tests.Dropbox.DropboxProviderChecks.Json(System.Text.Json.JsonSerializer.Serialize(reply));
        using var http = new HttpClient(new Tests.Dropbox.DropboxProviderChecks.ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            if (route == DropboxProtocol.ListFolderLongpoll)
            {
                await changes.WaitAsync(ct);
                return await Json(new { changes = true });
            }
            calls.Enqueue(route);
            if (route == DropboxProtocol.ListFolderContinue) return await Json(new { entries = calls.Count == 1 ? [] : new[] { Folder("/Parent/" + seen) }, cursor = "read", has_more = false });
            if (route == DropboxProtocol.GetMetadata) return Tests.Dropbox.DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
            if (storing.CurrentCount != 0 || next?.IsCompleted == true) open.Enqueue(route);
            if (next == null)
            {
                next = storing.WaitAsync(stop.Token); // Whoever comes next gets the lock only when the group has given it back.
                changes.Release();
                if (second is SecondRename.Paused or SecondRename.Cancelled)
                {
                    try { await account.ReadOneAsync("/Parent/other", ct); }
                    catch (RefusedReadException) { } // Dropbox asks for a pause here.
                }
                if (second == SecondRename.Cancelled) clock.CreateTimer(_ => turn.Cancel(), null, Tests.Dropbox.DispatcherChecks.Named / 2, Timeout.InfiniteTimeSpan);
            }
            else if (second == SecondRename.Refused) return new(System.Net.HttpStatusCode.Conflict) { Content = new StringContent("""{"error_summary":"to/conflict/folder/..","error":{".tag":"to","to":{".tag":"conflict","conflict":{".tag":"folder"}}}}""") };
            using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            string To(System.Text.Json.JsonElement move) => move.GetProperty("to_path").GetString()!;
            return folders == 1 ? await Json(new { metadata = Folder(To(body.RootElement)) }) : await Json(new Dictionary<string, object> { [".tag"] = "complete",
                ["entries"] = body.RootElement.GetProperty("entries").EnumerateArray().Select(move => new Dictionary<string, object> { [".tag"] = "success", ["success"] = Folder(To(move)) }).ToArray() });
        }));
        account = Tests.Dropbox.DropboxProviderChecks.Provider(Tests.Dropbox.DropboxProviderChecks.BoundApi(http, clock));
        LocalSeen[] Named(string prefix) => [.. Enumerable.Range(0, folders).Select(i => new LocalSeen(prefix + i, new(true, i + 1, 0, 0)))];
        ItemRow[] Rows() => [.. Named("a").Select(s => db.Pairs.Find(pair.Id, PathNames.Key(s.Path))!)];
        await db.Observed.ApplyLocalAsync(pair.Id, Named("a"), null, default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [.. Named("a").Select(s => new RemoteSeen(s.Path, new(true, "id:" + s.Path, null, null, 0, 0)))], null, default);
        await db.Base.RecordAsync(pair.Id, [.. Rows().Select(r => new Recorded(r, RecordKind.Synced, r.Local, r.Remote, null, null, 0))], default);
        await db.Observed.ApplyLocalAsync(pair.Id, Named("A"), null, default);
        var actor = new Actor(pair, () => new(pair), db.Observed, db.Base, Convergence.PcUser.Device(), account, account, SettingsParser.Load(), new RepairChecks.Log(), clock, () => { }, storing: storing);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var feed = new RemoteFeed.RemoteFeed(pair, account, db.Observed, storing).RunAsync("start", () => read.TrySetResult(), stop.Token);
        // Fires each timer as it comes: only the scripted pause and the cancellation set one.
        Task Until(string awaited, Func<bool> done) => RepairChecks.Until(awaited, Task.Delay(Timeout.Infinite, stop.Token), feed, stop.Token, () => done() || clock.AdvanceToNextTimer() && done());
        try
        {
            await Host.HostWaits.Comes("the feed's first read", read.Task, feed);
            await Until("the feed gave the lock back", () => storing.CurrentCount == 1);
            var running = actor.RunAsync([.. Rows().Select(r => new Step(Op.RenameCaseRemote, r, r.LocalName))], true, turn.Token);
            await Until("the turn ended", () => running.IsCompleted);
            try { await running; }
            catch (OperationCanceledException) when (second == SecondRename.Cancelled) { }
            await Until("the lock was given back", () => next?.IsCompletedSuccessfully == true);
            Check.Require(db.Pairs.Find(pair.Id, PathNames.Key(seen)) == null, "The feed stored before the group had ended");
            storing.Release();
            await Until("the feed stored again", () => db.Pairs.Find(pair.Id, PathNames.Key(seen)) != null && storing.CurrentCount == 1);
        }
        finally { await RepairChecks.Stopped(feed, stop); }
        string[] sent = second switch { SecondRename.Cancelled => [rename, DropboxProtocol.GetMetadata], SecondRename.Paused => [rename, DropboxProtocol.GetMetadata, rename], _ => [rename, rename] };
        Check.Require(calls.SequenceEqual([DropboxProtocol.ListFolderContinue, .. sent, DropboxProtocol.ListFolderContinue]) && open.IsEmpty, $"Asked: {string.Join(", ", calls)}; without the lock: {string.Join(", ", open)}");
        var renamed = second is SecondRename.Done or SecondRename.Paused;
        Check.Require(Rows().All(r => r.RemoteName == (renamed ? r.LocalName : r.LocalName!.ToLowerInvariant())), "The group did not end as Dropbox answered");
    }

    // New capitals wait for the feed, which is just reading an edit of the same file: the edit comes down all the same.
    private static async Task EditReadWhileCapitalsWait()
    {
        await using var f = await SyncedPair.Synced("a");
        using var storing = new SemaphoreSlim(1);
        using var stop = new CancellationTokenSource();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new Reader(f.cloud, async (cursor, ct) =>
        {
            asked.TrySetResult();
            await answer.Task.WaitAsync(ct);
            return await f.cloud.ContinueAsync(cursor, ct);
        });
        File.Move(f.At("a"), f.At("A"));
        await f.Observe(f.Seen("A"));
        var decided = f.Row("a")!;
        var start = f.cloud.Snapshot(f.pair.RemoteRoot).Cursor;
        var edit = f.cloud.User.Edit("/Parent/a", [2, 3]);
        RemoteFacts? stored = null;
        f.cloud.BeforeMove = _ => stored = f.Row("a")!.Remote;
        var actor = new Actor(f.pair, () => new(f.pair), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { }, storing: storing);
        var feed = new RemoteFeed.RemoteFeed(f.pair, reader, f.db.Observed, storing).RunAsync(start, () => { }, stop.Token);
        try
        {
            await asked.Task.WaitAsync(Check.HangLimit);
            var turn = actor.RunAsync([new(Op.RenameCaseRemote, decided, "A")], true, stop.Token);
            answer.SetResult();
            await turn.WaitAsync(Check.HangLimit);
        }
        finally { await RepairChecks.Stopped(feed, stop); }
        Check.Require(stored == edit, "The capitals did not wait until the edit was stored");
        await f.Turns();
        await RequireBoth(f, "A", [2, 3], null);
    }

    // A synced file is moved on the PC and is edited in Dropbox before Dropbox carries the move out.
    private static async Task<SyncedPair> EditedOnTheWay(DateTimeOffset modified)
    {
        var f = await SyncedPair.Synced("old");
        f.Files = f.pc.Files;
        File.Move(f.At("old"), f.At("moved"));
        f.cloud.BeforeMove = from =>
        {
            f.cloud.BeforeMove = null;
            f.cloud.User.Edit(from, [3, 3, 3], modified.ToUnixTimeSeconds());
        };
        return f;
    }

    // A file moved and edited on the PC is edited in Dropbox before Dropbox carries the move out: the ordinary conflict, in which the newest version wins.
    private static async Task BothEditedOnTheWay(bool pcNewer)
    {
        var (earlier, later) = (DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
        await using var f = await EditedOnTheWay(pcNewer ? earlier : later);
        File.WriteAllBytes(f.At("moved"), [2, 2]);
        File.SetLastWriteTimeUtc(f.At("moved"), (pcNewer ? later : earlier).UtcDateTime);
        await f.Observe(new("old", null), f.Seen("moved"));
        await f.Turns();
        Check.Require(f.sent.Contains("MoveRemote moved"), "Sent " + string.Join(", ", f.sent));
        await RequireBoth(f, "moved", pcNewer ? [2, 2] : [3, 3, 3], pcNewer ? nameof(TextKey.InfoNewestPcWon) : nameof(TextKey.InfoNewestRemoteWon));
        Check.Require(f.Row("old") == null && await f.InDropbox("old") == null && !File.Exists(f.At("old")), "The old name is still there");
        Check.Require(pcNewer || f.pc.RecoveredVersions().Contains(SyncShark.Cases.Tests.Convergence.VersionLedger.Id([2, 2])), "The version of the PC that lost is not in the bin");
    }

    // Of the two entries of a move, told of the old name and of the new one, the feed has stored so many before the move itself is recorded: the record leaves them alone, and the feed tells the others after it. The edit that went along is older than the file on the PC.
    private static async Task EditToldBeforeTheRecord(int entries)
    {
        await using var f = await EditedOnTheWay(DateTimeOffset.UtcNow.AddHours(-1));
        await f.Observe(new("old", null), f.Seen("moved"));
        var told = 0;
        RemoteSeen[] page = [];
        // The actor logs the move when Dropbox has answered, and records it after that.
        var log = new RepairChecks.Log(line =>
        {
            if (!line.Contains(nameof(Op.MoveRemote), StringComparison.Ordinal)) return;
            told++;
            page = [new("old", null), new("moved", f.InDropbox("moved").GetAwaiter().GetResult())];
            f.db.Observed.ApplyRemoteAsync(f.pair.Id, page[..entries], null, default).GetAwaiter().GetResult();
        });
        var actor = new Actor(f.pair, () => new(f.pair), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, SettingsParser.Load(), log, TimeProvider.System, () => { });
        await actor.RunAsync([new(Op.MoveRemote, f.Row("old")!, "moved", Other: f.Row("moved"))], true, default);
        Check.Require(told == 1, $"The move was logged {told} times");
        foreach (var entry in page[..entries])
            Check.Require(f.Row(entry.Path)?.Remote == entry.Facts, $"The record overwrote what the feed had stored: {f.Row(entry.Path)}");
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, page[entries..], null, default);
        await f.Turns();
        await RequireBoth(f, "moved", [3, 3, 3], null);
        Check.Require(f.Row("old") == null && !File.Exists(f.At("old")), "The old name is still there");
    }

    private static async Task RequireBoth(SyncedPair f, string path, byte[] content, string? notice)
    {
        var there = f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Single(e => PathNames.Same(PathNames.Name(e.Path), path));
        using var remote = new MemoryStream();
        await using (var body = f.cloud.OpenRevision(there.Facts!.Rev!)) await body.CopyToAsync(remote);
        var row = f.Row(path)!;
        Check.Require(File.ReadAllBytes(f.At(path)).SequenceEqual(content), $"The PC holds {string.Join(",", File.ReadAllBytes(f.At(path)))}: {row}");
        Check.Require(remote.ToArray().SequenceEqual(content), $"Dropbox holds {string.Join(",", remote.ToArray())}: {row}");
        Check.Require(PathNames.Name(there.Path) == path && new FileInfo(f.At(path)).Directory!.GetFiles().Select(file => file.Name).Contains(path), "The names differ: " + there.Path);
        Check.Require((row.LastError == null ? null : SavedNotice.Read(row.LastError).Reason) == notice, "The notice is " + row.LastError);
    }

    // A turn that changes no capitals does everything while somebody else holds the lock.
    private static async Task OtherChangesLeaveTheFeedAlone()
    {
        await using var f = await SyncedPair.Synced("old", "gone", "named", "same");
        Directory.CreateDirectory(f.At("folder"));
        File.WriteAllBytes(f.At("file"), [2]);
        File.Move(f.At("old"), f.At("moved"));
        File.Delete(f.At("gone"));
        await f.Observe([new("old", null), new("gone", null), .. new[] { "folder", "file", "moved" }.Select(f.Seen)]);
        using var held = new SemaphoreSlim(0);
        var actor = new Actor(f.pair, () => new(f.pair), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { }, storing: held);
        await Check.Within("a turn without new capitals ended", async ct =>
        {
            await actor.RunAsync([new(Op.CreateRemoteFolder, f.Row("folder")!), new(Op.Upload, f.Row("file")!), new(Op.MoveRemote, f.Row("old")!, "moved", Other: f.Row("moved")), new(Op.DeleteRemote, f.Row("gone")!)], true, ct);
            Check.Require(await actor.RenameAsync([new(Op.RenameRemote, f.Row("named")!, "renamed")], ct) is [RenameOutcome.Done], "The rename by name was not done");
        });
        var there = f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Select(e => PathNames.Name(e.Path)).Where(name => name != "Parent").Order(StringComparer.Ordinal);
        Check.Require(there.SequenceEqual(["file", "folder", "moved", "renamed", "same"]), "Dropbox holds " + string.Join(", ", there));
    }

    private static PairLoop WatchProgress(PairDef pair, Db db, ILocalObserver volume, FakeDropbox cloud, IRemoteWriter writer,
        ILog log, TimeProvider clock, out System.Collections.Concurrent.ConcurrentQueue<PairActivityInfo> seen) =>
        Watched(pair, db, volume, new ExclusionLoopChecks.GatedReader(cloud) { FeedHold = new() }, writer, log, clock, step => step.ProcessedChanges != null, out seen);

    // A loop that keeps each activity it wakes Home with, as far as the check asks for it.
    private static PairLoop Watched(PairDef pair, Db db, ILocalObserver volume, IRemoteReader reader, IRemoteWriter writer,
        ILog log, TimeProvider clock, Func<PairActivityInfo, bool> keep, out System.Collections.Concurrent.ConcurrentQueue<PairActivityInfo> seen, ILocalFiles? files = null)
    {
        var steps = seen = new();
        PairLoop? loop = null;
        loop = new PairLoop(pair, db, volume, files ?? Convergence.PcUser.Device(), _ => new((reader, writer)), SettingsParser.Load(), log, clock)
        {
            ActivityChanged = () =>
            {
                if (loop!.Activity is { } step && keep(step)) steps.Enqueue(step);
            }
        };
        return loop;
    }

    private static void CheckProgress(IEnumerable<PairActivityInfo> steps, int done, int total)
    {
        var numbers = steps.Select(a => a.ProcessedChanges).ToArray();
        Check.Require(numbers.Length != 0 && numbers.SequenceEqual(numbers.Order()) && numbers[^1] == done && steps.Last().PlannedChanges == total,
            "Progress restarted or ended short: " + string.Join(", ", steps.Select(a => $"{a.Kind} {a.ProcessedChanges}/{a.PlannedChanges}")));
    }

    private static bool WaitingCount(string sql) => sql.StartsWith("SELECT count(*) FROM item WHERE pair_id=", StringComparison.OrdinalIgnoreCase);

    // A held upload leaves the store and card visible while the independent read finishes.
    private static Task WaveProgress(bool changed = false, bool unread = false, bool fail = false, bool exclude = false) => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false };
        LocalSeen Save(string name)
        {
            File.AppendAllText(Path.Combine(pair.LocalRoot, name), name);
            return LocalStat.Read(pair, name);
        }
        await db.Observed.ApplyLocalAsync(pair.Id, [Save("a"), Save("b"), Save("c"), Save("d"), Save("e"), Save("outside")], volume.Head(), default);
        clock.AdvanceSave();
        await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { Ignores = [new(IgnoreRule.KindName.FileName, "outside")] }, default);
        if (exclude)
        {
            Directory.CreateDirectory(pc.At("pair/folder"));
            await db.Observed.ApplyLocalAsync(pair.Id, [LocalStat.Read(pair, "folder"), Save("folder/x"), Save("folder/y")], null, default);
        }
        if (unread)
        {
            await db.Observed.ApplyLocalAsync(pair.Id, [new("folder", LocalFacts.Unread(true)), new("folder/file", new LocalFacts(false, 0, 1, 1))], null, default);
            var row = db.Pairs.Find(pair.Id, PathNames.Key("folder"))!;
            await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Failed, row.Local, null, null, nameof(TextKey.FailLocalUnreadable), long.MaxValue)], default);
        }
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var writer = OneTurnEndCheck.FirstUpload.Of(cloud, out var first);
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (changed) writer = BusyPairEndCheck.Told.Of(writer, (method, args, real) =>
            method == nameof(IRemoteWriter.UploadAsync) && args[0] is IReadOnlyList<UploadItem> items && items.Any(i => i.RemotePath.EndsWith("/f", StringComparison.Ordinal))
                ? BusyPairEndCheck.Told.After<IReadOnlyList<WriteResult>>(last.Task, real, (CancellationToken)args[1]!) : real());
        if (fail) writer = BusyPairEndCheck.Told.Of(writer, (method, args, real) =>
            method == nameof(IRemoteWriter.UploadAsync) && args[0] is IReadOnlyList<UploadItem> { Count: 1 }
                ? Task.FromResult<IReadOnlyList<WriteResult>>([new(Outcome.Permanent, null, nameof(TextKey.FailRemoteUnreadable), null)]) : real());
        var loop = WatchProgress(pair, db, volume, cloud, writer, log, clock, out var seen);
        using var stop = new CancellationTokenSource();
        var counts = 0;
        await SqlTrace.TraceOpened(sql =>
        {
            if (WaitingCount(sql)) Interlocked.Increment(ref counts);
        }, RunWave);
        Console.WriteLine($"Wave: exclude={exclude}, changed={changed}, unread={unread}, fail={fail}, counts={counts}");
        Check.Require(counts == (changed || exclude ? 2 : 1), $"Unexpected number of waiting counts: {counts}");

        async Task RunWave()
        {
            var running = loop.RunAsync(stop.Token);
            try
            {
                await Host.HostWaits.Comes("the first upload started", first.Entered.Task, running);
                var total = exclude ? 8 : unread ? 6 : 5;
                await Check.Within("the pair total, not one portion", ct => RepairChecks.Until(Task.CompletedTask, running, ct)(() => loop.Activity?.PlannedChanges == total),
                    state: () => loop.Activity!.ToString());
                if (exclude)
                {
                    clock.AdvanceSave();
                    await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { Exclusions = [new("folder")] }, default);
                    loop.RulesSaved(db.Pairs.Find(pair.Id)!.Rules);
                }
                if (changed) await db.Observed.ApplyLocalAsync(pair.Id, [Save("e"), Save("f"), Save("g")], null, default);
                first.Release.SetResult();
                if (changed)
                {
                    await RepairChecks.Until("the total grew beyond the third portion", Task.CompletedTask, running, stop.Token, () => loop.Activity?.PlannedChanges == 7);
                    last.SetResult();
                }
                await RepairChecks.Until("the uploads ended", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.Idle);
                if (fail) Check.Require(loop.Activity?.Kind == PairActivityKind.WaitForRetry && cloud.Snapshot(pair.RemoteRoot).Entries.Length == 4 && db.Pairs.Find(pair.Id, PathNames.Key("e"))?.Tries == 1,
                    "The refused batch was not left for a retry");
                CheckProgress(seen, changed ? 7 : 5, exclude ? 5 : changed ? 7 : total);
                if (exclude)
                {
                    Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.Length == 5, "The excluded folder was uploaded");
                    return;
                }
                Check.Require(seen.Any(a => a is { Kind: PairActivityKind.Compare, ProcessedChanges: 2 } && a.PlannedChanges == total)
                    && seen.SkipWhile(a => a.PlannedChanges != total).All(a => a.PlannedChanges == total || changed && a.PlannedChanges is 6 or 7),
                    "The count of pending changes was lost or counted a queued name twice");
            }
            finally { await RepairChecks.Stopped(running, stop); }
        }
    }, clock => new(clock) { UploadBatchMaximum = 2 });

    [System.Runtime.InteropServices.DllImport("e_sqlite3")]
    private static extern int sqlite3_is_interrupted(nint db);

    private enum CountCase { Failure, Stop, Idle, Scan, Late }

    // Hold the first count inside SQLite. Only its own connection can tell whether cancellation reached the running statement.
    private static Task InterruptedCount(CountCase boundary) => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new RepairChecks.Log(line =>
        {
            if (line.StartsWith("Issue\tCountChanges\t", StringComparison.Ordinal)) failed.TrySetResult();
        });
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false, Walks = 1 };
        var reader = new ExclusionLoopChecks.GatedReader(cloud) { FeedHold = new(), ReadGate = ("/Parent/folder", new()) };
        // A held deletion advances nothing: the next turn counts again because nobody has counted it yet.
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var caught = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = BusyPairEndCheck.Told.Of<ILocalObserver>(volume, (method, _, real) =>
        {
            if (method == nameof(ILocalObserver.CaughtUp) && boundary == CountCase.Failure) return caught.Task.IsCompleted;
            if (method != nameof(ILocalObserver.ReachedAsync)) return real();
            held.TrySetResult();
            return caught.Task;
        });
        if (boundary == CountCase.Failure)
        {
            var remote = cloud.User.Create("/Parent/0", [1]);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new("0", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
            var row = db.Pairs.Find(pair.Id, "0")!;
            await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Synced, new(false, 1, 1, 1), remote, null, null, 0)], default);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("0", null)], null, default);
            PressedRetryCheck.PassMonth(clock);
        }
        string[] names = ["a", "b", "c"];
        foreach (var name in names) File.WriteAllText(pc.At("pair/" + name), name);
        await db.Observed.ApplyLocalAsync(pair.Id, [.. names.Select(name => LocalStat.Read(pair, name))], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var writer = OneTurnEndCheck.FirstUpload.Of(cloud, out var first);
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        writer = BusyPairEndCheck.Told.Of(writer, (method, args, real) =>
        {
            var hold = boundary == CountCase.Failure ? method == nameof(IRemoteWriter.DeleteAsync)
                : method == nameof(IRemoteWriter.UploadAsync) && first.Release.Task.IsCompleted && boundary != CountCase.Idle;
            if (!hold) return real();
            second.TrySetResult();
            return BusyPairEndCheck.Told.After<IReadOnlyList<WriteResult>>(resume.Task, real, (CancellationToken)args[1]!);
        });
        var loop = new PairLoop(pair, db, observer, Convergence.PcUser.Device(), _ => new((reader, writer)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var onCount = new ThreadLocal<bool>();
        var counts = 0;
        var interrupted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SqlTrace.Progress interrupt = handle =>
        {
            if (!onCount.Value) return 0;
            onCount.Value = false;
            entered.TrySetResult();
            if (!release.Wait(Check.HangLimit)) return 1;
            interrupted.TrySetResult(sqlite3_is_interrupted(handle) != 0);
            return boundary == CountCase.Failure ? 1 : 0;
        };
        await SqlTrace.TraceOpened(sql => onCount.Value = WaitingCount(sql) && Interlocked.Increment(ref counts) == 1,
            RunHeld, handle => SqlTrace.sqlite3_progress_handler(handle, 1, interrupt, handle));
        GC.KeepAlive(interrupt);
        Check.Require(await interrupted.Task.WaitAsync(Check.HangLimit) == (boundary is CountCase.Idle or CountCase.Scan or CountCase.Stop),
            $"Wrong interrupt at {boundary}");
        if (boundary == CountCase.Stop) Check.Require(loop.Activity is { PlannedChanges: null, ProcessedChanges: 0 }, "A cancelled count showed a total");
        Check.Require(counts == (boundary is CountCase.Failure or CountCase.Scan ? 2 : 1), $"{boundary}: {counts} counts");

        async Task RunHeld()
        {
            var running = Task.Run(() => loop.RunAsync(stop.Token));
            Task Wait(string what, Task task) => Host.HostWaits.Comes(what, task, running);
            try
            {
                await Wait("the independent count began", entered.Task);
                if (boundary == CountCase.Failure)
                {
                    await Wait("the deletion waited for the journal", held.Task);
                    release.Set();
                    await Wait("the failed count was logged", failed.Task);
                    Check.Require(loop.Activity is { PlannedChanges: null, ProcessedChanges: 0 }, "Failure showed a total");
                    caught.SetResult();
                    await Wait("the deletion was released by the journal", second.Task);
                    await RepairChecks.Until("the new count replaced the failed one", Task.CompletedTask, running, stop.Token, () => loop.Activity?.PlannedChanges == 4);
                    return;
                }
                await Wait("upload ran beside the held count", first.Entered.Task);
                if (boundary == CountCase.Stop)
                {
                    stop.Cancel();
                    return;
                }
                if (boundary == CountCase.Scan)
                {
                    cloud.User.CreateFolder("/Parent/folder");
                    clock.AdvanceSave();
                    await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { FirstSyncs = [new("folder", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
                    loop.RulesSaved(db.Pairs.Find(pair.Id)!.Rules);
                }
                first.Release.SetResult();
                if (boundary == CountCase.Idle)
                {
                    await RepairChecks.Until("the pair rested beside the count", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.Idle);
                    release.Set();
                    await Wait("the count checked its interrupt before stop", interrupted.Task);
                    return;
                }
                if (boundary == CountCase.Scan)
                {
                    await Wait("the range started beside the count", reader.ReadEntered.Task);
                    Check.Require(loop.Activity is { Kind: PairActivityKind.CheckRemote or PairActivityKind.ReadBoth, RepairFolder: "folder" }, "A scan after a batch is not seen as a scan: " + loop.Activity);
                    release.Set();
                    Check.Require(await interrupted.Task.WaitAsync(Check.HangLimit), "Scan did not interrupt the active statement");
                    reader.ReadGate!.Value.Gate.SetResult();
                }
                await Wait("the next portion began", second.Task);
                release.Set();
                await RepairChecks.Until("the wave got a full count", Task.CompletedTask, running, stop.Token,
                    () => loop.Activity?.PlannedChanges == (boundary == CountCase.Scan ? 4 : 3)); // The scanned folder is one change more.
                if (boundary == CountCase.Scan) Check.Require(loop.Activity?.ProcessedChanges == 1, "The scan started the count again");
            }
            finally
            {
                release.Set();
                await RepairChecks.Stopped(running, stop);
            }
        }
    }, clock => new(clock) { UploadBatchMaximum = 1 });

    private static async Task MoveProgress(int portion)
    {
        await using var f = await SyncedPair.Synced("old0", "old1");
        var changes = new List<LocalSeen>();
        foreach (var index in new[] { 0, 1 })
        {
            var from = "old" + index;
            var to = "new" + index;
            File.Move(f.At(from), f.At(to));
            changes.Add(new(from, null));
            changes.Add(f.Seen(to));
        }
        var seen = await RunProgress(f, changes, portion, changes.Count);
        Check.Require(seen.Any(a => a.Kind == PairActivityKind.Move), "No move reached the card");
        CheckProgress(seen, changes.Count, changes.Count);
    }

    private static async Task FolderProgress(Side side, int portion, bool delete = false, bool replace = false)
    {
        string[] files = ["old/a", "old/b", "old/c"];
        await using var f = await SyncedPair.Synced(delete ? [.. files, "other"] : files);
        var changes = new List<LocalSeen>();
        if (delete)
        {
            Directory.Move(f.At("old"), f.pc.At("outside"));
            File.Move(f.At("other"), f.pc.At("removed"));
            if (replace) File.WriteAllText(f.At("old"), "file");
            changes.Add(replace ? f.Seen("old") : new("old", null));
            changes.Add(new("other", null));
        }
        else if (side == Side.Local)
        {
            Directory.Move(f.At("old"), f.At("new"));
            changes.Add(new("old", null));
            changes.Add(f.Seen("new"));
            changes.AddRange(files.Select(path => f.Seen(PathNames.Child("new", PathNames.Name(path)))));
        }
        else
        {
            f.cloud.User.Move("/Parent/old", "/Parent/new");
            await f.ObserveDropbox();
        }
        var done = delete ? changes.Count + (replace ? 1 : 0) : files.Length + (side == Side.Local ? 1 : 2);
        var seen = await RunProgress(f, changes, portion, done);
        var kind = delete ? PairActivityKind.Delete : PairActivityKind.Move;
        Console.WriteLine($"Folder {kind} on {side}, portion {portion}: {seen[^1].ProcessedChanges}/{seen[^1].PlannedChanges}");
        Check.Require(seen.Any(a => a.Kind == kind && a.IsFolder == true), "No folder change reached the card");
        if (!delete && side == Side.Local)
        {
            // Mirroring the PC move restarts observation: progress belongs to each session separately.
            var moved = Array.FindIndex(seen, a => a.ProcessedChanges == 1);
            var restart = Array.FindIndex(seen, moved + 1, a => a.ProcessedChanges == 0);
            Check.Require(moved >= 0 && restart > moved, "The folder move did not start another session");
            Check.Require(seen[restart - 1].ProcessedChanges == 1, "The folder move did not finish as a single change");
            // Before the move the old and the new name of the folder and of each file wait.
            Check.Require(seen[restart - 1].PlannedChanges == 2 * done, "The first session showed another total than it counted: " + seen[restart - 1]);
            seen = seen[restart..];
        }
        CheckProgress(seen, done, done);
    }

    // The account's clock is asked between an item's announcement and its decision, and the unread file is looked at once every item is decided.
    private static async Task ComparisonNamesTheSide(string? expected, bool local = false, bool remote = false, bool folder = false, bool missing = false)
    {
        string[] items = ["a", "b"];
        await using var f = await SyncedPair.Synced([.. items, "z"]);
        var changes = new List<LocalSeen> { new("z", LocalFacts.Unread(false, TextKey.SkipUnreadable)) };
        foreach (var item in items)
        {
            if (folder || missing) File.Move(f.At(item), f.pc.At("moved " + item));
            if (folder) Directory.CreateDirectory(f.At(item));
            if (local && !folder) File.WriteAllText(f.At(item), "edited");
            if (remote) f.cloud.User.Edit("/Parent/" + item, [2, 3]);
            if (missing) changes.Add(new(item, null));
            else if (local) changes.Add(f.Seen(item));
        }
        if (remote) await f.ObserveDropbox();
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(f.pair.LocalRoot, f.db.Observed, log);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, changes, OneTurnEndCheck.ReadToTheEnd.Start, default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        PairLoop? loop = null;
        var compared = new TaskCompletionSource<PairActivityInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = BusyPairEndCheck.Told.Of<IRemoteReader>(f.cloud, (method, _, real) =>
        {
            if (method == "get_" + nameof(IRemoteReader.Clock) && loop?.Activity?.Kind == PairActivityKind.Compare)
                SpinWait.SpinUntil(() => loop.Activity?.PlannedChanges != null, Check.HangLimit); // The count wakes Home once more, for the next item.
            return real();
        });
        var files = BusyPairEndCheck.Told.Of<ILocalFiles>(Convergence.PcUser.Device(), (method, args, real) =>
        {
            if (method == nameof(ILocalFiles.Read) && args[1] is "z" && loop?.Activity is { Kind: PairActivityKind.Compare } seen) compared.TrySetResult(seen);
            return real();
        });
        loop = new PairLoop(f.pair, f.db, OneTurnEndCheck.ReadToTheEnd.Of(volume), files, _ => new((reader, f.cloud)), SettingsParser.Load(), log, TimeProvider.System) { ActivityChanged = () => { } }; // A name is kept only for a watcher.
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => loop.RunAsync(stop.Token));
        try
        {
            var seen = await Host.HostWaits.Comes("the changes were compared", compared.Task, running);
            Check.Require(seen.ReadPath is "a" or "b" && seen.Reason == expected, $"Expected {expected ?? "no difference"} for a or b: {seen}, {seen.Reason}");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    // The first scan of a pair, and one that a pair at rest is asked for, belong to no wave.
    private static Task ScanAtRestHasNoNumbers() => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false, Walks = 1 };
        File.WriteAllText(pc.At("pair/a"), "a");
        var loop = Watched(pair, db, volume, cloud, cloud, log, clock, a => a.RepairFolder != null, out var scans);
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try
        {
            await Settle(loop, clock, stop, running, "the first scan and its upload ended", () => cloud.Snapshot(pair.RemoteRoot).Entries.Length == 1);
            cloud.User.CreateFolder("/Parent/folder");
            clock.AdvanceSave();
            await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { FirstSyncs = [new("folder", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
            loop.RulesSaved(db.Pairs.Find(pair.Id)!.Rules);
            await Settle(loop, clock, stop, running, "the folder was scanned at rest", () => Directory.Exists(pc.At("pair/folder")));
        }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(scans.Where(a => a.Kind == PairActivityKind.Compare).Select(a => a.RepairFolder).Distinct().Count() == 2, "A scan did not come to its comparison: " + string.Join(" | ", scans));
        Check.Require(scans.All(a => a is { PlannedChanges: null, ProcessedChanges: null }), "A scan outside a wave shows old numbers: " + string.Join(" | ", scans));
    });

    private sealed class CheckedReader(FakeDropbox account) : Reader(account), IRemoteReader
    {
        internal Func<Task>? Validate { get; init; }
        internal bool Cut { get; set; }
        Func<string?, CancellationToken, Task>? IRemoteReader.ValidateListing => Validate == null ? null : (_, _) => Validate();
        public override Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true)
        {
            if (!Cut) return base.ContinueAsync(cursor, ct, retry);
            Cut = false;
            throw new IOException("cut");
        }
    }

    private static (long?, long?, bool?, bool?, DateTimeOffset?, bool?) Facts(PairActivityInfo? a) =>
        (a?.RepairLocalRows, a?.RepairRemoteRows, a?.RepairLocalComplete, a?.RepairRemoteComplete, a?.RepairStartedAtUtc, a?.RepairFirstSync);

    // A listing that stops for the test before each of its pages.
    private sealed class Pages
    {
        private readonly System.Threading.Channels.Channel<TaskCompletionSource<RemotePage>> asked =
            System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource<RemotePage>>();

        internal async IAsyncEnumerable<RemotePage> Listing(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            RemotePage page;
            do
            {
                var next = new TaskCompletionSource<RemotePage>(TaskCreationOptions.RunContinuationsAsynchronously);
                await asked.Writer.WriteAsync(next, ct);
                page = await next.Task.WaitAsync(ct);
                yield return page;
            }
            while (page.HasMore);
        }

        internal Task<TaskCompletionSource<RemotePage>> Asked(Task running) =>
            Host.HostWaits.Comes("the listing asked for a page", asked.Reader.ReadAsync().AsTask(), running);
    }

    // The first attempt fails after one page; the second reads three, of which one holds deleted names only. The upload after it is held.
    private static Task RepairTellsBothSides(bool folder, bool validated) => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        var range = folder ? "folder" : "";
        await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { FirstSyncs = [new(range, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false, Walks = 1 };
        var remoteRoot = folder ? "/Parent/folder" : "/Parent";
        if (folder)
        {
            Directory.CreateDirectory(pc.At("pair/folder"));
            cloud.User.CreateFolder(remoteRoot);
            await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        }
        File.WriteAllText(pc.At(folder ? "pair/folder/local" : "pair/local"), "local");
        var one = new RemoteSeen(remoteRoot + "/one", cloud.User.Create(remoteRoot + "/one", [1]));
        var two = new RemoteSeen(remoteRoot + "/two", cloud.User.Create(remoteRoot + "/two", [2]));
        var end = cloud.Snapshot(pair.RemoteRoot).Cursor;
        PairLoop? loop = null;
        (long?, long?, bool?, bool?, DateTimeOffset?, bool?)? checking = null;
        var pages = new Pages();
        var reader = new CheckedReader(cloud)
        {
            Listing = pages.Listing,
            Cut = !folder, // The first call after the whole pair was read: that session ends before the copying.
            Validate = !validated ? null : () =>
            {
                checking = Facts(loop!.Activity);
                return Task.CompletedTask;
            }
        };
        var writer = OneTurnEndCheck.FirstUpload.Of(cloud, out var upload);
        loop = Watched(pair, db, volume, reader, writer, log, clock, _ => true, out var seen);
        using var stop = new CancellationTokenSource();
        var began = clock.GetUtcNow();
        var running = Task.Run(() => loop.RunAsync(stop.Token));
        long own = folder ? 1 : 0; // The folder itself is one of the names on each side.
        Task Shows(string what, params object?[] expected) => Check.Within(what, async ct =>
        {
            while (!new[] { Facts(loop.Activity) }.Any(f => new object?[] { f.Item1, f.Item2, f.Item3, f.Item4, f.Item5, f.Item6 }.SequenceEqual(expected)))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }, state: () => Facts(loop.Activity).ToString());
        try
        {
            var page = await pages.Asked(running);
            await Shows("this device ended first", own + 1, own, true, false, began, true);
            await RepairChecks.Until("the end of one side woke Home", Task.CompletedTask, running, stop.Token, () => seen.Any(a => a.RepairLocalComplete == true && a.RepairRemoteComplete == false));
            page.SetResult(new([one], "first", true));
            page = await pages.Asked(running);
            await Shows("one name was found", own + 1, own + 1, true, false, began, true);
            page.SetException(new IOException("cut"));
            await RepairChecks.Until("the failed attempt waits", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            await Shows("nothing of the failed attempt stayed but its start", null, null, null, null, began, null);
            Check.Require(seen.All(a => a.RepairRemoteComplete != true), "The failed side was told as complete");
            await RepairChecks.Until("the failed attempt had its time", Task.CompletedTask, running, stop.Token, clock.AdvanceToNextTimer);
            page = await pages.Asked(running);
            await Shows("the next attempt kept the start of the first", own + 1, own, true, false, began, true);
            clock.AdvanceSave();
            page.SetResult(new([one, two], "first", true));
            page = await pages.Asked(running);
            await Shows("two names were found", own + 1, own + 2, true, false, began, true);
            Check.Require(loop.Activity?.DropboxPage == 2, "Not page 2: " + loop.Activity);
            page.SetResult(new([new(remoteRoot + "/gone", null), new(remoteRoot + "/left", null)], "second", true));
            page = await pages.Asked(running);
            await Shows("deleted names were not counted", own + 1, own + 2, true, false, began, true);
            Check.Require(loop.Activity?.DropboxPage == 3, "A page of deleted names did not move the page: " + loop.Activity);
            page.SetResult(new([], end, false));
            await Comes(loop, clock, stop, running, "the copying began", () => upload.Entered.Task.IsCompleted);
            Check.Require(!reader.Cut, "No session ended before the copying");
            await Shows("only the time stood through the copying", null, null, null, null, began, null);
            Check.Require(seen.Any(a => a.Kind == PairActivityKind.Compare && Facts(a) == (own + 1, own + 2, true, true, began, true)), "The comparison lost the counts or a sign");
            Check.Require(!validated || checking == (own + 1, own + 2, true, false, began, true), "The service was complete before its check: " + checking);
            upload.Release.SetResult();
            await RepairChecks.Until("the pair rests", Task.CompletedTask, running, stop.Token, () => loop.Activity?.Kind == PairActivityKind.Idle);
            Check.Require(Facts(loop.Activity) == default, "The time stayed at rest: " + loop.Activity);
        }
        finally
        {
            upload.Release.TrySetResult();
            await RepairChecks.Stopped(running, stop);
        }
    });

    private static Task RepairOfOneSide() => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        File.WriteAllText(pc.At("pair/local"), "local");
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { Walks = 1 };
        var began = clock.GetUtcNow();
        var loop = Watched(pair, db, volume, cloud, cloud, log, clock, a => a.RepairFolder != null, out var seen);
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try { await Settle(loop, clock, stop, running, "the walk and its upload ended", () => cloud.Snapshot(pair.RemoteRoot).Entries.Length == 1); }
        finally { await RepairChecks.Stopped(running, stop); }
        Check.Require(seen.All(a => a is { RepairRemoteRows: null, RepairRemoteComplete: null, RepairFirstSync: false } && a.RepairStartedAtUtc == began)
            && seen.Any(a => a is { Kind: PairActivityKind.Compare, RepairLocalRows: 1, RepairLocalComplete: true }), "A side that is not read is told: " + string.Join(" | ", seen));
    });

    // A first sync of two folders keeps the first start for the second scan; after the pair rests a new scan has its own moment.
    private static Task FirstSyncOfTwoFolders() => WithClock(async (clock, pc, pair, cloud, db) =>
    {
        await db.Pairs.SetRulesAsync(pair.Id, rules => rules with { FirstSyncs = [new("one", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything), new("two", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
        foreach (var name in new[] { "one", "two" }) Directory.CreateDirectory(pc.At("pair/" + name));
        foreach (var name in new[] { "one", "two" }) cloud.User.CreateFolder("/Parent/" + name);
        var log = new RepairChecks.Log();
        await using var volume = new JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, range => { if (range == PathNames.Key("one")) clock.AdvanceSave(); }) { WalksEveryStart = false, Walks = 1 };
        var first = clock.GetUtcNow();
        var loop = Watched(pair, db, volume, cloud, cloud, log, clock, a => a.RepairStartedAtUtc != null, out var seen);
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => loop.RunAsync(stop.Token));
        try
        {
            await Settle(loop, clock, stop, running, "the first sync of both folders ended", () => db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.All(r => r.Scanned));
            Check.Require(clock.GetUtcNow() != first && seen.First(a => a.RepairFolder == "one").RepairStartedAtUtc == first, "The first folder scan did not begin at the first start: " + string.Join(" | ", seen));
            Check.Require(seen.First(a => a.RepairFolder == "two").RepairStartedAtUtc == first, "The second folder scan took its own time instead of the first start: " + string.Join(" | ", seen));
            clock.AdvanceSave();
            loop.RequestRepair();
            await Settle(loop, clock, stop, running, "the scan after the rest ended", () => seen.Any(a => a.RepairFolder == pair.LocalRoot && a.RepairStartedAtUtc == clock.GetUtcNow()));
            Check.Require(seen.Last(a => a.RepairFolder == pair.LocalRoot).RepairStartedAtUtc == clock.GetUtcNow(), "A scan after the pair rested did not begin with its own moment: " + string.Join(" | ", seen));
        }
        finally { await RepairChecks.Stopped(running, stop); }
    });

    // The local side ends before the first page, so that the wakes come in one order. Each pair tells only its own numbers.
    private static async Task WakesOfARepair(int pageCount, int expected)
    {
        async Task<(int Wakes, long? Rows)> Scan(int size)
        {
            using var pc = new Convergence.PcUser();
            var (pair, cloud) = await RepairChecks.Bound(pc);
            await using var db = await RepairChecks.Stored(pc, pair);
            var log = new RepairChecks.Log();
            await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
            var facts = cloud.User.Create("/Parent/seen", [1]);
            var wakes = 0;
            long? rows = null;
            var started = false;
            PairActivitySlot? slot = null;
            slot = PairActivitySlot.Current.Value = new(() =>
            {
                wakes++;
                started |= slot!.LocalReadToken != 0;
                if (slot!.Read() is { Kind: PairActivityKind.Compare, RepairRemoteRows: { } found }) rows = found;
            });
            async IAsyncEnumerable<RemotePage> Listing(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
            {
                await Check.Within("this device was read", async limit =>
                {
                    while (!Volatile.Read(ref started) || slot.LocalReadToken != 0)
                    {
                        limit.ThrowIfCancellationRequested();
                        await Task.Yield();
                    }
                }, ct);
                for (var page = 0; page < pageCount; page++)
                    yield return new([.. Enumerable.Range(0, size).Select(i => new RemoteSeen($"/Parent/{page}-{i}", facts with { Id = $"{page}-{i}" }))], "page", page + 1 < pageCount);
            }
            await Repair.RunAsync(pair, volume, db.Observed, new Reader(cloud) { Listing = Listing }, false, null, log, default);
            return (wakes, rows);
        }
        var results = await Task.WhenAll(Task.Run(() => Scan(2)), Task.Run(() => Scan(3)));
        Console.WriteLine($"Wakes of a Repair with {pageCount} pages: {results[0].Wakes}, {results[1].Wakes}");
        Check.Require(results.All(r => r.Wakes == expected), $"Expected {expected} wakes: {results[0].Wakes}, {results[1].Wakes}");
        Check.Require(results.Select(r => r.Rows).SequenceEqual([2L * pageCount, 3L * pageCount]), $"Two Repairs at once mixed their numbers: {results[0].Rows}, {results[1].Rows}");
    }

    private static async Task<PairActivityInfo[]> RunProgress(SyncedPair f, List<LocalSeen> changes, int portion, int done)
    {
        var log = new RepairChecks.Log();
        PairLoop? loop = null;
        await using var volume = new VolumeFeed(f.pair.LocalRoot, f.db.Observed, log);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, changes, OneTurnEndCheck.ReadToTheEnd.Start, default);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        string? ranOut = null;
        void WaitTotal(string call, bool clock)
        {
            if (ranOut is not null) return;
            var ready = SpinWait.SpinUntil(() => loop?.Status.Phase != PairPhase.Acting || loop?.Activity is { PlannedChanges: not null } a && (!clock || (a.ProcessedChanges ?? 0) == 0 || a.PlannedChanges == done), Check.HangLimit);
            if (!ready) ranOut ??= $"{call} ran out: total {loop?.Activity?.PlannedChanges}, awaited {(clock ? done.ToString() : "any")}";
        }
        object? Held(string method, string call, bool clock, Func<object?> real)
        {
            if (method == call) WaitTotal(call, clock);
            return real();
        }
        var reader = BusyPairEndCheck.Told.Of<IRemoteReader>(new ExclusionLoopChecks.GatedReader(f.cloud) { FeedHold = new() }, (method, _, real) => Held(method, "get_" + nameof(IRemoteReader.Clock), true, real));
        var writer = BusyPairEndCheck.Told.Of<IRemoteWriter>(f.cloud, (method, _, real) => method == "get_" + nameof(IRemoteWriter.UploadBatchMaximum) ? portion : Held(method, nameof(IRemoteWriter.MoveAsync), false, real));
        var files = BusyPairEndCheck.Told.Of<ILocalFiles>(Convergence.PcUser.Device(), (method, _, real) => Held(method, nameof(ILocalFiles.Move), false, real));
        loop = Watched(f.pair, f.db, OneTurnEndCheck.ReadToTheEnd.Of(volume), reader, writer, log, TimeProvider.System, step => step.ProcessedChanges != null, out var seen, files);
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try
        {
            await RepairChecks.Until("the changes settled", Task.CompletedTask, running, stop.Token, () => loop.Status.Phase == PairPhase.Idle);
            Check.Require(ranOut == null, "A counted total never arrived: " + ranOut);
            return seen.ToArray();
        }
        catch (TimeoutException error)
        {
            await RepairChecks.Stopped(running, stop);
            if (ranOut is null) throw;
            throw new InvalidDataException("A counted total never arrived: " + ranOut, error);
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }

    public static async Task Run()
    {
        await Check.All(new("Five changes", () => WaveProgress()),
            new("Two new files and a resaved file", () => WaveProgress(changed: true)),
            new("A child under an unread folder", () => WaveProgress(unread: true)),
            new("A failed file still counts", () => WaveProgress(fail: true)),
            new("A failed count is retried", () => InterruptedCount(CountCase.Failure)),
            new("Stopping interrupts the count", () => InterruptedCount(CountCase.Stop)),
            new("Idle interrupts the count", () => InterruptedCount(CountCase.Idle)),
            new("A scan interrupts the count", () => InterruptedCount(CountCase.Scan)),
            new("A late count runs alone", () => InterruptedCount(CountCase.Late)),
            new("A wait in the words of .NET", () => WaitSays(() => Convert.FromBase64String("!"), null)),
            new("A wait in a bare word", () => WaitSays(() => throw new IOException("refused"), null)),
            new("A wait with an answer of Dropbox", () => WaitSays(() => throw new RefusedReadException(Answer, null, null, new(Outcome.Transient, null, null, null)), null)),
            new("A wait with an answer of Dropbox inside", () => WaitSays(() => throw new ItemFailedException("folder", TextKey.DownloadIncomplete, new IOException(Answer)), null)),
            new("A wait in our own words", () => WaitSays(() => throw new IOException(Text.Get(TextKey.RootLocalNoWatchLeft)), Text.Get(TextKey.RootLocalNoWatchLeft))),
            new("A wait in our own words with a name", () => WaitSays(() => throw new ItemFailedException("folder", TextKey.DownloadHashMismatch, null), Text.Get(TextKey.DownloadHashMismatch, (TextArg.Path, "folder")))),
            new(nameof(DownloadTellsItsBytes), DownloadTellsItsBytes),
            new("Folder renamed on PC in one portion", () => FolderProgress(Side.Local, 8)),
            new("Folder renamed on PC over two portions", () => FolderProgress(Side.Local, 2)),
            new("Folder renamed in Dropbox", () => FolderProgress(Side.Remote, 8)),
            new("Folder deleted beside other work", () => FolderProgress(Side.Local, 1, delete: true)),
            new("Folder replaced by a file beside other work", () => FolderProgress(Side.Local, 1, delete: true, replace: true)),
            new("Edited here", () => ComparisonNamesTheSide("Edited on This PC", local: true)),
            new("Edited in Dropbox", () => ComparisonNamesTheSide("Edited on Dropbox", remote: true)),
            new("Edited on both sides", () => ComparisonNamesTheSide("Edited on This PC and Dropbox", local: true, remote: true)),
            new("A file that became a folder", () => ComparisonNamesTheSide("Changed on this PC", local: true, folder: true)),
            new("Half a move", () => ComparisonNamesTheSide(null, missing: true)),
            new("A scan outside a wave", ScanAtRestHasNoNumbers),
            new("A first sync of the pair tells both sides", () => RepairTellsBothSides(folder: false, validated: false)),
            new("A first sync of a folder tells both sides", () => RepairTellsBothSides(folder: true, validated: false)),
            new("A service that is checked at its end", () => RepairTellsBothSides(folder: false, validated: true)),
            new("A Repair of one side", RepairOfOneSide),
            new("A first sync of two folders keeps the first start", FirstSyncOfTwoFolders),
            new("Wakes over two pages", () => WakesOfARepair(2, 10)),
            new("Wakes over six pages", () => WakesOfARepair(6, 18)),
            new("Folder left out during uploads", () => WaveProgress(exclude: true)),
            new("Moves in one portion", () => MoveProgress(4)),
            new("Moves over two portions", () => MoveProgress(1)));
        await Check.All([
            ..from differs in new[] { FirstRunPolicy.DropboxWins, FirstRunPolicy.NewestWins } from same in new[] { true, false }
              select new Check($"Found by a walk of the PC alone, {differs}, the same: {same}", () => FoundByWalkOfPcAlone(differs, same)),
            new(nameof(FailedSessionIsExplained), FailedSessionIsExplained)]);
        foreach (var winner in new[] { FirstRunPolicy.LocalWins, FirstRunPolicy.DropboxWins }) await InterruptedTickedFolder(winner);
        await RootNoticeChecks.Run();
        await GuardedPairError();
        await RootNoticeAfterRepair(nameof(TextKey.FailRootChanged), wrongRemote: true);
        await RootNoticeAfterRepair(nameof(TextKey.FailRootChanged), request: false);
        await RootNoticeAfterRepair(null, prior: nameof(TextKey.PairNotSyncing));
        await Check.All([
            ..from stop in new[] { nameof(TextKey.GoogleReconnect), nameof(TextKey.GoogleConnectAgain), nameof(TextKey.FolderUnavailable), nameof(TextKey.FolderListIncomplete) }
              select new Check("Listed after " + stop, () => RootNoticeAfterRepair(null, prior: stop)),
            new("A refused position waits for a listing", () => RootNoticeAfterRepair(nameof(TextKey.FolderListIncomplete), request: false, prior: nameof(TextKey.FolderListIncomplete)))]);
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
        await UnreadIsTriedAgain(changed: true);
        await UnreadIsTriedAgain(changed: false);
        await TwinsWaitForRename();
        await UnreadWaitsForChange();
        await OnlyOneWaitingFileHasAName();
        await OneRefusedFileIsNamed();
        await VanishedListingStartsNoRepair(missingRoot: true);
        await VanishedListingStartsNoRepair(missingRoot: false);
        await DiskFullRetry();
        await DiskFullRepairRetry();
        await BindingMatrix();
        await OnlineRecovery();
        await SerialPointers();
        await Replacement();
        await ReplacementHold();
        await FolderMoveBoundaryCheck.Run();
        await Check.All([
            ..from end in Enum.GetValues<SecondRename>() select new Check($"New capitals, the second rename is {end}", () => CapitalsHoldTheFeed(1, end)),
            ..from folders in new[] { 10, 500 } select new Check($"New capitals of {folders} folders", () => CapitalsHoldTheFeed(folders, SecondRename.Done)),
            new(nameof(EditReadWhileCapitalsWait), EditReadWhileCapitalsWait),
            ..from entries in new[] { 0, 1, 2 } select new Check($"{nameof(EditToldBeforeTheRecord)}: {entries}", () => EditToldBeforeTheRecord(entries)),
            ..from pcNewer in new[] { true, false } select new Check($"{nameof(BothEditedOnTheWay)}, the PC is newer: {pcNewer}", () => BothEditedOnTheWay(pcNewer)),
            new(nameof(OtherChangesLeaveTheFeedAlone), OtherChangesLeaveTheFeedAlone)]);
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
            using var stop = new CancellationTokenSource();
            var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, TimeProvider.System);
            var volumeTask = volume.RunAsync(stop.Token); var loopTask = loop.RunAsync(stop.Token);
            try
            {
                await RepairChecks.Until("the one remote change arrived", volumeTask, loopTask, stop.Token, () => loop.Status.Phase == PairPhase.Idle && Directory.Exists(Path.Combine(root, "changed")));
                Check.Require(Directory.Exists(Path.Combine(root, "changed")), "Single remote change did not converge");
                Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] == 0 && reader.Calls[nameof(reader.RootIdAsync)] == 1, "Incremental work required inventory or per-item metadata");
                Check.Require(reader.Calls[nameof(reader.DownloadAsync)] == 0 && db.Pairs.VisibleNotice(pair.Id,"export") == null && await db.Observed.NextDueAsync(pair.Id,default) == null, "ExportOnly listing was downloaded, raised a notice or remained due");
                ObservedStore.Scope(seed, pair.Id);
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
                    // The outer search itself, not a nested one, must seek the pair's dirty rows by their due time.
                    while (plan.Read()) indexed |= plan.GetString(3) == "SEARCH item USING INDEX item_due (pair_id=? AND next_try<?)";
                    Check.Require(indexed && trace.Statements >= 2, "Due lookup did not use the dirty index or trace was inactive");
                    Console.WriteLine($"Incremental: {population} stable, 1 change, {timer.ElapsedMilliseconds} ms; metadata=0, clean writes=0, verification statements={trace.Statements}");
                }
                finally { trace.Detach(); }
            }
            finally { await RepairChecks.Stopped(Task.WhenAll(volumeTask, loopTask), stop); }
        }
        finally { temp.Delete(true); }
    }
}
