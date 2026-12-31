using static SyncShark.Core.Contracts.PairActivitySlot;
using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    private async Task EnsureParents(List<Step> remote,List<Recorded> results,Dictionary<(Side,string),string?> failed,HashSet<string> ensured,CancellationToken ct)
    {
        var parents=remote.SelectMany(s=>PathNames.Ancestors(s.Row.Path)).DistinctBy(PathNames.Key).Where(p=>!ensured.Contains(PathNames.Key(p)))
            .GroupBy(p=>p.Count(c=>c=='/')).OrderBy(g=>g.Key);
        foreach(var depth in parents)
        {
            var names=await MissingFolders(depth,failed,ensured,ct);
            if(names.Length==0) continue;
            try
            {
                using var create=Show(new(PairActivityKind.CreateFolder,WriteSide:Side.Remote,WritePath:names.Length==1?names[0]:null,ItemCount:names.Length)
                    {Reason=Text.Get(TextKey.ReasonParent)});
                IReadOnlyList<WriteResult> replies;
                try { replies=await writer.CreateFoldersAsync(names.Select(Remote).ToArray(),ct); }
                catch (Exception error) {
                    if (error is not HttpRequestException { StatusCode:System.Net.HttpStatusCode.TooManyRequests } && !Limited((error as RefusedReadException)?.Reply))
                        foreach (var name in names) log.Result(nameof(EnsureParents),nameof(Outcome.Lost),name,error.GetType().Name);
                    throw;
                }
                ReportParents(names, replies);
                if(replies.Count!=names.Length || replies.Any(r=>r.Outcome==Outcome.Lost)) { Relist(); ct.ThrowIfCancellationRequested(); }
                for(int i=0;i<names.Length;i++)
                    if(replies.Count==names.Length && (replies[i].Outcome==Outcome.Done || replies[i] is {Outcome:Outcome.Changed,Facts.IsFolder:true})) ensured.Add(PathNames.Key(names[i]));
                    else failed[(Side.Remote,PathNames.Key(names[i]))]=replies.Count==names.Length ? NameRefused(replies[i].Error) : null;
            }
            catch(Exception) when(!ct.IsCancellationRequested) { Relist(); throw; }
        }
        remote.RemoveAll(s=> {if(BelowFailed(s,s.Row.Path,Side.Remote,failed) is not {} below) return false;
            results.Add(Report(s,Side.Remote,below)); return true;});
    }

    // The folders of one depth that Dropbox has to make. One that it has is ensured, and one that it cannot get has failed.
    private async Task<string[]> MissingFolders(IEnumerable<string> depth,Dictionary<(Side,string),string?> failed,HashSet<string> ensured,CancellationToken ct)
    {
        var names=depth.Where(p=>!PathNames.Ancestors(p).Any(a=>failed.ContainsKey((Side.Remote,PathNames.Key(a))))).ToArray();
        var missing=new List<string>();
        foreach(var name in names)
        {
            var k=PathNames.Key(name);
            var row=await At(k,ct);
            // An upload to the intended name would recreate a folder still at its intermediate name.
            if (row is { Remote.IsFolder: true, RemoteName: { } remote } &&
                PathNames.CaseHopOf(remote, settings.CaseRenameSuffix) is { } original && PathNames.Same(original, PathNames.Name(name)))
                failed[(Side.Remote, k)] = NameRefused(row.LastError);
            else if (row is { Remote: { IsFolder: true, Size: >= 0 } }) ensured.Add(k);
            else if(RelativePaths.IsRespelled(name)) failed[(Side.Remote,k)]=nameof(TextKey.FailNameForbidden);
            else if(row!=null && KindChange(row)) failed[(Side.Remote,k)]=null; // Dropbox has a file there: what is below waits with the folder.
            else missing.Add(name);
        }
        return missing.ToArray();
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

    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task RemoteBatch(List<Step> steps,List<Recorded> results,CancellationToken ct,bool ownedRoot=false,bool admitted=false,Dictionary<Step,WriteResult?>? received=null)
    {
        if(steps.Count==0) return;
        var working=new List<WorkingFile?>();
        var op=steps[0].Op;
        var sent=new List<Step>();
        var uploads=new List<UploadItem>();
        var paths=new List<string>();
        var moves=new List<MoveItem>();
        var deletes=new List<DeleteItem>();
        try
        {
            foreach(var s in steps)
            {
                ct.ThrowIfCancellationRequested();
                var r=s.Row;
                try
                {
#if WINDOWS
                    // An online-only file goes up with the bytes of the Dropbox version it stands for.
                    if(op==Op.Upload && LocalFacts.IsPointer(r.Local))
                    {
                        var path=On(r,Side.Local);
                        using var fetching=Show(new(PairActivityKind.Download,Side.Remote,Side.Local,path,path));
                        r=r with {Local=await Fetched(path,r.Local,null,ct)};
                    }
                    if(op==Op.DeleteRemote && ownedRoot) FillLeftOut(r,ct);
#endif
                    PrepareRemote(s,r,op,admitted,results,sent,working,uploads,paths,moves,deletes,nameof(steps));
                }
                catch(Exception e) when(!ct.IsCancellationRequested && !InsufficientSpaceException.IsDiskFull(e))
                {
                    if(received!=null) {
                        received[s]=new(Outcome.Permanent,null,null,null);
                        continue;
                    }
                    var side=op==Op.Upload?Side.Local:Side.Remote;
                    results.Add(Report(s,side,Error(s,e,side),e));
                }
            }
            if(sent.Count==0) return;
            await Submit(sent,working,uploads,paths,moves,deletes,results,ct,ownedRoot,received);
        }
        finally {
            foreach(var file in working) file?.Dispose();
            foreach(var u in uploads) u.Content.Dispose();
        }
    }
    private void PrepareRemote(Step s,ItemRow r,Op op,bool admitted,List<Recorded> results,List<Step> sent,List<WorkingFile?> working,
        List<UploadItem> uploads,List<string> paths,List<MoveItem> moves,List<DeleteItem> deletes,string parameter)
    {
        var destination=On(r,Side.Remote);
        var path=op==Op.RenameRemote ? Remote(destination) : Address(destination); // That rename is sent by id.
        WorkingFile? file=null;
        switch(op)
        {
            case Op.Upload:
                if(r.Remote is {Rev:null} || r.Remote?.IsFolder==true) {
                    results.Add(Status(s,RecordKind.Refused));
                    return;
                }
                var source=On(r,Side.Local);
                uploads.Add(new(new LocalReadStream(()=>Excluded(s) ? throw new ChangedUnderneathException(source) : files.Source(pair,source,r.Local),r.Local!.Size),path,r.Remote?.Rev,r.Local,source,destination,file=new(),
                    Together:r.Tries==0)); // After a counted try a file goes by itself, so that one bad file does not hold up others again.
                break;
            case Op.DeleteRemote:
                if(!(admitted || MayDelete(r,Side.Remote)) || r.Remote is not {IsFolder:false,Rev:not null}) {
                    results.Add(Status(s,RecordKind.Refused));
                    return;
                }
                deletes.Add(new(path,r.Remote.Rev,Confirm:ConfirmDelete));
                break;
            case Op.CreateRemoteFolder:
                paths.Add(path);
                break;
            case Op.MoveRemote: case Op.RenameCaseRemote: case Op.RenameRemote:
                moves.Add(new(path,Address(s.Target!),op==Op.RenameRemote ? r.Remote!.Id : null));
                break;
            default: throw new ArgumentOutOfRangeException(parameter);
        }
        working.Add(file);
        sent.Add(s);
    }
    private static IDisposable? Submitted(Op op,List<Step> sent) {
        if(op==Op.Upload) return null;
        var kind=op.IsMove()?PairActivityKind.Move:op==Op.DeleteRemote?PairActivityKind.Delete:PairActivityKind.CreateFolder;
        var path=sent.Count==1?On(sent[0].Row,Side.Remote):null;
        return Show(new(kind,kind==PairActivityKind.Move?Side.Remote:null,Side.Remote,
            kind==PairActivityKind.Move?path:null,kind==PairActivityKind.Move?(sent.Count==1?sent[0].Target:null):path,ItemCount:sent.Count) {
                IsFolder=sent.Count==1 && kind is PairActivityKind.Move or PairActivityKind.Delete ? sent[0].Row.Remote?.IsFolder : null,
                Reason=sent.Count==1 && op is Op.MoveRemote or Op.RenameCaseRemote ? Text.Get(TextKey.ReasonChangedLocal) : null });
    }
    private async Task Submit(List<Step> sent,List<WorkingFile?> working,List<UploadItem> uploads,List<string> paths,List<MoveItem> moves,List<DeleteItem> deletes,List<Recorded> results,CancellationToken ct,bool ownedRoot,Dictionary<Step,WriteResult?>? received,List<FileVersion>? copied=null)
    {
        var op=sent[0].Op;
        IReadOnlyList<WriteResult> replies;
        try
        {
            using var group=Submitted(op,sent);
            if(received==null && (op.IsMove() || op==Op.DeleteRemote))
                for(int i=0;i<sent.Count;i++)
                    if(sent[i].Row.Remote?.IsFolder==false) {
                        WorkingFile file=new();
                        working[i]=file;
                        var path=On(sent[i].Row,Side.Remote);
                        file.Start(op,sent[i].Target ?? path,op.IsMove()?path:null);
                    }
            replies=op switch {
#if WINDOWS
                Op.Upload when copied!=null=>await SendCopies(sent,moves,copied,ct),
#endif
                Op.Upload=>await writer.UploadAsync(uploads,ct),Op.DeleteRemote=>await writer.DeleteAsync(deletes,ct),Op.RenameCaseRemote=>await RenameCase(moves,ct),Op.MoveRemote or Op.RenameRemote=>await writer.MoveAsync(moves,ct),_=>await writer.CreateFoldersAsync(paths,ct)};
            if(ct.IsCancellationRequested && replies.Any(r => r.Outcome==Outcome.Lost)) Relist();
            if(replies.Count!=sent.Count) {
                ct.ThrowIfCancellationRequested();
                throw new InvalidDataException();
            }
        }
        catch(Exception e) when(!ct.IsCancellationRequested && !RemoteReadStoppedException.StopsPair(e)) { replies=[]; }
        var before=results.Count;
        RecordReplies(op,sent,working,uploads,results,replies,ownedRoot,received,copied);
        if(!ct.IsCancellationRequested) return;
        // The pair stops here, and nobody records the group any more: what Dropbox has confirmed is recorded now.
        await RecordGroup(results.Skip(before).Where(Confirmed).ToList(),ownedRoot,CancellationToken.None);
        ct.ThrowIfCancellationRequested();
    }
    // Dropbox changes capitals in two renames. The feed reads nothing until both have ended, and then goes on from where it stood: so it is never told of the name in between as one that is there.
    private async Task<IReadOnlyList<WriteResult>> RenameCase(List<MoveItem> moves,CancellationToken ct)
    {
        if(storing!=null) await storing.WaitAsync(ct);
        try { return await writer.MoveAsync(moves,ct); }
        finally { storing?.Release(); }
    }
    private void RecordReplies(Op op,List<Step> sent,List<WorkingFile?> working,List<UploadItem> uploads,List<Recorded> results,
        IReadOnlyList<WriteResult> replies,bool ownedRoot,Dictionary<Step,WriteResult?>? received,List<FileVersion>? copied)
    {
        for(int i=0;i<sent.Count;i++)
        {
            var s=sent[i];
            // The feed settles a Dropbox rename; until then its row backs off and the caller gets the actual reply.
            if(received!=null) {
                received[s]=replies.Count==0?null:replies[i];
                if(replies.Count!=0 && replies[i].Outcome==Outcome.Done) results.Add(Status(s,RecordKind.Refused));
                continue;
            }
            var failure=op==Op.Upload && copied==null ? ((LocalReadStream)uploads[i].Content).Failure : null;
            if(failure!=null) results.Add(Error(s,failure,Side.Local));
            else if(replies.Count==0) results.Add(Status(s,RecordKind.Lost));
            else if(replies[i].Outcome!=Outcome.Done) results.Add(RemoteError(s,replies[i]));
            else if(op==Op.DeleteRemote) results.Add(Deleted(s,Side.Remote));
            else if(replies[i].Facts==null) results.Add(Status(s,RecordKind.Lost));
            // With another hash the file changed in Dropbox on the way there: the copy stays, and the next turn compares it like any other file.
            else if(copied!=null && !Holds(replies[i].Facts,copied[i])) results.Add(Status(s,replies[i].Facts is {IsFolder:false,Hash:{} hash} && !hash.Equals(copied[i].Hash,StringComparison.OrdinalIgnoreCase) ? RecordKind.Refused : RecordKind.Lost));
            else if(op is Op.Upload or Op.CreateRemoteFolder) results.Add(Settle(s,ownedRoot,On(s.Row,Side.Local),op==Op.Upload && copied==null ? uploads[i].Source : s.Row.Local,replies[i].Facts));
            // With another content the file changed in Dropbox on the way there. The new name is agreed on, with the content that was decided on: the feed tells the other one, and the next turn takes it as a change.
            else results.Add(Done(s,s.Other?.Local ?? s.Row.Local,s.Row.Remote is {IsFolder:false} known && !Holds(replies[i].Facts,(known.Rev!,known.Hash!,known.Size)) ? known : replies[i].Facts,s.Target));
            Report(s,Side.Remote,results[^1],failure,copied!=null);
            // The feed must show the replacement before the old agreement can change: a deletion may still arrive first.
            if(copied!=null && s.Row.Remote!=null && results[^1].Kind==RecordKind.Synced)
                results[^1]=Status(s,RecordKind.Refused) with {Remote=replies[i].Facts,Note=s.Note};
            working[i]?.Dispose();
            working[i]=null;
        }
    }
    private static bool Holds(RemoteFacts? remote,FileVersion version) => remote is {IsFolder:false,Rev.Length:>0} && (remote.Hash,remote.Size)==(version.Hash,version.Size);
}
