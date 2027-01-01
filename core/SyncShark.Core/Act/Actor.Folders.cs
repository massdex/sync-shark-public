using SyncShark.Core.Store;
using static SyncShark.Core.Contracts.PairActivitySlot;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    // Deleting a folder mirrors a deletion: the other side is already gone. A confirmed removal takes only what both sides hold.
    private static bool Eligible(ItemRow r,Side side,bool removal=false) => removal ? BothHold(r,side) : (side==Side.Remote ? r.Local==null : r.Remote==null) && Matches(r,side);
    // One side of the item is there but could not be read.
    private static bool SideUnread(ItemRow r) => r.Local?.Size<0 || r.Remote?.Size<0;
    private static bool Matches(ItemRow r,Side side)
    {
        if(r.Base is not {} b || SideUnread(r)) return false;
        if(side==Side.Remote) return r.Remote is {} f && f.IsFolder==b.IsFolder && (b.RemoteId==null || b.RemoteId==f.Id) && (f.IsFolder || (f.Hash!=null && f.Hash==b.RemoteHash));
        return r.Local is {} l && l.IsFolder==b.IsFolder && b.LocalFileId==l.FileId && (l.IsFolder || (l.Size==b.LocalSize && l.MtimeTicks==b.LocalMtimeTicks));
    }
    private async Task<bool> SafeFolder(ItemRow root,Side side,bool caught,CancellationToken ct,List<Recorded>? removed=null)
    {
        if(!caught || !MayDelete(root,side)) return false;
        if(side==Side.Local) { if(MayHoldLeftOut(root)) return false; }
        else if(scope() is var rules && rules.HasRuleAtOrUnder(side,root.Key))
            foreach(var rule in rules.Exclusions)
                if(PrefixSet.ResponsibilityOverlaps(root.Key,PathNames.Key(rule.Path),true) &&
                    (await reader.ReadOneAsync(Remote(rule.Path),ct)).Facts!=null) return false;
        return await Unchanged(root,side,ct,removed);
    }
    // The pair's rules as they are saved at this moment: what is left out can have moved into the folder since the turn began.
    private PathScope SavedRules() => (savedScope ?? scope)();
    // Something is left out at or below the folder, and the folder is not empty. Observers filter protected children, so the actual PC directory is checked.
    private bool MayHoldLeftOut(ItemRow root) => SavedRules().HasRuleAtOrUnder(Side.Local,root.Key) && files.HasEntries(pair,On(root,Side.Local),root.Local);
    // A complete look: a full directory read, or every page of a Dropbox listing. An unread or partly listed folder is never empty.
    private async Task<bool> Empty(ItemRow root,Side side,CancellationToken ct)
    {
        if(side==Side.Local) return !files.HasEntries(pair,On(root,side));
        await foreach(var page in reader.ChildrenAsync(Remote(On(root,side)),ct,retry:false))
        {
            if(page.Entries.Any(e=>!StageNames.IsStage(PathNames.Name(e.Path)))) return false;
            if(!page.HasMore) return true;
        }
        return false;
    }
    internal bool CanName(string path)
    {
        try { files.CheckName(path); return true; }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailNameForbidden) { return false; }
    }
    // Every observed descendant on the given side still matches its base, so one folder-level effect on that side carries exactly the synced subtree.
    // Null when the folder row changed since it was read: the loop decides it again next turn.
    // With carries, what Dropbox added or edited in it goes along too when carries says so; it is asked once, for the first such item.
    internal async Task<bool?> MovesWhole(ItemRow root,ItemRow to,Side side,CancellationToken ct,Func<bool>? carries=null)
    {
        try { return await Unchanged(root,side,ct,arrival:to,carries:carries); } catch(ChangedUnderneathException) { return null; }
    }
    // Whether something in a synced folder that met a file is new or edited on the folder's own side: then both sides changed.
    private async Task<bool> BothChanged(ItemRow root,Side side,CancellationToken ct)
    {
        if(!KindChange(root) || root.Base is not {IsFolder:true}) return false;
        var rules=scope();
        return await observed.SubtreeAsync(pair.Id,root.Key,ct).AnyAsync(r=>r.Key!=root.Key && (side==Side.Local?r.Local?.IsFolder:r.Remote?.IsFolder) is {} folder
            && !SideUnread(r) && !Matches(r,side) && !rules.Excludes(r.Path,r.Path,folder),ct);
    }
    // At the old name of a folder renamed here: a readable or export-only item new in Dropbox, or a synced file with other content there.
    private static bool ChangedInDropbox(ItemRow r)
    {
        if(r is not {Local:null,Remote: {} f}) return false;
        var file=f is {IsFolder:false,Id.Length:>0,Rev.Length:>0,Hash.Length:>0,Size:>=0};
        if(r.Base is {} b) return file && !b.IsFolder && b.RemoteId==f.Id && b.RemoteHash!=null && b.RemoteHash!=f.Hash;
        return file || (f.IsFolder ? f is {Id.Length:>0,Size:>=0} : f.Size==RemoteFacts.NonDownloadable);
    }
    private async Task<bool> Unchanged(ItemRow root,Side side,CancellationToken ct,List<Recorded>? removed=null,ItemRow? arrival=null,bool removal=false,Func<bool>? carries=null)
    {
        var rules=scope(); bool? carried=null;
        // A file of Dropbox takes this folder's place: what only this device has in it, new or edited, goes to the bin with it.
        var loses=side==Side.Local && KindChange(root) && arrival==null && !removal;
        bool rootSeen=false;
        await foreach(var r in observed.SubtreeAsync(pair.Id,root.Key,ct))
        {
            if(r.Key==root.Key) { rootSeen=true; if(r.Local!=root.Local || r.Remote!=root.Remote || r.Base!=root.Base) throw new ChangedUnderneathException(root.Path); continue; }
            var kind = r.Local != null && r.Remote != null && r.Local.IsFolder != r.Remote.IsFolder ? null : r.Local?.IsFolder ?? r.Remote?.IsFolder;
            var ignored = rules.Ignores(r.Path,kind);
            if(arrival!=null && (ignored || rules.CoversKey(Side.Remote,r.Key))) continue; // What is left out or ignored goes along, whatever is stored of it.
            if(carries!=null && ChangedInDropbox(r)) { if(!(carried??=carries())) return false; continue; }
            if(SideUnread(r) && !ignored || removal && side==Side.Local && rootSeen && GoesByItem(r)) return false;
            if(r.Local==null && r.Remote==null && (arrival==null || r.Base==null)) continue;
            // Only the side that keeps the folder has it, and it was never synced: nothing of it is in the folder that goes.
            if(removal && r.Base==null && (side==Side.Local ? r.Local==null : r.Remote==null)) continue;
            if(!ignored && !Eligible(r,side,removal) && !(loses && r.Remote==null))
            {
                if(root.Base is {IsFolder:true} || r.Base!=null || (side==Side.Local ? r.Remote!=null : r.Local!=null)) return false;
                if(!KindChange(root) && (side!=Side.Local || r.Local?.IsFolder!=true || !await observed.IsDeletedNameAsync(pair.Id,r.Key,ct))) return false;
            }
            removed?.Add(Done(new(Op.Record,r),null,null));
        }
        if(!rootSeen) throw new ChangedUnderneathException(root.Path);
        return true;
    }
    // An item that one move of its folder cannot carry safely: a file without its content, or any recorded file when the bin takes the folder apart.
    private bool GoesByItem(ItemRow r) => LocalFacts.IsPointer(r.Local) ||
        files.TakesFoldersApart && r.Local is {IsFolder:false} && !scope().Ignores(r.Path,false);
    // A folder without recorded files goes into the bin. A bin that takes it apart gets each folder that holds nothing as an emptied one, the
    // innermost first, so what comes in while the bin works stays; one that still holds something, or is ignored, goes with it.
    private async Task<(string Entry,string Path)?> RecycleFolder(string path,LocalFacts expected,List<Recorded> under,CancellationToken ct)
    {
        if(!files.TakesFoldersApart) return await files.Recycle(pair,path,expected,ct);
        for(int i=under.Count-1; i>=0; i--)
            if(under[i].Read is {Local:{IsFolder:true} inner} child && !scope().Ignores(child.Path,true) && !files.HasEntries(pair,On(child,Side.Local),inner))
                await files.RecycleEmptied(pair,On(child,Side.Local),inner,ct);
        if(files.HasEntries(pair,path,expected)) return await files.Recycle(pair,path,expected,ct);
        await files.RecycleEmptied(pair,path,expected,ct);
        return null;
    }
    private async Task<Recorded?> Whole(Step s,Side side,bool caught,CancellationToken ct,bool replacement)
    {
        var r=s.Row; var removed=new List<Recorded>();
        Recorded? Kept()=>caught && KindChange(r) ? Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers)) : null;
        if(side==Side.Local)
        {
            var safe=await SafeFolder(r,side,caught,ct,removed);
            if(Stale) return Status(s,RecordKind.Waiting);
            if(!safe) return Kept();
            if(removed.Any(x=>GoesByItem(x.Read))) return null;
            using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:On(r,side)) {IsFolder=true});
            if (await RecycleFolder(On(r,side),r.Local!,removed,ct) is {} copy && !replacement)
            {
                var folders = new Dictionary<string,string> { [r.Key] = copy.Path };
                for (int i=0; i<removed.Count; i++)
                {
                    var child = removed[i].Read;
                    if (child.Local == null || !folders.TryGetValue(PathNames.Parent(child.Key), out var parent)) continue;
                    var path = PathNames.Child(parent, PathNames.Name(On(child, side)));
                    if (child.Local.IsFolder) folders.Add(child.Key, path);
                    else if (child.Remote == null) removed[i] = removed[i] with { Recovery = (copy.Entry, path) };
                }
            }
        }
        else
        {
            var result=await DeleteRemoteFolder(s,token=>SafeFolder(r,side,caught,token,removed),Kept,ct);
            if(result?.Kind is not (RecordKind.Synced or RecordKind.Unbase)) return result;
        }
        await Record(removed,CancellationToken.None); return Deleted(s,side);
    }
    // Every Dropbox delete that is asked again is sent here. A folder has no revision to bind its delete, so its contents are looked at only
    // once the wait is over, and its place is read last. Held is false when the look said no; only a full yes can have been sent.
    private async Task<(bool Held,WriteResult Answer)> SendDelete(string path,string id,string? revision,Func<CancellationToken,Task<bool>> look,Func<bool> wanted,CancellationToken ct)
    {
        var held=true; var asked=Task.FromResult(false); var lost=new WriteResult(Outcome.Lost,null,nameof(TextKey.FailDropboxOutcomeUnknown),null);
        async Task<bool> Ask(CancellationToken token)=>(held=await look(token)) && (revision!=null || (await reader.ReadOneAsync(path,token)).Facts?.Id==id) && wanted();
        IReadOnlyList<WriteResult> answer;
        try {answer=await writer.DeleteAsync([new(path,revision,revision==null?id:null,token=>asked=Ask(token))],ct);}
        catch(Exception e) when(!ct.IsCancellationRequested && !RemoteReadStoppedException.StopsPair(e) && asked is {IsCompletedSuccessfully:true,Result:true}) {return (true,lost);}
        await asked;
        // The pair stops here: only a delete that Dropbox confirmed still gets its answer.
        if(answer is not [{Outcome:Outcome.Done}]) ct.ThrowIfCancellationRequested();
        return (held,answer.Count==1 ? answer[0] : lost);
    }
    private async Task<Recorded?> DeleteRemoteFolder(Step s,Func<CancellationToken,Task<bool>> look,Func<Recorded?> kept,CancellationToken ct)
    {
        var place=On(s.Row,Side.Remote);
        using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:Side.Remote,WritePath:place) {IsFolder=true});
        var (held,answer)=await SendDelete(Address(place),s.Row.Remote!.Id,null,look,()=>!SavedRules().Excludes(null,place,true) && !Stale,ct);
        if(!held) return Stale ? Status(s,RecordKind.Waiting) : kept();
        if(answer.Error is nameof(TextKey.FailDropboxTooManyFiles)) { log.Result(s.Op.ToString(),nameof(TextKey.FailDropboxTooManyFiles),s.Row.Path); return null; }
        return answer.Outcome==Outcome.Done ? Deleted(s,Side.Remote) : RemoteError(s,answer);
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    // In a pending first sync a folder with no record goes item by item and only when a complete look then finds it empty, so excluded,
    // ignored and unread content stays; one with a record was synced and then deleted, as outside a first sync.
    // A losing conflict folder, on the PC any with nothing left out in it that a file of Dropbox replaces and in Dropbox one that never synced
    // as a folder, has its own items as its children. The whole-pair deleted-name folder is the one whole-folder case.
    // One below a folder that met a file goes item by item too when a rule lies in it, and stays without a notice of its own while it holds anything.
    private async Task<Recorded> FolderDelete(Step s,Side side,bool caught,CancellationToken ct,Func<Exception,bool> diskFull,bool loser=false,bool replacement=false,bool ownedRoot=false,bool below=false,bool? leftOutBelow=null)
    {
        var r=s.Row;
        // A folder with something left out in it stays, also in a first sync, so nothing in it goes for the file of Dropbox.
        if(side==Side.Local && KindChange(r) && MayHoldLeftOut(r)) return Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers));
        var perItem=below && scope().HasRuleAtOrUnder(Side.Remote,r.Key) || r.Base==null && scope().Range(r.Key) is {} range && !(range is {Path.Length:0,OneSide:OneSidePolicy.RespectDeletes} && side==Side.Local && r.Remote==null && await observed.IsDeletedNameAsync(pair.Id,r.Key,ct));
        replacement |= KindChange(r);
        loser|=KindChange(r) && (side==Side.Local || r.Base is not {IsFolder:true});
        if(side==Side.Remote && (await observed.MovedOutAsync(pair.Id,[r.Key],ct)).Count!=0) return Status(s,RecordKind.Refused); // Its own move takes that item along first, or the folder is back on the PC.
        // Without their records Dropbox's folder wins over the PC's file in the next turns, and all of it comes down. Where a choice of a first sync would decide that, all stays.
        if(side==Side.Remote && scope().Range(r.Key) is not ({OneSide:OneSidePolicy.CopyOnly} or {Differs:FirstRunPolicy.LocalWins}) && await BothChanged(r,side,ct))
        {
            await Record(await observed.SubtreeAsync(pair.Id,r.Key,ct).Where(x=>x.Base!=null).Select(x=>Status(new(s.Op,x),RecordKind.Unbase,x.Key==r.Key ? nameof(TextKey.InfoTieRemoteWon) : null)).ToListAsync(ct),ct);
            return Status(s,RecordKind.Refused); // Unlike Waiting it leaves the notice, which a choice of a first sync would not set again.
        }
        // What Dropbox moved out stays with the folders above it until its move ran, or as long as this device cannot use its new name.
        var moved=side==Side.Local ? await observed.MovedInDropboxAsync(pair.Id,r.Key,ct) : new Dictionary<string,long>();
        Recorded Held() { var soon=Status(s,RecordKind.Waiting); return soon with {NextTryMs=Math.Max(soon.NextTryMs,moved.Values.Min())}; }
        if(moved.ContainsKey(r.Key)) return Held();
        // A child can have moved even if the folder was deleted. What a parent's look found does not cover a folder below it,
        // so null asks again there and false stops once a full look found none.
        var leftOut=false;
#if WINDOWS
        leftOut=ownedRoot && side==Side.Remote && (LeftOutPlace(r,ct)!=null || (leftOutBelow ??
            await observed.SubtreeAsync(pair.Id,r.Key,ct,r.Key).AnyAsync(child=>LeftOutPlace(child,ct)!=null,ct)));
#endif
        if(!leftOut && !perItem && moved.Count==0 && await Whole(s,side,caught,ct,replacement) is {} done) return done;
        if(!caught && (r.Base==null || KindChange(r) || perItem)) return Status(s,RecordKind.Waiting);
        if(r.Base==null && !perItem && !loser) return await KeptFolder(s,side,ct);
        var children = await OwnedChildren(s, side, loser, ct); children.RemoveAll(c=>moved.ContainsKey(c.Row.Key));
        bool Folder(Step c) => (side==Side.Local?c.Row.Local?.IsFolder:c.Row.Remote?.IsFolder)==true;
        var batch=new List<Recorded>();
        if(side==Side.Remote) await RemoteBatch(children.Where(c=>!Folder(c)).ToList(),batch,ct,ownedRoot,admitted:true);
        try
        {
            foreach(var child in children.Where(c=>side==Side.Local || Folder(c)))
            {
                // A Save can interrupt the walk. Even in a fresh turn a child may still be awaiting its scan.
                if(Excluded(child) || scope().Range(child.Row.Key) is {Scanned:false}) {batch.Add(Status(child,RecordKind.Waiting)); continue;}
                Exception? error=null;
                using var file=new PairActivitySlot.WorkingFile();
                try {batch.Add(side==Side.Remote
                    ? await FolderDelete(child,side,caught,ct,diskFull,loser,replacement,ownedRoot,below,leftOut ? null : false)
                    : await One(child,file,caught,ct,diskFull,childOfRemoval:true,ownedRoot:ownedRoot,loser:loser,replacement:replacement,below:below));}
                catch(Exception e) when(!diskFull(e) && !ct.IsCancellationRequested) {error=e; batch.Add(Error(child,e,side));}
                Report(child,side,batch[^1],error);
            }
        }
        // However the items end, what is in the bin gets its record and its recovery entry. At a stop only what is done is recorded.
        finally { await Record(ct.IsCancellationRequested ? batch.Where(x=>x.Kind is RecordKind.Synced or RecordKind.Unbase).ToList() : batch,CancellationToken.None); }
        if(batch.Any(x=>x.Kind==RecordKind.Failed && x.Note==nameof(TextKey.RecycleFailed))) return Status(s,RecordKind.Failed,nameof(TextKey.RecycleFailed));
        if(moved.Count!=0) return Held();
        if(batch.Any(x=>x.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Waiting or RecordKind.Failed))
        {
            var soon=Status(s,RecordKind.Waiting);
            // Walked before what is below it is due again, the folder would look at all of it, or start a failed download, at once.
            return soon with {NextTryMs=batch.Where(x=>side==Side.Local ? x.Kind is RecordKind.Refused or RecordKind.Waiting or RecordKind.Failed : x.Kind==RecordKind.Waiting && x.Read.Remote?.IsFolder==true || x.Kind==RecordKind.Failed &&
                SavedNotice.Read(x.Note).Reason is nameof(TextKey.DownloadIncomplete) or nameof(TextKey.FailLocalUnreadable) or nameof(TextKey.FailLocalNoSpace)).Select(x=>x.NextTryMs).Append(soon.NextTryMs).Max()};
        }
        if(perItem) return await EmptiedFolder(s,side,below,ct);
        if((leftOut || batch.Count!=0) && await Whole(s,side,caught,ct,replacement) is {} after) return after;
        if(!caught && await SafeFolder(r,side,true,ct)) return Status(s,RecordKind.Waiting);
        return await KeptFolder(s,side,ct);
    }
    // A kept folder counts as new and is made again on the other side, so it is kept only once no file in it can still go by its own decision,
    // and on the device not while an item that Dropbox had is unread. A skipped item, such as a link, is never read: neither
    // it nor what is still stored below it from before holds the folder.
    private async Task<Recorded> KeptFolder(Step s,Side side,CancellationToken ct)
    {
        // Dropbox keeps this folder while a file of the PC has the name of a folder above. Without its record it would count as new, and Dropbox would win.
        if(side==Side.Remote) foreach(var above in PathNames.Ancestors(s.Row.Key))
            if(await At(above,ct) is {} folder && KindChange(folder)) return Status(s,RecordKind.Refused);
        var skipped=new PrefixSet(); // The rows come in the order of their keys, so a folder before what is below it.
        await foreach(var r in observed.SubtreeAsync(pair.Id,s.Row.Key,ct))
            if(side==Side.Local && r.Local?.Size<0 && LocalFacts.IsSkipped(r.LastError)) skipped.Add(r.Key);
            else if(r.Local is {} l && !scope().Excludes(r.Path,r.Path,l.IsFolder) && (side==Side.Remote
                // Held at its old name while its new place cannot be read: its own move takes it along first.
                ? r.Remote!=null && l.Size<0
                : r.Remote==null && (l.Size<0 || !l.IsFolder) && !skipped.Covers(r.Key) &&
                    (r.Base is {} b ? l.Size<0 || !b.IsFolder && b.LocalFileId==l.FileId && b.LocalSize==l.Size : await observed.IsDeletedNameAsync(pair.Id,r.Key,ct))))
                return Status(s,RecordKind.Refused);
        return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
    }
    // Sorts behind the keys below a folder: the last code point, which the subtree query ends with too.
    private const string BehindChildren="/\U0010FFFF";
    private async Task<List<Step>> OwnedChildren(Step s, Side side, bool loser, CancellationToken ct)
    {
        var r = s.Row;
        var children=new List<Step>();
        var rules=side==Side.Local ? SavedRules() : null;
        // Its own children only: after each child folder's first item the reading goes on behind that folder.
        for(string? after=string.Empty; after!=null;)
        {
            var from=after;
            after=null;
            await foreach(var child in observed.SubtreeAsync(pair.Id,r.Key,ct,from))
            {
                if(child.Key==r.Key) continue;
                if(PathNames.Parent(child.Key)!=r.Key)
                {
                    var behind=child.Key[..child.Key.IndexOf('/',r.Key.Length+1)]+BehindChildren;
                    if(behind==from) continue; // Its name starts with that last code point itself.
                    after=behind;
                    break;
                }
                // Unread or export-only items are never admitted: unknown is never removable.
                var mine=Eligible(child,side) || loser && (side==Side.Local || child.Base==null) && !SideUnread(child) &&
                    (side==Side.Local ? child.Local!=null && child.Remote==null : child.Remote!=null && child.Local==null);
                var folder=(side==Side.Local?child.Local?.IsFolder:child.Remote?.IsFolder)??false;
                if(mine && !scope().Excludes(child.Path,child.Path,folder) && rules?.Excludes(child.Path,null,folder)!=true) children.Add(new(s.Op,child));
            }
        }
        return children;
    }
    // The folder's own effect after its items: only when a complete look finds it empty; otherwise it is held with its notice, or without one below a folder that met a file.
    private async Task<Recorded> EmptiedFolder(Step s,Side side,bool below,CancellationToken ct)
    {
        var r=s.Row;
        Recorded Kept()=>below ? Status(s,RecordKind.Refused) : Status(s,RecordKind.Failed,KindChange(r) ? nameof(TextKey.FailKindDiffers) : nameof(TextKey.InfoFolderKept));
        if(side==Side.Remote) return await DeleteRemoteFolder(s,token=>Empty(r,side,token),Kept,ct) ?? Status(s,RecordKind.Waiting);
        var empty=await Empty(r,side,ct);
        if(Stale) return Status(s,RecordKind.Waiting);
        if(!empty) return Kept();
        using(PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:On(r,side)) {IsFolder=true})) await files.RecycleEmptied(pair,On(r,side),r.Local!,ct);
        return Deleted(s,side);
    }
}
