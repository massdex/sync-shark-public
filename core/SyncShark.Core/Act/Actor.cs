using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

// One action batch holds execution results until store recording; order and cancellation apply to the same steps.
public sealed partial class Actor(PairDef pair, Func<PathScope> scope, IObservedStore observed, IBaseStore store,
    IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog log, TimeProvider clock, Action relist)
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
            RecordKind.Waiting or RecordKind.Failed or RecordKind.Refused => (clock.GetUtcNow() + (wait ?? settings.Backoff.RetryDelay(kind == RecordKind.Waiting ? 1 : s.Row.Tries + 1))).ToUnixTimeMilliseconds(),
            _ => 0 };
        return new(s.Row,kind,s.Row.Local,s.Row.Remote,null,note,next);
    }
    private static Recorded Done(Step s,LocalFacts? local,RemoteFacts? remote,string? path=null,RecordKind kind=RecordKind.Synced) =>
        new(s.Row,kind,local,remote,path,s.Note == "KindChange" ? null : s.Note,0,s.Other);
    private static Recorded Deleted(Step s,Side side) => Done(s,side==Side.Local?null:s.Row.Local,side==Side.Remote?null:s.Row.Remote,
        kind:(side==Side.Local?s.Row.Remote!=null:s.Row.Local!=null)?RecordKind.Unbase:RecordKind.Synced);
    private Recorded Error(Step s,Exception e,Side side) => e switch {
        _ when side==Side.Remote && e.Data[typeof(WriteResult)] is WriteResult {Outcome:Outcome.Transient} retry => RemoteError(s,retry),
        ChangedUnderneathException or FileNotFoundException => Status(s,RecordKind.Refused),
        IOException io when LocalErrors.Missing(io.HResult) || (io.HResult & ushort.MaxValue) is 80 or LocalErrors.ErrorAlreadyExists => Status(s,RecordKind.Refused),
        ItemFailedException { Cause: TextKey.RecycleUnavailable, RefusedHash: {} hash } when s.Row.Local is { IsFolder: false, Size: >= 0 } =>
            Status(s, RecordKind.Failed, RecycleRefusal.Note(pair, s.Row, hash)),
        ItemFailedException item => Status(s,RecordKind.Failed,item.Cause.ToString()),
        _ => Status(s,RecordKind.Failed,LocalErrors.Cause(e,side==Side.Local?TextKey.FailLocalUnreadable:TextKey.FailRemoteUnreadable).ToString()) };

    private async Task Record(List<Recorded> batch,CancellationToken ct)
    {
        if(batch.Count==0) return;
        var start=Stopwatch.GetTimestamp();
        await store.RecordAsync(pair.Id,batch,ct);
        // The move reply names the folder, not the revisions or missing names beneath it.
        if(batch.Any(r=>r.Kind==RecordKind.Lost || r is {Kind:RecordKind.Synced,Other:not null,Read:{Remote:not null,Base.IsFolder:true}})) relist();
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
                side=Side.Local;
                if(LocalWrites.Pointer(s.Row.Local))
                {
                    using var t=new LocalWrites.Target(pair,On(s.Row,side));
                    using var h=LocalWrites.Hold(t.Full,LocalNative.ReadAttributes,s.Row.Local);
                    var version=CloudFiles.CfGetPlaceholderInfo(h).Version ?? throw new ChangedUnderneathException(t.Full);
                    ready.Add(new(s.Row,version.Hash,history)); continue;
                }
                using var source=LocalWrites.Source(pair,On(s.Row,side),s.Row.Local);
                using var hash=reader.NewHash(); var digest=await LocalWrites.Digest(source,hash,null,ct);
                ready.Add(new(s.Row,digest,history));
            }
            catch(Exception e) when(!ct.IsCancellationRequested) { errors.Add(side==Side.Remote && e is HttpRequestException ? Status(s,RecordKind.Waiting) : Error(s,e,side)); }
        }
        await Record(errors,ct); return ready;
    }
    private static int Phase(Op op) => op switch {
        Op.CreateLocalFolder or Op.CreateRemoteFolder=>1,Op.Upload=>2,Op.MoveLocal or Op.MoveRemote or Op.RenameCaseLocal or Op.RenameCaseRemote=>3,
        Op.DeleteLocal or Op.DeleteRemote=>4,Op.Download or Op.Release or Op.PlaceOnline=>5,_=>0 };
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    public async Task<bool> RunAsync(IReadOnlyList<Step> steps,bool feedsCaughtUp,CancellationToken ct,bool ownedRoot=false)
    {
        // Rows under a folder delete belong to it (plan rule 12): FolderDelete removes them whole or walks them itself.
        var owners=steps.Where(s=>s.Op==Op.DeleteRemote && s.Row.Remote?.IsFolder==true || s.Op==Op.DeleteLocal && s.Row.Local?.IsFolder==true).Select(s=>(s.Op,s.Row.Key)).ToHashSet();
        var owned=steps.Where(s=>PathNames.Ancestors(s.Row.Key).Any(a=>owners.Contains((s.Op,a)))).ToHashSet();
        var endpoints=new HashSet<string>(); var dependent=new HashSet<string>();
        foreach(var s in steps.Where(s=>Phase(s.Op)!=0))
        {
            endpoints.Add(s.Row.Key);
            if(s.Target!=null) endpoints.Add(s.Other?.Key ?? PathNames.Key(s.Target));
        }
        foreach(var key in endpoints) foreach(var ancestor in PathNames.Ancestors(key))
            if(endpoints.Contains(ancestor)) { dependent.Add(key); dependent.Add(ancestor); }
        var split=steps.Where(s=>!owned.Contains(s)).ToLookup(s=>Phase(s.Op)==5 && !dependent.Contains(s.Row.Key) ? (Op?)s.Op : null);
        Exception? full=null;
        Func<Exception,bool> diskFull=e=>
        {
            if(!InsufficientSpaceException.IsDiskFull(e)) return false;
            Interlocked.CompareExchange(ref full,e,null); return true;
        };
        try { return (await Task.WhenAll(split.Select(RunPart))).Any(held=>held); }
        finally { if(full!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(full); }

        async Task<bool> RunPart(IGrouping<Op?,Step> part)
        {
            await Task.Yield();
            bool beside=part.Key.HasValue, held=false;
            var failed=beside ? null : new HashSet<(Side,string)>(); var ensured=beside ? null : new HashSet<string>();
            var groups=part.GroupBy(s=>(phase:Phase(s.Op),depth:Phase(s.Op) switch {1=>s.Row.Path.Count(c=>c=='/'),4=>-s.Row.Path.Count(c=>c=='/'),_=>0},s.Op));
            try
            {
                foreach(var group in groups.OrderBy(g=>g.Key.phase).ThenBy(g=>g.Key.depth))
                {
                    bool stopped=false; var side=Destination(group.Key.Op); var results=new List<Recorded>(); var remote=new List<Step>();
                    var placements=beside && group.Key.Op==Op.Download ? new List<Task<Recorded?>>() : null;
                    async Task<Recorded?> Finish(Step s,Task<Recorded> placement)
                    {
                        try {return await placement;}
                        catch(Exception e) when(diskFull(e)) {return null;}
                        catch(Exception e) when(!ct.IsCancellationRequested) {return Error(s,e,side);}
                    }
                    try
                    {
                        foreach(var s in group)
                        {
                            if(beside && Volatile.Read(ref full)!=null) break;
                            ct.ThrowIfCancellationRequested(); var path=s.Target ?? s.Row.Path; var folder=s.Row.Local?.IsFolder ?? s.Row.Remote?.IsFolder ?? false;
                            try
                            {
                                if(!feedsCaughtUp && (s.Op==Op.DeleteRemote || s.Op==Op.DeleteLocal && s.Row.Local?.IsFolder==true || s.Op is Op.MoveRemote or Op.MoveLocal && s.Row.Base?.IsFolder==true || s.Op==Op.Download && s.Row.Local?.IsFolder==true)) { held=true; continue; }
                                if((failed!=null && PathNames.Ancestors(path).Any(a=>failed.Contains((side,PathNames.Key(a))))) || scope().Excludes(s.Row.Path,s.Row.Path,folder) || scope().Excludes(path,path,folder)) results.Add(Status(s,RecordKind.Waiting));
                                else if(side==Side.Remote && !(s.Op==Op.DeleteRemote && s.Row.Remote?.IsFolder==true)) remote.Add(s);
                                else if(await ApplyLocal(s,feedsCaughtUp,ownedRoot,ct,diskFull) is {} effect)
                                {
                                    if(placements!=null) placements.Add(Finish(s,effect)); else results.Add(await effect);
                                }
                            }
                            catch(Exception e) when(diskFull(e)) {stopped=true; break;}
                            catch(Exception e) when(!ct.IsCancellationRequested) {results.Add(Error(s,e,side));}
                        }
                    }
                    finally { if(placements!=null) results.AddRange((await Task.WhenAll(placements)).OfType<Recorded>()); }
                    if(!stopped) {
                        if(group.Key.Op is Op.CreateRemoteFolder or Op.Upload) await EnsureParents(remote,results,failed!,ensured!,ct);
                        await RemoteBatch(remote,results,ct,ownedRoot);
                    }
                    foreach(var x in results)
                    {
                        if(group.Key.Op==Op.CreateRemoteFolder && x.Kind==RecordKind.Synced) ensured!.Add(x.Read.Key);
                        if(x.Kind is not (RecordKind.Synced or RecordKind.Unbase)) failed?.Add((side,x.Read.Key));
                        else if(group.Key.phase!=0 && x.Note!=nameof(TextKey.InfoFolderKept)) log.Line(LogLine.Of("Effect",group.Key.Op.ToString(),x.Read.Path,x.Note ?? "",side.ToString()));
                    }
                    await RecordGroup(results,ownedRoot,ct);
                    if(stopped) return held;
                }
                if(failed!=null) await Record(owned.Where(s=>PathNames.Ancestors(s.Row.Key).Any(a=>failed.Contains((Destination(s.Op),a)))).Select(s=>Status(s,RecordKind.Waiting)).ToList(),ct);
                return held;
            }
            catch(Exception e) when(diskFull(e)) {throw;}
        }
    }
    private Task RecordGroup(List<Recorded> results,bool ownedRoot,CancellationToken ct)
    {
        if(ownedRoot) for(int i=0;i<results.Count;i++)
            if(results[i] is {Kind:RecordKind.Synced,Local:{IsFolder:false,Size:>=0} local} record &&
                local.Cloud.HasFlag(LocalWrites.Pointer(local)?LocalFacts.Pinned:LocalFacts.Unpinned)) results[i]=record with {Again=true};
        return Record(results,ct);
    }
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
                var replies=await writer.CreateFoldersAsync(names.Select(Remote).ToArray(),ct);
                if(replies.Count!=names.Length || replies.Any(r=>r.Outcome==Outcome.Lost)) { relist(); ct.ThrowIfCancellationRequested(); }
                for(int i=0;i<names.Length;i++)
                    if(replies.Count==names.Length && (replies[i].Outcome==Outcome.Done || replies[i] is {Outcome:Outcome.Changed,Facts.IsFolder:true})) ensured.Add(PathNames.Key(names[i]));
                    else failed.Add((Side.Remote,PathNames.Key(names[i])));
            }
            catch(Exception) when(!ct.IsCancellationRequested) { relist(); throw; }
        }
        remote.RemoveAll(s=> {if(!PathNames.Ancestors(s.Row.Path).Any(a=>failed.Contains((Side.Remote,PathNames.Key(a))))) return false;
            results.Add(Status(s,RecordKind.Waiting)); return true;});
    }
    private static bool KindChange(ItemRow r) => r.Local is {} local && r.Remote is {} remote && local.IsFolder != remote.IsFolder;
    private bool MayDelete(ItemRow row,Side side) => row.Base!=null || KindChange(row) ||
        !pair.FirstSyncDone && side==Side.Local && row.Local!=null && row.Remote==null;
    private async Task<Recorded> One(Step s,bool caught,CancellationToken ct,Func<Exception,bool> diskFull,bool childOfRemoval=false,bool ownedRoot=false)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        switch(s.Op)
        {
            case Op.Record: return ownedRoot ? Settle(s,path) : Done(s,l,remote);
            case Op.ExportOnly: return Status(s,RecordKind.ExportOnly);
            case Op.Fail: return Status(s,RecordKind.Failed,s.Note);
            case Op.DeleteRemote: case Op.DeleteLocal:
                var side=Destination(s.Op);
                if((side==Side.Local && l==null) || !MayDelete(r,side)) return Status(s,RecordKind.Refused);
                // A staged parent download owns its descendants even when the child is due in a different batch.
                if(!childOfRemoval && side==Side.Local && remote==null) foreach(var ancestor in PathNames.Ancestors(r.Key))
                {
                    await using var rows=observed.SubtreeAsync(pair.Id,ancestor,ct).GetAsyncEnumerator(ct);
                    if(await rows.MoveNextAsync() && rows.Current.Key==ancestor && rows.Current.Local?.IsFolder==true && rows.Current.Remote?.IsFolder==false) return Status(s,RecordKind.Waiting);
                }
                if((side==Side.Local?l?.IsFolder:remote?.IsFolder)==true) return await FolderDelete(s,side,caught,ct,diskFull);
                using(var t=new LocalWrites.Target(pair,path)) await LocalWrites.Recycle(t,l!,ct,reader.NewHash);
                return Deleted(s,side);
            case Op.CreateLocalFolder:
                using(var t=new LocalWrites.Target(pair,path,true)) return Done(s,LocalWrites.Folder(t,l),remote);
            case Op.Release: return await Release(s,ct);
            case Op.PlaceOnline: return PlaceOnline(s);
            case Op.MoveLocal: case Op.RenameCaseLocal:
                using(var from=new LocalWrites.Target(pair,path)) using(var to=new LocalWrites.Target(pair,s.Target!,true))
                    return Done(s,LocalWrites.Move(from,to,l,s.Op==Op.RenameCaseLocal),s.Other?.Remote ?? remote,s.Target);
            default: throw new ArgumentOutOfRangeException(nameof(s));
        }
    }
    private async Task<Task<Recorded>> Download(Step s,bool caught,CancellationToken ct,bool ownedRoot,Func<Exception,bool> diskFull)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        LocalWrites.CheckName(path);
        if(remote is not {IsFolder:false,Rev:not null,Hash:not null,Size:>=0}) return Task.FromResult(Status(s,RecordKind.Failed,nameof(TextKey.FailRemoteUnreadable)));
        Stream body;
        try {body=await reader.DownloadAsync(Remote(On(r,Side.Remote)),remote.Rev,ct);}
        catch(FileNotFoundException) {return Task.FromResult(Status(s,RecordKind.Refused));}
        catch(HttpRequestException) {return Task.FromResult(Status(s,RecordKind.Waiting));}
        return Place();
        async Task<Recorded> Place()
        {
            await using var stream=body; using var hash=reader.NewHash();
            async Task<bool> RemoveFolder()
            {
                var result=await FolderDelete(new(Op.DeleteLocal,r),Side.Local,caught,ct,diskFull);
                if(result.Kind==RecordKind.Failed && result.Note==nameof(TextKey.RecycleFailed)) throw new ItemFailedException(path,TextKey.RecycleFailed,null);
                return result.Local==null && result.Kind is RecordKind.Unbase or RecordKind.Synced && result.Note!=nameof(TextKey.InfoFolderKept);
            }
            var facts=await LocalWrites.Place(pair,path,remote,l,stream,hash,RemoveFolder,ct,reader.NewHash);
            return Done(s,ownedRoot ? Badge(path,facts,remote) : facts,remote);
        }
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task RemoteBatch(List<Step> steps,List<Recorded> results,CancellationToken ct,bool ownedRoot=false)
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
            await Submit(sent,uploads,paths,moves,deletes,results,ct,ownedRoot);
        }
        finally {foreach(var u in uploads) u.Content.Dispose();}
    }
    private async Task Submit(List<Step> sent,List<UploadItem> uploads,List<string> paths,List<MoveItem> moves,List<DeleteItem> deletes,List<Recorded> results,CancellationToken ct,bool ownedRoot)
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
            else if(op==Op.Upload && ownedRoot) results.Add(Done(s,Badge(On(s.Row,Side.Local),s.Row.Local!,replies[i].Facts!),replies[i].Facts));
            else results.Add(Done(s,s.Other?.Local ?? s.Row.Local,replies[i].Facts,s.Target));
        }
    }
    private Recorded RemoteError(Step s,WriteResult w) => w.Outcome switch {
        Outcome.Changed=>Status(s,RecordKind.Refused),Outcome.Lost=>Status(s,RecordKind.Lost),
        Outcome.Transient=>Status(s,RecordKind.Waiting,wait:w.Wait),
        Outcome.Permanent when s.Op==Op.MoveRemote && w.Error is "too_many_files" or nameof(TextKey.FailDropboxTooManyFiles)=>Status(s,RecordKind.Split),_=>Status(s,RecordKind.Failed,w.Error ?? nameof(TextKey.FailRemoteUnreadable)) };
}
