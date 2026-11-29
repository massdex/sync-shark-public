using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Massdex.SyncShark.Engine.Executor;
using Massdex.SyncShark.Engine.Run;
using Massdex.SyncShark.Engine.Tests.Scenarios;
using Massdex.SyncShark.Engine.Tests.TestDoubles;

namespace Massdex.SyncShark.Engine.Tests.Run;

public static class AutoSyncChecks
{
    /// <summary>Runs the check body as-is; a hang is bounded only by the CI job's timeout.</summary>
    internal static Task WithinDeadline(Func<CancellationToken,Task> run,[System.Runtime.CompilerServices.CallerMemberName] string check="")
        => run(CancellationToken.None);

    public static Task SourceRetryAsync() => WithinDeadline(async ct=>
    {
        // No jitter in this fixture: each observed duration identifies its attempt in the configured schedule.
        var settings=ItemChecks.Settings with {Backoff=new(0.01,2,0,0.025)};
        var initial=settings.Backoff.InitialBackoffSeconds;var second=initial*settings.Backoff.BackoffMultiplier;
        var positive=TimeSpan.FromSeconds(initial/2);var expected=new[]{initial,second,settings.Backoff.MaximumBackoffSeconds,positive.TotalSeconds,0d};
        var first=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts=0,waits=0;var next=new ChangePage([],"next",null);
        async Task<ChangePage> Read(CancellationToken t)
        {
            switch(attempts++)
            {
                case 0: throw Failure(TimeSpan.Zero);
                case 1: await release.Task.WaitAsync(t);throw Failure(null);
                case 2: throw new IOException("offline");
                case 3: throw Failure(positive);
                case 4: throw Failure(positive,TimeProvider.System.GetTimestamp()-TimeProvider.System.TimestampFrequency);
                default: return next;
            }
        }
        static ItemFailedException Failure(TimeSpan? floor,long? received=null)=>new("item",TextKey.ReadDropboxFailed,null){Disposition=FailureDisposition.TemporaryNoEffect,ProviderWait=floor,ProviderWaitStarted=received};
        void Observe(RunEvent e)
        {
            var seconds=expected[waits++].ToString(System.Globalization.CultureInfo.InvariantCulture);
            Check.Require(e.Cause==TextKey.WaitSourceRetry && e.Side==Side.Dropbox && e.Detail==Text.Get(TextKey.WaitSourceRetry,(TextArg.Seconds,seconds)),"Source retry did not use the attempt schedule or the remaining positive provider wait");
            first.TrySetResult();
        }
        var retry=AutoSync.ReadPageAsync(Read,Side.Dropbox,settings,Observe,ct);
        if(await Task.WhenAny(first.Task,retry).WaitAsync(ct)==retry) await retry;
        var other=await AutoSync.ReadPageAsync(_=>Task.FromResult(new ChangePage([],null,new(1,7))),Side.Local,settings,_=>{},ct);
        Check.Require(other.Position==new JournalPosition(1,7) && !retry.IsCompleted,"Failed source cancelled independent acquisition");
        release.TrySetResult();Check.Require(await retry==next && waits==expected.Length && attempts==waits+1,"Failed source did not retry its original read");
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            int reads=0, announced=0;
            var oversized=AutoSync.ReadPageAsync(_=>++reads==1 ? throw Failure(TimeSpan.FromMilliseconds(uint.MaxValue)) : Task.FromResult(next),Side.Dropbox,settings,_=>++announced,cancel.Token);
            Check.Require(announced==1 && reads==1 && !oversized.IsCompleted,"Oversized retry re-entered acquisition before cancellation");
            cancel.Cancel();await oversized;
            throw new InvalidDataException("Oversized provider wait was shortened instead of cancelled");
        }
        catch(OperationCanceledException) when(cancel.IsCancellationRequested && !ct.IsCancellationRequested) { }
        catch(ArgumentOutOfRangeException e) {throw new InvalidDataException("Oversized provider wait exceeded a single timer",e);}

    });

    /// <summary>A retained old-name input explains its wait before the matching rename settles both inputs.</summary>
    public static Task RetainedInputReasonAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore(); var pair=ItemChecks.Pair(); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox); var queue=new WorkQueue();
        var a=ItemChecks.File(Side.Local,"A",1,"local"); var b=a with {Path="B"}; var peer=ItemChecks.File(Side.Dropbox,"A",1,"remote");
        pc.Seed(b,[1]); db.Seed(peer,[1]); var saved=SyncedEntries.From(a,peer); await store.CommitAsync(pair.PairId,null,saved,null,null,ct);
        var rename=new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously); int waits=0;
        void Observe(RunEvent e)
        {
            if(e.Kind!=RunEventKind.Wait || e.Cause!=TextKey.WaitItemRetry || e.Path!=saved.LocalKey) return;
            if(Interlocked.Increment(ref waits)==1)
                rename.SetResult(Apply(new(Side.Local,ChangeKind.Renamed,"B","A",b.Id,b,false,false,12,JournalId:3),13));
        }
        Task Apply(Change input,ulong next)=>AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,Observe,paths,queue,Side.Local,new([input],null,new(3,next)),pc,db,store,ct);
        var original=Apply(new(Side.Local,ChangeKind.Changed,"A",null,a.Id,a,true,false,11,JournalId:3),12);
        await Task.WhenAll(original,rename.Task.Unwrap()).WaitAsync(ct);
        Check.Require(waits==1,"Old-name input did not report one wait before its rename settled");
        Check.Require(!db.Items.ContainsKey("A") && db.Items.TryGetValue("B",out var moved) && moved.Entry.Id==peer.Id &&
            store.Records.Values.Single() is {LocalPath:"B",DropboxPath:"B"},"Retained input and rename did not settle at the original peer identity");
    });

    /// <summary>A cloud copy records its elapsed interval; replaying its bound content records no second interval.</summary>
    public static Task ChangeLatencyAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore(); var pair=ItemChecks.Pair(); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox); var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var file=ItemChecks.File(Side.Dropbox,"file",1,"remote"); db.Seed(file,[1]);
        var input=new Change(Side.Dropbox,ChangeKind.Changed,file.Path,null,file.Id,file,false,false); var timings=new List<RunEvent>();
        void Observe(RunEvent e) { if(e.Kind==RunEventKind.Stage && e.Ended && e.Path==file.Path && e.Side==Side.Dropbox) timings.Add(e); }
        Task Apply(string cursor)=>AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,Observe,paths,queue,Side.Dropbox,new([input],cursor,null),pc,db,store,ct);
        await Apply("copy");
        Check.Require(pc.Items.TryGetValue(file.Path,out var copy) && copy.Bytes.SequenceEqual(new byte[]{1}) && timings.Count==1,"Completed download lacked its latency");
        var parts=Text.All[TextKey.ChangeLatency].Split("{Elapsed}"); var detail=timings[0].Detail;
        Check.Require(detail.StartsWith(parts[0],StringComparison.Ordinal) && detail.EndsWith(parts[1],StringComparison.Ordinal) &&
            TimeSpan.TryParse(detail.AsSpan(parts[0].Length,detail.Length-parts[0].Length-parts[1].Length),System.Globalization.CultureInfo.InvariantCulture,out var duration) && duration>=TimeSpan.Zero,"Latency event did not contain the measured interval");
        await Apply("echo"); Check.Require(timings.Count==1,"Echo reported a peer effect");
    });

    public static Task ChangedItemReplayAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore();var pair=ItemChecks.Pair();var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
        var queue=new WorkQueue();var paths=new PathScope(pair,[pair],DriveType.Fixed);await store.SavePairAsync(pair,ct);
        await new PairRunner().CatchUpAsync(pair,(null,null),ItemChecks.Settings,_=>{},paths,queue,pc,db,store,static()=>{},ct);
        var edits=new List<Change>();
        foreach(var path in new[]{"racing","sibling"})
        {
            var file=ItemChecks.File(Side.Dropbox,path,2,path);db.Seed(file,[2]);edits.Add(new(Side.Dropbox,ChangeKind.Changed,path,null,file.Id,file,false,false));
        }
        int attempts=0;var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadOneAsync) && (string?)args[0]=="racing" && Interlocked.Increment(ref attempts)==1 ?
            Task.FromException<Entry?>(new ChangedUnderneathException("racing")) : Observation.Forward(pc,m,args));
        try {await AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,_=>{},paths,queue,Side.Dropbox,new(edits,"done",null),local,db,store,ct);}
        catch(ChangedUnderneathException e) when(e.Path=="racing") {throw new InvalidDataException("Child precondition failure escaped the pair instead of re-observing its input");}
        Check.Require(attempts>=2 && pc.Items.TryGetValue("racing",out var fileA) && fileA.Bytes.SequenceEqual(new byte[]{2}) && pc.Items.TryGetValue("sibling",out var fileB) && fileB.Bytes.SequenceEqual(new byte[]{2}) && await store.CursorAsync(pair.PairId,ct)=="done","Child precondition failure escaped the pair instead of re-observing its input");
    });

    public static Task TwoLiveRecyclesAsync() => WithinDeadline(ct=>LiveRecyclesAsync(ct));
    public static Task ConcurrentRecoveryAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore();var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var item=ItemChecks.File(Side.Local,"a",1,"old");var saved=SyncedEntries.From(item,ItemChecks.File(Side.Dropbox,"a",1,"old-peer"));
        await store.CommitAsync(pair.PairId,null,saved,null,null,ct);pc.Seed(item,[1]);
        var victim=new RemovalSelection(new(item,FakeSide.Volume,item.ContentHash),saved);
        Check.Require(await store.ArmAsync(pair.PairId,victim,null,ct),"Fixture could not arm the recycle");await pc.DeleteAsync(item,victim,ct);
        var pages=System.Threading.Channels.Channel.CreateUnbounded<ChangePage>();
        var acquired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var last=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int reads=0,hashes=0;
        var c=item with {Path="c",Id="c"};var second=new RemovalSelection(new(c,FakeSide.Volume,c.ContentHash),null);
        var settled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Disarm(RemovalSelection v,CancellationToken token)
        {
            await store.DisarmAsync(pair.PairId,v,null,token);
            if(v==victim) Check.Require(await store.ArmAsync(pair.PairId,second,null,token),"Second note did not arm");
            else if(v==second) settled.TrySetResult();
        }
        var observed=Observation.Wrap<IStore>((m,args)=>m.Name==nameof(IStore.DisarmAsync)?Disarm((RemovalSelection)args[1]!, (CancellationToken)args[^1]!):Observation.Forward(store,m,args));
        async Task<(IdentityLocation,bool)?> Locate(string id,CancellationToken token)
        {
            if(id==item.Id){Interlocked.Increment(ref reads);await release.Task.WaitAsync(token);}
            var entry=id==item.Id?item:c;return (new(FakeSide.Volume,entry.Path,entry with {ContentHash=""}),false);
        }
        Task<Recovery?> Hash(){Interlocked.Increment(ref hashes);return Task.FromResult<Recovery?>(new Recovery.File(item,new MemoryStream([1],false)));}
        Task<ChangePage> Journal(JournalPosition? prior,CancellationToken token){if(prior?.NextUsn==5) last.TrySetResult();return pages.Reader.ReadAsync(token).AsTask();}
        var local=Observation.Wrap<ISide>((m,args)=>m.Name switch {
            nameof(ISide.ReadChangesAsync)=>Journal((JournalPosition?)args[1],(CancellationToken)args[^1]!),
            nameof(ISide.ReadByIdAsync)=>Locate((string)args[0]!, (CancellationToken)args[^1]!),
            nameof(ISide.RecoverAsync)=>Hash(),_=>Observation.Forward(pc,m,args)});
        var cloud=System.Threading.Channels.Channel.CreateUnbounded<ChangePage>();cloud.Writer.TryWrite(new([],"start",null));
        Task<ChangePage> Cloud(string? prior,CancellationToken token){if(prior=="start") acquired.TrySetResult();return cloud.Reader.ReadAsync(token).AsTask();}
        var remote=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadChangesAsync)?Cloud((string?)args[0],(CancellationToken)args[^1]!):Observation.Forward(db,m,args));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);var live=AutoSync.RunAsync(pair,ItemChecks.Settings,_=>{},paths,queue,local,remote,observed,stop.Token);
        try
        {
            await acquired.Task.WaitAsync(ct);
            for(ulong i=1;i<=5;i++){var at=new JournalPosition(1,i);pages.Writer.TryWrite(new([],null,at){ProjectedThrough=at});}
            await last.Task.WaitAsync(ct);Check.Require(Volatile.Read(ref reads)==1,"Concurrent pages must share one victim lookup");
            release.TrySetResult();await settled.Task.WaitAsync(ct);
        }
        finally {release.TrySetResult();stop.Cancel();try{await live;}catch(OperationCanceledException) when(stop.IsCancellationRequested){} }
        Check.Require(reads==1 && hashes==0 && await store.ArmedAsync(pair.PairId,ct)==null,"Recovery hashed a victim or failed to settle both notes");
    });
    public static Task ReusedRecycleNameAsync() => WithinDeadline(ct=>LiveRecyclesAsync(ct,reuseName:true));

    private static async Task LiveRecyclesAsync(CancellationToken ct,bool reuseName=false)
    {
        using var store=new InMemoryStateStore();var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var journal=System.Threading.Channels.Channel.CreateUnbounded<ChangePage>();var cloud=System.Threading.Channels.Channel.CreateUnbounded<ChangePage>();
        var gates=new Dictionary<string,TaskCompletionSource>();var next=new Dictionary<string,TaskCompletionSource>();
        foreach(var name in new[]{"a","b"})
        {
            var item=ItemChecks.File(Side.Local,name,1,name);pc.Seed(item,[1]);
            await store.CommitAsync(pair.PairId,null,SyncedEntries.From(item,ItemChecks.File(Side.Dropbox,name,1,"db-"+name)),null,null,ct);
            gates[name]=new(TaskCreationOptions.RunContinuationsAsynchronously);next[name]=new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        int usn=1;string cursor="start";
        async Task<RemovalResult> Recycle(Entry item,RemovalSelection selection,CancellationToken token)
        {
            await gates[item.Id].Task.WaitAsync(token);
            if(!await store.ArmAsync(pair.PairId,selection,null,token)) return new(RemovalOutcome.Pending,null,null);
            var result=await pc.DeleteAsync(item,selection,token);++usn;return result;
        }
        var projected=new[]{new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)};
        Task<ChangePage> ReadJournal(JournalPosition? prior,CancellationToken token){if(prior is {NextUsn:2 or 3}) projected[(int)prior.NextUsn-2].TrySetResult();return journal.Reader.ReadAsync(token).AsTask();}
        var local=Observation.Wrap<ISide>((m,args)=>m.Name switch {
            nameof(ISide.DeleteAsync)=>Recycle((Entry)args[0]!, (RemovalSelection)args[1]!, (CancellationToken)args[^1]!),
            nameof(ISide.ReadChangesAsync)=>ReadJournal((JournalPosition?)args[1],(CancellationToken)args[^1]!),
            nameof(ISide.BoundaryAsync)=>Task.FromResult(((string?)null,(JournalPosition?)new JournalPosition(1,(ulong)usn))),
            nameof(ISide.ReadByIdAsync) when pc.Items.TryGetValue((string)args[0]!,out var hit) && hit.Entry.Id==(string)args[0]! =>Task.FromResult<(IdentityLocation,bool)?>((new(FakeSide.Volume,hit.Entry.Path,hit.Entry),true)),
            _=>Observation.Forward(pc,m,args)});
        Task<ChangePage> ReadCloud(string? prior,CancellationToken token){if(prior!=null && next.TryGetValue(prior,out var gate)) gate.TrySetResult();return cloud.Reader.ReadAsync(token).AsTask();}
        var remote=Observation.Wrap<ISide>((m,args)=>m.Name switch {
            nameof(ISide.ReadChangesAsync)=>ReadCloud((string?)args[0],(CancellationToken)args[^1]!),
            nameof(ISide.BoundaryAsync)=>Task.FromResult(((string?)cursor,(JournalPosition?)null)),_=>Observation.Forward(db,m,args)});
        void Project(){var at=new JournalPosition(1,(ulong)usn);journal.Writer.TryWrite(new([],null,at){ProjectedThrough=at});}
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);Project();cloud.Writer.TryWrite(new([],cursor,null));
        var live=AutoSync.RunAsync(pair,ItemChecks.Settings,_=>{},paths,queue,local,remote,store,stop.Token);
        try
        {
            foreach(var name in new[]{"a","b"})
            {
                cursor=name;cloud.Writer.TryWrite(new([new(Side.Dropbox,ChangeKind.Deleted,name,null,"db-"+name,null,false,false)],name,null));
                await next[name].Task.WaitAsync(ct);gates[name].TrySetResult();
                while(await store.CursorAsync(pair.PairId,ct)!=name){ct.ThrowIfCancellationRequested();await Task.Yield();}
                Check.Require((await store.ArmedAsync(pair.PairId,ct))?.Victim.Proof.Expected.Id==name,"The unprojected recycle receipt did not leave its note pending");
                SyncedEntry? replacement=null;
                if(reuseName && name=="a")
                {
                    var fresh=ItemChecks.File(Side.Dropbox,name,2,"replacement");db.Seed(fresh,[2]);
                    await AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,_=>{},paths,queue,Side.Dropbox,new([new(Side.Dropbox,ChangeKind.Changed,name,null,fresh.Id,fresh,false,false)],"replacement",null),local,remote,store,ct);
                    replacement=await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(name),ct);
                    Check.Require(replacement?.DropboxId==fresh.Id && pc.Items[name].Bytes.SequenceEqual(new byte[]{2}),"Replacement was not downloaded and bound");
                }
                Project();await projected[usn-2].Task.WaitAsync(ct);
                if(replacement!=null) Check.Require(await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(name),ct)==replacement,"Recovery forgot the replacement binding");
                Check.Require(await store.ArmedAsync(pair.PairId,ct)==null,"Journal progress did not clear the pending recycle note");
            }
            Check.Require(pc.History.Select(h=>h.Entry.Id).SequenceEqual(new[]{"a","b"}) && await store.CursorAsync(pair.PairId,ct)=="b" && await store.ArmedAsync(pair.PairId,ct)==null,"Both live recycles must reach the bin and publish the second cursor");
        }
        finally {stop.Cancel();try{await live;}catch(OperationCanceledException) when(stop.IsCancellationRequested){} }
    }

    // A PC folder delete without a read-proof gate now sends and settles at once.
    public static Task UnprovedFolderDeleteSettlesAsync() => FolderProofAsync(null);
    // A sent folder delete recovers the held child edit registered behind it.
    public static Task SentFolderDeleteRecoversHeldChildAsync() => FolderProofAsync(true);
    public static Task ProofAfterIndexAsync() => FolderProofAsync(false);

    private static Task FolderProofAsync(bool? duringOriginal) => RepairChecks.WithRepairStore(async (store,pair,deadline)=>
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(deadline);var ct=budget.Token;
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);var paths=new PathScope(pair,[pair],DriveType.Fixed);var queue=new WorkQueue();
        await new PairRunner().CatchUpAsync(pair,(null,null),ItemChecks.Settings,_=>{},paths,queue,pc,db,store,static()=>{},ct);
        var folder=duringOriginal switch {true=>"during", false=>"after", null=>"denied"};
        var removed=ItemChecks.File(Side.Local,folder,0,"11",true);var target=ItemChecks.File(Side.Dropbox,folder,0,"remote",true);
        byte payload=(byte)(duringOriginal==true?8:7);var child=ItemChecks.File(Side.Dropbox,folder+"/child",payload,"child");db.Seed(target,[]);db.Seed(child,[payload]);
        if(duringOriginal==true) db.Recoverable[(child.Id,child.Revision,child.ContentHash)]=new Recovery.File(child,new MemoryStream([payload]));
        var binding=SyncedEntries.From(removed,target);await store.CommitAsync(pair.PairId,null,binding,null,null,ct);
        var projected=new JournalPosition(1,11);var raw=new JournalPosition(1,30);const string cloud="acquired";
        var cloudRegistered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var tried=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int visits=0;
        int cloudReads=0;int sent=0;
        Task<ChangePage> Cloud()
        {
            bool second=++cloudReads==2;
            if(!second) return Task.FromResult(new ChangePage([],cloud,null){CaughtUp=false});
            cloudRegistered.TrySetResult();
            return duringOriginal==true ? HeldChildAsync() : Task.FromResult(new ChangePage([],cloud,null){CaughtUp=true});
        }
        async Task<ChangePage> HeldChildAsync(){await tried.Task.WaitAsync(ct);return new([new(Side.Dropbox,ChangeKind.Changed,child.Path,null,child.Id,child,false,false)],"acquired2",null){CaughtUp=true};}
        var admitted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);int journalReads=0;
        async Task<ChangePage> Journal(CancellationToken t)
        {
            if(++journalReads==1)
            {
                await cloudRegistered.Task.WaitAsync(t);
                return new([new(Side.Local,ChangeKind.Deleted,removed.Path,null,removed.Id,null,false,true)],null,raw){CaughtUp=duringOriginal!=false,ProjectedThrough=duringOriginal==true?raw:projected};
            }
            await tried.Task.WaitAsync(t);
            return new([],null,raw){CaughtUp=true,ProjectedThrough=raw};
        }
        var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.SettleJournalAsync)?store.SavePositionAsync("1",(JournalPosition)args[0]!, (CancellationToken)args[1]!):m.Name==nameof(ISide.ReadChangesAsync) && args.Length==4?Journal((CancellationToken)args[3]!):m.Name==nameof(ISide.BoundaryAsync)?Task.FromResult(((string?)null,(JournalPosition?)raw)):Observation.Forward(pc,m,args));
        // ChangeAsync reads the exact member's notices once per callback, after AutoSync sampled its proof.
        int callbacks=0;var observed=Observation.Wrap<IStore>((m,args)=>{
            if(m.Name==nameof(IStore.NoticesAtAsync) && Equals(args[1],binding.LocalKey)) Interlocked.Increment(ref callbacks);
            return Observation.Forward(store,m,args);
        });
        var remote=Observation.Wrap<ISide>((m,args)=>{
            if(m.Name==nameof(ISide.ReadChangesAsync) && args.Length==4) return Cloud();
            if(m.Name==nameof(ISide.BoundaryAsync)) return Task.FromResult(((string?)(duringOriginal==true?(Volatile.Read(ref sent)>0?"moved":"acquired2"):cloud),(JournalPosition?)null));
            if(m.Name==nameof(ISide.ReadByIdAsync) && (string?)args[0]==target.Id && Volatile.Read(ref callbacks)==1 && Interlocked.Increment(ref visits)==1){tried.TrySetResult();if(duringOriginal==true) return AfterAdmission((CancellationToken)args[^1]!);}
            if(m.Name==nameof(ISide.DeleteAsync)) return Delete((Entry)args[0]!, (Task<RemovalResult>)Observation.Forward(db,m,args)!);
            return Observation.Forward(db,m,args);
        });
        async Task<(IdentityLocation Location,bool InScope)?> AfterAdmission(CancellationToken t){await admitted.Task.WaitAsync(t);return await db.ReadByIdAsync(target.Id,t);}
        async Task<RemovalResult> Delete(Entry selected,Task<RemovalResult> request)
        {
            var result=await request;
            if(result.Outcome==RemovalOutcome.Removed && selected.Id==target.Id) Interlocked.Increment(ref sent);
            return result.Outcome==RemovalOutcome.Removed ? result with {Reply=new JobReply.Terminal([(selected,null,null)])} : result;
        }
        var run=AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,queue,local,remote,observed,(raw,duringOriginal==true?"acquired2":cloud),()=>{
            if(duringOriginal==true) Check.Require(callbacks==1 && visits==1 && tried.Task.IsCompletedSuccessfully && journalReads==1 && cloudReads==2 && !db.Mutations.Contains(target.Id) && queue.Held(new(removed.Path,target.Path)).Any(c=>c.Id==child.Id),"Proof did not arrive while the original removal callback was held");
            admitted.TrySetResult();
        },ct);
        try
        {
            await run.WaitAsync(ct);
            if(duringOriginal==true)
                Check.Require(Volatile.Read(ref sent)==1 && db.Mutations.Count(id=>id==target.Id)==1 && !db.Items.Values.Any(v=>v.Entry==target) && db.History.Any(h=>h.Entry==target) && db.Items.TryGetValue(child.Path,out var dbChild) && dbChild.Bytes.SequenceEqual(new byte[]{payload}) && pc.Items.TryGetValue(child.Path,out var pcChild) && pcChild.Bytes.SequenceEqual(new byte[]{payload}) && await store.PositionAsync("1",ct)==raw && await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(removed.Path),ct)==null && await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(child.Path),ct) is {} cb && cb.LocalId==pc.Items[child.Path].Entry.Id && cb.DropboxId==db.Items[child.Path].Entry.Id,"Sent folder delete did not put back the held child edit");
            else if(duringOriginal==false)
                Check.Require(db.Mutations.Count(id=>id==target.Id)==1 && !db.Items.Values.Any(v=>v.Entry==target) && await store.PositionAsync("1",ct)==raw && tried.Task.IsCompletedSuccessfully && admitted.Task.IsCompletedSuccessfully && callbacks>=1,"A proof-admitted folder delete did not settle after indexing");
            else
                Check.Require(db.Mutations.Count(id=>id==target.Id)==1 && !db.Items.Values.Any(v=>v.Entry==target) && !db.Items.ContainsKey(child.Path) && db.History.Any(h=>h.Entry==target) && db.History.Any(h=>h.Entry.Id==child.Id && h.Bytes.SequenceEqual(new byte[]{7})) && await store.PositionAsync("1",ct)==raw && await store.FindAsync(pair.PairId,Side.Local,PathNames.Key(removed.Path),ct)==null,"Unproved PC folder delete parked; the journal position is held at the delete record");
        }
        catch(OperationCanceledException e) when(ct.IsCancellationRequested)
        {
            var message=duringOriginal switch {
                true=>Volatile.Read(ref sent)>0?"Sent folder delete did not put back the held child edit":"Folder delete never sent",
                false=>"Proof admitted after indexing did not wake the held removal",
                _=>"Unproved PC folder delete parked; the journal position is held at the delete record"};
            throw new InvalidDataException(message,e);
        }
        finally{budget.Cancel();try{await run.WaitAsync(TimeSpan.FromSeconds(30));}catch(OperationCanceledException) when(ct.IsCancellationRequested){} catch(TimeoutException e){throw new InvalidDataException("Folder-removal check did not stop",e);}}
    });

    public static Task FiniteAttemptAsync() => WithinDeadline(async ct=>
    {
        var local=new TaskCompletionSource(); var cloud=new TaskCompletionSource(); var held=new TaskCompletionSource();
        int attempts=0; var entered=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish=AutoSync.FinishIntakeAsync(Task.WhenAll(local.Task,cloud.Task),()=>Interlocked.Increment(ref attempts),()=>{entered.SetResult(attempts);return held.Task;});
        local.SetResult(); Check.Require(attempts==0 && !entered.Task.IsCompleted,"Attempt reported before both finite reads");
        cloud.SetResult(); int observed=await entered.Task.WaitAsync(ct); bool waiting=!finish.IsCompleted;
        held.SetResult(); await finish.WaitAsync(ct);
        Check.Require(observed==1 && waiting && attempts==1,"Held input postponed the attempt signal until settlement");
    });

    public static Task BlockedFinitePageAsync() => WithinDeadline(async ct=>
    {
        var pair=ItemChecks.Pair(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox); using var store=new InMemoryStateStore();
        var paths=new PathScope(pair,[pair],DriveType.Fixed); var queue=new WorkQueue();
        var observed=ItemChecks.File(Side.Local,"item",1,"file"); var remote=ItemChecks.File(Side.Dropbox,"item",1,"cloud");
        pc.Seed(observed,[1]); db.Seed(remote,[1]); var end=new JournalPosition(1,2);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(observed,remote),null,null,ct);
        var change=new Change(Side.Local,ChangeKind.Changed,"item",null,observed.Id,observed,false,false,1,JournalId:1);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var predecessor=queue.AdmitAsync(pair,new([change],null,null),(_,t)=>release.Task.WaitAsync(t),null,ct);
        pc.Pages.Enqueue(new([change],null,end)); await store.SaveCursorAsync(pair.PairId,"steady",ct);
        var attempted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int count=0;
        var finite=AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,queue,pc,db,store,(end,"steady"),()=>{Interlocked.Increment(ref count);attempted.TrySetResult();},ct);
        try
        {
            await Task.WhenAny(finite,attempted.Task).WaitAsync(ct); if(finite.IsFaulted) await finite;
            Check.Require(count==1 && !finite.IsCompleted && pc.Pages.Count==0 && queue.Held(new("item","item")).Any(),"Finite attempt did not include the prerequisite-blocked page before drain");
        }
        finally {release.TrySetResult();}
        await Task.WhenAll(predecessor,finite).WaitAsync(ct);
        Check.Require(count==1 && pc.Requests[nameof(ISide.SettleJournalAsync)]==1,"Attempt signal repeated or page failed to settle");
    });

    public static async Task ResetBehindHeldPageAsync()
    {
        await ResetBehindHeldPage(false);await ResetBehindHeldPage(true);
    }

    private static async Task ResetBehindHeldPage(bool continuous)
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var ct=timeout.Token;
        var pair=ItemChecks.Pair(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        using var store=new InMemoryStateStore(); await store.SavePairAsync(pair,ct);
        var queue=new WorkQueue(); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        await new PairRunner().CatchUpAsync(pair,(null,null),ItemChecks.Settings,_=>{},paths,queue,pc,db,store,static()=>{},ct);
        var before=ItemChecks.File(Side.Local,"held",1,"local"); var old=ItemChecks.File(Side.Dropbox,"held",1,"remote");
        var edit=ItemChecks.File(Side.Dropbox,"held",2,old.Id); pc.Seed(before,[1]); db.Seed(edit,[2]);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(before,old),null,null,ct); await store.SaveCursorAsync(pair.PairId,"initial",ct);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var change=new Change(Side.Dropbox,ChangeKind.Changed,"held",null,edit.Id,edit,false,false);
        var blocker=queue.AdmitAsync(pair,new([change],null,null),(_,t)=>release.Task.WaitAsync(t),null,ct);
        db.Pages.Enqueue(new([change],"obsolete",null)); db.Pages.Enqueue(new([],"fresh",null){ContinuityLost=true});
        var end=new JournalPosition(3,7); pc.Pages.Enqueue(new([],null,end){ProjectedThrough=end});
        var allowLocal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resetSaved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int count=0;
        var localLive=new TaskCompletionSource<JournalPosition?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var live=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saved=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observed=Observation.Wrap<IStore>((m,args)=>m.Name==nameof(IStore.ResetCursorAsync) ? Reset((string)args[1]!, (string)args[2]!, (CancellationToken)args[3]!) :
            m.Name==nameof(IStore.SaveCursorAsync) && (string?)args[1]=="after" ? SaveAfter((CancellationToken)args[2]!) :
            m.Name==nameof(IStore.CommitAsync) ? Commit(m,args) : Observation.Forward(store,m,args));
        async Task Commit(System.Reflection.MethodInfo m,object?[] args){await (Task)Observation.Forward(store,m,args)!;if(pc.Items["held"].Bytes.SequenceEqual(new byte[]{2})) applied.TrySetResult();} // the old effect's own commit, not a timed window
        async Task SaveAfter(CancellationToken t){await store.SaveCursorAsync(pair.PairId,"after",t);saved.TrySetResult();}
        async Task Reset(string fresh,string reason,CancellationToken t){await store.ResetCursorAsync(pair.PairId,fresh,reason,t);resetSaved.TrySetResult();}
        async Task<ChangePage> Idle(CancellationToken t){await Task.Delay(Timeout.Infinite,t);throw new InvalidOperationException();}
        var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.BoundaryAsync) ? Task.FromResult(((string?)null,(JournalPosition?)end)) : m.Name==nameof(ISide.ReadChangesAsync) ? (args.Length==4 ? FinishLocal((CancellationToken)args[3]!) : LocalLive((JournalPosition?)args[1],(CancellationToken)args[2]!)) : Observation.Forward(pc,m,args));
        var remote=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.BoundaryAsync) ? Task.FromResult(((string?)(live.Task.IsCompleted?"after":"fresh"),(JournalPosition?)null)) : m.Name==nameof(ISide.ReadChangesAsync) && args.Length==3 ? Live((string?)args[0],(CancellationToken)args[2]!) : Observation.Forward(db,m,args));
        Task<ChangePage> LocalLive(JournalPosition? from,CancellationToken t){localLive.TrySetResult(from);return Idle(t);}
        async Task<ChangePage> Live(string? cursor,CancellationToken t)
        {
            if(live.TrySetResult(cursor)) return new([],"after",null);
            return await Idle(t);
        }
        async Task<ChangePage> FinishLocal(CancellationToken t){await allowLocal.Task.WaitAsync(t);return await pc.ReadChangesAsync(null,null,(null,end),t);}
        var intake=AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,queue,local,remote,observed,(end,"end"),()=>{Interlocked.Increment(ref count);signal.TrySetResult();},ct,continuous);
        try
        {
            if(await Task.WhenAny(resetSaved.Task,intake).WaitAsync(ct)==intake) {await intake; throw new InvalidDataException("Feed returned before publishing reset");}
            // A continuous Dropbox reader goes live at its own target, so its live page may already have saved "after".
            Check.Require(count==0 && (await store.ReadRepairAsync(pair.PairId,Side.Dropbox,ct)).Reason!=null && await store.CursorAsync(pair.PairId,ct) is var at && (at=="fresh" || continuous && at=="after") && queue.Held(new("held","held")).Any(c=>c.Observed==edit),"Reset lost its held edit, omitted its debt, or reported an unfinished source as attempted");
            allowLocal.SetResult();
            if(await Task.WhenAny(signal.Task,intake).WaitAsync(ct)==intake) {await intake;throw new InvalidDataException("Finite reset skipped its actual attempt signal");}
            if(continuous)
            {
                var from=await live.Task.WaitAsync(ct); var localFrom=await localLive.Task.WaitAsync(ct);
                Check.Require(from=="fresh",$"Live Dropbox reader did not continue from the reset cursor (read from {from ?? "null"})");
                Check.Require(localFrom==end,$"Live PC reader did not continue from the finite end (read from {localFrom?.ToString() ?? "null"})");
                // A verified reset fences the old publication: the new cursor may save while the old effect is still held.
                await saved.Task.WaitAsync(ct);
                Check.Require(!blocker.IsCompleted && pc.Items["held"].Bytes.SequenceEqual(new byte[]{1}),"The old effect ran before its gate opened");
            }
            Check.Require(count==1 && pc.Pages.Count==0 && !intake.IsCompleted,"Finite reset waited for settlement or abandoned the other source");
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw new InvalidDataException("Held page prevented publication of verified reset and Repair debt");}
        finally {allowLocal.TrySetResult(); release.TrySetResult();}
        try
        {
            await blocker.WaitAsync(ct); // the old effect is joined before the reader is cancelled
            if(continuous)
            {
                try{await applied.Task.WaitAsync(ct);}catch(OperationCanceledException) when(ct.IsCancellationRequested){throw new InvalidDataException("The released old effect did not apply");}
                Check.Require(await store.CursorAsync(pair.PairId,ct)=="after","The released old effect rewound the new cursor");
                timeout.Cancel();
                try{await intake.WaitAsync(TimeSpan.FromSeconds(30));}catch(OperationCanceledException) when(ct.IsCancellationRequested){}
            }
            else await intake.WaitAsync(ct);
        }
        catch(TimeoutException e) {throw new InvalidDataException("Continuous reset reader did not stop",e);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw new InvalidDataException("Admitted change did not settle after reset released its predecessor");}
        Check.Require(pc.Items["held"].Bytes.SequenceEqual(new byte[]{2}) && await store.CursorAsync(pair.PairId,default)==(continuous?"after":"fresh"),"The prior page lost its edit or rewound the reset when it settled");
    }

    // A catch-up source at its target reads live while the other is still finite, and a live reset there keeps reading until the attempt.
    public static Task CatchUpSourceGoesLiveAsync() => WithinDeadline(async ct=>
    {
        var pair=ItemChecks.Pair(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        using var store=new InMemoryStateStore(); await store.SavePairAsync(pair,ct);
        var queue=new WorkQueue(); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        await new PairRunner().CatchUpAsync(pair,(null,null),ItemChecks.Settings,_=>{},paths,queue,pc,db,store,static()=>{},ct);
        var end=new JournalPosition(3,7); pc.Pages.Enqueue(new([],null,end){ProjectedThrough=end}); db.Pages.Enqueue(new([],"end",null));
        var allowLocal=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var resumed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int count=0, liveReads=0;
        async Task<ChangePage> Idle(CancellationToken t){await Task.Delay(Timeout.Infinite,t);throw new InvalidOperationException();}
        async Task<ChangePage> FinishLocal(CancellationToken t){await allowLocal.Task.WaitAsync(t);return await pc.ReadChangesAsync(null,null,(null,end),t);}
        Task<ChangePage> Live(CancellationToken t)=>Interlocked.Increment(ref liveReads) switch {1=>Task.FromResult(new ChangePage([],"reset",null){ContinuityLost=true}),2=>Resumed(t),_=>Idle(t)};
        Task<ChangePage> Resumed(CancellationToken t){resumed.TrySetResult();return Idle(t);}
        var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadChangesAsync) ? (args.Length==4 ? FinishLocal((CancellationToken)args[3]!) : Idle((CancellationToken)args[2]!)) : Observation.Forward(pc,m,args));
        var remote=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadChangesAsync) && args.Length==3 ? Live((CancellationToken)args[2]!) : Observation.Forward(db,m,args));
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var intake=AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,queue,local,remote,store,(end,"end"),()=>{Interlocked.Increment(ref count);attempted.TrySetResult();},stop.Token,continueLive:true);
        try
        {
            if(await Task.WhenAny(resumed.Task,intake).WaitAsync(ct)==intake) {await intake;throw new InvalidDataException("A live reset ended the catch-up before its attempt");}
            Check.Require(count==0 && await store.CursorAsync(pair.PairId,ct)=="reset","Dropbox did not read live while the PC catch-up was still reading, or reported the attempt early");
            allowLocal.SetResult(); await attempted.Task.WaitAsync(ct);
            Check.Require(count==1 && !intake.IsCompleted,"The PC catch-up did not report its attempt or stopped the live readers");
        }
        finally {allowLocal.TrySetResult(); stop.Cancel(); try{await intake.WaitAsync(TimeSpan.FromSeconds(30));}catch(OperationCanceledException){}}
    });

    /// <summary>A lasting fault on one source backs off that source alone. Local: the journal fails during both finite replays. Dropbox: the live feed fails while the PC
    /// is still replaying. While the fault stands the healthy source publishes durably (live: the startup attempt fires too), the wait keeps the native code, and the
    /// outage is one Info notice that offers no Retry. Once the fault clears the source applies its own change and its notice is closed.</summary>
    public static Task SourceFaultBacksOffAloneAsync() => WithinDeadline(async ct=>{ await FaultAloneAsync(Side.Local,ct); await FaultAloneAsync(Side.Dropbox,ct); });
    private static async Task FaultAloneAsync(Side faulted,CancellationToken outer)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(outer); stop.CancelAfter(TimeSpan.FromSeconds(30)); var ct=stop.Token;
        var pair=ItemChecks.Pair(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        using var memory=new InMemoryStateStore(); await memory.SavePairAsync(pair,ct);
        var store=DispatchProxy.Create<IStore,HostChecks.PublicationStore>(); var tap=(HostChecks.PublicationStore)(object)store; tap.Store=memory;
        var paths=new PathScope(pair,[pair],DriveType.Fixed); var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var up=ItemChecks.File(Side.Local,"up",1,"pc-up"); pc.Seed(up,[1]); var down=ItemChecks.File(Side.Dropbox,"down",2,"db-down"); db.Seed(down,[2]);
        var end=new JournalPosition(3,12); bool live=faulted==Side.Dropbox; var healthy=PathNames.Other(faulted);
        pc.Pages.Enqueue(new([new(Side.Local,ChangeKind.Changed,"up",null,up.Id,up,true,false,11,JournalId:3)],null,end){ProjectedThrough=end});
        db.Pages.Enqueue(new([new(Side.Dropbox,ChangeKind.Changed,"down",null,down.Id,down,false,false)],"end",null));
        TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=Signal(); var waited=Signal(); var published=Signal(); var attempted=Signal(); var cursorSaved=Signal(); int waits=0; RunEvent? wait=null;
        tap.CursorSaved=()=>cursorSaved.TrySetResult();
        Exception Fault() => faulted==Side.Local ? new Massdex.SyncShark.Engine.Local.JournalSourceException(Massdex.SyncShark.Engine.Local.NtfsUsnPageStatus.Unavailable,1179,"journal")
            : new ItemFailedException(string.Empty,TextKey.DropboxRefused,new HttpRequestException("server",null,System.Net.HttpStatusCode.InternalServerError)){Disposition=FailureDisposition.Permanent};
        ISide Wrap(FakeSide side) => Observation.Wrap<ISide>((m,args)=>
        {
            if(m.Name==nameof(ISide.SettleJournalAsync)) published.TrySetResult(); // the PC page's durable USN publication
            if(m.Name!=nameof(ISide.ReadChangesAsync)) return Observation.Forward(side,m,args);
            if(side.Side==faulted && !release.Task.IsCompleted) return Task.FromException<ChangePage>(Fault());
            return Read((CancellationToken)args[^1]!);
            async Task<ChangePage> Read(CancellationToken token)
            {
                if(live && side.Side==healthy) await waited.Task.WaitAsync(token); // the PC replay is still running when the Dropbox feed fails
                if(args.Length==3 && side.Pages.Count==0) await Task.Delay(Timeout.Infinite,token); // an idle live read waits for its stop
                return await (Task<ChangePage>)Observation.Forward(side,m,args)!;
            }
        });
        void Observe(RunEvent e) { if(e.Cause==TextKey.WaitSourceRetry && e.Side==faulted && Interlocked.Increment(ref waits)==2) {wait=e;waited.TrySetResult();} } // the second wait follows the first wait's notice
        List<Notice> Outages() => memory.OpenNotices.Where(n=>n is {Path.Length:0,Kind:NoticeKind.Info or NoticeKind.Failure}).ToList();
        var settings=ItemChecks.Settings with {Backoff=new(0.01,2,0,0.025)};
        var read=AutoSync.ReadThroughAsync(pair,settings,Observe,paths,queue,Wrap(pc),Wrap(db),store,(end,live?null:"end"),()=>attempted.TrySetResult(),ct,continueLive:live);
        try
        {
            var held=Task.WhenAll(waited.Task,live ? Task.WhenAll(published.Task,attempted.Task) : cursorSaved.Task);
            if(await Task.WhenAny(held,read).WaitAsync(ct)==read) { await read; throw new InvalidDataException($"The read ended while the {faulted} source was still failing"); }
            Check.Require(!read.IsCompleted && (faulted==Side.Local ? pc.Items.TryGetValue("down",out var copy) && copy.Bytes.SequenceEqual(new byte[]{2}) : db.Items.ContainsKey("up")),
                $"The {healthy} change was not durably published while the {faulted} source was held in its fault");
            Check.Require(faulted!=Side.Local || LogText.Format(wait!.Value).Contains(Text.Get(TextKey.FailureNativeCode,(TextArg.Name,nameof(System.ComponentModel.Win32Exception)),(TextArg.Count,"1179")),StringComparison.Ordinal),
                "The PC source's wait lost the journal's native error code");
            Check.Require(Outages() is [{Kind:NoticeKind.Info} n] && n.Cause==(faulted==Side.Local ? TextKey.JournalRepairRequired : TextKey.DropboxRefused) && !Massdex.SyncShark.Engine.Planner.Resolutions.Choices(n).Contains(ResolutionChoice.Retry),
                $"The {faulted} outage was not one Info notice naming its source without a Retry: {string.Join(",",Outages().Select(o=>$"{o.Kind}/{o.Cause}"))}");
        }
        finally { release.TrySetResult(); }
        if(live) await cursorSaved.Task.WaitAsync(ct); else await read.WaitAsync(ct);
        Check.Require(faulted==Side.Local ? db.Items.ContainsKey("up") : pc.Items.ContainsKey("down"),$"The {faulted} source did not apply its change after its fault cleared");
        Check.Require(Outages().Count==0,$"The {faulted} outage notice stayed open after the source read again");
        if(live) { stop.Cancel(); try { await read; } catch(OperationCanceledException) { } }
    }

    /// <summary>A stop while the PC source waits out its armed retry and a Dropbox change's PC copy is in flight ends the read promptly, with nothing written.</summary>
    public static Task StopDuringSourceFaultAsync() => WithinDeadline(async outer=>
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(outer);
        var pair=ItemChecks.Pair(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        using var store=new InMemoryStateStore(); await store.SavePairAsync(pair,stop.Token);
        var paths=new PathScope(pair,[pair],DriveType.Fixed); var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var down=ItemChecks.File(Side.Dropbox,"down",2,"db-down"); db.Seed(down,[2]);
        db.Pages.Enqueue(new([new(Side.Dropbox,ChangeKind.Changed,"down",null,down.Id,down,false,false)],"end",null));
        var staging=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var waiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ISide journal=Observation.Wrap<ISide>((m,args)=> m.Name==nameof(ISide.ReadChangesAsync)
            ? Task.FromException<ChangePage>(new Massdex.SyncShark.Engine.Local.JournalSourceException(Massdex.SyncShark.Engine.Local.NtfsUsnPageStatus.Unavailable,1179,"journal"))
            : m.Name==nameof(ISide.StageAsync) ? Hold((CancellationToken)args[^1]!) : Observation.Forward(pc,m,args));
        async Task<IStaged> Hold(CancellationToken t) { staging.TrySetResult(); await Task.Delay(Timeout.Infinite,t); throw new InvalidOperationException(); }
        var settings=ItemChecks.Settings with {Backoff=new(60,2,0,60)}; // the PC retry stays armed for the whole check
        var read=AutoSync.ReadThroughAsync(pair,settings,e=>{ if(e is {Cause:TextKey.WaitSourceRetry,Side:Side.Local}) waiting.TrySetResult(); },paths,queue,journal,db,store,(new(3,12),"end"),static()=>{},stop.Token);
        try { await Task.WhenAll(staging.Task,waiting.Task).WaitAsync(TimeSpan.FromSeconds(20)); }
        catch(TimeoutException e) { stop.Cancel(); throw new InvalidDataException($"The PC fault did not leave its retry armed with the Dropbox copy in flight (read: {read.Status})",e); }
        stop.Cancel();
        try { await read.WaitAsync(TimeSpan.FromSeconds(10)); throw new InvalidDataException("A stopped read completed as if nothing was cancelled"); }
        catch(OperationCanceledException) { }
        catch(TimeoutException e) { throw new InvalidDataException("A stop left the read waiting on its armed source retry or its in-flight copy",e); }
        Check.Require(!pc.Items.ContainsKey("down"),"A stopped copy was published");
    });

    /// <summary>A Dropbox edit of a name the PC renamed away, read before that rename, settles by the move decision; the later rename settles too, both versions end on both sides, and nothing is owed.</summary>
    public static Task MovedNameEditAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore(); var pair=ItemChecks.Pair(); await store.SavePairAsync(pair,ct); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var a=ItemChecks.File(Side.Local,"a",1,"pc"); var b=a with {Path="b"}; var peer=ItemChecks.File(Side.Dropbox,"a",1,"cloud");
        pc.Seed(b,[1]); var edited=ItemChecks.File(Side.Dropbox,"a",2,peer.Id); db.Seed(edited,[2]);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,peer),null,null,ct);
        var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        var refused=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Apply(Side side,ChangePage page) => AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,e=>{ if(e.Cause==TextKey.FailChanged) refused.TrySetResult(); },paths,queue,side,page,pc,db,store,ct);
        var edit=Apply(Side.Dropbox,new([new(Side.Dropbox,ChangeKind.Changed,"a",null,edited.Id,edited,false,false)],"edit",null));
        Check.Require(await Task.WhenAny(edit,refused.Task).WaitAsync(ct)==edit,"The Dropbox edit was refused by-ID and held, so the older PC rename would queue behind it");
        await edit;
        var rename=Apply(Side.Local,new([new(Side.Local,ChangeKind.Renamed,"b","a",b.Id,b,false,false,12,JournalId:3)],null,new(3,13)));
        Check.Require(await Task.WhenAny(rename,refused.Task).WaitAsync(ct)==rename,"The later PC rename was refused after the edit settled");
        await rename;
        bool Has(FakeSide leg,string path,byte value) => leg.Items.TryGetValue(path,out var item) && item.Bytes.SequenceEqual(new[]{value});
        Check.Require(Has(pc,"b",1) && Has(db,"b",1) && Has(pc,"a",2) && Has(db,"a",2),"The move and the edit did not converge to both versions on both sides");
        Check.Require((await store.PairAsync(pair.PairId,ct))?.OwedScopes is not {Count:>0},"One move and one edit owed a scope listing");
    });

    /// <summary>An old Dropbox edit report for a name Dropbox has since moved away is retired by the ordinary input gate even though the PC file moved too: it takes no move decision, copies nothing and raises no moved notice.</summary>
    public static Task StaleEditOfMovedNameAsync() => WithinDeadline(async ct=>
    {
        using var store=new InMemoryStateStore(); var pair=ItemChecks.Pair(); await store.SavePairAsync(pair,ct); var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var a=ItemChecks.File(Side.Local,"a",1,"pc"); var peer=ItemChecks.File(Side.Dropbox,"a",1,"cloud");
        pc.Seed(a with {Path="b"},[1]); db.Seed(peer with {Path="c"},[1]); // both sides moved the file; neither move has been read
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,peer),null,null,ct);
        var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store);
        await AutoSync.ApplyPageAsync(pair,ItemChecks.Settings,_=>{},paths,queue,Side.Dropbox,new([new(Side.Dropbox,ChangeKind.Changed,"a",null,peer.Id,peer,false,false)],"stale",null),pc,db,store,ct).WaitAsync(TimeSpan.FromSeconds(20),ct);
        Check.Require(!db.Items.ContainsKey("b") && !pc.Items.ContainsKey("a") && !pc.Items.ContainsKey("c"),"A stale Dropbox edit report copied a moved file before the real moves were read");
        Check.Require(!store.OpenNotices.Any(n=>n.Kind==NoticeKind.Info),"A stale Dropbox edit report raised a moved notice: "+string.Join(",",store.OpenNotices.Select(n=>n.Cause)));
    });

    internal static Task OwedRepairWakeAsync() => WithinDeadline(async ct=>
    {
        var pair=ItemChecks.Pair(); using var store=new InMemoryStateStore(); await store.SavePairAsync(pair,ct);
        var paths=new PathScope(pair,[pair],DriveType.Fixed); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var queue=await ItemChecks.StartQueueAsync(pair,paths,pc,db,store); int wakes=0;
        Action<JournalPosition?> wake=_=>Interlocked.Increment(ref wakes);
        typeof(WorkQueue).GetProperty("WakeOwedRepair",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(queue,wake);
        async Task Pages(string first,string last)
        {
            var end=new JournalPosition(1,1); pc.Pages.Enqueue(new([],null,end){ProjectedThrough=end});
            db.Pages.Enqueue(new([],first,null)); db.Pages.Enqueue(new([],last,null));
            await AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,queue,pc,db,store,(end,last),static()=>{},ct);
        }
        await store.OweRepairAsync(pair.PairId,Side.Dropbox,"requested",ct); await Pages("a","b");
        Check.Require(wakes==0,"Replay-only debt woke a full Repair");
        await store.OweRepairAsync(pair.PairId,Side.Dropbox,nameof(TextKey.WaitItemRetry),ct); await Pages("c","d");
        Check.Require(wakes==0,"Legacy-only scan debt woke a proof-bearing page");
        var localRev=(await store.ReadRepairAsync(pair.PairId,Side.Local,ct)).Revision;
        var remoteRev=(await store.ReadRepairAsync(pair.PairId,Side.Dropbox,ct)).Revision;
        await store.FinishRepairAsync(pair.PairId,(localRev,remoteRev),"{}",ct);
        await store.OweScopeAsync(pair.PairId,new("s","s"),ct); await Pages("g","h");
        Check.Require(wakes==1,"A scoped Repair debt alone did not wake a proof-bearing page");
        // A newer scope revision must get its own wake (once per newer revision, not once per queue).
        await store.OweScopeAsync(pair.PairId,new("t","t"),ct); await Pages("i","j");
        Check.Require(wakes==2,"A newer scope revision did not get its own wake");
    });

    public static async Task RunAsync()
    {
        await FiniteAttemptAsync(); await SourceRetryAsync(); await SourceFailureWithHeldPageAsync(); await BlockedFinitePageAsync(); await ResetBehindHeldPageAsync();
        await ManualRetryAsync();
    }

    public static async Task SourceFailureWithHeldPageAsync()
    {
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30));var ct=budget.Token;
        var pair=ItemChecks.Pair();using var store=new InMemoryStateStore();await store.SavePairAsync(pair,ct);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var waiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fault=new ChangedUnderneathException(pair.LocalRoot);
        async Task<ChangePage> Fail(CancellationToken token){await waiting.Task.WaitAsync(token);throw fault;}
        var exiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int exited=0;
        async Task Hold(CancellationToken token)
        {
            waiting.TrySetResult();
            try {await Task.Delay(Timeout.Infinite,token);}
            finally {exiting.TrySetResult();await release.Task.WaitAsync(ct);Volatile.Write(ref exited,1);}
        }
        var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadChangesAsync)?Fail((CancellationToken)args[^1]!):Observation.Forward(pc,m,args));
        var observed=Observation.Wrap<IStore>((m,args)=>m.Name==nameof(IStore.SaveCursorAsync)?Hold((CancellationToken)args[^1]!):Observation.Forward(store,m,args));
        db.Pages.Enqueue(new([],"held",null));
        var intake=AutoSync.ReadThroughAsync(pair,ItemChecks.Settings,_=>{},paths,new WorkQueue(),local,db,observed,(new(1,1),"held"),static()=>{},ct);
        try
        {
            if(await Task.WhenAny(exiting.Task,intake).WaitAsync(ct)==intake && !waiting.Task.IsCompleted) await intake;
            // A missing queue implementation never entered the publication and is not a join failure.
            Check.Require(exiting.Task.IsCompleted && !intake.IsCompleted,"Source failure returned before held publication exited");
        }
        finally {release.TrySetResult();}
        try {await intake.WaitAsync(ct);}
        catch(ChangedUnderneathException e) when(ReferenceEquals(e,fault)) {Check.Require(Volatile.Read(ref exited)==1,"Source failure returned before held publication exited");Check.Require(await store.CursorAsync(pair.PairId,ct)==null,"Failed reader published the held cursor");return;}
        catch(OperationCanceledException) {throw new InvalidDataException("Held page blocked or replaced the typed source failure");}
        throw new InvalidDataException("Held page swallowed the typed source failure");
    }

    public static async Task ManualRetryAsync()
    {
        const string root="parent", path="parent/item";
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var ct=timeout.Token;
        var pair=ItemChecks.Pair(); pair=pair with {Roots=new(pair.LocalRoot,pair.DropboxRoot,pair.ConnectionId,new(1,1,null),new("a","r","h","d"))};
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox); using var store=new InMemoryStateStore();
        pc.Root=(pair.Roots!.Local,null,null,DriveType.Fixed); db.Root=(null,pair.Roots.Dropbox,null,null);
        await store.SavePairAsync(pair,ct); await store.FinishRepairAsync(pair.PairId,(0,0),"{}",ct);
        await store.SavePositionAsync("1",new(1,1),ct); await store.SaveCursorAsync(pair.PairId,"before",ct);
        var old=ItemChecks.File(Side.Local,root,0,"pc-parent",true); var peer=ItemChecks.File(Side.Dropbox,root,0,"remote-parent",true);
        db.Seed(peer,[]); await store.CommitAsync(pair.PairId,null,SyncedEntries.From(old,peer),null,null,ct);
        var first=ItemChecks.File(Side.Dropbox,path,1,"child"); var last=ItemChecks.File(Side.Dropbox,path,2,"child"); db.Seed(last,[2]);
        pc.PublishFailures[path]=new ItemFailedException(path,TextKey.FailLocalInUse,null);
        Change Report(Entry v)=>new(Side.Dropbox,ChangeKind.Changed,v.Path,null,v.Id,v,false,false);
        var end=new JournalPosition(1,2);
        pc.Pages.Enqueue(new([new(Side.Local,ChangeKind.Deleted,root,null,old.Id,null,false,true,1,JournalId:1)],null,end){ProjectedThrough=end});
        db.Pages.Enqueue(new([Report(first),new(Side.Dropbox,ChangeKind.Deleted,path,null,null,null,false,true),Report(last)],"held",null));
        db.Pages.Enqueue(new([],"after",null));
        var admitted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refused=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bootJobsDone=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int afterRecovery=0,independent=0; string? lookupStack=null;
        var ownFlow=new AsyncLocal<StrongBox<bool>?>(); var ownLookups=new ConcurrentBag<(StrongBox<bool> ReadById,string Stack)>();
        var memory=Observation.Wrap<IStore>((m,args)=>{
            if(m.Name==nameof(IStore.CloseNoticeAsync) && args[1] is Notice {Kind:NoticeKind.PutBack}) Interlocked.Exchange(ref afterRecovery,1);
            if(m.Name==nameof(IStore.NoticesAtAsync) && (string?)args[1]==PathNames.Key(path) && Volatile.Read(ref afterRecovery)!=0)
            {
                // The page's own reports of this file (applied directly or by the Retry finishing the held page) may self-run concurrently with the put-back Retry and settle against the restored revision.
                if(new StackTrace().GetFrames().Any(f=>f.GetMethod() is {} own && (own.DeclaringType==typeof(ItemSync) && own.Name=="ChangeAsync" || own.DeclaringType?.DeclaringType==typeof(ItemSync) && own.DeclaringType.Name.StartsWith("<ChangeAsync>")))) {var box=new StrongBox<bool>(); ownFlow.Value=box; ownLookups.Add((box,Environment.StackTrace));}
                else {Interlocked.Increment(ref independent);Interlocked.CompareExchange(ref lookupStack,Environment.StackTrace,null);}
            }
            var settledNow=m.Name==nameof(IStore.SaveCursorAsync) && (string?)args[1]=="after";
            if(settledNow) Interlocked.Exchange(ref afterRecovery,0);
            var result=Observation.Forward(store,m,args);
            if(settledNow) settled.TrySetResult();
            if(m.Name==nameof(IStore.SaveNoticeAsync) && args[1] is Notice {Kind:NoticeKind.PutBack,Cause:TextKey.FailLocalInUse}) refused.TrySetResult();
            return result;
        });
        async Task<ChangePage> Idle(CancellationToken token){await Task.Delay(Timeout.Infinite,token);throw new InvalidOperationException();}
        var local=Observation.Wrap<ISide>((m,args)=>m.Name==nameof(ISide.ReadChangesAsync) && args.Length==3 ? Idle((CancellationToken)args[2]!) : m.Name==nameof(ISide.ReadByIdAsync) && (string?)args[0]==old.Id ? MissingAfterAdmission() :
            m.Name==nameof(ISide.BoundaryAsync) ? Task.FromResult(((string?)null,(JournalPosition?)end)) :
            m.Name==nameof(ISide.SettledJournalAsync) ? store.PositionAsync("1",ct) : Observation.Forward(pc,m,args));
        async Task<(IdentityLocation Location,bool InScope)?> MissingAfterAdmission(){await admitted.Task.WaitAsync(ct); return await pc.ReadByIdAsync(old.Id,ct);}
        var cloud=Observation.Wrap<ISide>((m,args)=>{
            if(m.Name==nameof(ISide.BoundaryAsync)) return Task.FromResult(((string?)"after",(JournalPosition?)null));
            if(m.Name==nameof(ISide.ReadChangesAsync) && args.Length==3) return Idle((CancellationToken)args[2]!);
            if(m.Name==nameof(ISide.ReadChangesAsync) && (string?)args[0]=="held") admitted.TrySetResult();
            // Of the page's reports only the id-less tombstone reads the bound file by id after its lookup; that one is not a same-file revision.
            if(m.Name==nameof(ISide.ReadByIdAsync) && ownFlow.Value is {} read) read.Value=true;
            if(m.Name==nameof(ISide.RecoverAsync) && args[1] is Entry e && (e==first || e==last)) return Task.FromResult<Recovery?>(new Recovery.File(e,new MemoryStream(e==first ? new byte[]{1} : new byte[]{2},false)));
            return Observation.Forward(db,m,args);
        });
        var logs=Observation.Wrap<ILogFiles>((m,_)=>m.Name==nameof(ILogFiles.Open)?TextWriter.Null:null);
        var host=new Host((_,_)=>Task.FromResult<IStore?>(memory),(_,_,_,_,_)=>Task.FromResult((local,cloud)),ItemChecks.Settings,logs,TimeProvider.System,_=>Task.FromResult(""),(_,_)=>Task.CompletedTask,trim:(_,_,_)=>{bootJobsDone.TrySetResult();return Task.CompletedTask;});
        try
        {
            await host.StartAsync(ct);
            try {await refused.Task.WaitAsync(ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw new InvalidDataException("Removal failed to retain the child for put-back");}
            try {await bootJobsDone.Task.WaitAsync(ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw new InvalidDataException("Startup boot job visit did not finish before the token install");}
            Check.Require(await store.CursorAsync(pair.PairId,ct)=="before","Failed put-back released the child page");
            var upload=new AcceptedJob(pair.PairId,"files/upload_session/finish_batch/check","token",[new(last.Id,path,null)]);
            db.JobReplies[upload.JobId]=new([new JobReply.Running(),new JobReply.Terminal([(last,null,null)])]);
            await store.SaveJobAsync(upload,ct);
            await host.InstalledAsync(upload,ct); long jobReads=db.Requests[nameof(ISide.ReadJobAsync)];
            Notice? choice=null; await foreach(var n in host.NoticesAsync(pair.PairId,ct)) if(n.Kind==NoticeKind.PutBack && n.Cause==TextKey.FailLocalInUse) choice=n;
            Check.Require(jobReads==1 && choice?.Reviewed!=null,"Held receipt did not wake the installed token or expose the reviewed failure");
            pc.PublishFailures.Remove(path);
            Check.Require(await store.CursorAsync(pair.PairId,ct)=="before" && db.Requests[nameof(ISide.ReadJobAsync)]==jobReads,"Startup settled its cursor or read the token before the reviewed Retry");
            await host.ResolveAsync(pair.PairId,choice!.Id,choice.Reviewed!,ResolutionChoice.Retry,null,ct);
            await settled.Task.WaitAsync(ct);
            Check.Require(db.Requests[nameof(ISide.ReadJobAsync)]==jobReads+1,$"Manual Retry expected one more token read; observed {db.Requests[nameof(ISide.ReadJobAsync)]-jobReads}");
            foreach(var (read,stack) in ownLookups) if(read.Value) {independent++;lookupStack??=stack;}
            Check.Require(independent==0,$"Observed {independent} child notice lookups after closing put-back and before cursor settlement\n{lookupStack}");
            Check.Require(await store.CursorAsync(pair.PairId,ct)=="after" && !store.OpenNotices.Any(n=>n.Kind==NoticeKind.PutBack),"Recovery failed to settle its cursor or notice");
            Check.Require(pc.Items[path].Bytes.SequenceEqual(new byte[]{2}) && db.Items[path].Bytes.SequenceEqual(new byte[]{2}),"Recovery lost the revision after the path-only tombstone");
            Check.Require(store.Records.Values.All(r=>r.LocalId!=old.Id && r.DropboxId!=peer.Id),"The removed parent's binding was not retired");
        }
        catch(OperationCanceledException e) when(ct.IsCancellationRequested) {throw new InvalidDataException("Manual retry did not finish before its deadline",e);}
        finally {admitted.TrySetResult();timeout.Cancel();try {await host.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));} catch(TimeoutException e){throw new InvalidDataException("Manual retry host did not stop",e);}}
    }

    // Observe the synthetic public store/adapter boundaries; the Host creates and owns its real queue and checker.
    public class Observation : DispatchProxy
    {
        private Func<MethodInfo,object?[],object?> call=null!;
        internal static T Wrap<T>(Func<MethodInfo,object?[],object?> invoke) where T:class
        {var obj=Create<T,Observation>(); ((Observation)(object)obj).call=invoke; return obj;}
        internal static object? Forward(object target,MethodInfo m,object?[] args)
        {
            try {return m.Invoke(target,args);}
            catch(TargetInvocationException e) when(e.InnerException!=null) {ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        }
        protected override object? Invoke(MethodInfo? method,object?[]? args)=>call(method!,args??[]);
    }
}
