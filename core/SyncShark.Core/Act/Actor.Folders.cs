using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    // Deleting a folder mirrors a deletion: the other side is already gone. A confirmed removal takes a side whose other side still holds a copy.
    private static bool Eligible(ItemRow r,Side side,bool removal=false) => (removal || (side==Side.Remote ? r.Local==null : r.Remote==null)) && Matches(r,side);
    private static bool Matches(ItemRow r,Side side)
    {
        if(r.Base is not {} b || r.Local?.Size<0 || r.Remote?.Size<0) return false;
        if(side==Side.Remote) return r.Remote is {} f && f.IsFolder==b.IsFolder && (b.RemoteId==null || b.RemoteId==f.Id) && (f.IsFolder || (f.Hash!=null && f.Hash==b.RemoteHash));
        return r.Local is {} l && l.IsFolder==b.IsFolder && b.LocalFileId==l.FileId && (l.IsFolder || (l.Size==b.LocalSize && l.MtimeTicks==b.LocalMtimeTicks));
    }
    private async Task<bool> SafeFolder(ItemRow root,Side side,bool caught,CancellationToken ct,List<Recorded>? removed=null)
    {
        var rules=scope();
        if(!caught || !MayDelete(root,side)) return false;
        // A dispatch removal of a folder with no record takes only an empty folder: excluded, ignored and unread content stays.
        if(root.Base==null && !KindChange(root) && !(side==Side.Local && await observed.IsDeletedNameAsync(pair.Id,root.Key,ct)) && !await Empty(root,side,ct)) return false;
        // A losing folder of a file-against-folder conflict with no record goes whole only when it holds nothing that is ignored or excluded.
        if(root.Base==null && KindChange(root) && await HoldsUnsynced(root.Path,side,ct)) return false;
        if(rules.HasRuleAtOrUnder(side,root.Key))
        {
            if(side==Side.Remote)
            {
                foreach(var rule in rules.Exclusions)
                    if(PrefixSet.ResponsibilityOverlaps(root.Key,PathNames.Key(rule.Path),true) &&
                        (await reader.ReadOneAsync(Remote(rule.Path),ct)).Facts!=null) return false;
            }
            else
            {
                // Observers filter protected children; check the actual PC directory before recycling it.
                using var target=new LocalWrites.Target(pair,On(root,side));
                LocalWrites.Check(target.Full,root.Local);
                if(Directory.EnumerateFileSystemEntries(target.Full).Any()) return false;
            }
        }
        return await Unchanged(root,side,ct,removed);
    }
    // True when the folder holds an ignored or excluded item at any depth, or cannot be read completely (unknown is never clear).
    private async Task<bool> HoldsUnsynced(string path,Side side,CancellationToken ct)
    {
        var rules=scope();
        try
        {
            if(side==Side.Local)
            {
                using var target=new LocalWrites.Target(pair,path);
                var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=0,IgnoreInaccessible=false};
                return new DirectoryInfo(target.Full).EnumerateFileSystemInfos("*",options).Any(e=>
                    rules.Excludes(path+"/"+Path.GetRelativePath(target.Full,e.FullName).Replace(Path.DirectorySeparatorChar,'/'),null,e is DirectoryInfo));
            }
            await foreach(var page in reader.ChildrenAsync(Remote(path),ct,retry:false))
            {
                foreach(var entry in page.Entries)
                {
                    var child=PathNames.Child(path,PathNames.Name(entry.Path));
                    if(entry.Facts==null) continue;
                    if(rules.Excludes(null,child,entry.Facts.IsFolder) || entry.Facts.IsFolder && await HoldsUnsynced(child,side,ct)) return true;
                }
                if(!page.HasMore) return false;
            }
            return true;
        }
        catch(Exception e) when(!ct.IsCancellationRequested && e is IOException or UnauthorizedAccessException or HttpRequestException) { return true; }
    }
    // A complete look: a full directory read, or every page of a Dropbox listing. An unread or partly listed folder is never empty.
    private async Task<bool> Empty(ItemRow root,Side side,CancellationToken ct)
    {
        if(side==Side.Local)
        {
            using var target=new LocalWrites.Target(pair,On(root,side));
            return !Directory.EnumerateFileSystemEntries(target.Full).Any();
        }
        await foreach(var page in reader.ChildrenAsync(Remote(On(root,side)),ct,retry:false))
        {
            if(page.Entries.Count!=0) return false;
            if(!page.HasMore) return true;
        }
        return false;
    }
    // Every observed descendant on the given side still matches its base, so one folder-level effect on that side carries exactly the synced subtree.
    // Null when the folder row changed since it was read: the loop decides it again next turn.
    internal async Task<bool?> MovesWhole(ItemRow root,ItemRow to,Side side,CancellationToken ct)
    {
        try { return await Unchanged(root,side,ct,arrival:to); } catch(ChangedUnderneathException) { return null; }
    }
    private async Task<bool> Unchanged(ItemRow root,Side side,CancellationToken ct,List<Recorded>? removed=null,ItemRow? arrival=null,bool removal=false)
    {
        var rules=scope();
        bool rootSeen=false;
        await foreach(var r in observed.SubtreeAsync(pair.Id,root.Key,ct))
        {
            if(r.Key==root.Key) { rootSeen=true; if(r.Local!=root.Local || r.Remote!=root.Remote || r.Base!=root.Base) throw new ChangedUnderneathException(root.Path); continue; }
            if(r.Local?.Size<0 || r.Remote?.Size<0) return false;
            if(r.Local==null && r.Remote==null && (arrival==null || r.Base==null)) continue;
            var kind = r.Local != null && r.Remote != null && r.Local.IsFolder != r.Remote.IsFolder ? null : r.Local?.IsFolder ?? r.Remote?.IsFolder;
            if(!rules.Ignores(r.Path,kind) && !Eligible(r,side,removal))
            {
                if(root.Base!=null || r.Base!=null || (side==Side.Local ? r.Remote!=null : r.Local!=null)) return false;
                if(!KindChange(root) && (side!=Side.Local || r.Local?.IsFolder!=true || !await observed.IsDeletedNameAsync(pair.Id,r.Key,ct))) return false;
            }
            removed?.Add(Done(new(Op.Record,r),null,null));
        }
        if(!rootSeen) throw new ChangedUnderneathException(root.Path);
        return true;
    }
    private async Task<Recorded?> Whole(Step s,Side side,bool caught,CancellationToken ct)
    {
        var r=s.Row; var removed=new List<Recorded>();
        if(!await SafeFolder(r,side,caught,ct,removed)) return caught && KindChange(r) ? Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers)) : null;
        if(side==Side.Local && removed.Any(x=>LocalWrites.Pointer(x.Read.Local))) return null;
        if(side==Side.Local) {using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:On(r,side))); using var t=new LocalWrites.Target(pair,On(r,side)); await LocalWrites.Recycle(t,r.Local!,ct);}
        else
        {
            var result=await DeleteRemoteFolder(s,ct);
            if(result?.Kind is not (RecordKind.Synced or RecordKind.Unbase)) return result;
        }
        await Record(removed,ct); return Deleted(s,side);
    }
    private async Task<Recorded?> DeleteRemoteFolder(Step s,CancellationToken ct)
    {
        IReadOnlyList<WriteResult> answer;
        try {using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:Side.Remote,WritePath:On(s.Row,Side.Remote))); answer=await writer.DeleteAsync([new(Remote(On(s.Row,Side.Remote)),null)],ct);}
        catch(Exception) when(!ct.IsCancellationRequested) {return Status(s,RecordKind.Lost);}
        if(answer.Count!=1) return Status(s,RecordKind.Lost);
        if(answer[0].Error is "too_many_files" or nameof(TextKey.FailDropboxTooManyFiles)) return null;
        if(answer[0].Outcome!=Outcome.Done) return RemoteError(s,answer[0]);
        return Deleted(s,Side.Remote);
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task<Recorded> FolderDelete(Step s,Side side,bool caught,CancellationToken ct,Func<Exception,bool> diskFull)
    {
        var r=s.Row;
        if(await Whole(s,side,caught,ct) is {} done) return done;
        if(!caught && (r.Base==null || KindChange(r))) return Status(s,RecordKind.Waiting);
        if(r.Base==null) return scope().Range(r.Key) is {OneSide:OneSidePolicy.MatchExactly} ? Status(s,RecordKind.Failed,nameof(TextKey.InfoFolderKept)) : Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
        var children=new List<Step>();
        await foreach(var child in observed.SubtreeAsync(pair.Id,r.Key,ct))
        {
            if(PathNames.Parent(child.Key)!=r.Key || !Eligible(child,side) || scope().Excludes(child.Path,child.Path,child.Base!.IsFolder)) continue;
            children.Add(new(s.Op,child));
        }
        var batch=new List<Recorded>();
        if(side==Side.Remote) await RemoteBatch(children.Where(c=>!c.Row.Base!.IsFolder).ToList(),batch,ct);
        foreach(var child in children.Where(c=>side==Side.Local || c.Row.Base!.IsFolder))
        {
            try {batch.Add(await One(child,caught,ct,diskFull,childOfRemoval:true));}
            catch(Exception e) when(diskFull(e))
            {
                try { await Record(batch,ct); }
                finally { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e); }
            }
            catch(Exception e) when(!ct.IsCancellationRequested) {batch.Add(Error(child,e,side));}
            Report(child,side,batch[^1]);
        }
        await Record(batch,ct);
        if(batch.Any(x=>x.Kind==RecordKind.Failed && x.Note==nameof(TextKey.RecycleFailed))) return Status(s,RecordKind.Failed,nameof(TextKey.RecycleFailed));
        if(batch.Any(x=>x.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Waiting or RecordKind.Failed)) return Status(s,RecordKind.Waiting);
        if(batch.Count!=0 && await Whole(s,side,caught,ct) is {} after) return after;
        if(!caught && await SafeFolder(r,side,true,ct)) return Status(s,RecordKind.Waiting);
        return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
    }
}
