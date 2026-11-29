using Massdex.SyncShark.Engine.Executor;
using Massdex.SyncShark.Engine.Planner;
using Massdex.SyncShark.Engine.Tests.Scenarios;
using Massdex.SyncShark.Engine.Tests.TestDoubles;

namespace Massdex.SyncShark.Engine.Tests.Executor;

/// <summary>Exercise label selection and the atomic settlement with two different file versions.</summary>
public static class KeepBothChecks
{
    public static async Task RunAsync()
    {
        await Run.AutoSyncChecks.WithinDeadline(CrossedCopiesAsync);
        await Run.AutoSyncChecks.WithinDeadline(BoundPeerAsync);
        await Run.AutoSyncChecks.WithinDeadline(OwnedPeerKindAsync);
        await Run.AutoSyncChecks.WithinDeadline(OccupiedMovesAsync);
        await Run.AutoSyncChecks.WithinDeadline(DeleteRecoveryAsync);
        await Run.AutoSyncChecks.WithinDeadline(FolderPopulationAsync);
        var pair = ItemChecks.Pair();
        var settings = ItemChecks.Settings with { ComputerName = "Test-PC" };
        var local = new FakeSide(Side.Local); var cloud = new FakeSide(Side.Dropbox);
        var a = ItemChecks.File(Side.Local, "report.txt", 1, "a");
        var b = ItemChecks.File(Side.Dropbox, a.Path, 2, "b");
        local.Seed(a, [1]); cloud.Seed(b, [2]);
        using var store = new InMemoryStateStore();
        var previous=SyncedEntries.From(a,b);
        await store.CommitAsync(pair.PairId,null,previous,null,null,default);
        var row = new Row(a.Path, a, b, previous, [], a.ContentHash, RowContext.Neutral);
        var outcome = await new KeepBoth().ApplyAsync(pair, settings, _ => {}, new(pair, [pair], DriveType.Fixed), row,
            local, cloud, store, (_,_,_,_) => throw new InvalidOperationException(), default);
        const string pcName="report [Dropbox version 1 Jan 00.00].txt", dbName="report [Local version Test-PC 1 Jan 00.00].txt";
        Check.Require(local.Items.Count==2 && cloud.Items.Count==2 && local.Items[a.Path].Entry==a && cloud.Items[b.Path].Entry==b && local.Items[a.Path].Bytes.SequenceEqual(new byte[]{1}) && cloud.Items[b.Path].Bytes.SequenceEqual(new byte[]{2}),"Originals changed during keep-both");
        Check.Require(local.Items.ContainsKey(pcName) && cloud.Items.ContainsKey(dbName),"Conflict label must contain the exact source name and timestamp");
        var pcLabel=local.Items[pcName].Entry; var cloudLabel=cloud.Items[dbName].Entry;
        Check.Require(pcLabel.Path==pcName && cloudLabel.Path==dbName && local.Items[pcName].Bytes.SequenceEqual(new byte[]{2}) && cloud.Items[dbName].Bytes.SequenceEqual(new byte[]{1}) && !store.Records.Values.Contains(previous),"Wrong label spelling, bytes, or stale original link");
        var links = new[]{SyncedEntries.From(a,cloudLabel),SyncedEntries.From(pcLabel,b)};
        var notice = store.OpenNotices.Single();
        var members = new HashSet<NoticeItem>{new(Side.Local,a.Path,a.Id),new(Side.Dropbox,b.Path,b.Id),new(Side.Local,pcLabel.Path,pcLabel.Id),new(Side.Dropbox,cloudLabel.Path,cloudLabel.Id)};
        Check.Require(outcome==EffectOutcome.Applied && links.ToHashSet().SetEquals(store.Records.Values) && store.Records.Count==2,"Kept endpoints linked to the wrong versions");
        Check.Require(notice.Kind==NoticeKind.Info && notice.Cause==TextKey.InfoKeptBoth && notice.Path==a.Path && notice.Subject.Items.Count==4 && members.SetEquals(notice.Subject.Items),"Kept-both notice did not name the four actual endpoints");
        foreach (var receiving in new[]{Side.Local,Side.Dropbox})
        {
            var onlyPc=new FakeSide(Side.Local); var onlyDb=new FakeSide(Side.Dropbox); using var onlyStore=new InMemoryStateStore();
            onlyPc.Seed(a,[1]);onlyDb.Seed(b,[2]); await onlyStore.CommitAsync(pair.PairId,null,previous,null,null,default);
            var legEvents=new List<RunEvent>();
            var one=await new KeepBoth().ApplyAsync(pair,settings,legEvents.Add,new(pair,[pair],DriveType.Fixed),row,onlyPc,onlyDb,onlyStore,(_,_,_,_)=>throw new InvalidOperationException(),default,receiving);
            var receivingEndpoint=receiving==Side.Local?onlyPc:onlyDb;
            var label=receivingEndpoint.Items.Values.Single(x=>x.Entry.Path!=a.Path).Entry;
            var excluded=receiving==Side.Local?onlyDb:onlyPc;
            var name=receiving==Side.Local?pcName:dbName;
            Check.Require(label.Path==name && receivingEndpoint.Items.Count==2 && excluded.Items.Count==1 && receivingEndpoint.Items[name].Bytes.SequenceEqual(new byte[]{receiving==Side.Local?(byte)2:(byte)1}),"Wrong one-sided label, extra label or bytes");
            Check.Require(onlyPc.Items[a.Path].Entry==a && onlyDb.Items[b.Path].Entry==b && onlyPc.Items[a.Path].Bytes.SequenceEqual(new byte[]{1}) && onlyDb.Items[b.Path].Bytes.SequenceEqual(new byte[]{2}) && !onlyStore.Records.Values.Contains(previous),"One-sided conflict changed an original or retained old link");
            Check.Require(excluded.Requests[nameof(ISide.DeleteAsync)]==0 && excluded.Requests[nameof(ISide.MoveAsync)]==0 && excluded.Requests[nameof(ISide.EnsureFolderAsync)]==0 && excluded.Requests[nameof(ISide.StageAsync)]==0 && excluded.Requests[nameof(ISide.PublishAsync)]==0 && excluded.Requests[nameof(ISide.CreateFolderExclusiveAsync)]==0 && excluded.Requests[nameof(ISide.ReadOneAsync)]==1 && receivingEndpoint.Requests[nameof(ISide.OpenReadAsync)]==0,"An omitted conflict leg still queried or transferred a label");
            Check.Require(legEvents.Count==1 && legEvents[0].Kind==RunEventKind.Effect && legEvents[0].Side==receiving && legEvents[0].Path==name && legEvents[0].Detail==a.Path,"Conflict emitted an extra event or attributed the omitted leg");
            var expected=receiving==Side.Local?SyncedEntries.From(label,b):SyncedEntries.From(a,label);
            var three=new HashSet<NoticeItem>{new(Side.Local,a.Path,a.Id),new(Side.Dropbox,b.Path,b.Id),new(receiving,label.Path,label.Id)};
            var oneNotice=onlyStore.OpenNotices.Single();
            Check.Require(one==EffectOutcome.Applied && onlyStore.Records.Values.Single()==expected && oneNotice.Path==a.Path && oneNotice.Kind==NoticeKind.Info && oneNotice.Cause==TextKey.InfoKeptBoth && oneNotice.Subject.Items.Count==3 && three.SetEquals(oneNotice.Subject.Items),"Single receiving side persisted the wrong link or notice members");
        }
        // Three occupied names and a fourth that fills after the probe: the fifth must be tried next, not a rescan.
        string Label(int n)=>n==1?pcName:pcName.Replace(".txt",$" ({n}).txt",StringComparison.Ordinal);
        var raced=Label(4); FakeSide target=null!;
        target=new FakeSide(Side.Local,_=>
        {
            if(target.PublishFailures.Remove(raced)) target.Seed(a with {Path=raced,Id="raced"},[1]);
            return Task.FromResult(false);
        });
        target.Seed(a,[1]); for(int i=2;i<4;i++) target.Seed(a with {Path=Label(i),Id=$"occupied-{i}"},[1]);
        var alternate=b with {Path=Label(1).ToUpperInvariant(),Id="alternate"}; target.Seed(alternate,[2]);
        var hashes=cloud.Requests[nameof(ISide.ContentHashAsync)];
        target.PublishFailures.Add(raced,new PathOccupiedException(raced));
        using var raceStore=new InMemoryStateStore(); await raceStore.CommitAsync(pair.PairId,null,previous,null,null,default);
        var racedOutcome=await new KeepBoth().ApplyAsync(pair,settings,_=>{},new(pair,[pair],DriveType.Fixed),row,target,cloud,raceStore,(_,_,_,_)=>throw new InvalidOperationException(),default,Side.Local);
        Check.Require(target.Items[alternate.Path].Entry==alternate && cloud.Requests[nameof(ISide.ContentHashAsync)]==hashes+1,"An occupied label was adopted with different casing or the source was hashed repeatedly");
        Check.Require(racedOutcome==EffectOutcome.Applied && target.Items[Label(5)].Bytes.SequenceEqual(new byte[]{2}) && target.Requests[nameof(ISide.ReadOneAsync)]==7,"A lost publication race restarted the conflict-label probe before the occupied ordinal");
    }
    // After crossed keep-both, an unbound file at a label name that the other side's binding owns.
    // Only the unbound file is copied beside it; the bound peer is neither copied back nor relinked.
    private static async Task BoundPeerAsync(CancellationToken ct)
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        foreach(var incoming in new[]{Side.Local,Side.Dropbox})
        foreach(var ownerFailed in new[]{true,false})
        {
            var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
            var a=ItemChecks.File(Side.Local,"cross",1,"a");var d=ItemChecks.File(Side.Dropbox,a.Path,2,"d");
            var b=ItemChecks.File(Side.Dropbox,ConflictName.For(a.Path,Side.Local,a.Modified,settings.ComputerName,settings,1),1,"b");
            var c=ItemChecks.File(Side.Local,ConflictName.For(a.Path,Side.Dropbox,d.Modified,settings.ComputerName,settings,1),2,"c");
            pc.Seed(a,[1]);db.Seed(b,[1]);pc.Seed(c,[2]);db.Seed(d,[2]);
            var crossed=new[]{SyncedEntries.From(a,b),SyncedEntries.From(c,d)};
            foreach(var kept in crossed) await store.CommitAsync(pair.PairId,null,kept,null,null,ct);
            // The stray takes the name whose other-side entry is bound: b's name on the PC, or c's name on Dropbox.
            var stray=ItemChecks.File(incoming,incoming==Side.Local?b.Path:c.Path,9,"stray");
            (incoming==Side.Local?pc:db).Seed(stray,[9]);
            // The name's one Failure slot holds either the owner's failure (both bound members) or the stray's own (stray and peer).
            var (owned,peer)=incoming==Side.Local?(a,b):(d,c);
            await store.SaveNoticeAsync(pair.PairId,ownerFailed ? Failure(peer.Path,new(PathNames.Other(incoming),peer.Path,peer.Id),new(incoming,owned.Path,owned.Id))
                : Failure(stray.Path,new(incoming,stray.Path,stray.Id),new(PathNames.Other(incoming),peer.Path,peer.Id)),ct);
            await ItemSync.ApplyAsync(pair,settings,_=>{},paths,new Change(incoming,ChangeKind.Changed,stray.Path,null,stray.Id,stray,false,false),pc,db,store,null!,null!,ct);
            var failures=store.OpenNotices.Where(n=>n.Kind==NoticeKind.Failure).ToList();
            Check.Require(ownerFailed ? failures is [{} open] && open.Subject.Items.Any(i=>i.Id==owned.Id) : failures.Count==0,
                ownerFailed ? $"{incoming}: copying the stray closed the owning binding's failure" : $"{incoming}: the stray's own failure stayed open after it synced");
            var to=incoming==Side.Local?db:pc;
            var label=ConflictName.For(stray.Path,incoming,stray.Modified,settings.ComputerName,settings,1);
            Check.Require(to.Items.TryGetValue(label,out var copy) && copy.Bytes.SequenceEqual(new byte[]{9}) && pc.Items.Count+db.Items.Count==6,
                $"{incoming}: the unbound file was not copied once beside the bound peer, or the bound peer was copied back");
            var link=incoming==Side.Local?SyncedEntries.From(stray,copy.Entry):SyncedEntries.From(copy.Entry,stray);
            Check.Require(store.Records.Count==3 && crossed.All(store.Records.Values.Contains) && store.Records.Values.Contains(link),
                $"{incoming}: crossed links changed or the copy was not linked to the unbound file");
        }
    }
    private static Notice Failure(string path,params NoticeItem[] items)=>new(0,NoticeKind.Failure,TextKey.FailChanged,path,new(items,null),DateTimeOffset.UnixEpoch,false);

    /// <summary>After crossed keep-both of folders, a new folder at a name whose other-side folder another binding owns. It cannot be adopted
    /// (that folder is bound already), so only it is copied beside the owned folder: empty or with a child, either direction, and a repeat settles.</summary>
    public static async Task OwnedFolderPeerAsync()
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        foreach(var incoming in new[]{Side.Local,Side.Dropbox})
        foreach(var filled in new[]{false,true})
        {
            var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
            var a=ItemChecks.File(Side.Local,"box",1,"a",true);var d=ItemChecks.File(Side.Dropbox,a.Path,2,"d",true);
            var b=ItemChecks.File(Side.Dropbox,ConflictName.For(a.Path,Side.Local,a.Modified,settings.ComputerName,settings,1),1,"b",true);
            var c=ItemChecks.File(Side.Local,ConflictName.For(a.Path,Side.Dropbox,d.Modified,settings.ComputerName,settings,1),2,"c",true);
            pc.Seed(a,[]);db.Seed(b,[]);pc.Seed(c,[]);db.Seed(d,[]);
            var crossed=new[]{SyncedEntries.From(a,b),SyncedEntries.From(c,d)};
            foreach(var kept in crossed) await store.CommitAsync(pair.PairId,null,kept,null,null,default);
            var from=incoming==Side.Local?pc:db; var to=incoming==Side.Local?db:pc;
            var stray=ItemChecks.File(incoming,incoming==Side.Local?b.Path:c.Path,9,"stray",true); from.Seed(stray,[]);
            if(filled) from.Seed(ItemChecks.File(incoming,PathNames.Child(stray.Path,"x"),7,"x"),[7]);
            var change=new Change(incoming,ChangeKind.Changed,stray.Path,null,stray.Id,stray,false,false);
            var label=ConflictName.For(stray.Path,incoming,stray.Modified,settings.ComputerName,settings,1);
            var what=$"{incoming} filled={filled}";
            for(int pass=0;pass<2;pass++)
                await ItemSync.ApplyAsync(pair,settings,_=>{},paths,change,pc,db,store,ItemChecks.Population(pair,paths,pc,db,store),(_,_,_,_)=>Task.CompletedTask,default);
            Check.Require(to.Items.TryGetValue(label,out var copy) && copy.Entry.IsFolder && pc.Items.Count+db.Items.Count==(filled?8:6) &&
                (!filled || to.Items.TryGetValue(PathNames.Child(label,"x"),out var inner) && inner.Bytes.SequenceEqual(new byte[]{7})),
                $"{what}: the unbound folder was not copied once beside the folder another binding owns");
            var link=incoming==Side.Local?SyncedEntries.From(stray,copy.Entry):SyncedEntries.From(copy.Entry,stray);
            Check.Require(crossed.All(store.Records.Values.Contains) && store.Records.Values.Contains(link) && store.Records.Count==(filled?4:3) &&
                !store.OpenNotices.Any(n=>n.Kind==NoticeKind.Failure),$"{what}: crossed links changed, the folder copy was not linked, or a failure was left");
        }
    }

    /// <summary>A folder copy that fails after its label folder exists finishes in that folder on retry; it never publishes the next label.</summary>
    public static async Task FolderLabelRetryAsync()
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var folder=ItemChecks.File(Side.Local,"mixed",1,"f",true);var child=ItemChecks.File(Side.Local,"mixed/x",7,"x");var file=ItemChecks.File(Side.Dropbox,folder.Path,2,"g");
        pc.Seed(folder,[]);pc.Seed(child,[7]);db.Seed(file,[2]);
        var row=new Row(PathNames.Key(folder.Path),folder,file,null,[],null,RowContext.Neutral);
        string Label(int ordinal)=>ConflictName.For(file.Path,Side.Local,folder.Modified,settings.ComputerName,settings,ordinal);
        Task<EffectOutcome> CopyAsync()=>new KeepBoth().ApplyAsync(pair,settings,_=>{},paths,row,pc,db,store,ItemChecks.Population(pair,paths,pc,db,store),default,Side.Dropbox);
        pc.ContentFailures[child.Path]=new ItemFailedException(child.Path,TextKey.ReadLocalFailed,null);
        try { await CopyAsync(); throw new InvalidDataException("A child's read failure did not fail the folder copy"); } catch(ItemFailedException) {}
        Check.Require(db.Items.TryGetValue(Label(1),out var first) && first.Entry.IsFolder,"The failed folder copy left no label folder (fixture)");
        pc.ContentFailures.Remove(child.Path);
        Check.Require(await CopyAsync()==EffectOutcome.Applied && !db.Items.ContainsKey(Label(2)) && db.Items.Count==3 &&
            db.Items.TryGetValue(PathNames.Child(Label(1),"x"),out var inner) && inner.Bytes.SequenceEqual(new byte[]{7}),
            "A retried folder copy published another labelled folder instead of finishing its own");
        Check.Require(store.Records.Values.Contains(SyncedEntries.From(folder,db.Items[Label(1)].Entry)),"The finished folder copy was not linked to its source");
    }

    /// <summary>A hard-link name of a bound file, at a name the file's own binding holds on Dropbox, is an item of its own: it keeps both beside
    /// that peer once the move owner rules the alias out, and the owner's failure stays open.</summary>
    public static async Task AliasPeerAsync()
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"one",1,"L");
        var b=ItemChecks.File(Side.Dropbox,ConflictName.For(a.Path,Side.Local,a.Modified,settings.ComputerName,settings,1),1,"b");
        var alias=a with {Path=b.Path};
        pc.Seed(a,[1]);pc.Seed(alias,[1]);db.Seed(b,[1]);pc.LinkNames[a.Id]=[a.Path,alias.Path];
        var bound=SyncedEntries.From(a,b);await store.CommitAsync(pair.PairId,null,bound,null,null,default);
        await store.SaveNoticeAsync(pair.PairId,Failure(b.Path,new(Side.Local,a.Path,a.Id),new(Side.Dropbox,b.Path,b.Id)),default);
        await ItemSync.ApplyAsync(pair,settings,_=>{},paths,new Change(Side.Local,ChangeKind.Changed,alias.Path,null,alias.Id,alias,false,false),pc,db,store,null!,null!,default);
        var label=ConflictName.For(alias.Path,Side.Local,alias.Modified,settings.ComputerName,settings,1);
        Check.Require(db.Items.TryGetValue(label,out var copy) && copy.Bytes.SequenceEqual(new byte[]{1}) && db.Items.Count==2 && db.Items[b.Path].Entry==b,
            "A hard-link name at a Dropbox name its file's binding holds was not copied beside it");
        Check.Require(store.Records.Count==2 && store.Records.Values.Contains(bound) && store.Records.Values.Contains(SyncedEntries.From(alias,copy.Entry)),
            "The hard-link name was not linked to its copy, or the owning binding changed");
        Check.Require(store.OpenNotices.Any(n=>n.Kind==NoticeKind.Failure && n.Subject.Items.Contains(new(Side.Local,a.Path,a.Id))),
            "Copying a hard-link name closed its file's binding failure");
    }

    /// <summary>A PC rename onto the Dropbox name of its own binding stays a move: no copy is kept beside its own peer.</summary>
    public static async Task RenameOntoOwnPeerAsync()
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"old",1,"L");var b=ItemChecks.File(Side.Dropbox,"new",1,"b");
        db.Seed(b,[1]);await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,b),null,null,default);
        var moved=a with {Path=b.Path};pc.Seed(moved,[1]);
        await ItemSync.ApplyAsync(pair,settings,_=>{},paths,new Change(Side.Local,ChangeKind.Renamed,moved.Path,a.Path,moved.Id,moved,false,false),pc,db,store,null!,null!,default);
        Check.Require(db.Items.Count==1 && db.Items[b.Path].Entry==b && store.Records.Values.Single() is {LocalId:"L",DropboxId:"b"} only && PathNames.Same(only.LocalPath,moved.Path),
            "A rename onto its own binding's Dropbox name was kept both instead of recorded as the move");
    }

    // An unbound PC folder at the name of a Dropbox file another binding owns, on a first run that prefers the PC.
    // Unmarked, the row is refused before any effect; marked with its owner, it keeps both. The bound file is never replaced.
    private static async Task OwnedPeerKindAsync(CancellationToken ct)
    {
        var pair=ItemChecks.Pair() with {FirstRun=FirstRunPolicy.LocalWins};var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"cross",1,"a");
        var b=ItemChecks.File(Side.Dropbox,ConflictName.For(a.Path,Side.Local,a.Modified,settings.ComputerName,settings,1),1,"b");
        pc.Seed(a,[1]);db.Seed(b,[1]);var bound=SyncedEntries.From(a,b);await store.CommitAsync(pair.PairId,null,bound,null,null,ct);
        var folder=ItemChecks.File(Side.Local,b.Path,0,"stray",true);pc.Seed(folder,[]);
        var row=new Row(PathNames.Key(folder.Path),folder,b,null,[],null,RowContext.Neutral with {FirstRun=true,CompleteInventory=true});
        try { await RowExecution.ExecuteWithOutcomeAsync(pair,settings,_=>{},paths,row,[],false,pc,db,store,null!,null!,ct,null,null,false); }
        catch(ChangedUnderneathException) {}
        Check.Require(db.Items.TryGetValue(b.Path,out var kept) && kept.Entry==b && store.Records.Count==1 && store.Records.Values.Contains(bound),
            "An unbound row replaced or deleted a Dropbox file another binding owns");
        var marked=await ItemSync.BoundPeerAsync(pair,row,Side.Local,store,ct);
        Check.Require(Decide.For(marked,pair.FirstRun,DateTimeOffset.UtcNow,false) is {Kind:ActionKind.KeepBoth,Side:Side.Dropbox},
            "A folder against a file another binding owns did not keep both beside that file");
    }
    private static async Task CrossedCopiesAsync(CancellationToken ct)
    {
        var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var a=ItemChecks.File(Side.Local,"cross",1,"a");var d=ItemChecks.File(Side.Dropbox,a.Path,2,"d");
        string Label(Side side,Entry source)=>ConflictName.For(a.Path,side,source.Modified,settings.ComputerName,settings,1);
        var b=ItemChecks.File(Side.Dropbox,Label(Side.Local,a),3,"b");var c=ItemChecks.File(Side.Local,Label(Side.Dropbox,b),3,"c");
        pc.Seed(a,[1]);db.Seed(b,[3]);pc.Seed(c,[3]);db.Seed(d,[2]);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(a,b),null,null,ct);
        await store.CommitAsync(pair.PairId,null,SyncedEntries.From(c,d),null,null,ct);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool secondEntered=false;
        Task<EffectOutcome> Copy(Entry left,Entry right,bool first)
        {
            var row=new Row(left.Path,left,right,SyncedEntries.From(left,right),[],null,RowContext.Neutral);
            return new ItemLocks().RunAsync(pair,new(ActionKind.KeepBoth,row),[],async ()=>
            {
                if(first) await release.Task.WaitAsync(ct); else secondEntered=true;
                return await new KeepBoth().ApplyAsync(pair,settings,_=>{},paths,row,pc,db,store,ItemChecks.Population(pair,paths,pc,db,store),ct);
            },ct);
        }
        var first=Copy(a,b,true);var second=Copy(c,d,false);
        bool queued=!secondEntered && !second.IsCompleted;release.SetResult();
        var outcomes=await Task.WhenAll(first,second);
        Check.Require(queued && outcomes.All(x=>x==EffectOutcome.Applied) && store.OpenNotices.Count==2 && store.Records.Count==4 &&
            store.Records.Values.All(link=>pc.Items[link.LocalPath].Bytes.SequenceEqual(db.Items[link.DropboxPath].Bytes)),"Crossed conflicts did not settle all four versions");
    }

    private static async Task OccupiedMovesAsync(CancellationToken ct)
    {
        var pair=ItemChecks.Pair();var second=pair with {PairId="second",LocalRoot=pair.LocalRoot+"-other",Roots=null};var settings=ItemChecks.Settings;
        var remote=new FakeSide(Side.Dropbox);using var store=new InMemoryStateStore();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<EffectOutcome?> Move(PairConfig config,string target,string opposite,bool first)
        {
            var local=new FakeSide(Side.Local);byte value=first?(byte)1:(byte)4;var moved=ItemChecks.File(Side.Local,target,value,target+"-pc");local.Seed(moved,[value]);
            var oldPath=ConflictName.For(opposite,Side.Local,moved.Modified,settings.ComputerName,settings,1);
            var old=ItemChecks.File(Side.Dropbox,oldPath,value,target+"-remote");remote.Seed(old,[value]);remote.Seed(ItemChecks.File(Side.Dropbox,target,2,target+"-occupant"),[2]);
            var saved=SyncedEntries.From(moved with {Path=oldPath},old);await store.CommitAsync(config.PairId,null,saved,null,null,ct);
            var side=FolderDeleteChecks.Observe.On(local,(name,args)=>first && name==nameof(ISide.ReadOneAsync) && Equals(args[0],target) && ItemLocks.Busy(config,Side.Dropbox,oldPath)?Pause():null);
            async Task<Entry?> Pause(){entered.TrySetResult();await release.Task.WaitAsync(ct);return moved;}
            var paths=new PathScope(config,[config],DriveType.Fixed);
            return await RowExecution.ApplyAsync(config,settings,_=>{},paths,null,[new(Side.Local,moved,saved)],side,remote,store,ItemChecks.Population(config,paths,side,remote,store),(_,_,_,_)=>throw new InvalidOperationException(),ct);
        }
        var a=Move(pair,"x","y",true);await entered.Task.WaitAsync(ct);
        var b=Move(second,"y","x",false);
        var secondOld=ConflictName.For("x",Side.Local,ItemChecks.File(Side.Local,"y",4,"y-pc").Modified,settings.ComputerName,settings,1);
        bool queued=!b.IsCompleted && !ItemLocks.Busy(second,Side.Dropbox,secondOld);release.SetResult();
        var results=await Task.WhenAll(a,b);
        Check.Require(queued && results.All(x=>x==EffectOutcome.Applied) && store.OpenNotices.Count==2,"An unbound move target did not reserve conflict ownership before its keys");
    }

    private static async Task DeleteRecoveryAsync(CancellationToken ct)
    {
        foreach(bool crossed in new[]{true,false})
        {
            var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
            using var store=new InMemoryStateStore();var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            var victim=ItemChecks.File(Side.Local,"removed",1,"pc");var newer=ItemChecks.File(Side.Local,victim.Path,2,victim.Id);
            var other=ItemChecks.File(Side.Dropbox,"peer",3,"different");var old=SyncedEntries.From(victim,other with {Id="old"});
            pc.Seed(victim,[1]);await store.CommitAsync(pair.PairId,null,old,null,null,ct);
            var proof=FolderDeleteChecks.Admitted(pc,db);bool acknowledged=false;
            var report=new Change(Side.Local,ChangeKind.Changed,newer.Path,null,newer.Id,newer,true,false){ConsumeHeld=()=>acknowledged=true};
            pc.AfterDelete=_=>{pc.History[^1]=(newer,[2]);db.Seed(other,[3]);};
            var restored=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.AfterPublish=entry=>{if(entry.Path==victim.Path) restored.TrySetResult();};
            var locks=new ItemLocks();var label=ConflictName.For(other.Path,Side.Local,newer.Modified,settings.ComputerName,settings,1);
            var key=ItemLocks.Physical(pair,Side.Dropbox,label);var victimKey=ItemLocks.Physical(pair,Side.Local,victim.Path);
            using var silent=crossed?null:await locks.AcquireAsync([(Side.Dropbox,key,false)],ct);
            var next=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var holder=locks.RunAsync([(Side.Dropbox,crossed?key:key+"-other",false)],async ()=>
            {
                await next.Task.WaitAsync(ct);
                if(crossed) {using var grant=await locks.AcquireAsync([(Side.Local,victimKey,false)],ct);}
                return true;
            },ct,serial:true);
            var row=new Row(old.LocalKey,victim,null,old,[],victim.ContentHash,RowContext.Neutral);
            var action=new SyncAction(ActionKind.DeleteLocal,row);
            var deleting=locks.RunAsync(pair,action,[],()=>new Effects().ApplyAsync(pair,settings,_=>{},paths,action,pc,db,store,ItemChecks.Population(pair,paths,pc,db,store),(_,_,_,_)=>throw new InvalidOperationException(),ct,_=>[report],proof),ct);
            await restored.Task.WaitAsync(ct);silent?.Dispose();next.SetResult();await holder;
            Check.Require(await deleting==EffectOutcome.Pending && acknowledged && !store.OpenNotices.Any(n=>n.Kind==NoticeKind.PutBack) &&
                db.Items[label].Bytes.SequenceEqual(new byte[]{2}) && pc.Items[victim.Path].Bytes.SequenceEqual(new byte[]{2}) && store.Records.Count==2,
                "A completed delete failed to settle its restored newer version while another conflict held its label");
        }
    }

    private static async Task FolderPopulationAsync(CancellationToken ct)
    {
        foreach(bool conflict in new[]{false,true})
        {
            var pair=ItemChecks.Pair();var settings=ItemChecks.Settings;var paths=new PathScope(pair,[pair],DriveType.Fixed);
            using var store=new InMemoryStateStore();var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);
            var folder=ItemChecks.File(Side.Dropbox,"folder",0,"source",true);var child=ItemChecks.File(Side.Dropbox,"folder/child",1,"child");
            db.Seed(folder,[]);db.Seed(child,[1]);var file=conflict?ItemChecks.File(Side.Local,folder.Path,2,"pc"):null;
            if(file!=null) pc.Seed(file,[2]);
            var root=conflict?ConflictName.For(folder.Path,Side.Dropbox,folder.Modified,settings.ComputerName,settings,1):folder.Path;
            var at=PathNames.Child(root,"child");var locks=new ItemLocks();
            var row=new Row(folder.Path,file,folder,null,[],file?.ContentHash,RowContext.Neutral);
            var action=new SyncAction(conflict?ActionKind.KeepBoth:ActionKind.EnsureLocalFolder,row,Target:conflict?null:root,Side:Side.Local);
            Task<EffectOutcome> apply;
            using(await locks.AcquireAsync([(Side.Local,ItemLocks.Physical(pair,Side.Local,at),false)],ct))
            {
                apply=locks.RunAsync(pair,action,[],()=>new Effects().ApplyAsync(pair,settings,_=>{},paths,action,pc,db,store,ItemChecks.Population(pair,paths,pc,db,store),(_,_,_,_)=>throw new InvalidOperationException(),ct),ct);
                Check.Require(!apply.IsCompleted,"Population finished through a silently held child");
            }
            Check.Require(await apply==EffectOutcome.Applied && pc.Items[at].Bytes.SequenceEqual(new byte[]{1}) &&
                store.Records.Values.Single(b=>b.IsFolder).LocalPath==root && store.Records.Values.Single(b=>!b.IsFolder).LocalPath==at && pc.Items.Values.Count(v=>v.Entry.IsFolder)==1,
                "Population did not bind its child under the single committed folder");
        }
    }

    public static async Task RewrittenSourceAsync()
    {
        var pair=ItemChecks.Pair(); var settings=ItemChecks.Settings;
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var source=ItemChecks.File(Side.Local,"report.txt",1,"source") with {ContentHash=string.Empty};
        var peer=ItemChecks.File(Side.Dropbox,source.Path,2,"peer");
        pc.Seed(source,[1]); db.Seed(peer,[2]);
        var row=new Row(source.Path,source,peer,null,[],null,RowContext.Neutral);
        string Label(int ordinal)=>ConflictName.For(peer.Path,Side.Local,source.Modified,settings.ComputerName,settings,ordinal);
        var first=Label(1); var occupied=ItemChecks.File(Side.Dropbox,first,1,"occupied"); db.Seed(occupied,[1]);
        using var store=new InMemoryStateStore();
        Task<EffectOutcome> copy;
        using (await new ItemLocks().AcquireAsync(pair,new(ActionKind.KeepBoth,row,Target:first,Side:Side.Dropbox),[],default))
        {
            copy=new KeepBoth().ApplyAsync(pair,settings,_=>{},new(pair,[pair],DriveType.Fixed),row,pc,db,store,(_,_,_,_)=>throw new InvalidOperationException(),default,Side.Dropbox);
            Check.Require(!copy.IsCompleted && pc.Requests[nameof(ISide.ContentHashAsync)]!=0,"The source digest was not probed before the label grant");
            pc.Items[source.Path].Bytes[0]=3;
        }
        Check.Require(await copy==EffectOutcome.Applied && db.Items[first].Entry==occupied && db.Items[first].Bytes.SequenceEqual(new byte[]{1}) &&
            db.Items.TryGetValue(Label(2),out var fresh) && fresh.Bytes.SequenceEqual(new byte[]{3}) && store.Records.Values.Single()==SyncedEntries.From(source,fresh.Entry),
            "The edited source must link to its new Dropbox copy, leaving the occupied label unchanged");
    }

    public static Task CollisionRetryAsync() => CollisionRetryAsync(false);
    public static Task BoundCollisionRetryAsync() => CollisionRetryAsync(true);

    private static async Task CollisionRetryAsync(bool bound)
    {
        var pair=ItemChecks.Pair(); var paths=new PathScope(pair,[pair],DriveType.Fixed); using var store=new InMemoryStateStore();
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var selected=ItemChecks.File(Side.Local,"old",1,"selected"); var occupant=ItemChecks.File(Side.Local,"new",2,"occupant"); var peer=ItemChecks.File(Side.Dropbox,occupant.Path,1,"peer");
        pc.Seed(selected,[1]); pc.Seed(occupant,[2]); db.Seed(peer,[1]); var saved=SyncedEntries.From(selected,peer with {Path=selected.Path}); await store.CommitAsync(pair.PairId,null,saved,null,null,default);
        pc.Pages.Enqueue(new([],null,new(1,2))); db.Pages.Enqueue(new([],"after",null));
        Task<EffectOutcome> Attempt()=>Collisions.CollisionAsync(pair,ItemChecks.Settings,_=>{},paths,Side.Local,selected,occupant,peer,saved,pc,db,store,_=>[],(_,_,_,_)=>throw new InvalidOperationException(),(_,_,_,_)=>throw new InvalidOperationException(),default,f=>f.Local==new JournalPosition(1,2) && f.Dropbox=="after");
        var interrupted=new ChangedUnderneathException(selected.Path); pc.RecycleRefusals[selected.Path]=interrupted;
        try { await Attempt(); } catch(ChangedUnderneathException e) when(ReferenceEquals(e,interrupted)) { }
        var firstPc=pc.Items.Values.Single(i=>i.Entry!=selected && i.Entry!=occupant); var firstDb=db.Items.Values.Single(i=>i.Entry!=peer);
        Check.Require(pc.Items.ContainsKey(selected.Path) && store.Records.Values.Single()==saved && store.OpenNotices.Count==0,"First attempt did not stop between publication and settlement");
        if(bound)
        {
            var pcPartner=peer with {Path=firstPc.Entry.Path,Id="pc-partner"}; db.Seed(pcPartner,firstPc.Bytes);
            var dbPartner=occupant with {Path=firstDb.Entry.Path,Id="db-partner"}; pc.Seed(dbPartner,firstDb.Bytes);
            var pcOwner=SyncedEntries.From(firstPc.Entry,pcPartner); var dbOwner=SyncedEntries.From(dbPartner,firstDb.Entry);
            await store.CommitAsync(pair.PairId,null,pcOwner,null,null,default); await store.CommitAsync(pair.PairId,null,dbOwner,null,null,default);
            pc.RecycleRefusals.Clear(); var retry=await Attempt();
            var nextPc=pc.Items.Values.Single(i=>i.Entry!=occupant && i.Entry!=firstPc.Entry && i.Entry!=dbPartner); var nextDb=db.Items.Values.Single(i=>i.Entry!=peer && i.Entry!=firstDb.Entry && i.Entry!=pcPartner);
            Check.Require(retry==EffectOutcome.Applied && pc.Items[firstPc.Entry.Path]==firstPc && db.Items[firstDb.Entry.Path]==firstDb && pc.Items[dbPartner.Path].Entry==dbPartner && db.Items[pcPartner.Path].Entry==pcPartner &&
                store.Records.Values.ToHashSet().SetEquals([pcOwner,dbOwner,SyncedEntries.From(nextPc.Entry,peer),SyncedEntries.From(occupant,nextDb.Entry)]) && store.OpenNotices.Single().Cause==TextKey.InfoKeptBoth,"Retry adopted or changed independently bound copies");
            return;
        }
        pc.RecycleRefusals.Clear(); var result=await Attempt();
        Check.Require(result==EffectOutcome.Applied && pc.Items.Count==2 && db.Items.Count==2 && pc.Items[firstPc.Entry.Path].Entry==firstPc.Entry && db.Items[firstDb.Entry.Path].Entry==firstDb.Entry &&
            store.Records.Values.ToHashSet().SetEquals([SyncedEntries.From(firstPc.Entry,peer),SyncedEntries.From(occupant,firstDb.Entry)]) && store.OpenNotices.Single().Cause==TextKey.InfoKeptBoth,"Retry did not link the two earlier copies exactly once");
    }

    public static async Task RewrittenLabelAsync()
    {
        var pair=ItemChecks.Pair(); var settings=ItemChecks.Settings;
        var pc=new FakeSide(Side.Local); var db=new FakeSide(Side.Dropbox);
        var local=ItemChecks.File(Side.Local,"report.txt",1,"pc"); var peer=ItemChecks.File(Side.Dropbox,local.Path,2,"db");
        pc.Seed(local,[1]); db.Seed(peer,[2]);
        var row=new Row(local.Path,local,peer,null,[],local.ContentHash,RowContext.Neutral);
        string Label(int ordinal)=>ConflictName.For(local.Path,Side.Dropbox,peer.Modified,settings.ComputerName,settings,ordinal);
        var first=Label(1); var orphan=local with {Path=first,Id="orphan",ContentHash=string.Empty}; pc.Seed(orphan,[2]);
        using var store=new InMemoryStateStore();
        Task<EffectOutcome> copy;
        using (await new ItemLocks().AcquireAsync(pair,new(ActionKind.KeepBoth,row,Target:first,Side:Side.Local),[],default))
        {
            copy=new KeepBoth().ApplyAsync(pair,settings,_=>{},new(pair,[pair],DriveType.Fixed),row,pc,db,store,(_,_,_,_)=>throw new InvalidOperationException(),default,Side.Local);
            Check.Require(!copy.IsCompleted && pc.Requests[nameof(ISide.ReadOneAsync)]!=0,"The occupied label was not probed before waiting for its grant");
            pc.Items[first].Bytes[0]=3; // Same identity, length and visible timestamp; only the bytes change.
        }
        var second=Label(2);
        Check.Require(await copy==EffectOutcome.Applied && pc.Items[first].Entry==orphan && pc.Items[first].Bytes.SequenceEqual(new byte[]{3}) &&
            pc.Items.TryGetValue(second,out var valid) && valid.Bytes.SequenceEqual(new byte[]{2}) && store.Records.Values.Single()==SyncedEntries.From(valid.Entry,peer),
            "Reusing a stale digest linked an edited local label instead of preserving it and copying the peer");
    }

    /// <summary>A peer holds the actual selected physical label; publication and link settlement must wait for release.</summary>
    public static async Task LabelGrantAsync()
    {
        var pair=ItemChecks.Pair(); var settings=ItemChecks.Settings with {ComputerName="Test-PC"};
        var a=ItemChecks.File(Side.Local,"report.txt",1,"original-pc"); var b=ItemChecks.File(Side.Dropbox,a.Path,2,"original-cloud");
        var pc=new FakeSide(Side.Local);var db=new FakeSide(Side.Dropbox);pc.Seed(a,[1]);db.Seed(b,[2]);
        var row=new Row(a.Path,a,b,null,[],a.ContentHash,RowContext.Neutral); using var store=new InMemoryStateStore();
        var selected=ConflictName.For(a.Path,Side.Dropbox,b.Modified,settings.ComputerName,settings,1);
        var peerEntry=a with {Path=selected};var otherRow=new Row(selected,peerEntry,null,null,[],null,RowContext.Neutral);
        var entered=new TaskCompletionSource(); var release=new TaskCompletionSource();
        var hold=new ItemLocks().RunAsync(pair,new(ActionKind.Record,otherRow),[],async ()=>{entered.SetResult();await release.Task;return true;},default);
        await Task.WhenAny(hold,entered.Task); if (hold.IsCompleted) await hold;
        await entered.Task;
        var copy=new KeepBoth().ApplyAsync(pair,settings,_=>{},new(pair,[pair],DriveType.Fixed),row,pc,db,store,(_,_,_,_)=>throw new InvalidOperationException(),default,Side.Local);
        try { Check.Require(!copy.IsCompleted && pc.Requests[nameof(ISide.StageAsync)]==0 && !pc.Items.ContainsKey(selected) && store.Records.Count==0,"Conflict label published or settled while another physical grant held its selected path"); }
        finally { release.SetResult();await hold; }
        Check.Require(await copy==EffectOutcome.Applied && pc.Items[selected].Bytes.SequenceEqual(new byte[]{2}) && store.Records.Count==1,"Released conflict-label grant did not finish exactly one receiving leg");
    }

}
