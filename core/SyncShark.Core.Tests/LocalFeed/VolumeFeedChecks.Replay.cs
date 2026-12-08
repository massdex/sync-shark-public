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
            PairDef pair=new("behind","Pair",true,Environment.CurrentDirectory,"","provider","connection",new([],[]),new(1,"1","",""),null);
            var journal=new ReplayJournal(head,new(status,success ? head.NextUsn : start.NextUsn,null,
                success ? [new(2,1,start.NextUsn,0x200,0,leaf)] : null));
            var store=new Recorder(); await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            List<string> repaired=[]; int changes=0;
            var bothRepaired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach(var (member,cursor) in new[]{(pair,tailWait ? head : start),(pair with {Id="current"},head)})
                await feed.AttachAsync(member,()=>new(member,DriveType.Fixed),cursor,()=>changes++,()=>{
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

    // A waiter is released only at its own position, never at an earlier one asked before it; a reader that stops first (its store write
    // fails, or it is detached) releases the waiter without having caught up.
    internal static async Task WaitersFollowTheirOwnHead(CancellationToken ct)
    {
        JournalPosition start=new(7,128), middle=start with {NextUsn=192}, head=start with {NextUsn=256};
        PairDef pair=new("waits","Pair",true,Environment.CurrentDirectory,"","provider","connection",new([],[]),new(1,"1","",""),null);
        foreach(var fails in new[]{false,true})
        {
            var journal=new ReplayJournal(head,new(NtfsUsnPageStatus.Complete,middle.NextUsn,null,[new(2,1,start.NextUsn,0x200,0,Guid.NewGuid().ToString("N"))]));
            var store=new Recorder(); if(fails) store.Observed=_=>throw new IOException("store unavailable");
            await using var feed=new VolumeFeed(pair.LocalRoot,store,store,journal);
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},()=>{},ct);
            _=feed.ReachedAsync(pair.Id,start with {NextUsn=160}); var late=feed.ReachedAsync(pair.Id,head);
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
            var running=feed.RunAsync(stop.Token);
            try
            {
                if(fails) await late.WaitAsync(ct);
                else
                {
                    await journal.NextRead.Task.WaitAsync(ct);
                    Check.Require(feed.CaughtUp(pair.Id,middle) && !late.IsCompleted,"A waiter was released at an earlier waiter's position");
                    feed.Detach(pair.Id);
                }
                Check.Require(late.IsCompleted && !feed.CaughtUp(pair.Id,head),$"A stopped reader left its waiter waiting or reported caught up (store fails: {fails})");
            }
            finally { stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { } }
        }
    }
}
