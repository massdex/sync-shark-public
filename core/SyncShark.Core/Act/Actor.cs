using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

// One action batch holds execution results until store recording; order and cancellation apply to the same steps.
public sealed class Actor(PairDef pair, Func<PathScope> scope, IObservedStore observed, IBaseStore store,
    IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog log, TimeProvider clock)
{
    private static string On(ItemRow row, Side side)
    {
        var leaf = (side == Side.Local ? row.LocalName ?? row.RemoteName : row.RemoteName ?? row.LocalName) ?? PathNames.Name(row.Path);
        if (!PathNames.IsSingleSegment(leaf)) throw new ArgumentException(nameof(leaf));
        return PathNames.Folder(row.Path) + leaf;
    }
    private string Remote(string path) => PathNames.RootedDropboxPath(pair.RemoteRoot, PathNames.NormalizeInventoryPath(path));
    private static Side Destination(Op op) => op is Op.Upload or Op.MoveRemote or Op.RenameCaseRemote or Op.DeleteRemote or Op.CreateRemoteFolder ? Side.Remote : Side.Local;
    private Recorded Status(Step s, RecordKind kind, string? note = null, TimeSpan? wait = null)
    {
        var next = kind switch {
            RecordKind.Failed when note is nameof(TextKey.FailNameForbidden) or nameof(TextKey.FailSkipped) => long.MaxValue,
            RecordKind.Waiting or RecordKind.Failed or RecordKind.Refused or RecordKind.Lost => (clock.GetUtcNow() + (wait ?? settings.Backoff.RetryDelay(kind == RecordKind.Waiting ? 1 : s.Row.Tries + 1))).ToUnixTimeMilliseconds(),
            _ => 0 };
        return new(s.Row,kind,s.Row.Local,s.Row.Remote,null,note,next);
    }
    private static Recorded Done(Step s,LocalFacts? local,RemoteFacts? remote,string? path=null,RecordKind kind=RecordKind.Synced) =>
        new(s.Row,kind,local,remote,path,s.Note == "KindChange" ? null : s.Note,0,s.Other);
    private static Recorded Deleted(Step s,Side side) => Done(s,side==Side.Local?null:s.Row.Local,side==Side.Remote?null:s.Row.Remote,
        kind:(side==Side.Local?s.Row.Remote!=null:s.Row.Local!=null)?RecordKind.Unbase:RecordKind.Synced);
    private Recorded Error(Step s,Exception e,Side side) => e switch {
        ChangedUnderneathException or FileNotFoundException => Status(s,RecordKind.Refused),
        IOException io when LocalErrors.Missing(io.HResult) || (io.HResult & ushort.MaxValue) is 80 or LocalErrors.ErrorAlreadyExists => Status(s,RecordKind.Refused),
        ItemFailedException item => Status(s,RecordKind.Failed,item.Cause.ToString()),
        _ => Status(s,RecordKind.Failed,LocalErrors.Cause(e,side==Side.Local?TextKey.FailLocalUnreadable:TextKey.FailRemoteUnreadable).ToString()) };

    private async Task Record(List<Recorded> batch,CancellationToken ct)
    {
        if(batch.Count==0) return;
        var start=Stopwatch.GetTimestamp();
        await store.RecordAsync(pair.Id,batch,ct);
        log.Line(LogLine.Of("Stage","RecordAsync","",Text.Get(TextKey.RecordStageDetail,
            (TextArg.Count, batch.Count.ToString(InvariantCulture)),
            (TextArg.Elapsed, Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0", InvariantCulture))),LogLine.EndedOutcome));
    }
    public async Task<IReadOnlyList<Prepared>> PrepareAsync(IReadOnlyList<Step> needs,CancellationToken ct)
    {
        var ready=new List<Prepared>(); var errors=new List<Recorded>();
        foreach(var s in needs)
        {
            ct.ThrowIfCancellationRequested(); var side=Side.Local;
            try
            {
                DeletionRecord? history=null;
                if(s.Op==Op.NeedDeletion)
                {
                    side=Side.Remote; history=await reader.LastDeletionAsync(Remote(On(s.Row,side)),ct) ?? new(false,null,null);
                    if(history is not {IsDeleted:true,LastHash:not null}) {ready.Add(new(s.Row,null,history)); continue;}
                }
                else if(s.Op!=Op.NeedHash) throw new ArgumentOutOfRangeException(nameof(needs));
                side=Side.Local; using var source=LocalWrites.Source(pair,On(s.Row,side),s.Row.Local);
                using var hash=reader.NewHash(); var digest=await LocalWrites.Digest(source,hash,null,ct);
                ready.Add(new(s.Row,digest,history));
            }
            catch(Exception e) when(!ct.IsCancellationRequested) { errors.Add(side==Side.Remote && e is HttpRequestException or TimeoutException ? Status(s,RecordKind.Waiting) : Error(s,e,side)); }
        }
        await Record(errors,ct); return ready;
    }
    private static int Phase(Op op) => op switch {
        Op.CreateLocalFolder or Op.CreateRemoteFolder=>1,Op.Upload=>2,Op.MoveLocal or Op.MoveRemote or Op.RenameCaseLocal or Op.RenameCaseRemote=>3,
        Op.DeleteLocal or Op.DeleteRemote=>4,Op.Download=>5,_=>0 };
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    public async Task RunAsync(IReadOnlyList<Step> steps,bool feedsCaughtUp,CancellationToken ct)
    {
        var failed=new HashSet<(Side,string)>(); var ensured=new HashSet<string>();
        var groups=steps.GroupBy(s=>(phase:Phase(s.Op),depth:Phase(s.Op) switch {1=>s.Row.Path.Count(c=>c=='/'),4=>-s.Row.Path.Count(c=>c=='/'),_=>0},s.Op));
        foreach(var group in groups.OrderBy(g=>g.Key.phase).ThenBy(g=>g.Key.depth))
        {
            var side=Destination(group.Key.Op); var results=new List<Recorded>(); var remote=new List<Step>();
            foreach(var s in group)
            {
                ct.ThrowIfCancellationRequested(); var path=s.Target ?? s.Row.Path; var folder=s.Row.Local?.IsFolder ?? s.Row.Remote?.IsFolder ?? false;
                try
                {
                    if(!feedsCaughtUp && s.Op is (Op.Download or Op.DeleteRemote) || PathNames.Ancestors(path).Any(a=>failed.Contains((side,PathNames.Key(a)))) || scope().Excludes(s.Row.Path,s.Row.Path,folder) || scope().Excludes(path,path,folder))
                        results.Add(Status(s,RecordKind.Waiting));
                    else if(side==Side.Remote && !(s.Op==Op.DeleteRemote && s.Row.Remote?.IsFolder==true)) remote.Add(s);
                    else results.Add(await One(s,feedsCaughtUp,ct));
                }
                catch(Exception e) when(!ct.IsCancellationRequested) {results.Add(Error(s,e,side));}
            }
            if(group.Key.Op is Op.CreateRemoteFolder or Op.Upload)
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
                        var replies=await writer.CreateFoldersAsync(names.Select(Remote).ToArray(),ct);
                        for(int i=0;i<names.Length;i++)
                            if(replies.Count==names.Length && (replies[i].Outcome==Outcome.Done || replies[i] is {Outcome:Outcome.Changed,Facts.IsFolder:true})) ensured.Add(PathNames.Key(names[i]));
                            else failed.Add((Side.Remote,PathNames.Key(names[i])));
                    }
                    catch(Exception) when(!ct.IsCancellationRequested) {foreach(var p in names) failed.Add((Side.Remote,PathNames.Key(p)));}
                }
                remote.RemoveAll(s=> {if(!PathNames.Ancestors(s.Row.Path).Any(a=>failed.Contains((Side.Remote,PathNames.Key(a))))) return false;
                    results.Add(Status(s,RecordKind.Waiting)); return true;});
            }
            await RemoteBatch(remote,results,ct);
            foreach(var x in results)
            {
                if(group.Key.Op==Op.CreateRemoteFolder && x.Kind==RecordKind.Synced) ensured.Add(x.Read.Key);
                if(x.Kind is not (RecordKind.Synced or RecordKind.Unbase)) failed.Add((side,x.Read.Key));
                else if(group.Key.phase!=0 && x.Note!=nameof(TextKey.InfoFolderKept)) log.Line(LogLine.Of("Effect",group.Key.Op.ToString(),x.Read.Path,x.Note ?? "",side.ToString()));
            }
            await Record(results,ct);
        }
    }
    private static bool KindChange(ItemRow r) => r.Local is {} local && r.Remote is {} remote && local.IsFolder != remote.IsFolder;
    private bool MayDelete(ItemRow row,Side side) => row.Base!=null || KindChange(row) ||
        !pair.FirstSyncDone && side==Side.Local && row.Local!=null && row.Remote==null;
    private async Task<Recorded> One(Step s,bool caught,CancellationToken ct)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        switch(s.Op)
        {
            case Op.Record: return Done(s,l,remote);
            case Op.Fail: return Status(s,RecordKind.Failed,s.Note);
            case Op.DeleteRemote: case Op.DeleteLocal:
                var side=Destination(s.Op);
                if((side==Side.Local && l==null) || !MayDelete(r,side)) return Status(s,RecordKind.Refused);
                // A staged parent download owns its descendants even when the child is due in a different batch.
                if(side==Side.Local && remote==null) foreach(var ancestor in PathNames.Ancestors(r.Key))
                {
                    await using var rows=observed.SubtreeAsync(pair.Id,ancestor,ct).GetAsyncEnumerator(ct);
                    if(await rows.MoveNextAsync() && rows.Current.Key==ancestor && rows.Current.Local?.IsFolder==true && rows.Current.Remote?.IsFolder==false) return Status(s,RecordKind.Waiting);
                }
                if((side==Side.Local?l?.IsFolder:remote?.IsFolder)==true) return await FolderDelete(s,side,caught,ct);
                using(var t=new LocalWrites.Target(pair,path)) await LocalWrites.Recycle(t,l!,ct);
                return Deleted(s,side);
            case Op.CreateLocalFolder:
                using(var t=new LocalWrites.Target(pair,path,true)) return Done(s,LocalWrites.Folder(t,l),remote);
            case Op.Download:
                LocalWrites.CheckName(path);
                if(remote is not {IsFolder:false,Rev:not null,Hash:not null,Size:>=0}) return Status(s,RecordKind.Failed,nameof(TextKey.FailRemoteUnreadable));
                Stream body;
                try {body=await reader.DownloadAsync(Remote(On(r,Side.Remote)),remote.Rev,ct);}
                catch(FileNotFoundException) {return Status(s,RecordKind.Refused);}
                catch(HttpRequestException) {return Status(s,RecordKind.Waiting);}
                await using(body) using(var hash=reader.NewHash()) using(var t=new LocalWrites.Target(pair,path,true))
                {
                    var removed=new List<Recorded>();
                    var facts=await LocalWrites.Place(t,remote,l,body,hash,()=>SafeFolder(r,Side.Local,caught,ct,removed),ct);
                    await Record(removed,ct);
                    return Done(s,facts,remote);
                }
            case Op.MoveLocal: case Op.RenameCaseLocal:
                using(var from=new LocalWrites.Target(pair,path)) using(var to=new LocalWrites.Target(pair,s.Target!,true))
                    return Done(s,LocalWrites.Move(from,to,l,s.Op==Op.RenameCaseLocal),s.Other?.Remote ?? remote,s.Target);
            default: throw new ArgumentOutOfRangeException(nameof(s));
        }
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task RemoteBatch(List<Step> steps,List<Recorded> results,CancellationToken ct)
    {
        if(steps.Count==0) return;
        var op=steps[0].Op; var sent=new List<Step>(); var uploads=new List<UploadItem>(); var paths=new List<string>(); var moves=new List<MoveItem>(); var deletes=new List<DeleteItem>();
        try
        {
            foreach(var s in steps)
            {
                ct.ThrowIfCancellationRequested(); var r=s.Row;
                try
                {
                    var path=Remote(On(r,Side.Remote));
                    switch(op)
                    {
                        case Op.Upload:
                            if(r.Remote is {Rev:null} || r.Remote?.IsFolder==true) {results.Add(Status(s,RecordKind.Refused)); continue;}
                            uploads.Add(new(LocalWrites.Source(pair,On(r,Side.Local),r.Local),path,r.Remote?.Rev,r.Local!)); break;
                        case Op.DeleteRemote:
                            if(!MayDelete(r,Side.Remote) || r.Remote is not {IsFolder:false,Rev:not null}) {results.Add(Status(s,RecordKind.Refused)); continue;}
                            deletes.Add(new(path,r.Remote.Rev)); break;
                        case Op.CreateRemoteFolder: paths.Add(path); break;
                        case Op.MoveRemote: case Op.RenameCaseRemote:
                            moves.Add(new(path,Remote(s.Target!))); break;
                        default: throw new ArgumentOutOfRangeException(nameof(steps));
                    }
                    sent.Add(s);
                }
                catch(Exception e) when(!ct.IsCancellationRequested) {results.Add(Error(s,e,op==Op.Upload?Side.Local:Side.Remote));}
            }
            if(sent.Count==0) return;
            await Submit(sent,uploads,paths,moves,deletes,results,ct);
        }
        finally {foreach(var u in uploads) u.Content.Dispose();}
    }
    private async Task Submit(List<Step> sent,List<UploadItem> uploads,List<string> paths,List<MoveItem> moves,List<DeleteItem> deletes,List<Recorded> results,CancellationToken ct)
    {
        var op=sent[0].Op;
        IReadOnlyList<WriteResult> replies;
        try
        {
            replies=op switch {Op.Upload=>await writer.UploadAsync(uploads,ct),Op.DeleteRemote=>await writer.DeleteAsync(deletes,ct),Op.MoveRemote or Op.RenameCaseRemote=>await writer.MoveAsync(moves,ct),_=>await writer.CreateFoldersAsync(paths,ct)};
            if(replies.Count!=sent.Count) throw new InvalidDataException();
        }
        catch(Exception) when(!ct.IsCancellationRequested) { replies=[]; }
        for(int i=0;i<sent.Count;i++)
        {
            var s=sent[i];
            if(op==Op.Upload && ((LocalReadStream)uploads[i].Content).Failure is {} failure) results.Add(Error(s,failure,Side.Local));
            else if(replies.Count==0) results.Add(Status(s,RecordKind.Lost));
            else if(replies[i].Outcome!=Outcome.Done) results.Add(RemoteError(s,replies[i]));
            else if(op==Op.DeleteRemote) results.Add(Deleted(s,Side.Remote));
            else if(replies[i].Facts==null) results.Add(Status(s,RecordKind.Lost));
            else results.Add(Done(s,s.Other?.Local ?? s.Row.Local,replies[i].Facts,s.Target));
        }
    }
    private Recorded RemoteError(Step s,WriteResult w) => w.Outcome switch {
        Outcome.Changed=>Status(s,RecordKind.Refused),Outcome.Lost=>Status(s,RecordKind.Lost),
        Outcome.Transient=>Status(s,RecordKind.Waiting,wait:w.Wait),
        Outcome.Permanent when s.Op==Op.MoveRemote && w.Error is "too_many_files" or nameof(TextKey.FailDropboxTooManyFiles)=>Status(s,RecordKind.Split),_=>Status(s,RecordKind.Failed,w.Error ?? nameof(TextKey.FailRemoteUnreadable)) };
    private static bool Eligible(ItemRow r,Side side)
    {
        if(r.Base is not {} b || r.Local?.Size<0 || r.Remote?.Size<0) return false;
        if(side==Side.Remote) return r.Local==null && r.Remote is {} f && f.IsFolder==b.IsFolder && (b.RemoteId==null || b.RemoteId==f.Id) && (f.IsFolder || (f.Hash!=null && f.Hash==b.RemoteHash));
        return r.Remote==null && r.Local is {} l && l.IsFolder==b.IsFolder && b.LocalFileId==l.FileId && (l.IsFolder || (l.Size==b.LocalSize && l.MtimeTicks==b.LocalMtimeTicks));
    }
    private async Task<bool> SafeFolder(ItemRow root,Side side,bool caught,CancellationToken ct,List<Recorded>? removed=null)
    {
        var rules=scope();
        if(!MayDelete(root,side) || rules.HasRuleAtOrUnder(side,root.Key) || !caught) return false;
        bool rootSeen=false;
        await foreach(var r in observed.SubtreeAsync(pair.Id,root.Key,ct))
        {
            if(r.Key==root.Key) { rootSeen=true; if(r.Local!=root.Local || r.Remote!=root.Remote || r.Base!=root.Base) throw new ChangedUnderneathException(root.Path); continue; }
            if(r.Local?.Size<0 || r.Remote?.Size<0) return false;
            if(r.Local==null && r.Remote==null) continue;
            if(!Eligible(r,side))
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
        if(!await SafeFolder(r,side,caught,ct,removed)) return null;
        if(side==Side.Local) {using var t=new LocalWrites.Target(pair,On(r,side)); await LocalWrites.Recycle(t,r.Local!,ct);}
        else
        {
            IReadOnlyList<WriteResult> answer;
            try {answer=await writer.DeleteAsync([new(Remote(On(r,side)),null)],ct);}
            catch(Exception) when(!ct.IsCancellationRequested) {return Status(s,RecordKind.Lost);}
            if(answer.Count!=1) return Status(s,RecordKind.Lost);
            if(answer[0].Error is "too_many_files" or nameof(TextKey.FailDropboxTooManyFiles)) return null;
            if(answer[0].Outcome!=Outcome.Done) return RemoteError(s,answer[0]);
        }
        await Record(removed,ct); return Deleted(s,side);
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task<Recorded> FolderDelete(Step s,Side side,bool caught,CancellationToken ct)
    {
        var r=s.Row;
        if(await Whole(s,side,caught,ct) is {} done) return done;
        if(!caught && (r.Base==null || KindChange(r))) return Status(s,RecordKind.Waiting);
        if(KindChange(r)) return Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers));
        if(r.Base==null) return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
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
            try {batch.Add(await One(child,caught,ct));}
            catch(Exception e) when(!ct.IsCancellationRequested) {batch.Add(Error(child,e,side));}
        }
        foreach(var child in batch.Where(x=>x.Kind is RecordKind.Synced or RecordKind.Unbase && x.Note!=nameof(TextKey.InfoFolderKept)))
            log.Line(LogLine.Of("Effect",s.Op.ToString(),child.Read.Path,child.Note ?? "",side.ToString()));
        await Record(batch,ct);
        if(batch.Any(x=>x.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Waiting or RecordKind.Failed)) return Status(s,RecordKind.Waiting);
        if(batch.Count!=0 && await Whole(s,side,caught,ct) is {} after) return after;
        if(!caught && await SafeFolder(r,side,true,ct)) return Status(s,RecordKind.Waiting);
        return Status(s,RecordKind.Unbase,nameof(TextKey.InfoFolderKept));
    }
}
