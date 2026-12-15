using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Loop;

namespace SyncShark.Core.Tests.LocalFeed;

internal static partial class VolumeFeedChecks
{
    private sealed class ReplayJournal(JournalPosition head, NtfsUsnPage page, ulong first=0) : IVolumeJournal
    {
        internal readonly List<(JournalPosition Start,JournalPosition? End)> Reads=[];
        internal readonly TaskCompletionSource NextRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (ulong,JournalPosition) Retained(string root) => (first,head);
        public async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Reads.Add((from,end));
            // Detaching another pair can interrupt the read before this page is applied.
            if(Reads.Count==1 || from.NextUsn<page.ConsumedNextUsn) return page;
            NextRead.TrySetResult();
            await Task.Delay(Timeout.Infinite,ct);
            throw new InvalidOperationException();
        }
    }

    internal static async Task MatchedActivity(CancellationToken ct)
    {
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        var leaf=Guid.NewGuid().ToString("N");
        foreach(var matches in new[]{false,true})
        {
            PairDef pair=new("pair","Pair",Environment.CurrentDirectory,"","provider","connection",new([],[]),new(1,"1","",""),null);
            var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[new(2,matches ? 1UL : 3UL,start.NextUsn,0x200,0,leaf)]));
            var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            List<long> tokens=[]; PairActivitySlot slot=null!;
            PairActivitySlot.Current.Value=slot=new(()=>tokens.Add(slot.LocalReadToken));
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(_,_)=>throw new InvalidDataException(),ct);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var running=feed.RunAsync(stop.Token);
            try { await journal.NextRead.Task.WaitAsync(ct); }
            finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
            Check.Require(feed.CaughtUp(pair.Id,head),"The reader must advance past the page");
            Check.Require(matches ? tokens.Count>=2 && tokens[0]>0 && tokens[^1]==0 : tokens.Count==0,
                $"Unexpected journal activity (matching: {matches}): [{string.Join(',',tokens)}]");
        }
    }

    private static async Task SavedPositions(CancellationToken ct)
    {
        using var pc=new Convergence.PcUser(); var (pair,cloud)=await RepairChecks.Bound(pc);
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),ct);
        await db.Pairs.AddAsync(pair,ct);
        JournalPosition head=new(7,256), ahead=head with {NextUsn=head.NextUsn+1};
        await db.Observed.ApplyLocalAsync(pair.Id,[],ahead,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,ct);
        var repair=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log=new RepairChecks.Log(line=>{ if(line.Split(LogLine.FieldSeparator) is [_,nameof(PairLoop.RequestRepair),_,var cause,..]) repair.TrySetResult(cause); });
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[]),first:128);
        await using var volume=new VolumeFeed(pair.LocalRoot,db.Observed,log,journal);
        var loop=new PairLoop(pair,db,volume,new LocalWrites(),_=>(cloud,cloud),SettingsParser.Load(),log,TimeProvider.System);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run=loop.RunAsync(stop.Token);
        try
        {
            while(!loop.Status.ObservationAttached && !run.IsCompleted) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            var errors=new Dictionary<string,string>();
            foreach(var (id,start) in new[]{("expired",new JournalPosition(7,127)),("changed",ahead with {JournalId=8}),("valid",new JournalPosition(7,128))})
            {
                var peer=pair with {Id=id,Name=id}; await db.Pairs.AddAsync(peer,ct);
                await volume.AttachAsync(peer,()=>new(peer,DriveType.Fixed),start,()=>{},(cause,_)=>errors.Add(id,cause),ct);
            }
            _=volume.RunAsync(stop.Token);
            await Task.WhenAny(run,repair.Task).WaitAsync(ct);
            Check.Require(!repair.Task.IsCompleted,"A restored drive started Repair");
            await run;
            Check.Require(db.Pairs.Find(pair.Id)?.LastError==nameof(TextKey.FailDriveRestored) && await db.Observed.LocalCursorAsync(pair.Id,ct)==ahead,
                "The restored pair must stop with its notice and original position");
            await journal.NextRead.Task.WaitAsync(ct);
            Check.Require(volume.CaughtUp("valid",head) && errors.Count==2 && errors["expired"]==nameof(NtfsUsnPageStatus.HistoryLost) &&
                errors["changed"]==nameof(NtfsUsnPageStatus.JournalChanged),"Only genuine history loss should request Repair; the valid reader must advance");
            var expired=db.Pairs.Find("expired")!;
            await db.Observed.ApplyRemoteAsync(expired.Id,[],cloud.Snapshot(expired.RemoteRoot).Cursor,ct);
            run=new PairLoop(expired,db,volume,new LocalWrites(),_=>(cloud,cloud),SettingsParser.Load(),log,TimeProvider.System).RunAsync(stop.Token);
            Check.Require(await repair.Task.WaitAsync(ct)==Text.Get(TextKey.RepairCauseDetail,(TextArg.Reason,errors["expired"]),(TextArg.Value,"")),
                "A saved position below the journal window must start Repair for lost history");
        }
        finally { stop.Cancel(); try { await run; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    private static async Task BindingRetry(CancellationToken ct, bool foreign)
    {
        var clock=new TestDoubles.FakeTimeProvider(); using var pc=new Convergence.PcUser(clock);
        var (pair,cloud)=await RepairChecks.Bound(pc); var root=pair.LocalRoot;
        await using var db=await Db.OpenAsync(pc.At("fixture.db"),ct,clock); await db.Pairs.AddAsync(pair,ct);
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        var parent=LocalWalk.Expected(pair.Roots!).FileId;
        var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,head.NextUsn,null,[new(2,parent,start.NextUsn,0x200,0,"item")]));
        await db.Observed.ApplyLocalAsync(pair.Id,[],start,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[],cloud.Snapshot(pair.RemoteRoot).Cursor,ct);
        var reader=new PairLoopChecks.Reader(cloud);
        int repairs=0;
        var log=new RepairChecks.Log(line=>{ if(line.Split(LogLine.FieldSeparator)[1]==nameof(PairLoop.RequestRepair)) Interlocked.Increment(ref repairs); });
        await using var volume=new VolumeFeed(root,db.Observed,log,journal);
        int starts=0;
        var loop=new PairLoop(pair,db,volume,new LocalWrites(),_=>(reader,cloud),SettingsParser.Load(),log,clock,
            ()=>(true,++starts==1 || !foreign),(_,_)=>Task.CompletedTask);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run=loop.RunAsync(stop.Token);
        try
        {
            while(!loop.Status.ObservationAttached) { ct.ThrowIfCancellationRequested(); if(run.IsCompleted) await run; await Task.Yield(); }
            // The root disappears between attachment and the page's ownership query.
            var moved=pc.At("moved"); Directory.Move(root,moved);
            var status=CloudFiles.ReadRootInfo(root,out _,out _);
            try { CloudFiles.Binding(root,pair.Id); throw new InvalidOperationException("Expected a failed ownership query"); }
            catch(Exception e) when(status<0 && e.HResult==status) { }
            var pump=volume.RunAsync(stop.Token); var until=RepairChecks.Until(pump,run,ct);
            await until(()=>loop.Status.Phase==PairPhase.Repairing || loop.Activity?.Kind==PairActivityKind.WaitForRetry || starts>1);
            Check.Require(repairs==0 && reader.Calls[nameof(reader.ListAsync)]==0 && starts==1 && await db.Observed.LocalCursorAsync(pair.Id,ct)==start &&
                loop.Activity?.WaitReason==Text.Get(TextKey.RepairCauseDetail,(TextArg.Reason,nameof(CloudFiles.Binding)),(TextArg.Value,status.ToString(System.Globalization.CultureInfo.InvariantCulture))),
                "Failed ownership query did not hold the page on session backoff");
            Directory.Move(moved,root); File.WriteAllText(Path.Combine(root,"item"),"returned");
            await until(clock.AdvanceToNextTimer);
            if(foreign) await run.WaitAsync(ct); else await journal.NextRead.Task.WaitAsync(ct);
            Check.Require(repairs==0 && reader.Calls[nameof(reader.ListAsync)]==0 && starts==2 && (foreign
                ? db.Pairs.Find(pair.Id)?.LastError==nameof(TextKey.OnlineOnlyForeignRoot) && journal.Reads.Count==1
                : journal.Reads is [var first,var second,..] && first.Start==start && second.Start==start && volume.CaughtUp(pair.Id,head)) &&
                await db.Observed.LocalCursorAsync(pair.Id,ct)==(foreign ? start : head),"Expected replay or the foreign-owner stop, without Repair");
        }
        finally { stop.Cancel(); try { await run; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    // An unnamed child forces the ordinary identity lookup to authenticate its configured root.
    private static async Task RootStop(CancellationToken ct, bool replaced)
    {
        using var pc = new Convergence.PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var peer = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("peer")).FullName) with { Id = "peer" };
        JournalPosition start = new(7, 128), head = start with { NextUsn = 256 };
        var journal = new ReplayJournal(head, new(NtfsUsnPageStatus.Complete, head.NextUsn, null,
            [new(2, LocalWalk.Expected(pair.Roots!).FileId, start.NextUsn, 0x200, 0, null),
             new(3, LocalWalk.Expected(peer.Roots!).FileId, start.NextUsn, 0x200, 0, "deleted")]));
        var store = new Recorder();
        var stalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var feed = new VolumeFeed(pair.LocalRoot, store, new RepairChecks.Log(_ => stalled.TrySetResult()), journal);
        List<(string Id, string Cause, int? Native)> stops = [];
        foreach (var member in new[] { pair, peer })
            await feed.AttachAsync(member, () => new(member, DriveType.Fixed), start, () => { },
                (cause, native) => stops.Add((member.Id, cause, native)), ct, owned: member == pair && replaced);
        Directory.Move(pair.LocalRoot, pc.At("away"));
        if (replaced) Directory.CreateDirectory(pair.LocalRoot);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pump = feed.RunAsync(stop.Token);
        try { await Task.WhenAny(stalled.Task, journal.NextRead.Task, pump).WaitAsync(ct); }
        finally { stop.Cancel(); try { await pump; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
        var expected = replaced ? nameof(TextKey.FailRootChanged) : nameof(TextKey.LocalRootMissing);
        Check.Require(!stalled.Task.IsCompleted && stops.SequenceEqual([(pair.Id, expected, (int?)null)]) &&
            !feed.CaughtUp(pair.Id, head) && feed.CaughtUp(peer.Id, head) && store.Seen[peer.Id].ContainsKey("deleted") &&
            store.Saves.Where(s => s.Pair == pair.Id).Single().Position == start, "A root stop stalled its peer or advanced the failed page");
    }

    internal static async Task ReplayOutcomes(CancellationToken ct)
    {
        await RootStop(ct, false);
        await RootStop(ct, true);
        await SavedPositions(ct);
        await BindingRetry(ct,false);
        await BindingRetry(ct,true);
        JournalPosition start=new(7,128), head=start with {NextUsn=256};
        foreach(var (status,tailWait) in new[] {
            (NtfsUsnPageStatus.Unavailable,false), (NtfsUsnPageStatus.NoProgress,false), (NtfsUsnPageStatus.Unavailable,true),
            (NtfsUsnPageStatus.HistoryLost,false), (NtfsUsnPageStatus.Complete,false) })
        {
            var success=status==NtfsUsnPageStatus.Complete;
            var lost=status==NtfsUsnPageStatus.HistoryLost;
            var leaf=Guid.NewGuid().ToString("N");
            PairDef pair=new("behind","Pair",Environment.CurrentDirectory,"","provider","connection",new([],[]),new(1,"1","",""),null);
            var journal=new ReplayJournal(head,new(status,success ? head.NextUsn : start.NextUsn,null,
                success ? [new(2,1,start.NextUsn,0x200,0,leaf)] : null));
            var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            List<string> repaired=[]; int changes=0;
            var bothRepaired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach(var (member,cursor) in new[]{(pair,tailWait ? head : start),(pair with {Id="current"},head)})
                await feed.AttachAsync(member,()=>new(member,DriveType.Fixed),cursor,()=>changes++,(_,_)=>{
                    repaired.Add(member.Id); if(repaired.Count==2) bothRepaired.TrySetResult();
                },ct);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var running=feed.RunAsync(stop.Token);
            try { await Task.WhenAny(journal.NextRead.Task,bothRepaired.Task,running).WaitAsync(ct); }
            finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
            Check.Require(journal.Reads[0]==(tailWait ? head : start,tailWait ? null : head),"Wrong journal interval");
            string[] expected=lost ? [pair.Id,"current"] : tailWait || success ? [] : [pair.Id];
            Check.Require(repaired.Order().SequenceEqual(expected.Order()),$"Unexpected Repair targets for {status}: {string.Join(',',repaired)}");
            Check.Require(lost || journal.Reads.Count==2 && journal.Reads[1]==(head,null),"Retried an unread interval instead of waiting at the head");
            Check.Require(changes==(success ? 1 : 0) && store.Saves.Count==(success ? 3 : 2) &&
                (!success || store.Saves.Last()==(pair.Id,head) && store.Seen[pair.Id].TryGetValue(leaf,out var facts) && facts==null),"Only successful replay may publish the deletion and cursor");
        }
    }
}
