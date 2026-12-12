using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Tests.LocalFeed;

internal static partial class VolumeFeedChecks
{
    private sealed class ReplayJournal(JournalPosition head, NtfsUsnPage page) : IVolumeJournal
    {
        internal readonly List<(JournalPosition Start,JournalPosition? End)> Reads=[];
        internal readonly TaskCompletionSource NextRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public (ulong,JournalPosition) Retained(string root) => (0,head);
        public async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            Reads.Add((from,end));
            if(Reads.Count==1) return page;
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
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(_,_,_)=>throw new InvalidDataException(),ct);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var running=feed.RunAsync(stop.Token);
            try { await journal.NextRead.Task.WaitAsync(ct); }
            finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
            Check.Require(feed.CaughtUp(pair.Id,head),"The reader must advance past the page");
            Check.Require(matches ? tokens.Count>=2 && tokens[0]>0 && tokens[^1]==0 : tokens.Count==0,
                $"Unexpected journal activity (matching: {matches}): [{string.Join(',',tokens)}]");
        }
    }

    internal static async Task ReplayOutcomes(CancellationToken ct)
    {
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
                await feed.AttachAsync(member,()=>new(member,DriveType.Fixed),cursor,()=>changes++,(_,_,_)=>{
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
