using static System.Globalization.CultureInfo;
using static SyncShark.Core.Contracts.PairActivitySlot;
using System.Diagnostics;
using SyncShark.Core.Store;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
namespace SyncShark.Core.Act;

// One action batch holds execution results until store recording; order and cancellation apply to the same steps.
public sealed partial class Actor(PairDef pair, Func<PathScope> scope, IObservedStore observed, IBaseStore store, ILocalFiles files,
    IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog log, TimeProvider clock, Action relist, ILog? appLog = null)
{
    private static string On(ItemRow row, Side side)
    {
        var leaf = (side == Side.Local ? row.LocalName ?? row.RemoteName : row.RemoteName ?? row.LocalName) ?? PathNames.Name(row.Path);
        if (!PathNames.IsSingleSegment(leaf)) throw new ArgumentException(nameof(leaf));
        return PathNames.Folder(row.Path) + leaf;
    }
    private string Remote(string path) => PathNames.RootedDropboxPath(pair.RemoteRoot, PathNames.NormalizeInventoryPath(path));
    private static Side Destination(Op op) => op is Op.Upload or Op.MoveRemote or Op.RenameCaseRemote or Op.RenameRemote or Op.DeleteRemote or Op.CreateRemoteFolder ? Side.Remote : Side.Local;
    private Recorded Status(Step s, RecordKind kind, string? note = null, TimeSpan? wait = null)
    {
        var next = kind switch {
            RecordKind.Failed when note?.Split('\t', 2)[0] == nameof(TextKey.FailNameForbidden) || LocalFacts.IsSkipped(note) => long.MaxValue,
            RecordKind.Waiting or RecordKind.Failed or RecordKind.Refused => (clock.GetUtcNow() + (wait ?? settings.Backoff.RetryDelay(kind == RecordKind.Waiting ? 1 : s.Row.Tries + 1))).ToUnixTimeMilliseconds(),
            _ => 0 };
        if (kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Split or RecordKind.ExportOnly) note = s.Op.ToString();
        return new(s.Row,kind,s.Row.Local,s.Row.Remote,null,note,next);
    }
    private static Recorded Done(Step s,LocalFacts? local,RemoteFacts? remote,string? path=null,RecordKind kind=RecordKind.Synced) =>
        new(s.Row,kind,local,remote,path,s.Note == "KindChange" ? null : s.Note,0,s.Other,
            Again: s.Op is (Op.Download or Op.Upload or Op.PlaceOnline) && s.Row.LocalName is {} left && s.Row.RemoteName is {} right && left!=right);
    private static Recorded Deleted(Step s,Side side) => Done(s,side==Side.Local?null:s.Row.Local,side==Side.Remote?null:s.Row.Remote,
        kind:(side==Side.Local?s.Row.Remote!=null:s.Row.Local!=null)?RecordKind.Unbase:RecordKind.Synced);
    private static bool Limited(WriteResult? result) => result is { Wait: not null, Error: nameof(TextKey.WaitTooManyRequests) or nameof(TextKey.WaitTooManyWrites) };
    private Recorded Waiting(Step s, HttpRequestException error)
    {
        var reply = error.Data[typeof(WriteResult)] as WriteResult;
        if (error.StatusCode == System.Net.HttpStatusCode.TooManyRequests || Limited(reply)) return Status(s, RecordKind.Waiting);
        if (reply is { Outcome: not Outcome.Transient }) { log.Result(s.Op.ToString(), reply.Outcome.ToString(), s.Row.Path); return Status(s, RecordKind.Waiting); }
        return Status(s, RecordKind.Waiting, s.Op.ToString());
    }
    private Recorded Error(Step s,Exception e,Side side) => e switch {
        _ when side==Side.Remote && e.Data[typeof(WriteResult)] is WriteResult {Outcome:Outcome.Transient} retry => RemoteError(s,retry),
        ChangedUnderneathException or FileNotFoundException => Status(s,RecordKind.Refused),
        IOException io when LocalErrors.Missing(io.HResult) || (io.HResult & ushort.MaxValue) is 80 or LocalErrors.ErrorAlreadyExists => Status(s,RecordKind.Refused),
        ItemFailedException { Cause: TextKey.RecycleUnavailable, RefusedHash: {} hash } when s.Row.Local is { IsFolder: false, Size: >= 0 } =>
            Status(s, RecordKind.Failed, RecycleRefusal.Note(pair, s.Row, hash)),
        // A move refused at its destination names that path, as a move note names its other path.
        ItemFailedException { Cause: TextKey.FailNameForbidden } named when PathNames.Key(named.Path) != s.Row.Key =>
            Status(s, RecordKind.Failed, $"{nameof(TextKey.FailNameForbidden)}\t{named.Path}"),
        ItemFailedException item => Status(s,RecordKind.Failed,item.Cause.ToString()),
        _ => Status(s,RecordKind.Failed,LocalErrors.Cause(e,side==Side.Local?TextKey.FailLocalUnreadable:TextKey.FailRemoteUnreadable).ToString()) };
    private System.Collections.Concurrent.ConcurrentQueue<ItemRow>? named;
    internal void Relist() { log.Line(LogLine.Of("Stage",nameof(Relist),"","",LogLine.EndedOutcome)); relist(); } // Names the restart's start walk as this refresh.
    private async Task Record(List<Recorded> batch,CancellationToken ct)
    {
        if(batch.Count==0) return;
        var start=Stopwatch.GetTimestamp();
        await store.RecordAsync(pair.Id,batch,ct);
        if(named!=null) foreach(var r in batch) if(r.Kind==RecordKind.Failed && r.Note?.Split('\t',2)[0]==nameof(TextKey.FailNameForbidden)) named.Enqueue(r.Read with {LastError=r.Note});
        foreach (var record in batch)
            if (record.Kind == RecordKind.Failed) log.Line(LogLine.Of(nameof(RecordKind.Failed), nameof(Record), record.Read.Path, record.Note ?? "", nameof(RecordKind.Failed)));
            else if (record.Note != null && record.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Split or RecordKind.ExportOnly or RecordKind.Waiting)
                log.Result(record.Note, record.Kind.ToString(), record.Read.Path);
        // The move reply names the folder, not the revisions or missing names beneath it.
        if(batch.Any(r=>r.Kind==RecordKind.Lost || r is {Kind:RecordKind.Synced,Other:not null,Read:{Remote:not null,Base.IsFolder:true}})) Relist();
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
                    side=Side.Remote; using var lookup=Show(new(PairActivityKind.ReadFile,side,ReadPath:On(s.Row,side))); history=await reader.LastDeletionAsync(Remote(On(s.Row,side)),ct) ?? new(false,null,null);
                    if(history is not {IsDeleted:true,LastHash:not null}) {ready.Add(new(s.Row,null,history)); continue;}
                }
                else if(s.Op!=Op.NeedHash) throw new ArgumentOutOfRangeException(nameof(needs));
                side=Side.Local;
                using var reading=Show(new(PairActivityKind.ReadFile,side,ReadPath:On(s.Row,side)));
#if WINDOWS
                if(LocalFacts.IsPointer(s.Row.Local))
                {
                    using var t=new LocalWrites.Target(pair,On(s.Row,side));
                    using var h=LocalWrites.Hold(t.Full,LocalNative.ReadAttributes,s.Row.Local);
                    var version=CloudFiles.CfGetPlaceholderInfo(h).Version ?? throw new ChangedUnderneathException(t.Full);
                    ready.Add(new(s.Row,version.Hash,history)); continue;
                }
#endif
                using var source=files.Source(pair,On(s.Row,side),s.Row.Local);
                using var hash=reader.NewHash(); var digest=await ContentDigest.Digest(source,hash,null,ct);
                ready.Add(new(s.Row,digest,history));
            }
            catch(Exception e) when(!ct.IsCancellationRequested) { errors.Add(side==Side.Remote && e is HttpRequestException http ? Waiting(s,http) : Error(s,e,side)); }
        }
        await Record(errors,ct); return ready;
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
                using var create=Show(new(PairActivityKind.CreateFolder,WriteSide:Side.Remote,WritePath:names.Length==1?names[0]:null,ItemCount:names.Length));
                IReadOnlyList<WriteResult> replies;
                try { replies=await writer.CreateFoldersAsync(names.Select(Remote).ToArray(),ct); }
                catch (Exception error) {
                    if (error is not HttpRequestException { StatusCode:System.Net.HttpStatusCode.TooManyRequests } && !Limited(error.Data[typeof(WriteResult)] as WriteResult))
                        foreach (var name in names) log.Result(nameof(EnsureParents),nameof(Outcome.Lost),name,error.GetType().Name);
                    throw;
                }
                for (int i=0; i<names.Length; i++) {
                    var reply = replies.Count == names.Length ? replies[i] : null;
                    if (Limited(reply) || reply == WriteResult.Cancelled) continue;
                    if (reply is null or { Outcome:Outcome.Lost or Outcome.Transient })
                        log.Result(nameof(EnsureParents),reply?.Outcome == Outcome.Transient ? nameof(RecordKind.Waiting) : nameof(Outcome.Lost),names[i]);
                    else appLog.Result(nameof(EnsureParents),reply.Outcome.ToString(),names[i],reply is {Outcome:Outcome.Changed,Facts.IsFolder:true} ? pair.Id + " " + LogLine.Folder : pair.Id);
                }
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
    private static bool KindChange(ItemRow r) => r.Local is {} local && r.Remote is {} remote && local.IsFolder != remote.IsFolder;
    // No base, no delete, except a proven deletion under Respect deletes and a loser-only item under Match exactly.
    private bool MayDelete(ItemRow row,Side side) => row.Base!=null || KindChange(row) || scope().Range(row.Key) switch {
        {OneSide:OneSidePolicy.RespectDeletes} => side==Side.Local && row.Local!=null && row.Remote==null,
        {OneSide:OneSidePolicy.MatchExactly} => side==Side.Local ? row.Local!=null && row.Remote==null : row.Remote!=null && row.Local==null,
        _ => false };
    // childOfRemoval: a child its folder's removal already admitted (recorded and unchanged, or owned by a losing conflict folder).
    private async Task<Recorded> One(Step s,bool caught,CancellationToken ct,Func<Exception,bool> diskFull,bool childOfRemoval=false,bool ownedRoot=false,bool loser=false)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        switch(s.Op)
        {
            case Op.Record: return Settle(s,ownedRoot,path,l,remote);
            case Op.ExportOnly: return Status(s,RecordKind.ExportOnly);
            case Op.Fail: return Status(s,RecordKind.Failed,s.Note);
            case Op.DeleteRemote: case Op.DeleteLocal:
                var side=Destination(s.Op);
                if((side==Side.Local && l==null) || !(childOfRemoval || MayDelete(r,side))) return Status(s,RecordKind.Refused);
                // A staged parent download owns its descendants even when the child is due in a different batch.
                if(!childOfRemoval && side==Side.Local && remote==null) foreach(var ancestor in PathNames.Ancestors(r.Key))
                {
                    await using var rows=observed.SubtreeAsync(pair.Id,ancestor,ct).GetAsyncEnumerator(ct);
                    if(await rows.MoveNextAsync() && rows.Current.Key==ancestor && rows.Current.Local?.IsFolder==true && rows.Current.Remote?.IsFolder==false) return Status(s,RecordKind.Waiting);
                }
                if((side==Side.Local?l?.IsFolder:remote?.IsFolder)==true) return await FolderDelete(s,side,caught,ct,diskFull,loser);
                using(Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:path))) await files.Recycle(pair,path,l!,ct,reader.NewHash);
                return Deleted(s,side);
            case Op.CreateLocalFolder:
                using(Show(new(PairActivityKind.CreateFolder,WriteSide:Side.Local,WritePath:path))) return Settle(s,ownedRoot,path,files.Folder(pair,path,l),remote);
#if WINDOWS
            case Op.PlaceOnline: using(Show(new(PairActivityKind.PlaceOnline,WriteSide:Side.Local,WritePath:path))) return PlaceOnline(s);
#endif
            case Op.MoveLocal: case Op.RenameCaseLocal:
                using(Show(new(PairActivityKind.Move,Side.Local,Side.Local,path,s.Target)))
                    return Done(s,files.Move(pair,path,s.Target!,l,s.Op==Op.RenameCaseLocal),s.Other?.Remote ?? remote,s.Target);
            default: throw new ArgumentOutOfRangeException(nameof(s));
        }
    }
    // Only a Windows Cloud Files root is ever owned; elsewhere the settled facts are recorded as read.
    private Recorded Settle(Step s,bool ownedRoot,string path,LocalFacts? local,RemoteFacts? remote) =>
#if WINDOWS
        Done(s,ownedRoot && local is {Size:>=0} && remote is {Size:>=0} && local.IsFolder==remote.IsFolder && !LocalFacts.IsPointer(local) &&
            (remote.IsFolder || remote is {Rev:not null,Hash:not null}) ? Badge(s.Op,path,local,remote) : local,remote);
#else
        Done(s,local,remote);
#endif
    private async Task<Task<Recorded>?> ApplyLocal(Step s,bool caught,bool ownedRoot,CancellationToken ct,Func<Exception,bool> diskFull,CancellationToken spaceExhausted)
    {
        var r=s.Row;
#if WINDOWS
        if(s.Op==Op.Release) return await PooledRelease(s,ct,spaceExhausted);
        if(ownedRoot && r.Base is {IsFolder:false} b && r.Local is {IsFolder:false} l && l.FileId==b.LocalFileId && LocalNative.IsLink(l.Cloud) &&
            (s.Op==Op.DeleteLocal || s.Op is Op.Download or Op.PlaceOnline && r.Remote?.Hash!=b.RemoteHash)) Badge(s.Op,On(r,Side.Local),l,null,b);
#endif
        if(s.Op!=Op.Download) return One(s,caught,ct,diskFull,ownedRoot:ownedRoot);
#if WINDOWS
        if(LocalFacts.IsPointer(r.Local))
        {
            using var reading=PairActivitySlot.Show(new(PairActivityKind.Download,Side.Remote,Side.Local,On(r,Side.Remote),On(r,Side.Local)));
            await Keep(s,ct); return null;
        }
#endif
        return await Download(s,caught,ct,ownedRoot,diskFull,spaceExhausted);
    }
    private async Task<Task<Recorded>?> Download(Step s,bool caught,CancellationToken ct,bool ownedRoot,Func<Exception,bool> diskFull,CancellationToken spaceExhausted)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        files.CheckName(path);
        if(remote is not {IsFolder:false,Rev:not null,Hash:not null,Size:>=0}) return Task.FromResult(Status(s,RecordKind.Failed,nameof(TextKey.FailRemoteUnreadable)));
        var reading=Show(new(PairActivityKind.Download,Side.Remote,Side.Local,On(r,Side.Remote),path,FileSize:remote.Size));
        Stream body;
        // A full disk stops only the open: the link ends before the body is read, so a started write finishes under ct.
        var opening=spaceExhausted.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(ct,spaceExhausted) : null;
        try {body=await reader.DownloadAsync(Remote(On(r,Side.Remote)),remote.Rev,opening?.Token ?? ct);}
        catch(OperationCanceledException) when(spaceExhausted.IsCancellationRequested && !ct.IsCancellationRequested) {reading?.Dispose(); return null;}
        catch(FileNotFoundException) {reading?.Dispose(); return Task.FromResult(Status(s,RecordKind.Refused));}
        catch(HttpRequestException error) {reading?.Dispose(); return Task.FromResult(Waiting(s,error));}
        catch { reading?.Dispose(); throw; }
        finally { opening?.Dispose(); }
        if(spaceExhausted.IsCancellationRequested) { reading?.Dispose(); await body.DisposeAsync(); return null; }
        return Place();
        async Task<Recorded> Place()
        {
            using var transferring=reading; await using var stream=body; using var hash=reader.NewHash();
            async Task<bool> Replacing()
            {
                if(!l!.IsFolder)
                {
                    // The checked PC file is replaced by the recorded Dropbox version (a who-wins choice): drop the record first, or a stop
                    // between recycling it and installing would read as a PC delete of a synced file and delete Dropbox's copy.
                    if(r.Base is {IsFolder:false} saved && saved.RemoteHash==remote.Hash) await store.RecordAsync(pair.Id,[Status(s,RecordKind.Unbase,r.LastError)],ct);
                    return true;
                }
                var result=await FolderDelete(new(Op.DeleteLocal,r),Side.Local,caught,ct,diskFull);
                if (result.Kind is RecordKind.Unbase or RecordKind.Synced) Report(new(Op.DeleteLocal,r),Side.Local,result);
                else if (result.Kind != RecordKind.Waiting || result.Note != null) log.Result(nameof(Op.DeleteLocal), result.Kind.ToString(), path);
                if(result.Kind==RecordKind.Failed && result.Note==nameof(TextKey.RecycleFailed)) throw new ItemFailedException(path,TextKey.RecycleFailed,null);
                return result.Local==null && result.Kind is RecordKind.Unbase or RecordKind.Synced && result.Note!=nameof(TextKey.InfoFolderKept);
            }
            var facts=await files.Place(pair,path,remote,l,stream,hash,Replacing,ct,reader.NewHash);
            return Settle(s,ownedRoot,path,facts,remote);
        }
    }
    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    private async Task RemoteBatch(List<Step> steps,List<Recorded> results,CancellationToken ct,bool ownedRoot=false,bool admitted=false,Dictionary<Step,WriteResult?>? received=null)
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
                    var destination=On(r,Side.Remote); var path=Remote(destination);
                    switch(op)
                    {
                        case Op.Upload:
                            if(r.Remote is {Rev:null} || r.Remote?.IsFolder==true) {results.Add(Status(s,RecordKind.Refused)); continue;}
                            var source=On(r,Side.Local); uploads.Add(new(files.Source(pair,source,r.Local),path,r.Remote?.Rev,r.Local!,source,destination)); break;
                        case Op.DeleteRemote:
                            if(!(admitted || MayDelete(r,Side.Remote)) || r.Remote is not {IsFolder:false,Rev:not null}) {results.Add(Status(s,RecordKind.Refused)); continue;}
                            deletes.Add(new(path,r.Remote.Rev)); break;
                        case Op.CreateRemoteFolder: paths.Add(path); break;
                        case Op.MoveRemote: case Op.RenameCaseRemote: case Op.RenameRemote:
                            moves.Add(new(path,Remote(s.Target!),op==Op.RenameRemote ? r.Remote!.Id : null)); break;
                        default: throw new ArgumentOutOfRangeException(nameof(steps));
                    }
                    sent.Add(s);
                }
                catch(Exception e) when(!ct.IsCancellationRequested) {if(received!=null) received[s]=new(Outcome.Permanent,null,null,null); else results.Add(Error(s,e,op==Op.Upload?Side.Local:Side.Remote));}
            }
            if(sent.Count==0) return;
            await Submit(sent,uploads,paths,moves,deletes,results,ct,ownedRoot,received);
        }
        finally {foreach(var u in uploads) u.Content.Dispose();}
    }
    private static IDisposable? Submitted(Op op,List<Step> sent) {
        if(op==Op.Upload) return null;
        var kind=op.IsMove()?PairActivityKind.Move:op==Op.DeleteRemote?PairActivityKind.Delete:PairActivityKind.CreateFolder;
        var path=sent.Count==1?On(sent[0].Row,Side.Remote):null;
        return Show(new(kind,kind==PairActivityKind.Move?Side.Remote:null,Side.Remote,
            kind==PairActivityKind.Move?path:null,kind==PairActivityKind.Move?(sent.Count==1?sent[0].Target:null):path,ItemCount:sent.Count));
    }
    private async Task Submit(List<Step> sent,List<UploadItem> uploads,List<string> paths,List<MoveItem> moves,List<DeleteItem> deletes,List<Recorded> results,CancellationToken ct,bool ownedRoot,Dictionary<Step,WriteResult?>? received)
    {
        var op=sent[0].Op;
        IReadOnlyList<WriteResult> replies;
        try
        {
            using var group=Submitted(op,sent);
            replies=op switch {Op.Upload=>await writer.UploadAsync(uploads,ct),Op.DeleteRemote=>await writer.DeleteAsync(deletes,ct),Op.MoveRemote or Op.RenameCaseRemote or Op.RenameRemote=>await writer.MoveAsync(moves,ct),_=>await writer.CreateFoldersAsync(paths,ct)};
            if(ct.IsCancellationRequested) {
                if(replies.Any(r => r.Outcome==Outcome.Lost)) Relist();
                ct.ThrowIfCancellationRequested();
            }
            if(replies.Count!=sent.Count) throw new InvalidDataException();
        }
        catch(Exception) when(!ct.IsCancellationRequested) { replies=[]; }
        for(int i=0;i<sent.Count;i++)
        {
            var s=sent[i];
            // The feed settles a Dropbox rename; until then its row backs off and the caller gets the actual reply.
            if(received!=null) { received[s]=replies.Count==0?null:replies[i]; if(replies.Count!=0 && replies[i].Outcome==Outcome.Done) results.Add(Status(s,RecordKind.Refused)); continue; }
            if(op==Op.Upload && ((LocalReadStream)uploads[i].Content).Failure is {} failure) results.Add(Error(s,failure,Side.Local));
            else if(replies.Count==0) results.Add(Status(s,RecordKind.Lost));
            else if(replies[i].Outcome!=Outcome.Done) results.Add(RemoteError(s,replies[i]));
            else if(op==Op.DeleteRemote) results.Add(Deleted(s,Side.Remote));
            else if(replies[i].Facts==null) results.Add(Status(s,RecordKind.Lost));
            else if(op is Op.Upload or Op.CreateRemoteFolder) results.Add(Settle(s,ownedRoot,On(s.Row,Side.Local),s.Row.Local,replies[i].Facts));
            else results.Add(Done(s,s.Other?.Local ?? s.Row.Local,replies[i].Facts,s.Target));
            Report(s,Side.Remote,results[^1]);
        }
    }
}
