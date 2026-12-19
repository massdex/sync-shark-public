using SyncShark.Core.Store;
using static SyncShark.Core.Contracts.PairActivitySlot;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    internal static async Task<WriteResult> CreateFolderAsync(IRemoteWriter writer,string path,CancellationToken ct) =>
        (await writer.CreateFoldersAsync([path],ct)).Single();

    private async Task EnsureParents(List<Step> remote,List<Recorded> results,HashSet<(Side,string)> failed,HashSet<string> ensured,CancellationToken ct)
    {
        var parents=remote.SelectMany(s=>PathNames.Ancestors(s.Row.Path)).DistinctBy(PathNames.Key).Where(p=>!ensured.Contains(PathNames.Key(p)))
            .GroupBy(p=>p.Count(c=>c=='/')).OrderBy(g=>g.Key);
        foreach(var depth in parents)
        {
            var names=depth.Where(p=>!PathNames.Ancestors(p).Any(a=>failed.Contains((Side.Remote,PathNames.Key(a))))).ToArray();
            var missing=new List<string>();
            foreach(var name in names)
            {
                var k=PathNames.Key(name);
                await using var rows=observed.SubtreeAsync(pair.Id,k,ct).GetAsyncEnumerator(ct);
                if(await rows.MoveNextAsync() && rows.Current.Key==k && rows.Current.Remote is { IsFolder:true, Size:>=0 }) ensured.Add(k);
                else missing.Add(name);
            }
            names=missing.ToArray();
            if(names.Length==0) continue;
            try
            {
                using var create=Show(new(PairActivityKind.CreateFolder,WriteSide:Side.Remote,WritePath:names.Length==1?names[0]:null,ItemCount:names.Length)
                    {Reason=Text.Get(TextKey.ReasonParent)});
                IReadOnlyList<WriteResult> replies;
                try { replies=await writer.CreateFoldersAsync(names.Select(Remote).ToArray(),ct); }
                catch (Exception error) {
                    if (error is not HttpRequestException { StatusCode:System.Net.HttpStatusCode.TooManyRequests } && !Limited(error.Data[typeof(WriteResult)] as WriteResult))
                        foreach (var name in names) log.Result(nameof(EnsureParents),nameof(Outcome.Lost),name,error.GetType().Name);
                    throw;
                }
                ReportParents(names, replies);
                if(replies.Count!=names.Length || replies.Any(r=>r.Outcome==Outcome.Lost)) { Relist(); ct.ThrowIfCancellationRequested(); }
                for(int i=0;i<names.Length;i++)
                    if(replies.Count==names.Length && (replies[i].Outcome==Outcome.Done || replies[i] is {Outcome:Outcome.Changed,Facts.IsFolder:true})) ensured.Add(PathNames.Key(names[i]));
                    else failed.Add((Side.Remote,PathNames.Key(names[i])));
            }
            catch(Exception) when(!ct.IsCancellationRequested) { Relist(); throw; }
        }
        remote.RemoveAll(s=> {if(!PathNames.Ancestors(s.Row.Path).Any(a=>failed.Contains((Side.Remote,PathNames.Key(a))))) return false;
            results.Add(Status(s,RecordKind.Waiting)); return true;});
    }

    private void ReportParents(string[] names, IReadOnlyList<WriteResult> replies)
    {
        for (int i=0; i<names.Length; i++) {
            var reply = replies.Count == names.Length ? replies[i] : null;
            if (Limited(reply) || reply == WriteResult.Cancelled) continue;
            if (reply is null or { Outcome:Outcome.Lost or Outcome.Transient })
                log.Result(nameof(EnsureParents),reply?.Outcome == Outcome.Transient ? nameof(RecordKind.Waiting) : nameof(Outcome.Lost),names[i]);
            else appLog.Result(nameof(EnsureParents),reply.Outcome.ToString(),names[i],reply is {Outcome:Outcome.Changed,Facts.IsFolder:true} ? pair.Id + " " + LogLine.Folder : pair.Id);
        }
    }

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
                if(files.HasEntries(pair,On(root,side),root.Local)) return false;
            }
        }
        return await Unchanged(root,side,ct,removed);
    }
    // A complete look: a full directory read, or every page of a Dropbox listing. An unread or partly listed folder is never empty.
    private async Task<bool> Empty(ItemRow root,Side side,CancellationToken ct)
    {
        if(side==Side.Local) return !files.HasEntries(pair,On(root,side));
        await foreach(var page in reader.ChildrenAsync(Remote(On(root,side)),ct,retry:false))
        {
            if(page.Entries.Count!=0) return false;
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
    private async Task<Recorded?> Whole(Step s,Side side,bool caught,CancellationToken ct,bool replacement)
    {
        var r=s.Row; var removed=new List<Recorded>();
        if(!await SafeFolder(r,side,caught,ct,removed)) return caught && KindChange(r) ? Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers)) : null;
        if(side==Side.Local && removed.Any(x=>LocalFacts.IsPointer(x.Read.Local))) return null;
        if(side==Side.Local)
        {
            using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:On(r,side)) {IsFolder=true});
            if (await files.Recycle(pair,On(r,side),r.Local!,ct) is {} copy && !replacement)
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
            var result=await DeleteRemoteFolder(s,ct);
            if(result?.Kind is not (RecordKind.Synced or RecordKind.Unbase)) return result;
        }
        await Record(removed,ct); return Deleted(s,side);
    }
    private async Task<Recorded?> DeleteRemoteFolder(Step s,CancellationToken ct)
    {
        IReadOnlyList<WriteResult> answer;
        try {using var removing=PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:Side.Remote,WritePath:On(s.Row,Side.Remote)) {IsFolder=true}); answer=await writer.DeleteAsync([new(Remote(On(s.Row,Side.Remote)),null)],ct);}
        catch(Exception) when(!ct.IsCancellationRequested) {return Status(s,RecordKind.Lost);}
        if(answer.Count!=1) return Status(s,RecordKind.Lost);
        if(answer[0].Error is nameof(TextKey.FailDropboxTooManyFiles)) { log.Result(s.Op.ToString(),nameof(TextKey.FailDropboxTooManyFiles),s.Row.Path); return null; }
        if(answer[0].Outcome!=Outcome.Done) return RemoteError(s,answer[0]);
        return Deleted(s,Side.Remote);
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    // In a pending first sync a folder goes item by item and only when a complete look then finds it empty, so excluded, ignored and unread
    // content stays; a losing conflict folder's own items are its children. The whole-pair deleted-name folder is the one whole-folder case.
    private async Task<Recorded> FolderDelete(Step s,Side side,bool caught,CancellationToken ct,Func<Exception,bool> diskFull,bool loser=false,bool replacement=false)
    {
        var r=s.Row;
        var perItem=scope().Range(r.Key) is {} range && !(range is {Path.Length:0,OneSide:OneSidePolicy.RespectDeletes} && side==Side.Local && r.Base==null && r.Remote==null && await observed.IsDeletedNameAsync(pair.Id,r.Key,ct));
        replacement |= KindChange(r);
        loser|=perItem && KindChange(r);
        if(!perItem && await Whole(s,side,caught,ct,replacement) is {} done) return done;
        if(!caught && (r.Base==null || KindChange(r) || perItem)) return Status(s,RecordKind.Waiting);
        if(r.Base==null && !perItem) return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
        var children = await OwnedChildren(s, side, loser, ct);
        bool Folder(Step c) => (side==Side.Local?c.Row.Local?.IsFolder:c.Row.Remote?.IsFolder)==true;
        var batch=new List<Recorded>();
        if(side==Side.Remote) await RemoteBatch(children.Where(c=>!Folder(c)).ToList(),batch,ct,admitted:true);
        foreach(var child in children.Where(c=>side==Side.Local || Folder(c)))
        {
            Exception? error=null;
            using var file=new PairActivitySlot.WorkingFile();
            try {batch.Add(await One(child,file,caught,ct,diskFull,childOfRemoval:true,loser:loser,replacement:replacement));}
            catch(Exception e) when(diskFull(e))
            {
                try { await Record(batch,ct); }
                finally { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e); }
            }
            catch(Exception e) when(!ct.IsCancellationRequested) {error=e; batch.Add(Error(child,e,side));}
            Report(child,side,batch[^1],error);
        }
        await Record(batch,ct);
        if(batch.Any(x=>x.Kind==RecordKind.Failed && x.Note==nameof(TextKey.RecycleFailed))) return Status(s,RecordKind.Failed,nameof(TextKey.RecycleFailed));
        if(batch.Any(x=>x.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Waiting or RecordKind.Failed)) return Status(s,RecordKind.Waiting);
        if(perItem) return await EmptiedFolder(s,side,ct);
        if(batch.Count!=0 && await Whole(s,side,caught,ct,replacement) is {} after) return after;
        if(!caught && await SafeFolder(r,side,true,ct)) return Status(s,RecordKind.Waiting);
        return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
    }
    private async Task<List<Step>> OwnedChildren(Step s, Side side, bool loser, CancellationToken ct)
    {
        var r = s.Row;
        var children=new List<Step>();
        await foreach(var child in observed.SubtreeAsync(pair.Id,r.Key,ct))
        {
            // Unread or export-only items are never admitted: unknown is never removable.
            var mine=Eligible(child,side) || loser && child.Base==null && !(child.Local?.Size<0 || child.Remote?.Size<0) &&
                (side==Side.Local ? child.Local!=null && child.Remote==null : child.Remote!=null && child.Local==null);
            if(PathNames.Parent(child.Key)!=r.Key || !mine || scope().Excludes(child.Path,child.Path,(side==Side.Local?child.Local?.IsFolder:child.Remote?.IsFolder)??false)) continue;
            children.Add(new(s.Op,child));
        }
        return children;
    }
    // The folder's own effect after its items: only when a complete look finds it empty; otherwise it is held with its notice.
    private async Task<Recorded> EmptiedFolder(Step s,Side side,CancellationToken ct)
    {
        var r=s.Row;
        if(!await Empty(r,side,ct)) return Status(s,RecordKind.Failed,KindChange(r) ? nameof(TextKey.FailKindDiffers) : nameof(TextKey.InfoFolderKept));
        if(side==Side.Remote) return await DeleteRemoteFolder(s,ct) ?? Status(s,RecordKind.Waiting);
        using(PairActivitySlot.Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:On(r,side)) {IsFolder=true})) await files.Recycle(pair,On(r,side),r.Local!,ct);
        return Deleted(s,side);
    }
}
