using Massdex.SyncShark.Engine.Executor;
using Massdex.SyncShark.Engine.Tests.Scenarios;
using Massdex.SyncShark.Engine.Tests.TestDoubles;

namespace Massdex.SyncShark.Engine.Tests.Executor;

/// <summary>Retry takes the last held revision; an occupied destination retains the notice and input.</summary>
public static class RetriesChecks
{
    public static async Task RetryCurrentSpellingAsync()
    {
        var pair=ItemChecks.Pair(); var paths=new PathScope(pair,[pair],DriveType.Fixed); using var store=new InMemoryStateStore();
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var old=ItemChecks.File(Side.Local,"Doc.txt",1,"file"); var peer=ItemChecks.File(Side.Dropbox,old.Path,1,"peer");
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(old,peer),null,null,default);
        pc.Seed(ItemChecks.File(Side.Local,"doc.txt",2,old.Id),[2]); db.Seed(peer,[1]);
        await Retry(pair,paths,pc,db,store,old,TextKey.FailLocalInUse,[new(Side.Local,old.Path,old.Id)]);
        Check.Require(store.OpenNotices.Count==0 && db.Items["doc.txt"].Bytes.SequenceEqual(new byte[]{2}),"Case-only rename turned the retry stale");
    }

    public static async Task RetryCarryingFolderAsync()
    {
        var pair=ItemChecks.Pair(); var inner=pair with {PairId="inner",LocalRoot=Path.Combine(pair.LocalRoot,"G/inner"),DropboxRoot=pair.DropboxRoot+"/G/inner",Roots=null};
        var paths=new PathScope(pair,[pair,inner],DriveType.Fixed); using var store=new InMemoryStateStore(); var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var old=ItemChecks.File(Side.Local,"F",0,"left",true); var peer=ItemChecks.File(Side.Dropbox,"F",0,"right",true); var moved=old with {Path="G"};
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(old,peer),null,null,default); pc.Seed(moved,[]); db.Seed(peer,[]);
        NoticeItem[] members=[new(Side.Local,moved.Path,moved.Id),new(Side.Dropbox,peer.Path,peer.Id)]; var reads=new List<(string,string)>();
        await Retry(pair,paths,pc,db,store,moved,TextKey.FailCarriesOtherPair,members,Recording(pc,reads));
        Check.Require(NameFirst(reads,members[0]),"Retry looked up a present member by ID before its reviewed name");
        Check.Require(store.OpenNotices.Count(n=>n.Cause==TextKey.FailCarriesOtherPair && n.Subject.HasSameItems(new(members,Side.Local)))==1,"The refused Retry did not keep the exact reviewed subject");
        Check.Require(db.Items.TryGetValue("F",out var still) && still.Entry==peer && !db.Items.ContainsKey("G") && db.Requests[nameof(ISide.CreateFolderExclusiveAsync)]==0 && db.Requests[nameof(ISide.EnsureFolderAsync)]==0 && store.OpenNotices.Any(n=>n.Cause==TextKey.FailCarriesOtherPair && n.At!=DateTimeOffset.UnixEpoch),"Retry copied a folder carrying another pair");
    }

    private static async Task RetryPathOnlyCloudAsync()
    {
        var pair=ItemChecks.Pair(); var paths=new PathScope(pair,[pair],DriveType.Fixed); using var store=new InMemoryStateStore();
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var left=ItemChecks.File(Side.Local,"pc-parent",0,"pc",true); var right=ItemChecks.File(Side.Dropbox,"cloud-parent",0,"db",true);
        pc.Seed(left,[]); db.Seed(right,[]); await store.CommitAsync(pair.PairId,null,SyncedEntries.From(left,right),null,null,default);
        var file=ItemChecks.File(Side.Dropbox,"cloud-parent/child",1,"child"); db.Seed(file,[1]);
        var failure=await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.ReadDropboxFailed,file.Path,new([],null),DateTimeOffset.UnixEpoch,false),default) ?? throw new InvalidDataException();
        var reads=new List<(string,string)>(); var owner=new Unfinished();
        // A loaded owner with no open job covers nothing; an unloaded one covers every path and never reaches the retry.
        await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,null,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,failure,Recording(pc,reads),db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(pc.Items.TryGetValue("pc-parent/child",out var copied) && copied.Bytes.SequenceEqual(new byte[]{1}) && store.OpenNotices.Count==0 &&
            !reads.Contains((nameof(ISide.ReadOneAsync),file.Path)),"Path-only Dropbox Retry used the notice path as a PC name");
        // The itemless notice's reviewed footprint is the Dropbox path even when the PC spelling maps elsewhere.
        {
            var pair2=ItemChecks.Pair(); var paths2=new PathScope(pair2,[pair2],DriveType.Fixed); using var store2=new InMemoryStateStore();
            var pc2=new FakeSide(Side.Local); var db2=new FakeSide(Side.Dropbox);
            var localParent=ItemChecks.File(Side.Local,"cloud-parent",0,"lp",true); var cloudParent=ItemChecks.File(Side.Dropbox,"elsewhere",0,"ep",true);
            pc2.Seed(localParent,[]); db2.Seed(cloudParent,[]);
            await store2.CommitAsync(pair2.PairId,null,SyncedEntries.From(localParent,cloudParent),null,null,default);
            var reviewed=await store2.SaveNoticeAsync(pair2.PairId,new(0,NoticeKind.Failure,TextKey.ReadDropboxFailed,"cloud-parent/child",new([],null),DateTimeOffset.UnixEpoch,false),default) ?? throw new InvalidDataException();
            var job=new AcceptedJob(pair2.PairId,"files/upload","open",[new(null,"cloud-parent/child",null)]);
            await store2.SaveJobAsync(job,default); db2.JobReplies[job.JobId]=new Queue<JobReply>([new JobReply.Running()]);
            var owner2=new Unfinished();
            await owner2.CheckAsync(pair2,ItemChecks.Settings,_=>{},paths2,null,pc2,db2,store2,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default,reviewed:reviewed);
            Check.Require(db2.Requests[nameof(ISide.ReadJobAsync)]==1 && owner2.CoversOpenJob(new("cloud-parent/child","cloud-parent/child")),"A reviewed itemless Dropbox notice did not cover its open Dropbox job");
        }
    }

    // The ordered member reads one side receives: ReadOneAsync by path, ReadByIdAsync by id.
    private static ISide Recording(FakeSide side,List<(string Method,string Arg)> reads)=>Run.AutoSyncChecks.Observation.Wrap<ISide>((m,args)=>
    {
        if(m.Name is nameof(ISide.ReadOneAsync) or nameof(ISide.ReadByIdAsync)) lock(reads) reads.Add((m.Name,(string)args[0]!));
        return Run.AutoSyncChecks.Observation.Forward(side,m,args);
    });
    // A present member is selected at its exact reviewed name; an ID lookup may only follow that name read.
    private static bool NameFirst(List<(string Method,string Arg)> reads,NoticeItem member)
    {
        lock(reads) return reads.FirstOrDefault(r=>r==(nameof(ISide.ReadOneAsync),member.Path) || r==(nameof(ISide.ReadByIdAsync),member.Id))==(nameof(ISide.ReadOneAsync),member.Path);
    }
    private static async Task Retry(PairConfig pair,PathScope paths,FakeSide pc,FakeSide db,InMemoryStateStore store,Entry subject,TextKey cause,NoticeItem[] items,ISide? local=null)
    {
        await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,cause,subject.Path,new(items,Side.Local),DateTimeOffset.UnixEpoch,false),default);
        var failure=store.OpenNotices.Single(); var owner=new Unfinished();
        await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,null,local??pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,failure,local??pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
    }

    /// <summary>An unchecked owner is never evidence that a manual Retry can resend a cloud effect.</summary>
    public static async Task OpenJobAsync()
    {
        var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var cloud=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var remote=ItemChecks.File(Side.Dropbox,"folder/child",1,"cloud-child");cloud.Seed(remote,[1]);
        var notice=new Notice(0,NoticeKind.Failure,TextKey.FailChanged,remote.Path,new([new(Side.Dropbox,remote.Path,remote.Id)],Side.Dropbox),DateTimeOffset.UnixEpoch,false);
        await store.SaveNoticeAsync(pair.PairId,notice,default);notice=store.OpenNotices.Single();
        var job=new AcceptedJob(pair.PairId,"delete","pending",[new(null,"folder",null)]);
        await store.SaveJobAsync(job,default);
        try { await new Retries().RetryAsync(pair,ItemChecks.Settings,_=>{},paths,notice,pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default); }
        catch(InvalidOperationException) { } catch(NotImplementedException) { }
        Check.Require(cloud.Requests[nameof(ISide.ReadByIdAsync)]==0 && store.OpenNotices.Single().Matches(notice),"Ordinary retry entered item execution without its pair job owner");
        var owner=new Unfinished();cloud.JobReplies[job.JobId]=new Queue<JobReply>([new JobReply.Running()]);
        await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,new Change(Side.Dropbox,ChangeKind.Changed,remote.Path,null,remote.Id,null,false,false),pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,notice,pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(cloud.Requests[nameof(ISide.ReadJobAsync)]==1 && cloud.Requests[nameof(ISide.ReadByIdAsync)]==0 && cloud.Mutations.Count==0 && pc.Mutations.Count==0 && store.OpenNotices.Single().Matches(notice),"Pending accepted folder job fell through to ordinary child retry");
        var free=ItemChecks.File(Side.Dropbox,"separate",2,"other-id");cloud.Seed(free,[2]);
        await store.SaveNoticeAsync(pair.PairId,notice with {Path=free.Path,Subject=new([new(Side.Dropbox,free.Path,free.Id)],Side.Dropbox)},default);
        var other=store.OpenNotices.Single(n=>n.Path==free.Path);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,other,pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(pc.Items.TryGetValue(free.Path,out var copied) && copied.Bytes.SequenceEqual(new byte[]{2}) && store.OpenNotices.All(n=>n.Id!=other.Id) && store.OpenNotices.Any(n=>n.Matches(notice)),"Running job suppressed disjoint ordinary Retry");
    }

    internal static async Task MoveObservationAsync(List<string> defects)
    {
        var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"old",1,"pc");var b=ItemChecks.File(Side.Dropbox,"old",1,"db");var binding=SyncedEntries.From(a,b);var moved=b with {Path="new"};
        await store.CommitAsync(pair.PairId,null,binding,null,null,default);db.Seed(moved,[1]);var move=new IssueSubject.UnknownMove(b.Id,b.Path,moved.Path,null,false);
        var observation=await Retries.ObserveMoveAsync(pair,paths,move,pc,db,store,default);
        if(observation is not {} input || input.Row.Synced!=binding || input.Row.Local!=null || input.Row.Dropbox!=moved || !input.Group.SequenceEqual(new[]{new RenameCandidate(Side.Dropbox,moved,binding)}))
            defects.Add("Definitive missing peer must give the planner the original binding, absent Local and surviving Dropbox move");
        db.Items.Clear();var absent=await Retries.ObserveMoveAsync(pair,paths,move,pc,db,store,default);
        if(absent is not {} ordinary || ordinary.Row.Synced!=binding || ordinary.Row.Local!=null || ordinary.Row.Dropbox!=null || ordinary.Group.Count!=0)
            defects.Add("Definitive absence on both sides must give ordinary Decide the bound row and no move candidates");
    }

    public static async Task MovedDeletedRetryAsync()
    {
        var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"old",1,"pc");var b=ItemChecks.File(Side.Dropbox,"old",1,"db");var moved=b with {Path="new"};db.Seed(moved,[1]);await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,b),null,null,default);
        await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailDropboxOutcomeUnknown,"new",new([new(Side.Dropbox,"old",b.Id)],Side.Dropbox){Move=new(b.Id,"old","new",null,false)},DateTimeOffset.UtcNow,false),default);var notice=store.OpenNotices.Single();var owner=new Unfinished();
        await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,new Change(Side.Dropbox,ChangeKind.Changed,"new",null,b.Id,moved,false,false),pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,notice,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(db.Items["new"].Bytes.SequenceEqual(new byte[]{1}) && db.Mutations.Count==0 && store.OpenNotices.Any(n=>n.Cause==TextKey.InfoMovedDeleted) && store.OpenNotices.All(n=>n.Kind!=NoticeKind.Failure),"R4 definitive move with deleted PC peer was rewritten as stale instead of decided");
        // An unresolved intermediate retains the old binding by identity, not by its transient path.
        var aa=ItemChecks.File(Side.Local,"reuse",1,"gone");var bb=ItemChecks.File(Side.Dropbox,"reuse",1,"bound");var successor=ItemChecks.File(Side.Local,"reuse",2,"replacement");pc.Seed(successor,[2]);db.Seed(bb,[1]);
        var binding=SyncedEntries.From(aa,bb);await store.CommitAsync(pair.PairId,null,binding,null,null,default);
        await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailDropboxOutcomeUnknown,"goal",new([new(Side.Dropbox,"reuse",bb.Id)],Side.Dropbox){Move=new(bb.Id,"hop","goal","hop",false)},DateTimeOffset.UtcNow,false),default);
        var original=store.OpenNotices.Single(n=>n.Path=="goal");
        try {await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,original,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);} catch(ChangedUnderneathException) { }
        Check.Require(!store.OpenNotices.Any(n=>n.Id==original.Id) && !db.Items.ContainsKey(bb.Path) && !store.Records.Values.Contains(binding) && pc.Items[aa.Path].Entry.Id==successor.Id,"Unknown-move Retry must retire the selected old binding without deleting the occupant of its reused name");
        var stale=await store.SaveNoticeAsync(pair.PairId,original with {Id=0,Path="retired",Subject=new([new(Side.Dropbox,"gone","unbound")],Side.Dropbox){Move=new("unbound","gone","retired",null,false)}},default) ?? throw new InvalidDataException();
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,stale,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        var ordinaryNotice=await store.NoticeAsync(pair.PairId,stale.Id,default);
        Check.Require(ordinaryNotice is {Cause:TextKey.FailChanged,Subject.Move:null} && ordinaryNotice.At>stale.At,"A Retry without a binding left its stale move hold active");
        // With the hold gone the member's own retry proceeds: it syncs and the notice closes.
        var returned=ItemChecks.File(Side.Dropbox,"gone",3,"unbound"); db.Seed(returned,[3]);
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,ordinaryNotice!,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(pc.Items.TryGetValue("gone",out var synced) && synced.Bytes.SequenceEqual(new byte[]{3}) && await store.NoticeAsync(pair.PairId,stale.Id,default) is null,"The turned-over notice still blocked its member's own retry");
        // A binding of the expected identity but the other kind is not the moved item either: the hold turns over the same way.
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(ItemChecks.File(Side.Local,"kind",0,"kind-pc",true),ItemChecks.File(Side.Dropbox,"kind",0,"kind-db",true)),null,null,default);
        var otherKind=await store.SaveNoticeAsync(pair.PairId,original with {Id=0,Path="kind-goal",Subject=new([new(Side.Dropbox,"kind","kind-db")],Side.Dropbox){Move=new("kind-db","kind","kind-goal",null,false)}},default) ?? throw new InvalidDataException();
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,otherKind,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        Check.Require(await store.NoticeAsync(pair.PairId,otherKind.Id,default) is {Cause:TextKey.FailChanged,Subject.Move:null},"A Retry over an other-kind binding left its stale move hold active");
        foreach(var physical in new[]{"source","waypoint","landed","outside","absent","unreadable"}) await CheckPosition(physical);
        async Task CheckPosition(string physical)
        {
            using var ledger=new InMemoryStateStore();var local=new FakeSide(Side.Local);var cloud=new FakeSide(Side.Dropbox);
            var original=ItemChecks.File(Side.Local,"origin",1,"p");var old=ItemChecks.File(Side.Dropbox,"origin",1,"d");var saved=SyncedEntries.From(original,old);
            var goal="ORIGIN";var hop=PathNames.CaseRenamePath(goal,ItemChecks.Settings.CaseRenameSuffix);var current=original with {Path=goal};
            if(physical=="outside") local.History.Add((original,[1]));else if(physical!="absent") local.Seed(current,[1]);
            var at=old with {Path=physical=="waypoint"?hop:physical=="landed"?goal:old.Path};
            if(physical=="unreadable") at=at with {Skip=nameof(TextKey.SkipUnreadable)};
            cloud.Seed(at,[1]);await ledger.CommitAsync(pair.PairId,null,saved,null,null,default);
            await ledger.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailDropboxOutcomeUnknown,goal,new([new(Side.Dropbox,old.Path,old.Id)],Side.Dropbox){Move=new(old.Id,old.Path,goal,hop,false)},DateTimeOffset.UnixEpoch,false),default);
            var notice=ledger.OpenNotices.Single();var q=await ItemChecks.StartQueueAsync(pair,paths,local,cloud,ledger);
            try {await new Retries(q.Unfinished).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,notice,local,cloud,ledger,q.Held,ItemChecks.Population(pair,paths,local,cloud,ledger),ItemChecks.Hop(pair,paths,q,local,cloud,ledger),default,q.CoversHop);} catch(ItemFailedException) when(physical=="unreadable") { }
            if(physical=="unreadable") Check.Require(ledger.OpenNotices.SingleOrDefault()?.Matches(notice)==true && ledger.Records.Values.Contains(saved) && cloud.Mutations.Count==0,"Unreadable move evidence must leave the exact failure and binding available for Retry");
            else if(physical is "outside" or "absent") Check.Require(ledger.OpenNotices.All(n=>n.Id!=notice.Id) && ledger.Records.Count==0 && !cloud.Items.ContainsKey(old.Path) && cloud.History.Count(x=>x.Entry.Id==old.Id)==1,"An absent or outside selected peer must settle the original deletion");
            else Check.Require(ledger.OpenNotices.All(n=>n.Id!=notice.Id) && ledger.Records.Values.SingleOrDefault() is {} link && link.LocalPath==goal && link.DropboxPath==goal && link.LocalId==original.Id && link.DropboxId==old.Id && cloud.Items.TryGetValue(goal,out var result) && result.Entry.Path==goal && result.Entry.Id==old.Id && cloud.Requests[nameof(ISide.MoveAsync)]==(physical=="source"?2:physical=="waypoint"?1:0),"Retry must finish only the remaining physical move legs and bind the two exact identities at the goal");
        }
    }

    /// <summary>A retained first-run deletion debt re-runs the ordinary decision; the deletion already consumed at that
    /// name is never applied again, so the restored copy is kept and uploaded.</summary>
    public static async Task RetainedDeletedNameDebtAsync()
    {
        var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var cloud=new FakeSide(Side.Dropbox){ClockOffset=(TimeSpan.Zero,TimeSpan.Zero)};
        using var store=new InMemoryStateStore();const string path="debt";
        var entry=ItemChecks.File(Side.Local,path,1,"pc-debt");
        pc.Seed(entry,[1]);
        var deletion=new DeletionEvidence.DeletedFile(path,"cloud","prior-id","r1",entry.Modified.AddDays(1),null,entry.ContentHash,null);
        cloud.DeletedHistory[path]=deletion;
        await store.CommitAsync(pair.PairId,null,null,null,PathNames.DropboxKey(path),default,deletion.DeletedAt);
        await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.ReadLocalFailed,path,
            new([new(Side.Local,path,entry.Id)],Side.Local,IssueSubject.FirstRunDeletionKind.Item),DateTimeOffset.UnixEpoch,false),default);
        var debt=store.OpenNotices.Single(n=>n.Path==path && n.Kind==NoticeKind.Failure);
        var owner=new Unfinished();
        await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,new Change(Side.Dropbox,ChangeKind.Changed,path,null,null,null,false,false),pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        var before=cloud.Requests[nameof(ISide.DeletedAsync)];
        await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,debt,pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default,coversThrough:_=>true);
        Check.Require(cloud.Requests[nameof(ISide.DeletedAsync)]>before,"The retained deletion debt was settled without probing the live deletion evidence");
        Check.Require(pc.Items.TryGetValue(path,out var kept) && kept.Bytes.SequenceEqual(new byte[]{1}) &&
            cloud.Items.TryGetValue(path,out var synced) && synced.Bytes.SequenceEqual(new byte[]{1}),
            "The retained deletion debt recycled the restored copy or never uploaded it");
    }

    /// <summary>Retry closes its notice only after every member applied true, and never over a generation re-raised since its token was read.</summary>
    public static async Task RetryCloseTableAsync()
    {
        var defects=new List<string>();
        foreach(var arm in new[]{"a","b","c","d","e","f","h","i","j","k","l","m"})
        {
            var pair=ItemChecks.Pair() with {Exclusions=arm=="c"?[new Exclusion(Side.Local,"c1",false)]:[]};
            using var store=new InMemoryStateStore(); await store.SavePairAsync(pair,default);
            var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox); var items=new List<NoticeItem>();
            foreach(var name in arm is "e" or "i" or "k" or "l" or "m"?new[]{arm+"1",arm+"2"}:[arm+"1"])
            {
                var a=ItemChecks.File(Side.Local,name,1,"pc-"+name); var b=ItemChecks.File(Side.Dropbox,name,1,"db-"+name); db.Seed(b,[1]);
                if(arm=="d") pc.Seed(a with {Modified=a.Modified.AddSeconds(5)},[1]); // unbound, equal bytes, timestamp only
                else { pc.Seed(a,[1]); await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,b),null,null,default); }
                items.Add(new(Side.Local,name,a.Id));
            }
            if(arm is "k" or "m") pc.Items.Remove(arm+"1"); // the first member left: its turnover is decided by ID
            if(arm=="f") { var gone=pc.Items["f1"]; pc.Items.Remove("f1"); pc.History.Add(gone); db.Items.Remove("f1"); } // binned PC member, peer gone
            if(arm is "k" or "l" or "m") pc.Items[arm+"2"]=(pc.Items[arm+"2"].Entry with {Size=2},[2,2]); // an applied second member uploads
            if(arm=="l") pc.ContentFailures["l1"]=new ItemFailedException("l1",TextKey.ReadLocalFailed,null);
            if(arm=="e") items.Add(new(Side.Local,"e-missing","no-such-id"));
            var token=(await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailLocalInUse,items[0].Path,new(arm=="j"?[]:items,Side.Local),DateTimeOffset.UnixEpoch,false),default))!;
            Notice Reraise()=>store.SaveNoticeAsync(pair.PairId,token with {Id=0,At=DateTimeOffset.UtcNow},default).GetAwaiter().GetResult()!;
            if(arm=="a") token=Reraise(); // the caller reads the current generation
            int closes=0; bool raised=false;
            var watched=FolderDeleteChecks.Observe.Wrap<IStore>(store,(op,args)=>
            {
                if(op==nameof(IStore.CloseNoticeAsync) && args[1] is Notice {Id:var id} && id==token.Id) closes++;
                if(arm=="b" && !raised && op==nameof(IStore.NoticesAtAsync)) { raised=true; Reraise(); }
                return null;
            });
            var local=FolderDeleteChecks.Observe.On(pc,(op,args)=>
            {
                if(raised) return null;
                if(arm=="h" && op==nameof(ISide.ReadOneAsync) && Equals(args[0],"h1") || arm=="k" && op==nameof(ISide.ReadByIdAsync) && Equals(args[0],"pc-k1") || arm=="l" && op==nameof(ISide.ContentHashAsync)) { raised=true; Reraise(); }
                return null;
            });
            var paths=new PathScope(pair,[pair],DriveType.Fixed); var owner=new Unfinished();
            await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,null,local,db,watched,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
            try { await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,token,local,db,watched,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default); }
            catch(ItemFailedException) when(arm=="l") { }
            var open=store.OpenNotices.SingleOrDefault(n=>n.Id==token.Id);
            bool secondApplied=db.Items.TryGetValue(arm+"2",out var second) && second.Bytes.Length==2;
            bool ok=arm switch
            {
                "a" or "c" or "d" or "f" or "j" => open==null,                                   // every Apply returned true: the live close
                "b" or "h" => open is {Cause:TextKey.FailLocalInUse} && open.At>token.At,         // the newer generation survives the stale token's close
                "e" => open!=null,                                                                // an unresolved member keeps the notice
                "i" => open==null && closes==1,                                                   // one close after both members
                "k" or "l" => open is {Cause:TextKey.FailLocalInUse} && open.At>token.At && !secondApplied, // a re-raise during a member ends the Retry
                "m" => open is {Cause:TextKey.FailChanged} && secondApplied && closes==0,         // own turnover: member 2 still applied, no close
                _ => false
            };
            if(!ok) defects.Add($"({arm}) open={open?.Cause}/{open?.At>token.At} closes={closes} second={secondApplied}");
        }
        Check.Require(defects.Count==0,"Retry close table: "+string.Join("; ",defects));
    }

    // A Recycle Bin warning's own Retry decides by the recycling id, and only a copy back in the pair settles it.
    public static async Task BinWarningRetryAsync(TextKey cause)
    {
        var pair=ItemChecks.Pair();var paths=new PathScope(pair,[pair],DriveType.Fixed);
        async Task<Notice> Seed(TestDoubles.InMemoryStateStore store,Entry folder)
        {
            await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,cause,folder.Path,new([new(Side.Local,folder.Path,folder.Id)],Side.Local),DateTimeOffset.UnixEpoch,false),default);
            return store.OpenNotices.Single(n=>n.Cause==cause);
        }
        async Task Retry(FakeSide pc,FakeSide db,TestDoubles.InMemoryStateStore store,Notice failure)
        {
            // Before initial load no absence is proved, so the owner must load its jobs first (as the pair queue does).
            var owner=new Unfinished();
            await owner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,null,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
            await new Retries(owner).RetryAsync(pair,ItemChecks.Settings,_=>{},paths,failure,pc,db,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        }
        var folder=ItemChecks.File(Side.Local,"p",0,"folder",true);
        // (a) no binding: the warning stays, unchanged, and nothing is attempted.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);pc.History.Add((folder,[]));
            var warning=await Seed(store,folder);
            await Retry(pc,db,store,warning);
            Check.Require(store.OpenNotices.Any(n=>n.Id==warning.Id && n.Cause==cause && n.At==warning.At) && pc.History.Count==1 && pc.Mutations.Count==0 && db.Mutations.Count==0,
                "Retry on a still-binned folder warning closed or replaced it, or touched a version");}
        // (b) binding at p kept: the warning stays while the copy is outside the pair.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            var peer=ItemChecks.File(Side.Dropbox,"p",0,"peer",true);db.Seed(peer,[]);var binding=SyncedEntries.From(folder,peer);
            await store.CommitAsync(pair.PairId,null,binding,null,null,default);pc.History.Add((folder,[]));
            var warning=await Seed(store,folder);
            await Retry(pc,db,store,warning);
            Check.Require(store.OpenNotices.Any(n=>n.Id==warning.Id && n.Cause==cause && n.At==warning.At) && store.Records.Values.Contains(binding) && pc.Mutations.Count==0 && db.Mutations.Count==0,
                "Retry on a kept binding turned the bin warning over or touched a version");}
        // (c) control: the same folder back at its own name settles the warning.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);pc.Seed(folder,[]);
            var warning=await Seed(store,folder);
            await Retry(pc,db,store,warning);
            Check.Require(store.OpenNotices.All(n=>n.Cause!=cause),"A folder back at its own name did not settle its bin warning");}
        // (d) purge: once the copy left the bin, the warning turns over instead of closing.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            var warning=await Seed(store,folder);
            await Retry(pc,db,store,warning);
            Check.Require(store.OpenNotices.All(n=>n.Cause!=cause) && store.OpenNotices.Any(n=>n.Id==warning.Id && n.Cause==TextKey.FailChanged && n.At>warning.At && n.Subject.HasSameItems(warning.Subject)),"A purged copy did not turn its bin warning over to the same item's FailChanged: "+cause);}
        // (e) an unreadable new occupant at p is not the recycled item; the old warning generation survives.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            pc.History.Add((folder,[]));pc.History.Add((ItemChecks.File(Side.Local,"p/a",5,"p-a"),[5]));
            pc.Seed(ItemChecks.File(Side.Local,"p",1,"occupant",true),[]);
            pc.ReadFailures["p"]=new ItemFailedException("p",TextKey.ReadLocalFailed,null);
            var warning=await Seed(store,folder);bool threw=false;
            try { await Retry(pc,db,store,warning); }
            catch(ItemFailedException x) when(x.Path=="p" && x.Cause==TextKey.ReadLocalFailed) { threw=true; }
            Check.Require(!threw && store.OpenNotices.Any(n=>n.Id==warning.Id && n.Cause==cause && n.At==warning.At) && store.OpenNotices.All(n=>n.Cause!=TextKey.ReadLocalFailed),
                "Retry turned an unreadable new occupant at the warning's name into a replacement failure");
            Check.Require(pc.History.Count==2 && pc.History[1].Bytes.SequenceEqual(new byte[]{5}) && pc.Mutations.Count==0 && db.Mutations.Count==0,
                "The old warning generation, the bin bytes or the no-effect control was lost");}
        // (f) control: the same fault on an ordinary Failure keeps base behaviour (reported in the reviewed slot, then rethrown).
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            var item=ItemChecks.File(Side.Local,"p",1,"generic");pc.Seed(item,[1]);pc.ReadFailures["p"]=new ItemFailedException("p",TextKey.ReadLocalFailed,null);
            await store.SaveNoticeAsync(pair.PairId,new(0,NoticeKind.Failure,TextKey.FailChanged,"p",new([new(Side.Local,"p",item.Id)],Side.Local),DateTimeOffset.UnixEpoch,false),default);
            var generic=store.OpenNotices.Single();bool threw=false;
            try { await Retry(pc,db,store,generic); }
            catch(ItemFailedException x) when(x.Path=="p" && x.Cause==TextKey.ReadLocalFailed) { threw=true; }
            var replacement=store.OpenNotices.SingleOrDefault(n=>n.Path=="p");
            Check.Require(threw && replacement is {Cause:TextKey.ReadLocalFailed} && replacement.At>generic.At,"An ordinary Failure's unreadable name no longer reports in the reviewed slot");}
        // (g) the same id live at another in-pair name: not a return to its own name, so the warning turns over instead of closing or holding.
        using(var store=new InMemoryStateStore()){var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);pc.Seed(folder with {Path="q"},[]);
            var warning=await Seed(store,folder);
            await Retry(pc,db,store,warning);
            Check.Require(store.OpenNotices.Any(n=>n.Id==warning.Id && n.Cause==TextKey.FailChanged && n.At>warning.At && n.Subject.HasSameItems(warning.Subject)) && store.OpenNotices.All(n=>n.Cause!=cause) && pc.Mutations.Count==0 && db.Mutations.Count==0,
                "A bin warning whose item lives elsewhere in the pair was held, closed or acted on: "+cause);}
    }

    public static async Task RunAsync()
    {
        await RetryCloseTableAsync();
        await RetryPathOnlyCloudAsync();
        var pair = ItemChecks.Pair(); var paths = new PathScope(pair, [pair], DriveType.Fixed);
        var pc = new FakeSide(Side.Local); var cloud = new FakeSide(Side.Dropbox);
        using var store = new InMemoryStateStore(); const string path = "parent/item";
        var first = ItemChecks.File(Side.Dropbox, path, 1, "child");
        var last = ItemChecks.File(Side.Dropbox, path, 2, first.Id); cloud.Seed(last, [2]);
        cloud.Recoverable[(last.Id,last.Revision,last.ContentHash)]=new Recovery.File(last,new MemoryStream([2]));
        var notice = new Notice(1, NoticeKind.PutBack, TextKey.FailLocalInUse, path,
            new([new(Side.Dropbox, path, last.Id)], Side.Dropbox), DateTimeOffset.UnixEpoch, false);
        await store.SaveNoticeAsync(pair.PairId, notice, default);
        var consumed = new List<string>();
        bool Published()=>store.Records.Values.Any(link=>link.DropboxId==last.Id && link.DropboxContentHash==last.ContentHash && pc.Items.TryGetValue(link.LocalPath,out var copy) && copy.Entry.Id==link.LocalId && copy.Bytes.SequenceEqual(new byte[]{2}));
        Change Held(Entry e) => new Change(Side.Dropbox, ChangeKind.Changed,path,null,e.Id,e,false,false)
            { ConsumeHeld = () => { Check.Require(Published(),"MF6 settled held version before publishing final bytes"); consumed.Add(e.Revision); } };
        Change[] input = [Held(first), Held(last)];
        var defects=new List<string>();
        try { input[0].ConsumeHeld!(); defects.Add("MF6 ordering assertion accepted acknowledgment before publication"); } catch(InvalidDataException) { }
        consumed.Clear();
        var debt=new Notice(2,NoticeKind.Failure,TextKey.ReadLocalFailed,"debt",new([new(Side.Local,"debt","pc-debt")],Side.Local,IssueSubject.FirstRunDeletionKind.Item),DateTimeOffset.UnixEpoch,false);
        await store.SaveNoticeAsync(pair.PairId,debt,default); pc.Seed(ItemChecks.File(Side.Local,"debt",1,"pc-debt"),[1]);
        var pairOwner=new Unfinished();
        await pairOwner.CheckAsync(pair,ItemChecks.Settings,_=>{},paths,new Change(Side.Dropbox,ChangeKind.Changed,"debt",null,null,null,false,false),pc,cloud,store,_=>[],(_,_,_,_)=>Task.CompletedTask,(_,_,_,_)=>Task.CompletedTask,default);
        var reads=new List<(string,string)>(); var recorded=Recording(pc,reads);
        Task Ordinary(Retries retries,Notice n)=>retries.RetryAsync(pair,ItemChecks.Settings,_=>{},paths,n,recorded,cloud,store,_=>[],(_,_,_,_)=>throw new InvalidOperationException(),(_,_,_,_)=>throw new InvalidOperationException(),default);
        bool plannerStub=false;
        try { await Ordinary(new Retries(pairOwner),debt); } catch(NotImplementedException) { plannerStub=true; } catch(ItemFailedException) { }
        if((!plannerStub && (!cloud.Items.TryGetValue("debt",out var syncedDebt) || !syncedDebt.Bytes.SequenceEqual(new byte[]{1}) || store.OpenNotices.Any(n=>n.Kind==NoticeKind.Failure && n.Path==debt.Path))) || cloud.Requests[nameof(ISide.DeletedAsync)]==0) defects.Add("MF5 reviewed historical retry neither probed history nor settled debt");
        var renamed=debt with {Path="caption",Subject=new([new(Side.Local,"renamed","moved-id")],Side.Local)};
        await store.SaveNoticeAsync(pair.PairId,renamed,default);renamed=store.OpenNotices.Single(n=>n.Path=="caption");
        pc.ReadFailures["caption"]=new InvalidDataException("unrelated replacement"); pc.Seed(ItemChecks.File(Side.Local,"renamed",1,"moved-id"),[1]);
        lock(reads) reads.Clear();
        try { await Ordinary(new Retries(pairOwner),renamed); } catch(InvalidDataException){defects.Add("Ordinary Retry followed caption instead of reviewed subject");} catch(NotImplementedException) { }
        if(!NameFirst(reads,renamed.Subject.Items[0])) defects.Add("Did not select the reviewed member at its own name before any ID lookup");
        pc.ReadFailures.Remove("caption"); await store.CloseNoticeAsync(pair.PairId,renamed,default);
        var unknown=renamed with {Path="source",Subject=new([new(Side.Dropbox,"source","cloud-move")],Side.Dropbox){Move=new("cloud-move","source","destination",null,false)}};
        await store.SaveNoticeAsync(pair.PairId,unknown,default);unknown=store.OpenNotices.Single(n=>n.Path=="source");
        var movePc=ItemChecks.File(Side.Local,"source",1,"pc-move");var moveDb=ItemChecks.File(Side.Dropbox,"source",1,"cloud-move");
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(movePc,moveDb),null,null,default);pc.Seed(movePc,[1]);cloud.Seed(moveDb,[1]);
        long beforeId=cloud.Requests[nameof(ISide.ReadByIdAsync)];
        try { await Ordinary(new Retries(pairOwner),unknown); } catch(NotImplementedException) { }
        if(cloud.Requests[nameof(ISide.ReadByIdAsync)]==beforeId) defects.Add("Unaccepted unknown move was not observed by id");
        Check.Require(defects.Count==0,string.Join("; ",defects));
        // Both checks use other groups. Run the custody check even when the notice owner is still a stub.
        NotImplementedException? missing=null;
        try { await ItemSyncChecks.UnreadableAsync(); } catch(NotImplementedException e) { missing=e; }
        Task Retry() => new Retries().RetryAsync(pair,ItemChecks.Settings,_=>{},paths,notice,pc,cloud,store,
            scope => scope == new Scope(path,path) ? input : [], (_,_,_,_)=>throw new InvalidOperationException(),
            (_,_,_,_)=>throw new InvalidOperationException(),default);
        pc.Seed(ItemChecks.File(Side.Local,path,3,"occupant"),[3]);
        // Refuse the conflict copy too: a successful keep-both legitimately publishes at a label.
        var label=global::Massdex.SyncShark.Engine.Planner.ConflictName.For(path,Side.Dropbox,last.Modified,ItemChecks.Settings.ComputerName,ItemChecks.Settings,1);
        pc.PublishFailures[label]=new ItemFailedException(label,TextKey.FailChanged,null);
        try { await Retry(); } catch (ItemFailedException) { } catch (PathOccupiedException) { }
        Check.Require(pc.Items[path].Bytes.SequenceEqual(new byte[]{3}) && consumed.Count==0 && store.OpenNotices.Count(n=>n.Kind==NoticeKind.PutBack)==1,"Occupied put-back consumed its evidence or replaced the occupant");
        notice=store.OpenNotices.Single(n=>n.Kind==NoticeKind.PutBack);
        pc.PublishFailures.Clear();
        await Retry();
        Check.Require(pc.Items[path].Bytes.SequenceEqual(new byte[]{3}) && Published() && consumed.SequenceEqual(new[]{first.Revision,last.Revision}) && store.OpenNotices.All(n=>n.Kind!=NoticeKind.PutBack),"Retry did not publish the last held revision before settling ordered input");
        if(missing!=null) throw missing;
        if(plannerStub) throw new NotImplementedException(nameof(ItemSync));
    }
}
