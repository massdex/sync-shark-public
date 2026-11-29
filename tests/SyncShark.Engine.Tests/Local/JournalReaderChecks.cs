using Massdex.SyncShark.Engine.Local;
using Massdex.SyncShark.Engine.Run;
using Massdex.SyncShark.Engine.Executor;
using Massdex.SyncShark.Engine.Tests.Scenarios;
using Massdex.SyncShark.Engine.Tests.TestDoubles;

namespace Massdex.SyncShark.Engine.Tests.Local;

/// <summary>A paused member retains its own prefix; settling another member must not acknowledge it.</summary>
public static class JournalReaderChecks
{
    public static async Task RunAsync()
    {
        await ReviewCases();
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var journal=new UsnJournal(); var start=journal.Current(dir.FullName);
            var identity=new RootIdentity(dir.FullName,"/a","connection",new(1,1,null),new("a","b","c","d"));
            var a=new PairConfig("a","Pair A",dir.FullName,"/a","connection",[],[],FirstRunPolicy.NewestWins,true,null,identity);
            var b=a with { PairId="b",Name="Pair B" };
            using var store=new InMemoryStateStore();
            await store.SavePositionAsync("1",start,default);
            var reader=new JournalReader(); var scope=new PathScope(a,[a],DriveType.Fixed); var settings=SettingsParser.Load();
            var file=Path.Combine(dir.FullName,"change"); File.WriteAllBytes(file,[1]);
            using var held=File.OpenHandle(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var (fileId,_)=UsnJournalChecks.FileRecord(held);
            var id=unchecked((long)fileId).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var entry=new Entry("change",false,1,DateTimeOffset.UnixEpoch,id,"","",null);
            foreach(var pair in new[]{a,b}) reader.Attach(pair,store,()=>scope,(key,_,_)=>key==fileId ? (file,null) : (null,null),_=>entry);
            await reader.Membership(b,true);
            var end=journal.Current(dir.FullName);
            Check.Require(end.NextUsn>start.NextUsn,"Fixture did not create journal input");
            ulong? firstRelevant=null;
            async Task ReadToEnd(PairConfig pair)
            {
                ChangePage page; bool projected=false;
                do
                {
                    page=await reader.ReadPageAsync(pair,start,end,settings,default);
                    foreach(var c in page.Changes.Where(c=>c.Id==id)) firstRelevant??=c.Usn;
                    projected |= page.Changes.Any(c=>c.Path==entry.Path && c.Id==id && c.LocalContentDirty && c.JournalId==start.JournalId);
                } while(!page.CaughtUp);
                Check.Require(projected,"Active or resumed member missed its ordered content-write record");
                Check.Require(page.Position==end && !page.ContinuityLost,"Finite read did not reach its own boundary");
                await reader.SettleAsync(pair,end,store,default);
            }
            await ReadToEnd(a);
            reader.Attach(b);
            Check.Require(await store.PositionAsync("1",default)==new JournalPosition(start.JournalId,firstRelevant!.Value),"Paused or reattached member lost its unsettled prefix");
            await reader.Membership(b,false); await ReadToEnd(b);
            Check.Require(await store.PositionAsync("1",default)==end,"Common settled prefix did not advance without another read");
        }
        finally { dir.Delete(true); }
    }
    /// <summary>Integration: the real queue retries the original projected deletion and releases the waiting successor.</summary>
    public static async Task RetryReleasesReplacementAsync()
    {
        var pair=ItemChecks.Pair(); var root=pair.LocalRoot;
        pair=pair with {Roots=new(root,pair.DropboxRoot,pair.ConnectionId,new(1,11,null),new("a","b","c","d"))};
        var paths=new PathScope(pair,[pair],DriveType.Fixed); using var store=new InMemoryStateStore();
        await store.SavePairAsync(pair,default);
        var local=new FakeSide(Side.Local); var cloud=new FakeSide(Side.Dropbox);
        var queue=await ItemChecks.StartQueueAsync(pair,paths,local,cloud,store);
        var old=ItemChecks.File(Side.Local,"item",1,"12"); var peer=ItemChecks.File(Side.Dropbox,"item",1,"peer");
        var successor=ItemChecks.File(Side.Local,"item",2,"13"); local.Seed(successor,[2]); local.Seed(old with {Path="elsewhere"},[1]); cloud.Seed(peer,[1]);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(old,peer),null,null,default);
        var src=new Source {Page=(_,_,_)=>Task.FromResult(new NtfsUsnPage(NtfsUsnPageStatus.Complete,20,null,
            [new(12,11,11,0x200,FileAttributes.Normal,"item"),new(13,11,12,0x100,FileAttributes.Normal,"item")]))};
        var reader=new JournalReader(src); reader.Attach(pair,store,()=>paths,(id,_,_)=>id==12?throw new IOException():(Path.Join(root,"item"),null),_=>successor);
        var page=await reader.ReadPageAsync(pair,new(1,10),new(1,20),ItemChecks.Settings,default);
        using var stop=new CancellationTokenSource(); var parked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished=new List<ulong>(); int refusals=0;
        var admission=queue.AdmitAsync(pair,page,async (change,ct)=>
        {
            await ItemSync.ApplyAsync(pair,ItemChecks.Settings,_=>{},paths,change,local,cloud,store,ItemChecks.Population(pair,paths,local,cloud,store),ItemChecks.Hop(pair,paths,queue,local,cloud,store),ct,queue.Held,(_,reproducible)=>
            { if(!reproducible) { if(change.Usn==11 && Interlocked.Increment(ref refusals)==2) parked.TrySetResult(); throw new WorkQueue.Unsettled(); } });
            lock(finished) finished.Add(change.Usn!.Value);
        },(position,ct)=>reader.SettleAsync(pair,position,store,ct),stop.Token);
        try
        {
            if(await Task.WhenAny(parked.Task,admission)==admission) await admission;
            Check.Require(parked.Task.IsCompletedSuccessfully && !admission.IsCompleted && cloud.Items["item"].Entry==peer,"A present original was not held ahead of the replacement");
            local.Items.Remove("elsewhere");
            var retried=await queue.RetryHeldAsync(new Scope("item","item"),stop.Token);
            const string release="Retry did not release the original deletion before applying the replacement";
            lock(finished) Check.Require(retried && finished.Contains(11UL),release);
            await admission;
            lock(finished) Check.Require(finished.SequenceEqual(new ulong[]{11,12}),release);
            Check.Require(local.Items["item"].Entry.Id==successor.Id && cloud.Items["item"].Bytes.SequenceEqual(new byte[]{2}) && store.Records.Values.Single().LocalId==successor.Id,release);
        }
        finally {stop.Cancel(); try {await admission;} catch(OperationCanceledException) when(stop.IsCancellationRequested) {}}
    }

    private sealed class Source : UsnJournal
    {
        public JournalPosition Tail=new(1,100);
        public Func<JournalPosition,JournalPosition?,CancellationToken,Task<NtfsUsnPage>> Page=null!;
        public override (ulong First,JournalPosition Tail) Retained(string root)=>(0,Tail);
        public override Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)=>Page(from,end,ct);
    }
    public class ResetPause : System.Reflection.DispatchProxy
    {
        public IStore Store=null!; public Func<Task> Pause=null!; public bool CrashAfterCommit;
        protected override object? Invoke(System.Reflection.MethodInfo? method,object?[]? args)
        {
            if(method!.Name!=nameof(IStore.ResetJournalAsync)) return method.Invoke(Store,args);
            return Reset(); async Task Reset(){await Pause(); await (Task)method.Invoke(Store,args)!; if(CrashAfterCommit) throw new IOException("interrupted after commit");}
        }
    }
    private static async Task ReviewCases()
    {
        var failures=new List<string>();
        foreach(var test in new[]{"rename","rename-file","rename-keep","unreadable","failure-detail","outside-file","outside-unresolved","outside-folder","outside-folder-hop","outside-folder-scoped","outside-inner-move","settled-hops","reset-wrap","reset-id","root","skip","remove","skew","live-skew","early-write","child-hop","redacted-hop","locate-fails","entry-fails","join-reset","leave-reset","mismatch-fence","old-dead","old-late","backlog16","backlog32","name-race","after-observation","alias-old","alias-new","alias-unbound","armed-child","link-race","link-unlink","cold-high","stale-valid","member-bound","paused-alias-write","paused-alias-write-excluded","paused-ancestor-case","armed-missing","armed-substitute","reset-crash","settlement-surface","armed-delete","lookup-hold","entry-hold","failed-order","child-lookup-failed","child-exact-absent","child-exact-substitute","stage-lookup-failure","stage-entry-failure","armed-stage-entry-failure","retired-stage-create","retired-stage-delete"})
        {
            try { await RunCase(test); }
            catch(Exception error) { failures.Add(test+": "+error.GetType().Name+" "+error.Message); }
        }
        Check.Require(failures.Count==0,string.Join("; ",failures));
    }
    private static async Task RunCase(string test)
    {
        using var store=new InMemoryStateStore(); var src=new Source(); var reader=new JournalReader(src);
        var root=Path.Join(Path.GetTempPath(),"Pair A"); var identity=new RootIdentity(root,"/a","test",new(1,11,null),new("a","b","c","d"));
        var a=new PairConfig("a","Pair A",root,"/a","test",[],[],FirstRunPolicy.NewestWins,true,null,identity); var b=a with {PairId="b"};
        if(test=="rename-keep") a=a with {Exclusions=[new(Side.Local,"start",true)]};
        if(test=="paused-alias-write-excluded") b=b with {Exclusions=[new(Side.Local,"excluded",true)]};
        var start=new JournalPosition(1,10); var scope=new PathScope(a,[a],DriveType.Fixed); var settings=SettingsParser.Load();
        UsnRecord R(ulong u,uint flags,string? name,ulong id=12,ulong parent=11,bool folder=false)=>new(id,parent,u,flags,folder?FileAttributes.Directory:FileAttributes.Normal,name);
        var pages=new Dictionary<ulong,UsnRecord[]>(); int reads=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        src.Page=async (p,end,ct)=>{ ++reads; if(test.StartsWith("reset",StringComparison.Ordinal)) {entered.TrySetResult(); await release.Task.WaitAsync(ct); return new(test=="reset-id"?NtfsUsnPageStatus.JournalChanged:NtfsUsnPageStatus.HistoryLost,p.NextUsn,null);}
            return new(NtfsUsnPageStatus.Complete,p.NextUsn+10,null,pages.GetValueOrDefault(p.NextUsn)??[]);};
        await store.SavePositionAsync("1",start,default);
        IStore actual=store;
        var duringReset=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completeReset=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if(test is "join-reset" or "leave-reset" or "reset-crash")
        {
            actual=System.Reflection.DispatchProxy.Create<IStore,ResetPause>();
            var proxy=(ResetPause)(object)actual; proxy.Store=store; proxy.CrashAfterCommit=test=="reset-crash"; proxy.Pause=async ()=>{duringReset.TrySetResult(); await completeReset.Task;};
        }
        bool failRead=false;
        void Attach(PairConfig pair)=>reader.Attach(pair,actual,()=>scope,(id,force,ct)=>
            test=="unreadable" || test=="locate-fails" && failRead && id==12 ? throw new IOException() : id switch {
                12=>(Path.Join(root,"END"),null),13 when test=="child-hop"=>(Path.Join(root,"END","child"),null),14=>(Path.Join(root,"independent"),null),_=>(null,null)},
            p=>test=="entry-fails" && failRead && p=="END" ? throw new IOException() : new(p,false,1,DateTimeOffset.UnixEpoch,p=="independent"?"14":p.EndsWith("child",StringComparison.Ordinal)?"13":"12","","",test=="skip"?nameof(TextKey.SkipOnlineOnly):null));
        foreach(var pair in new[]{a,b}) {await store.SavePairAsync(pair,default); Attach(pair);}
        Task<ChangePage> Fetch(PairConfig pair,ulong n)=>reader.ReadPageAsync(pair,start,new(1,n),settings,default);
        // A journal record owes only scopes, never the whole pair.
        async Task<string[]> Owed() { Check.Require((await store.ReadRepairAsync("a",Side.Local,default)).Revision==0,test+": a journal record owed the whole-pair Repair");
            return [..((await store.PairAsync("a",default))?.OwedScopes ?? []).Select(x=>x.LocalPath+">"+x.DropboxPath)]; }
        if(test is "cold-high" or "stale-valid")
        {
            await store.SavePositionAsync("1",new(1,80),default); src.Tail=new(1,test=="cold-high"?60UL:100UL);
            var result=await Fetch(a,60); var debt=await store.ReadRepairAsync("a",Side.Local,default);
            Check.Require(test=="cold-high" ? result.ContinuityLost && !result.CaughtUp && debt.Revision==1 && await store.PositionAsync("1",default)==src.Tail : result.CaughtUp && result.Position==new JournalPosition(1,80) && debt.Revision==0,"cold retained range or valid obsolete capture misclassified");return;
        }
        if(test is "paused-alias-write" or "paused-alias-write-excluded")
        {
            var historicalName=b.Exclusions.SingleOrDefault()?.Path;
            var pausedScope=new PathScope(b,[b],DriveType.Fixed);
            var names=new[]{"A","X"};
            foreach(var name in names) await store.CommitAsync(b.PairId,null,new(PathNames.Key(name),name,name,name,false,"12",0,0,"d",""),null,null,default);
            bool resolved=false;
            reader.Attach(b,actual,()=>pausedScope,(id,_,_)=>id==12 && resolved ? (Path.Join(root,"A"),names.Select(name=>Path.Join(root,name)).ToArray()) : (null,null),
                path=>new(path,false,1,DateTimeOffset.UnixEpoch,"12","","",null));
            pages[10]=[R(11,1,historicalName),R(12,1,"later",14)]; pages[11]=pages[10];
            await reader.Membership(b,true);
            var active=await Fetch(a,20); await reader.SettleAsync(a,active.Position!,store,default);
            var held=new JournalPosition(1,11);
            Check.Require(await reader.SettledJournalAsync(a,default)==active.Position && await reader.SettledJournalAsync(b,default)==held && await store.PositionAsync("1",default)==held,"another member acknowledged a paused unresolved alias write");
            resolved=true; await reader.Membership(b,false);
            var replay=await Fetch(b,20);
            Check.Require(replay.Changes.Where(c=>c is {Id:"12",Usn:11,LocalContentDirty:true}).Select(c=>c.Path).ToHashSet().SetEquals(names),"resumed member missed the original content write");
            await reader.SettleAsync(b,replay.Position!,store,default);
            Check.Require(await store.PositionAsync("1",default)==active.Position,"acknowledged replay did not release the volume cursor");return;
        }
        if(test=="paused-ancestor-case")
        {
            // Two saved links under an unbound parent: the unnamed OLD half is not a probe stop; the NEW is a relevant change at 12.
            foreach(var name in new[]{"Dir/a","Dir/b"}) await store.CommitAsync(b.PairId,null,new(PathNames.Key(name),name,name,name,false,"12",0,0,"d",""),null,null,default);
            reader.Attach(b,actual,()=>scope,(id,_,_)=>id==12 ? (Path.Join(root,"dir","renamed"),new[]{Path.Join(root,"dir","a"),Path.Join(root,"dir","b")}) : (null,null),
                path=>path is "dir/a" or "dir/b" ? new(path,false,1,DateTimeOffset.UnixEpoch,"12","","",null) : null);
            pages[10]=[R(11,0x1000,null,12,98),R(12,0x2000,null,12,98)];
            await reader.Membership(b,true);
            var page=await Fetch(a,20);
            await reader.SettleAsync(a,page.Position!,store,default);
            var stop=new JournalPosition(1,12);
            Check.Require(await reader.SettledJournalAsync(b,default)==stop && await store.PositionAsync("1",default)==stop,"a paused member's ancestor-case probe did not stop at its first relevant NEW");
            return;
        }
        if(test=="member-bound")
        {
            var page=await Fetch(a,20); await reader.SettleAsync(a,page.Position!,store,default);
            Check.Require(await reader.SettledJournalAsync(a,default)==page.Position && await reader.SettledJournalAsync(b,default)==start && await store.PositionAsync("1",default)==start,"member settlement is not volume minimum or offered position");return;
        }
        if(test.StartsWith("outside",StringComparison.Ordinal))
        {
            // An unnamed, unbound record whose item now has its only name outside the pair (recycled) settles. A record the page
            // cannot classify owes a scoped Repair of its own ends and settles too: an unbound folder that left bound f (or f/g
            // for f/y) owes f, the one folder holding both ends; one known only as "under the root" owes the root scope.
            await reader.Membership(b,false,true);
            var gone=Path.Join(Path.GetTempPath(),"elsewhere","item");
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id!=91 ? (Path.Join(root,"independent"),null) : test=="outside-unresolved" ? throw new IOException() : test=="outside-inner-move" ? (Path.Join(root,"f","y"),null) : (gone,null),
                path=>new(path,false,1,DateTimeOffset.UnixEpoch,"14","","",null));
            if(test is "outside-folder-scoped" or "outside-inner-move") await store.CommitAsync("a",null,new(PathNames.Key("f"),"f","f","/f",true,"50",0,0,"d",""),null,null,default);
            if(test=="outside-inner-move") await store.CommitAsync("a",null,new(PathNames.Key("f/g"),"f/g","f/g","/f/g",true,"51",0,0,"d",""),null,null,default);
            pages[10]=test=="outside-inner-move" ? [R(12,0x1000,null,91,51,true),R(13,0x2000,null,91,60,true),R(14,1,"independent",14)]
                : test=="outside-folder-scoped" ? [R(11,0x100,null,91,50,true),R(12,0x1000,null,91,50,true),R(13,0x2000,null,91,77,true),R(14,1,"independent",14)]
                : test=="outside-folder-hop" ? [R(11,0x100,null,91,folder:true),R(12,0x1000,null,91,folder:true),R(13,0x2000,null,91,77,true),R(14,1,"independent",14)]
                : [R(11,0x100,null,91,folder:test=="outside-folder"),R(14,1,"independent",14)];
            var page=await Fetch(a,20); await reader.SettleAsync(a,page.Position!,store,default);
            var owed=await Owed(); var saved=await store.PositionAsync("1",default);
            // A hop whose item is still in the pair hands its current name to intake (its by-ID move); one now outside offers nothing.
            Check.Require(page.Changes.Any(c=>c is {Path:"independent",Usn:14}) && page.Changes.Count==(test=="outside-inner-move" ? 2 : 1) &&
                (test!="outside-inner-move" || page.Changes.Any(c=>c is {Kind:ChangeKind.Changed,Path:"f/y",Id:"91"})),test+": the ordinary change was lost, or the hop's current name was not offered");
            Check.Require(page.ProjectedThrough==page.Position && saved==page.Position,test+": a record pinned the position");
            string[] expected=test switch { "outside-folder-scoped" or "outside-inner-move"=>["f>/f"], "outside-folder-hop" or "outside-unresolved"=>[">"], _=>[] };
            Check.Require(owed.SequenceEqual(expected) && page.Uncertain.Count==expected.Length,test+": owed "+string.Join(",",owed)+", uncertain "+page.Uncertain.Count);
            return;
        }
        if(test=="unreadable")
        {
            await reader.Membership(b,false,true);
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id==91 ? throw new IOException() : (Path.Join(root,"independent"),null),
                path=>new(path,false,1,DateTimeOffset.UnixEpoch,"14","","",null));
            pages[10]=[R(11,0x100,null,91),R(12,1,"independent",14)];
            var ordinary=await Fetch(a,20); Check.Require(ordinary.Changes is [{Path:"independent",Usn:12}] && !ordinary.ContinuityLost,"mixed page dropped independent work");
            // The record reaches the run log once, naming its USN, file id and branch, and owes the scope of the only place it is known by.
            var branch="LocateFailedAsync IOException 0x"+new IOException().HResult.ToString("X8",System.Globalization.CultureInfo.InvariantCulture);
            Check.Require(ordinary.Uncertain is [{Kind:RunEventKind.Wait,Side:Side.Local} record] && record.Detail==Text.Get(TextKey.JournalUncertainRecord,(TextArg.Value,"11"),(TextArg.Id,"91"),(TextArg.Reason,branch)),"page did not write one run-log record naming its record and branch: "+string.Join(" | ",ordinary.Uncertain.Select(e=>e.Detail)));
            Check.Require(ordinary.ProjectedThrough==ordinary.Position && ordinary.CaughtUp,"an unreadable record still held projection");
            await reader.SettleAsync(a,ordinary.Position!,store,default);
            Check.Require(await store.PositionAsync("1",default)==ordinary.Position && (await Owed()).SequenceEqual([">"]),"an unreadable record under the root did not owe its scope, or pinned the position");
            var next=await reader.ReadPageAsync(a,null,new(1,20),settings,default);
            Check.Require(!next.ContinuityLost,"a scoped record still woke the whole-pair Repair");return;
        }
        if(test=="failure-detail")
        {
            // By-id lookup failures carry the native operation, exact code and kind on the same Wait row, once each.
            // The fake Locate exercises attachment and formatting only, not a real P/Invoke producer.
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id switch
                {
                    91=>throw LocalErrors.Trace(new System.ComponentModel.Win32Exception(5),"OpenFileById"),
                    92=>throw LocalErrors.Trace(new IOException(),"GetFinalPathNameByHandle",87),
                    _=>(null,null)
                },
                path=>new(path,false,1,DateTimeOffset.UnixEpoch,"14","","",null));
            pages[10]=[R(11,0x100,null,91),R(12,0x100,null,92,folder:true)];
            var page=await Fetch(a,20);
            var fileRow="LocateFailedAsync Win32Exception 0x"+new System.ComponentModel.Win32Exception(5).HResult.ToString("X8",System.Globalization.CultureInfo.InvariantCulture)+" op=OpenFileById native=5 kind=file";
            var folderRow="LocateFailedAsync IOException 0x"+new IOException().HResult.ToString("X8",System.Globalization.CultureInfo.InvariantCulture)+" op=GetFinalPathNameByHandle native=87 kind=folder";
            Check.Require(page.Uncertain is [{Kind:RunEventKind.Wait,Side:Side.Local} a1,{Kind:RunEventKind.Wait,Side:Side.Local} a2] && a1.Detail==Text.Get(TextKey.JournalUncertainRecord,(TextArg.Value,"11"),(TextArg.Id,"91"),(TextArg.Reason,fileRow)) && a2.Detail==Text.Get(TextKey.JournalUncertainRecord,(TextArg.Value,"12"),(TextArg.Id,"92"),(TextArg.Reason,folderRow)),"by-id failure rows lost their exact native operation, code, HRESULT or kind, or were duplicated: "+string.Join(" | ",page.Uncertain.Select(e=>e.Detail)));
            return;
        }
        if(test is "stage-lookup-failure" or "stage-entry-failure" or "armed-stage-entry-failure" or "retired-stage-create" or "retired-stage-delete")
        {
            var stage=Path.GetFileName(StageNames.For(Path.Join(root,"target")));
            var retired=test.StartsWith("retired-stage-",StringComparison.Ordinal);
            var armed=retired || test=="armed-stage-entry-failure";
            var current=armed ? Path.Join("folder",Path.GetFileName(StageNames.For(Path.Join(root,"target")))) : stage;
            if(armed)
            {
                var folder=new Entry("folder",true,0,DateTimeOffset.UnixEpoch,"98","","",null);
                await store.CommitAsync(a.PairId,null,new("folder","folder","folder","folder",true,"98",0,0,"parent",""),null,null,default);
                await store.ArmAsync(a.PairId,new(new RemovalProof(folder,"1",null),null),null,default);
            }
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id==12 && test=="stage-lookup-failure" ? throw new IOException() : id==12 && retired ? (null,null) : (Path.Join(root,id==12 ? current : "ordinary"),null),
                path=>StageNames.IsStage(PathNames.Name(path)) ? throw new IOException() : new(path,false,1,DateTimeOffset.UnixEpoch,"14","","",null));
            pages[10]=[R(11,test=="retired-stage-delete"?0x200U:0x100U,stage,12,armed?98UL:11UL),R(12,0x100,"ordinary",14)];
            var page=await Fetch(a,20); await reader.SettleAsync(a,page.Position!,store,default);
            Check.Require(page.Changes is [{Path:"ordinary",Id:"14",Usn:12}] && store.OpenNotices.Count==0 &&
                (await store.ReadRepairAsync(a.PairId,Side.Local,default)).Revision==0 && await reader.SettledJournalAsync(a,default)==new JournalPosition(1,20),
                "failed internal stage entered ordinary work, created a notice or held settlement");return;
        }
        if(test.StartsWith("child-",StringComparison.Ordinal) && test!="child-hop")
        {
            var folder=new Entry("folder",true,0,DateTimeOffset.UnixEpoch,"98","","",null);
            await store.ArmAsync(a.PairId,new(new RemovalProof(folder,"1",null),null),null,default);
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id==99 ? test=="child-lookup-failed" ? throw new IOException() : (Path.Join(root,"folder","child"),null) : (null,null),
                path=>test=="child-exact-absent"?null:new(path,false,1,DateTimeOffset.UnixEpoch,"replacement","","",null));
            pages[10]=[R(11,0x200,null,99,98)];var page=await Fetch(a,20);
            Check.Require(page.Changes is [{Kind:ChangeKind.Deleted,Id:"99",Usn:11,Path:null,AffectedPath:"folder",HistoricalParentId:"98",IdentityDeleted:false}],"armed tombstone lost or full identity absence inferred from inconclusive lookup");
            await reader.SettleAsync(a,page.Position!,store,default);
            // The incomplete armed report stays in the queue for the removal; its record owes the victim folder's scope and settles.
            Check.Require(await reader.SettledJournalAsync(a,default)==page.Position && (await Owed()) is [var victim] && victim.StartsWith("folder>",StringComparison.Ordinal),"an incomplete armed record did not owe its victim folder, or pinned the journal");return;
        }
        if(test=="failed-order")
        {
            await store.CommitAsync("a",null,new(PathNames.Key("folder"),"folder","folder","folder",true,"12",0,0,"d",""),null,null,default);
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id==12?throw new IOException():(Path.Join(root,id==13?"folder":"other"),null),
                path=>new(path,path=="folder",0,DateTimeOffset.UnixEpoch,path=="folder"?"13":"14","","",null));
            pages[10]=[R(11,0x200,"folder",folder:true),R(12,0x100,"folder",13,folder:true),R(13,1,"other",14)];
            var changes=(await Fetch(a,20)).Changes;
            Check.Require(changes is [{Path:"folder",Id:"12",Usn:11,Kind:ChangeKind.Deleted,IdentityDeleted:false,Observed:null,HistoricalParentId:"11",HistoricalName:"folder"},{Path:"folder",Id:"13",Usn:12,Kind:ChangeKind.Changed},{Path:"other",Id:"14",Usn:13}],"missing earlier failed footprint ahead of same-name reuse");
            await reader.SettleAsync(a,new(1,20),store,default);
            Check.Require(await reader.SettledJournalAsync(a,default)==new JournalPosition(1,20) && store.OpenNotices.Count(n=>n.Path=="folder")==1 && (await Owed()).SequenceEqual(["folder>folder"]),"ordered failure did not owe its folder, pinned the journal or duplicated its notice");return;
        }
        if(test=="armed-delete")
        {
            var folder=new Entry("folder",true,0,DateTimeOffset.UnixEpoch,"98","","",null);
            await store.ArmAsync(a.PairId,new(new RemovalProof(folder,"1",null),null),null,default);
            pages[10]=[R(11,1,null,99,98),R(12,0x200,null,99,98)];var p=await Fetch(a,20);
            Check.Require(p.Changes is [{Kind:ChangeKind.Changed,Path:null,AffectedPath:"folder",IdentityDeleted:false},{Kind:ChangeKind.Deleted,Path:null,AffectedPath:"folder",HistoricalParentId:"98",Id:"99",Usn:12,IdentityDeleted:true}],"redacted child tombstone lost positive deletion evidence");return;
        }
        if(test is "lookup-hold" or "entry-hold")
        {
            await reader.Membership(b,false,true); bool unwritable=true;
            await store.CommitAsync("a",null,new(PathNames.Key("folder"),"folder","folder","folder",true,"12",0,0,"d",""),null,null,default);
            reader.Attach(a,actual,()=>scope,(id,_,_)=>id==12 ? test=="lookup-hold" ? unwritable ? throw new IOException() : (null,null) : (Path.Join(root,"folder"),null) : (Path.Join(root,"other"),null),
                path=>path=="folder"&&unwritable ? throw LocalErrors.Trace(new IOException(),"GetFinalPathNameByHandle",87) : new(path,path=="folder",0,DateTimeOffset.UnixEpoch,path=="folder"?"12":"14","","",null));
            uint reason=test=="lookup-hold"?0x200U:1U;
            pages[10]=[R(11,reason,"folder",folder:true),R(12,1,"other",14)];var first=await Fetch(a,20);
            Check.Require(first.Changes.Any(c=>c.Id=="14") && store.OpenNotices.Count(n=>n.Kind==NoticeKind.Failure && n.Path=="folder")==1,"failure lost its typed notice or blocked independent work");
            if(test=="entry-hold")
            {
                // A tagged Entry-origin error still prints the pre-change row: the by-id gate, not the tag, decides enrichment.
                var entryRow="RetainFailure IOException 0x"+new IOException().HResult.ToString("X8",System.Globalization.CultureInfo.InvariantCulture);
                Check.Require(first.Uncertain is [{Kind:RunEventKind.Wait,Side:Side.Local} entry] && entry.Detail==Text.Get(TextKey.JournalUncertainRecord,(TextArg.Value,"11"),(TextArg.Id,"12"),(TextArg.Reason,entryRow)),"an ordinary Entry-failure row changed shape (A3 broken): "+string.Join(" | ",first.Uncertain.Select(e=>e.Detail)));
            }
            await reader.SettleAsync(a,first.Position!,store,default);
            Check.Require(await store.PositionAsync("1",default)==first.Position && (await Owed()).SequenceEqual(["folder>folder"]),"a metadata failure did not owe its path's scope, or pinned the journal");
            Check.Require(!(await reader.ReadPageAsync(a,null,new(1,20),settings,default)).ContinuityLost,"a scoped record still woke the whole-pair Repair");return;
        }
        if(test=="settlement-surface")
        {
            Check.Require(typeof(JournalReader).GetConstructors().All(c=>c.GetParameters().All(p=>p.ParameterType!=typeof(Action<int>))),"shipping settlement exposes a visit callback");return;
        }
        if(test is "armed-missing" or "armed-substitute")
        {
            var folder=new Entry("folder",true,0,DateTimeOffset.UnixEpoch,"98","","",null); var oldPath="folder/A";
            await store.ArmAsync(a.PairId,new(new RemovalProof(folder,"1",null),null),null,default);
            await store.CommitAsync(a.PairId,null,new(PathNames.Key("folder"),"folder","folder","folder",true,"98",0,0,"parent",""),null,null,default);
            await store.CommitAsync(a.PairId,null,new(PathNames.Key(oldPath),oldPath,oldPath,oldPath,false,"12",0,0,"child",""),null,null,default);
            reader.Attach(a,actual,()=>scope,(_,_,_)=>(Path.Join(root,"folder","A"),null),p=>test=="armed-missing"?null:new(p,false,1,DateTimeOffset.UnixEpoch,"other","","",null));
            pages[10]=[R(11,1,"A",12,98)]; var page=await Fetch(a,20);
            Check.Require(page.Changes is [{Path:null,AffectedPath:"folder",Id:"12",HistoricalParentId:"98",HistoricalName:"A",IdentityDeleted:false,Kind:ChangeKind.Changed}],"armed footprint re-emitted absent name as ordinary work");
            await reader.SettleAsync(a,page.Position!,store,default);Check.Require((await reader.SettledJournalAsync(a,default))?.NextUsn==11,"armed footprint released withheld binding");return;
        }
        if(test=="armed-child")
        {
            var folder=new Entry("folder",true,0,DateTimeOffset.UnixEpoch,"98","","",null);
            await store.ArmAsync(a.PairId,new(new RemovalProof(folder,"1",null),null),null,default);
            pages[10]=[R(11,1,null,99,98),R(12,1,null,100,97)]; var result=await Fetch(a,20);
            Check.Require(result.Changes.Single() is {Path:null,Id:"99",AffectedPath:"folder",HistoricalParentId:"98"},"pathless report did not carry the exact armed parent footprint");return;
        }
        if(test=="link-unlink")
        {
            // One name of a two-name synced file is unlinked (redacted record); the other name and the file live on.
            foreach(var path in new[]{"A","X"}) await store.CommitAsync("a",null,new(PathNames.Key(path),path,path,path,false,"12",0,0,"d",""),null,null,default);
            await reader.Membership(b,false,true);
            reader.Attach(a,actual,()=>scope,(_,_,_)=>(Path.Join(root,"X"),new[]{Path.Join(root,"X")}),path=>path=="A"?null:new(path,false,1,DateTimeOffset.UnixEpoch,"12","","",null));
            pages[10]=[R(11,0x80010000U,null)]; var page=await Fetch(a,20);
            Check.Require(page.Changes.Any(x=>x is {Path:"A",Kind:ChangeKind.Deleted,Id:"12",IdentityDeleted:false}) && !page.Changes.Any(x=>x.Path=="X" && x.Kind==ChangeKind.Deleted),"a one-name unlink of a hard-linked file was not that name's delete");return;
        }
        if(test is "alias-old" or "alias-new" or "alias-unbound" or "link-race" or "name-race" or "after-observation")
        {
            bool stale=false; var dirtyOld=test=="alias-old"; var alias=test is "alias-old" or "alias-new" or "alias-unbound";
            foreach(var path in test=="alias-unbound" ? new[]{"A"} : new[]{"A","X"}) await store.CommitAsync("a",null,new(PathNames.Key(path),path,path,path,false,"12",0,0,"d",""),null,null,default);
            await reader.Membership(b,false,true);
            reader.Attach(a,actual,()=>scope,(_,_,_)=>(test is "name-race" or "after-observation")&&!stale?(Path.Join(root,"A"),new[]{Path.Join(root,"A"),Path.Join(root,"X")}):(Path.Join(root,"B"),new[]{Path.Join(root,"B"),Path.Join(root,"X")}),
                path=>test=="name-race"&&path=="A" ? null : new(path,false,1,DateTimeOffset.UnixEpoch,"12","","",null));
            if(!alias)
            {
                pages[10]=[R(11,test=="link-race"?0x10000U:1U,test=="link-race"?"X":"A")];var first=await Fetch(a,20);
                Check.Require(!first.Changes.Any(x=>x.Path=="A" && (x.Kind==ChangeKind.Deleted || x.Observed==null)),"ordinary input authorized work at now-missing A or removed an unrelated alias");
                if(test=="after-observation") Check.Require(first.Changes.Any(x=>x is {Path:"A",Kind:ChangeKind.Changed,Id:"12",IdentityDeleted:false,JournalId:1} && x.Observed?.Id==x.Id && x.HistoricalName=="A"),"source dropped identity at decisive observation handoff");
                stale=true;
            }
            ulong n=alias?10UL:20UL; pages[n]=[R(n+1,0x1000U|(dirtyOld?1U:0U),"A")];pages[n+10]=[R(n+11,0x2000U|(test is "alias-new" or "alias-unbound"?1U:0U),"B")];
            var old=await Fetch(a,n+10);await reader.SettleAsync(a,old.Position!,store,default);var moved=await Fetch(a,n+20);
            Check.Require(moved.Changes.Any(x=>x.Kind==ChangeKind.Renamed && x.OldPath=="A" && x.Path=="B" && (!alias || x.LocalContentDirty)),"move lost dirty lineage or substituted name");
            if(alias) Check.Require(moved.Changes.Count(x=>x.Path=="X" && x.Kind==ChangeKind.Changed && x.Id=="12" && x.LocalContentDirty)==1 && moved.Changes.Count==2,"dirty rename missed or duplicated independent link");
            Check.Require((await store.PositionAsync("1",default))!.NextUsn<=n+1,"unsettled OLD released"); await reader.SettleAsync(a,moved.Position!,store,default);Check.Require(await store.PositionAsync("1",default)==moved.Position,"settled NEW did not release OLD");return;
        }
        if(test=="settled-hops")
        {
            await reader.Membership(b,false,true); pages[10]=[R(11,0x1000,"start")]; pages[20]=[R(21,0x2000,"END")];
            await Fetch(a,20); await reader.SettleAsync(a,new(1,20),store,default);
            var move=await Fetch(a,30); Check.Require(move.Changes.Single().OldPath=="start" && (await store.PositionAsync("1",default))?.NextUsn==11,"reading NEW advanced OLD");
            await reader.Membership(a,true); await reader.Membership(a,false);
            pages[11]=pages[10]; pages[21]=pages[20]; var replay=await Fetch(a,21); await reader.SettleAsync(a,replay.Position!,store,default);
            var resumed=await Fetch(a,31); Check.Require(resumed.Changes.Single().Kind==ChangeKind.Renamed && (await store.PositionAsync("1",default))?.NextUsn==11,"pause/resume released OLD before ack");
            await reader.SettleAsync(a,resumed.Position!,store,default); Check.Require(await store.PositionAsync("1",default)==resumed.Position,"NEW ack did not release OLD");return;
        }
        if(test is "mismatch-fence" or "old-dead" or "old-late" or "early-write" or "child-hop" or "redacted-hop" or "locate-fails" or "entry-fails")
        {
            await store.CommitAsync("a",null,new(PathNames.Key("start"),"start","start","start",true,"12",0,0,"d",""),null,null,default);
            await reader.Membership(b,false,true);
            if(test is "old-dead" or "old-late")
            {
                // An OLD half unpaired at the page end gets a fence: a NEW before it pairs as usual; past it the half is dead, owes its
                // saved name's scope, offers the id's current name with the half's dirty bit (old-dead carries a data write) and releases the journal.
                src.Tail=new(1,30); pages[10]=[R(11,test=="old-dead" ? 0x1001u : 0x1000u,"start")]; if(test=="old-late") pages[20]=[R(21,0x2000,"END")];
                var first=await Fetch(a,20); Check.Require(first.ProjectedThrough==new JournalPosition(1,11),test+": an unpaired OLD did not hold projection");
                await reader.SettleAsync(a,first.Position!,store,default);
                var last=await reader.ReadPageAsync(a,null,null,settings,default); await reader.SettleAsync(a,last.Position!,store,default);
                Check.Require(last.Position==src.Tail && await store.PositionAsync("1",default)==last.Position,test+": an OLD half still pinned the journal after its fence");
                if(test=="old-late") Check.Require(last.Changes.Any(c=>c is {Kind:ChangeKind.Renamed,OldPath:"start",Path:"END",Id:"12"}) && (await Owed()).Length==0 && last.Uncertain.Count==0,"a late NEW before the fence did not pair as a rename, or owed Repair");
                else Check.Require((await Owed()).SequenceEqual(["start>start"]) && last.Changes.Any(c=>c is {Kind:ChangeKind.Changed,Path:"END",Id:"12",LocalContentDirty:true,Usn:11}) && last.Uncertain.Count==1,"a dead OLD half did not owe its saved name's scope or offer the id's current name with its dirty bit");
                return;
            }
            if(test=="mismatch-fence")
            {
                src.Tail=new(1,30); pages[10]=[R(11,0x80000000,"start")];var first=await Fetch(a,20);
                Check.Require(first.ProjectedThrough==new JournalPosition(1,11) && (await Fetch(a,20)).ProjectedThrough==first.ProjectedThrough,"deferred record missing from projected frontier on finite page");
                await reader.SettleAsync(a,first.Position!,store,default);Check.Require((await store.PositionAsync("1",default))?.NextUsn==11,"unresolved close escaped before capture");
                var last=await reader.ReadPageAsync(a,null,null,settings,default);await reader.SettleAsync(a,last.Position!,store,default);
                // The expired fence owes the scoped Repair of the id's saved name and releases its hold.
                Check.Require(last.Position==src.Tail && (await Owed()).SequenceEqual(["start>start"]) && last.Changes.Any(c=>c is {Kind:ChangeKind.Changed,Path:"END",Id:"12"}),"an expired fence did not owe its saved name's scope or offer the id's current name");
                Check.Require(await reader.SettledJournalAsync(a,default)==last.Position && await store.PositionAsync("1",default)==last.Position,"an expired fence still pinned the journal");return;
            }
            if(test=="early-write")
            {
                pages[10]=[R(11,0x80000001,"start")]; var write=await Fetch(a,20);
                Check.Require(write.Changes.All(x=>x.Path!="start" || x.Kind==ChangeKind.Renamed) && !write.Changes.Any(x=>x.Path=="END"),"write before OLD fabricated deletion or premature new-name creation");
                pages[20]=[R(21,0x1000,"start")]; pages[30]=[R(31,0x2000,"START")]; await Fetch(a,30); var renamed=await Fetch(a,40);
                Check.Require(renamed.Changes.Single() is {Kind:ChangeKind.Renamed,OldPath:"start",Path:"START",LocalContentDirty:true},"earlier write not carried into physical rename"); return;
            }
            pages[10]=[R(11,0x1000,"start",folder:true)]; await Fetch(a,20); await reader.SettleAsync(a,new(1,20),store,default);
            var newName=test=="redacted-hop" ? null : test=="child-hop" ? "middle" : "END";
            pages[20]=[R(21,0x2000,newName,folder:true),R(22,1,"independent",14)]; failRead=true; var hop=await Fetch(a,30);
            if(test=="redacted-hop")
            {
                // A root-level folder rename has no bound folder holding both names: each name owes its own scope, never the pair.
                Check.Require(hop.Position==new JournalPosition(1,30) && hop.ProjectedThrough==hop.Position,"a scoped redacted hop still held projection at OLD");
                Check.Require(hop.Changes.Count==2 && hop.Changes.Any(x=>x is {Path:"independent",Usn:22}) && hop.Changes.Any(x=>x is {Kind:ChangeKind.Changed,Path:"END",Id:"12"}) && (await Owed()).OrderBy(x=>x,StringComparer.Ordinal).Select(x=>x.Split('>')[0]).SequenceEqual(["END","start"]),"redacted hop lost independent work, substituted the latest alias, or did not owe both names: "+string.Join(",",await Owed()));
                await reader.SettleAsync(a,hop.Position!,store,default);
                Check.Require(await reader.SettledJournalAsync(a,default)==hop.Position && await store.PositionAsync("1",default)==hop.Position,"a scoped redacted hop pinned the journal");
                Check.Require(!(await reader.ReadPageAsync(a,null,new(1,30),settings,default)).ContinuityLost,"a scoped record still woke the whole-pair Repair");return;
            }
            if(test=="child-hop") {pages[30]=[R(31,1,"child",13,12)];var child=await Fetch(a,40); Check.Require(child.Changes.Any(x=>x.Path=="middle/child")&&!child.Changes.Any(x=>x.Path=="END/child"),"child escaped physical parent across pages"); return;}
            Check.Require(hop.Changes.Any(x=>x.Kind==ChangeKind.Renamed && x.OldPath=="start" && x.Path=="END" && x.Id=="12") && hop.Changes.Any(x=>x.Path=="independent"),"failed metadata lost exact move or stranded unrelated entry");
            Check.Require((await store.PositionAsync("1",default))?.NextUsn==11,"unacknowledged NEW lost OLD prefix"); return;
        }
        if(test is "join-reset" or "leave-reset" or "reset-crash")
        {
            src.Page=(_,_,_)=>Task.FromResult(new NtfsUsnPage(NtfsUsnPageStatus.HistoryLost,10,null));
            await reader.Membership(b,true); var detecting=Fetch(a,80); await duringReset.Task;
            if(test=="leave-reset")
            {
                await store.RemovePairAsync(b.PairId,default); var retiring=reader.Membership(b,false,true); completeReset.SetResult(); await retiring;
                Check.Require((await detecting).ContinuityLost && (await store.ReadRepairAsync("a",Side.Local,default)).Revision==1 && (await store.ReadRepairAsync("b",Side.Local,default)).Revision==0 && await store.PositionAsync("1",default)==src.Tail,"departed member prevented atomic reset");return;
            }
            var joined=a with {PairId="joining"}; await store.SavePairAsync(joined,default); Attach(joined);
            completeReset.SetResult();
            if(test=="reset-crash")
            {
                try {await detecting;throw new InvalidDataException("reset interruption was not exercised");}catch(IOException){}
                // A new reader after a process loss sees only the durable state, not the old reader's pending join list.
                var cursor=await store.PositionAsync("1",default); var debt=await store.ReadRepairAsync(joined.PairId,Side.Local,default);
                Check.Require(cursor==src.Tail && debt.Revision==1,"fresh cursor committed without the joining pair's Repair");return;
            }
            var fresh=await detecting; var joinSignal=await Fetch(joined,80);
            await reader.Membership(b,false); var resumed=await Fetch(b,80);
            foreach(var id in new[]{"a","b","joining"})Check.Require((await store.ReadRepairAsync(id,Side.Local,default)).Revision==1,"reset omitted repair for "+id);
            Check.Require(fresh.ContinuityLost && joinSignal.ContinuityLost && resumed.ContinuityLost && await store.PositionAsync("1",default)==src.Tail,"reset membership and position diverged"); return;
        }
        if(test.StartsWith("backlog",StringComparison.Ordinal))
        {
            int count=test=="backlog16"?16:32;
            await reader.Membership(b,false,true);
            for(int i=0;i<count;i++){ulong n=(ulong)(10+i*10);pages[n]=[R(n+1,0x1000,"a"+i,(ulong)(100+i)),R(n+2,0x2000,"b"+i,(ulong)(100+i))];await Fetch(a,n+10);}
            for(int i=0;i<count;i++)
            {
                var through=new JournalPosition(1,(ulong)(20+i*10));
                await reader.SettleAsync(a,through,store,default);
                Check.Require(await reader.SettledJournalAsync(a,default)==through && await store.PositionAsync("1",default)==through,"backlog did not settle each contiguous prefix");
            }
            return;
        }
        if(test.StartsWith("rename",StringComparison.Ordinal))
        {
            // rename-keep: the kept item's own hops are reported; a child created inside the kept item stays out of sync.
            await store.CommitAsync("a",null,new(PathNames.Key("start"),"start","start","start",test=="rename","12",0,0,"d",""),null,null,default);
            pages[10]=[R(11,0x1000,"start",folder:test=="rename")]; pages[20]=[R(21,0x2000,"START",folder:test=="rename"),R(22,0x100,"child",13,12)];
            pages[30]=[R(31,0x1000,"START",folder:test=="rename"),R(32,0x2000,"END",folder:test=="rename")];
            var first=await Fetch(a,20); await reader.SettleAsync(a,first.Position!,store,default); await reader.Membership(b,false,true);
            var bound=await store.PositionAsync("1",default); var second=await Fetch(a,30); var third=await Fetch(a,40);
            Check.Require(first.Changes.Count==0 && bound!.NextUsn<=11 && second.Changes.Any(x=>x.Kind==ChangeKind.Renamed&&x.OldPath=="start"&&x.Path=="START") && (test=="rename-keep" ? !second.Changes.Any(x=>x.Id=="13") : second.Changes.Any(x=>x.Id=="13" && x.HistoricalParentId=="12" && x.HistoricalName=="child" && (test!="rename" || x.Path=="START/child"))) && third.Changes.Any(x=>x.Kind==ChangeKind.Renamed&&x.OldPath=="START"&&x.Path=="END"),"OLD escaped or NEW used a later hop"); return;
        }
        if(test.StartsWith("reset",StringComparison.Ordinal))
        {
            var one=Fetch(a,80); await entered.Task; var two=Fetch(b,80); src.Tail=new(test=="reset-id"?2UL:1UL,100); release.SetResult();
            var answers=await Task.WhenAll(one,two); var stale=await Fetch(b,80);
            Check.Require(answers.All(x=>x.ContinuityLost && x.Position==src.Tail) && (test!="reset-id" || stale.ContinuityLost) && (await store.ReadRepairAsync("b",Side.Local,default)).Revision==1,"shared reset lost a member or repeated the write");return;
        }
        if(test=="root") {pages[10]=[R(11,0x200,null,11)];try {await Fetch(a,20);}catch(JournalRootChangedException){Check.Require(await store.PositionAsync("1",default)==start,"root event advanced position");return;}throw new InvalidDataException("root signal missing");}
        if(test=="skip") {pages[10]=[R(11,0x100,"END")];var page=await Fetch(a,20);Check.Require(page.Changes.SingleOrDefault()?.Observed?.Skip==nameof(TextKey.SkipOnlineOnly),"eligible skip discarded");return;}
        if(test=="remove") {var page=await Fetch(a,20);await reader.SettleAsync(a,page.Position!,store,default);await reader.Membership(b,false,true);Check.Require(await store.PositionAsync("1",default)==page.Position,"removal left obsolete hold");return;}
        if(test=="live-skew")
        {
            src.Tail=new(1,40); var finite=src.Page; int waits=0;
            src.Page=async (p,end,ct)=>{if(end is null && ++waits==1){entered.SetResult(); await release.Task.WaitAsync(ct);} return await finite(p,end,ct);};
            for(ulong i=20;i<=40;i+=10) await Fetch(a,i);
            var waiting=reader.ReadPageAsync(a,null,null,settings,default); await entered.Task;
            try { var lag=await reader.ReadPageAsync(b,null,null,settings,default); Check.Require(waits==1 && lag.Position?.NextUsn==20,"lag started a second native wait on the volume"); }
            finally {release.SetResult(); await waiting;}
            return;
        }
        for(ulong i=20;i<=70;i+=10) await Fetch(a,i);
        int before=reads; await Fetch(b,20); Check.Require(reads>before,"lag replayed from accumulated raw backlog, not NTFS");
    }
}
