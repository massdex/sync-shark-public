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
        var repair=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var log=new RepairChecks.Log(line=>{ if(line.Split(LogLine.FieldSeparator)[1]==nameof(PairLoop.RequestRepair)) repair.TrySetResult(); });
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
        }
        finally { stop.Cancel(); try { await run; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
    }

    internal static async Task ReplayOutcomes(CancellationToken ct)
    {
        await SavedPositions(ct);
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
