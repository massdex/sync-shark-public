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
        public Task<(string FolderId,string NamespaceId)> RootIdAsync(string root, CancellationToken ct) { Calls.Count(nameof(RootIdAsync)); return account.RootIdAsync(root, ct); }
        public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) { Calls.Count(nameof(ReadOneAsync)); return account.ReadOneAsync(path, ct); }
        public IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) { Calls.Count(nameof(ListAsync)); return account.ListAsync(path, deleted, ct); }
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ChildrenAsync)); return account.ChildrenAsync(path, ct, retry); }
        public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) { Calls.Count(nameof(ContinueAsync)); if (!retry) Calls.Count("OneShotContinue"); return delayedRead?.Invoke(cursor, ct) ?? account.ContinueAsync(cursor, ct, retry); }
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
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Effect	Download	", StringComparison.Ordinal))
                db.Observed.ApplyLocalAsync(pair.Id, [new("item", null)], null, default).GetAwaiter().GetResult();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", LocalStat.Read(path))], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reader = new Reader(cloud);
        var actor = new SyncShark.Core.Act.Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),reader,cloud,SettingsParser.Load(),log,TimeProvider.System,()=>throw new InvalidOperationException());
        var before=DueBatch.Read(db, pair.Id,long.MaxValue,1,default).Batch.Rows.Single();
        await actor.RunAsync([new(Op.Download,before)],true,default);
        var gap=DueBatch.Read(db, pair.Id,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),1,default).Batch.Rows.Single();
        Check.Require(gap.Local==null && gap.Base!=null && gap.Remote==remote,"Missing intermediate absence");
        var decision=SyncShark.Core.Decide.Decider.For(new(gap,null,DateTimeOffset.UtcNow,null,false,null,reader.Clock,SettingsParser.Load().CaseRenameSuffix));
        Check.Require(decision.Op==Op.DeleteRemote && await actor.RunAsync([decision],false,default) && await db.Observed.NextDueAsync(pair.Id,default) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() && cloud.Snapshot(pair.RemoteRoot).Entries.Single().Facts==remote,"A held delete changed the revision or scheduled a retry");
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalStat.Read(path))],volume.Head(),default);
        var loop = new PairLoop(pair, db, volume, new LocalWrites(), _ => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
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
        var loop=new PairLoop(pair,db,volume, new LocalWrites(),_=>(reader,cloud),SettingsParser.Load(),log,TimeProvider.System);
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
    private static async Task UnreadRetry()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(root,cloud);
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        File.WriteAllBytes(Path.Combine(root,"item"),[1]);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"),default,clock);
        await db.Pairs.AddAsync(pair,default);
        var triggers = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(TextKey.StageRepair), _, var trigger, LogLine.InProgressOutcome]) triggers.Enqueue(trigger);
        }); await using var volume = new VolumeFeed(root,db.Observed,log);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("item",LocalFacts.Unread(false,TextKey.SkipUnreadable))],volume.Head(),default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("item",remote)],cloud.Snapshot(pair.RemoteRoot).Cursor,default);
        var reader = new Reader(cloud); var loop = new PairLoop(pair,db,volume, new LocalWrites(),_=>(reader,cloud),SettingsParser.Load(),log,clock);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var running = loop.RunAsync(stop.Token);
        try {
            while (loop.Status.Phase != PairPhase.Idle || !clock.AdvanceToNextTimer()) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            while (reader.Calls[nameof(reader.ReadOneAsync)] == 0 || loop.Status.Phase != PairPhase.Idle) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(triggers.Contains(LogLine.Automatic) && !triggers.Contains(LogLine.Requested), "Unread recovery was not an automatic Repair");
            Check.Require(loop.Status.LastRepairEnd == null && await db.Observed.NextDueAsync(pair.Id,default) == null,
                $"Unread file did not recover: full={loop.Status.LastRepairEnd}, due={await db.Observed.NextDueAsync(pair.Id,default)}, reads={reader.Calls[nameof(reader.ReadOneAsync)]}");
        } finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    // With a journal, item requests queued together (a Retry, an automatic recheck of another item and the same Retry again) never widen
    // to a whole-pair Repair, and every Retried unread item gets its own re-read: Retry All of two Dropbox-unreadable notices downloads both.
    private static async Task ItemRequestsStayItems()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock); var (pair, cloud) = await RepairChecks.Bound(pc);
        var ranges = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(TextKey.StageRepair), var range, _, LogLine.InProgressOutcome]) ranges.Enqueue(range);
        });
        await using var db = await Db.OpenAsync(pc.At("items.db"), default, clock); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        string[] unread = ["x", "y"];
        var seen = unread.Select(name => new RemoteSeen(name, cloud.User.Create(pair.RemoteRoot + "/" + name, [3]) with { Size = -1 })).ToArray();
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, seen, cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        foreach (var name in unread) Check.Require((await db.Pairs.RetryAsync(pair.Id, name, default)).Unread, "Retry did not report an unread item");
        var reader = new Reader(cloud);
        var loop = new PairLoop(pair, db, volume, new LocalWrites(), _ => (reader, cloud), SettingsParser.Load(), log, clock);
        loop.RequestRepair(PathNames.Key("a")); loop.RequestRepair(PathNames.Key("b"), requested: false, reason: nameof(TextKey.FailLocalUnreadable)); loop.RequestRepair(PathNames.Key("a"));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var running = loop.RunAsync(stop.Token);
        try
        {
            // Back-offs are bounded by the default settings; a row that is never re-read keeps waiting, so stop after a few of them.
            for (int waits = 0; loop.Status.Phase != PairPhase.Idle || await db.Observed.NextDueAsync(pair.Id, default) != null;)
            {
                if (running.IsCompleted) await running; stop.Token.ThrowIfCancellationRequested();
                if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || ++waits > 8 || !clock.AdvanceToNextTimer()) await Task.Yield();
                if (waits > 8) break;
            }
            Check.Require(!ranges.Contains("") && ranges.Contains(PathNames.Key("a")) && loop.Status.LastRepairEnd == null && reader.Calls[nameof(reader.ListAsync)] == 0,
                $"Queued item requests widened to a whole-pair Repair: ranges={string.Join(",", ranges)}, lists={reader.Calls[nameof(reader.ListAsync)]}");
            Check.Require(unread.All(name => File.Exists(Path.Combine(pair.LocalRoot, name))), "A Retried Dropbox-unreadable item was never read again: " + string.Join(",", ranges));
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
    private static async Task DiskFullRetry()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(root,cloud);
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
        loop = new PairLoop(pair,db,volume, new LocalWrites(),_=>(cloud,cloud),SettingsParser.Load(),log,clock);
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
        loop = new(pair, db, volume, new LocalWrites(), _ => {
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

    internal static async Task BindingMatrix()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await BoundPair(pc);
        var root = pair.LocalRoot;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        foreach (var eligible in new[] { false, true })
        foreach (var binding in new bool?[] { null, false, true })
        {
            var before = volume.Head();
            await db.Observed.ApplyLocalAsync(pair.Id, [], before, default);
            await db.Pairs.SetPairErrorAsync(pair.Id, null, default);
            using var stop = new CancellationTokenSource();
            var calls = new List<bool>();
            var loop = new PairLoop(pair, db, volume, new LocalWrites(), _ => {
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
        loop = new(pair, db, volume, new LocalWrites(), _ => (cloud, cloud), SettingsParser.Load(), log, TimeProvider.System,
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
                await loop.UpdateRulesAsync(pair.Rules with { NewFilesOnlineOnly = true }, "", stop.Token);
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
        var loop=new PairLoop(pair,db,volume, new LocalWrites(),_=>(reader,cloud),SettingsParser.Load(),log,TimeProvider.System);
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
        internal Action<string,int?>? LoseObservation { get; private set; }
        internal Action? Changed { get; private set; } internal int WholeWalks;
        public bool WalksEveryStart => true;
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
            if (seen.Count != 0) changed();
            return () => false;
        }
        public void Detach(string pairId) { }
        public Task RunAsync(CancellationToken ct) => Task.CompletedTask;
        public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, string? rangeKey, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            if (Interlocked.Increment(ref Walks) == 1) { beforeFault?.Invoke(); throw new IOException("first walk fails"); }
            if (rangeKey == null) Interlocked.Increment(ref WholeWalks);
            await foreach (var batch in walker.WalkAsync(pair, scope, rangeKey, ct, owned, reconcile)) yield return batch;
            afterWalk(rangeKey);
        }
        public LocalSeen? ReadRangeRoot(PairDef pair, string rangeKey, bool owned, PathScope scope, Action<string,long,bool>? reconcile) => walker.ReadRangeRoot(pair, rangeKey, owned, scope, reconcile);
        public ValueTask DisposeAsync() => walker.DisposeAsync();
    }
    // Every start walks; a failed walk, a local recheck and item Retries continue the Dropbox cursor, item Retries survive a failed
    // walk and merge to their folder, and a save made after a walk (start or Sync again range) or held in the backlog still syncs.
    private static async Task WalkEveryStart()
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(root, cloud);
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
        var loop = new PairLoop(pair, db, volume, new LocalWrites(), _ => { lock (volume) return (reader, cloud); }, SettingsParser.Load(), log, clock);
        loop.RequestRepair(PathNames.Key("dir/a")); loop.RequestRepair(PathNames.Key("dir/b")); // Two item Retries queued before a start whose walk fails.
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
            Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0, "Two queued item Retries listed all of Dropbox");
            Check.Require(scoped.Contains(PathNames.Key("dir")), "Item Retries queued before a failed start walk were lost: " + string.Join(",", scoped));
            var reads = reader.Calls[nameof(reader.ReadOneAsync)]; var whole = volume.WholeWalks;
            // An unread local item fails once, then its due recheck reads it in the session: no restart, no whole walk.
            await db.Observed.ApplyLocalAsync(pair.Id, [new("local", LocalFacts.Unread(false))], null, default); volume.Changed!();
            await Settle(volume.Walks);
            Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ContinueAsync)] > 0, "Start without a journal listed Dropbox instead of continuing its cursor after a failed walk");
            Check.Require(volume.WholeWalks == whole && db.Pairs.Find(pair.Id, PathNames.Key("local"))?.Local is { Size: 1 },
                $"An unread item's recheck without a journal walked the whole pair: whole walks {whole} -> {volume.WholeWalks}");
            reads = reader.Calls[nameof(reader.ReadOneAsync)]; var walks = volume.Walks + 1;
            loop.RequestRepair("local"); // Item Retry (HostApi ItemRetry).
            await Settle(walks);
            Check.Require(reader.Calls[nameof(reader.ListAsync)] == 0 && reader.Calls[nameof(reader.ReadOneAsync)] > reads, "Item Retry without a journal listed all of Dropbox instead of reading the item");
            var sibling = Path.Combine(root, "sibling"); File.WriteAllBytes(sibling, [6]); volume.Saw("sibling", sibling); // Seen, not yet recorded.
            var rules = db.Pairs.Find(pair.Id)!.Rules with { FirstSyncs = [new("dir", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] };
            walks = volume.Walks + 1; syncAgain = true;
            await db.Pairs.SetRulesAsync(pair.Id, rules, default); loop.RulesSaved(rules); // Save > Sync again on a watched folder.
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
        await WalkEveryStart();
        await LateActivityCompletion();
        await UnreadRetry();
        await ItemRequestsStayItems();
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
            var timer = Stopwatch.StartNew(); using var stop = new CancellationTokenSource();
            var loop = new PairLoop(pair, db, volume, new LocalWrites(), _ => (reader, cloud), SettingsParser.Load(), log, TimeProvider.System);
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
