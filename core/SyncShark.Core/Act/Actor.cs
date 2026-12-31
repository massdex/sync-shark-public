using static SyncShark.Core.Contracts.PairActivitySlot;
using SyncShark.Core.Store;
#if WINDOWS
using SyncShark.Core.LocalFeed;
#endif
namespace SyncShark.Core.Act;

/// <summary>Applies one pair’s planned operations, recording effects in the run log and optional application log. It takes <paramref name="storing"/>, the lock of the pair's Dropbox feed, while it changes capitals in Dropbox.</summary>
public sealed partial class Actor(PairDef pair, Func<PathScope> scope, IObservedStore observed, IBaseStore store, ILocalFiles files,
    IRemoteReader reader, IRemoteWriter writer, EngineSettings settings, ILog sink, TimeProvider clock, Action relist, ILog? appLog = null, Func<PathScope>? savedScope = null,
    Action<Exception>? activityFailed = null, SemaphoreSlim? storing = null) : ILog
{
    private ILog log => this;
    void ILog.Line(string text) {
        sink.Line(text);
        if (activityFailed != null && sink.LastFailure is {} error) activityFailed(error);
    }
    private static string On(ItemRow row, Side side)
    {
        var leaf = (side == Side.Local ? row.LocalName ?? row.RemoteName : row.RemoteName ?? row.LocalName) ?? PathNames.Name(row.Path);
        if (!PathNames.IsSingleSegment(leaf)) throw new ArgumentException(nameof(leaf));
        return PathNames.Folder(row.Path) + leaf;
    }
    private string Remote(string path) => PathNames.RootedDropboxPath(pair.RemoteRoot, PathNames.NormalizeInventoryPath(path));
    // The path a request may carry: a respelled one is no Dropbox address, so its item fails as a name that cannot be used.
    private string Address(string path) => RelativePaths.IsRespelled(path) ? throw new ItemFailedException(path,TextKey.FailNameForbidden,null) : Remote(path);
    private Recorded Status(Step s, RecordKind kind, string? note = null, TimeSpan? wait = null)
    {
        var next = kind switch {
            RecordKind.Failed when SavedNotice.Read(note).Reason is nameof(TextKey.FailNameForbidden) or nameof(TextKey.FailChooseVersion)
                or nameof(TextKey.FailDriveUnsupported) or nameof(TextKey.FailDriveReadOnly) || LocalFacts.IsSkipped(note) => long.MaxValue,
            RecordKind.Waiting or RecordKind.Failed or RecordKind.Refused => (clock.GetUtcNow() + (wait ?? settings.Backoff.RetryDelay(kind == RecordKind.Waiting ? 1 : s.Row.Tries + 1))).ToUnixTimeMilliseconds(),
            _ => 0 };
        // For these four kinds the note is the operation name, used as a log label rather than a stored notice.
        if (kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Split or RecordKind.ExportOnly) note = s.Op.ToString();
        return new(s.Row,kind,s.Row.Local,s.Row.Remote,null,note,next,s.Other);
    }
    private static Recorded Done(Step s,LocalFacts? local,RemoteFacts? remote,string? path=null,RecordKind kind=RecordKind.Synced) =>
        new(s.Row,kind,local,remote,path,s.Note == "KindChange" ? null : s.Note,0,s.Other,
            Again: s.Op is (Op.Download or Op.Upload or Op.PlaceOnline) && s.Row.LocalName is {} left && s.Row.RemoteName is {} right && left!=right);
    private static Recorded Deleted(Step s,Side side) => Done(s,side==Side.Local?null:s.Row.Local,side==Side.Remote?null:s.Row.Remote,
        kind:(side==Side.Local?s.Row.Remote!=null:s.Row.Local!=null)?RecordKind.Unbase:RecordKind.Synced);
    private static bool Limited(WriteResult? result) => result is { Wait: not null, Error: nameof(TextKey.WaitTooManyRequests) or nameof(TextKey.WaitTooManyWrites) };
    private Recorded Waiting(Step s, Exception error)
    {
        var reply = (error as RefusedReadException)?.Reply;
        if (error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } || Limited(reply)) return Status(s, RecordKind.Waiting);
        var refused = WriteResult.LogRefusal(log, s.Op.ToString(), s.Row.Path, error);
        log.Result(s.Op.ToString(), reply is { Outcome: not Outcome.Transient } ? reply.Outcome.ToString() : nameof(RecordKind.Waiting), s.Row.Path,
            refused ? Text.Get(TextKey.WaitItemRetry) : "", refused ? null : error);
        return Status(s, RecordKind.Waiting);
    }
    private Recorded Error(Step s,Exception e,Side side) => e switch {
        _ when side==Side.Remote && e is RefusedReadException {Reply:{Outcome:Outcome.Transient} retry} => RemoteError(s,retry),
        // The connection dropped, or the answer broke off or cannot be parsed: Dropbox said nothing about the item.
        _ when side==Side.Remote && e is HttpRequestException {StatusCode:null} or HttpIOException or System.Text.Json.JsonException or RefusedReadException {Reply.Outcome:Outcome.Lost} => Waiting(s,e),
        // The look at the end of the content met a limit, which says nothing about the item. The record's line is its only trace.
        HttpRequestException {StatusCode:System.Net.HttpStatusCode.TooManyRequests} when s.Op==Op.Download => Status(s,RecordKind.Waiting,nameof(System.Net.HttpStatusCode.TooManyRequests)),
        ChangedUnderneathException or FileNotFoundException => Status(s,RecordKind.Refused),
        IOException io when LocalErrors.Missing(io.HResult) || (io.HResult & ushort.MaxValue) is LocalErrors.ErrorFileExists or LocalErrors.ErrorAlreadyExists => Status(s,RecordKind.Refused),
        ItemFailedException { Cause: TextKey.RecycleUnavailable, RefusedHash: {} hash } when s.Row.Local is { IsFolder: false, Size: >= 0 } =>
            Status(s, RecordKind.Failed, RecycleRefusal.Note(pair, s.Row, hash)),
        // A move refused at its destination names that path, as a move note names its other path.
        ItemFailedException { Cause: TextKey.FailNameForbidden } named when PathNames.Key(named.Path) != s.Row.Key =>
            Status(s, RecordKind.Failed, SavedNotice.Of(nameof(TextKey.FailNameForbidden), named.Path)),
        ItemFailedException item => Status(s,RecordKind.Failed,item.Cause.ToString()),
        _ => Status(s,RecordKind.Failed,LocalErrors.Cause(e,s.Op==Op.Download ? TextKey.DownloadIncomplete :
            side==Side.Local?TextKey.FailLocalUnreadable:TextKey.FailRemoteUnreadable).ToString()) };
    internal void Relist() { log.Line(LogLine.Of(LogLine.StageKind,nameof(Relist),"","",LogLine.EndedOutcome)); relist(); } // Names the restart's start walk as this refresh.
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
                    side=Side.Remote; using var lookup=Show(new(PairActivityKind.ReadFile,side,ReadPath:On(s.Row,side)) {Reason=Text.Get(TextKey.ReasonDeletion)}); history=await reader.LastDeletionAsync(Address(On(s.Row,side)),ct) ?? new(false,null,null);
                    if(history is not {IsDeleted:true,LastHash:not null}) {ready.Add(new(s.Row,null,history)); continue;}
                }
                else if(s.Op!=Op.NeedHash) throw new ArgumentOutOfRangeException(nameof(needs));
                side=Side.Local;
                using var reading=Show(new(PairActivityKind.ReadFile,side,ReadPath:On(s.Row,side)) {Reason=Text.Get(TextKey.ReasonHash)});
#if WINDOWS
                if(LocalFacts.IsPointer(s.Row.Local)) {ready.Add(new(s.Row,Label(On(s.Row,side),s.Row.Local).Hash,history)); continue;}
#endif
                using var source=files.Source(pair,On(s.Row,side),s.Row.Local);
                using var hash=reader.NewHash(); var digest=await ContentDigest.Digest(source,hash,null,ct);
                ready.Add(new(s.Row,digest,history));
            }
            // Dropbox's own answer about this path (409), which stays the same: a refused sign-in or right says nothing about the history.
            catch(RefusedReadException e) when(e is {StatusCode:System.Net.HttpStatusCode.Conflict,Reply.Outcome:Outcome.Permanent})
            {
                WriteResult.LogRefusal(log,s.Op.ToString(),s.Row.Path,e);
                ready.Add(new(s.Row,null,new(true,null,null)));
            }
            catch(Exception e) when(!ct.IsCancellationRequested && !RemoteReadStoppedException.StopsPair(e)) { errors.Add(side==Side.Remote && e is HttpRequestException http ? Waiting(s,http) : Report(s,side,Error(s,e,side),e)); }
        }
        await Record(errors,ct); return ready;
    }
    private static bool KindChange(ItemRow r) => r.Local is {} local && r.Remote is {} remote && local.IsFolder != remote.IsFolder;
    // No base, no delete, except a proven deletion under Respect deletes and a loser-only item under Match exactly.
    private bool MayDelete(ItemRow row,Side side) => row.Base!=null || KindChange(row) || scope().Range(row.Key) switch {
        {OneSide:OneSidePolicy.RespectDeletes} => side==Side.Local && row.Local!=null && row.Remote==null,
        {OneSide:OneSidePolicy.MatchExactly} => side==Side.Local ? row.Local!=null && row.Remote==null : row.Remote!=null && row.Local==null,
        _ => false };
    // childOfRemoval: a child its folder's removal already admitted (recorded and unchanged, or owned by a losing conflict folder).
    private async Task<Recorded> One(Step s,WorkingFile file,bool caught,CancellationToken ct,Func<Exception,bool> diskFull,bool childOfRemoval=false,bool ownedRoot=false,bool loser=false,bool replacement=false,Dictionary<string,bool>? staged=null,bool below=false)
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
                // A staged parent download owns its descendants even when the child is due in a different batch. A folder with something left out
                // below it cannot go for that file, so what was synced goes by its own deletion.
                if(!childOfRemoval && side==Side.Local && remote==null) foreach(var ancestor in PathNames.Ancestors(r.Key))
                    if(await Staged(ancestor,staged ??= new(),ct)) { if(r.Base!=null && scope().HasRuleAtOrUnder(Side.Remote,ancestor)) { below=true; break; } return Status(s,RecordKind.Waiting); }
                if((side==Side.Local?l?.IsFolder:remote?.IsFolder)==true) return await FolderDelete(s,side,caught,ct,diskFull,loser,replacement,ownedRoot,below);
                file.Start(s.Op,path);
                using(Show(new(PairActivityKind.Delete,WriteSide:side,WritePath:path) {IsFolder=l?.IsFolder}))
                {
                    await SaveBeforeReplacing(s,ct);
                    var copy = await files.Recycle(pair,path,l!,ct,reader.NewHash);
                    return Deleted(s,side) with { Recovery = !replacement && remote == null ? copy : null };
                }
            case Op.CreateLocalFolder:
                using(Show(new(PairActivityKind.CreateFolder,WriteSide:Side.Local,WritePath:path))) return Settle(s,ownedRoot,path,files.Folder(pair,path,l),remote);
#if WINDOWS
            case Op.PlaceOnline:
                file.Start(s.Op,path);
                await SaveBeforeReplacing(s,ct);
                using(Show(new(PairActivityKind.PlaceOnline,WriteSide:Side.Local,WritePath:path))) return PlaceOnline(s);
#endif
            case Op.MoveLocal: case Op.RenameCaseLocal:
                if(l?.IsFolder==false) file.Start(s.Op,s.Target!,path);
                using(Show(new(PairActivityKind.Move,Side.Local,Side.Local,path,s.Target)
                    {IsFolder=l?.IsFolder,Reason=Text.Get(TextKey.ReasonChangedRemote)}))
                    return Done(s,files.Move(pair,path,s.Target!,l,s.Op==Op.RenameCaseLocal),s.Other?.Remote ?? remote,s.Target);
            default: throw new ArgumentOutOfRangeException(nameof(s));
        }
    }
    // What loses a conflict on this device goes only after the database has taken a save for its row. Its record, facts and notice stay, so a stop from here on decides the same conflict again.
    private Task SaveBeforeReplacing(Step s,CancellationToken ct) => NoticeKeys.ReplacedLocal(s.Note)
        ? store.RecordAsync(pair.Id,[new(s.Row,RecordKind.Refused,s.Row.Local,s.Row.Remote,null,null,0)],ct) : Task.CompletedTask;
    // Whether a file and a folder of this name meet. The steps of one group share their parents, so each parent is read once for them.
    private async Task<bool> Staged(string folder,Dictionary<string,bool> known,CancellationToken ct)
    {
        if(!known.TryGetValue(folder,out var staged))
            known[folder]=staged=await At(folder,ct) is {} row && KindChange(row);
        return staged;
    }
    // Only a Windows Cloud Files root is ever owned; elsewhere the settled facts are recorded as read.
    private Recorded Settle(Step s,bool ownedRoot,string path,LocalFacts? local,RemoteFacts? remote) =>
#if WINDOWS
        Done(s,ownedRoot && local is {Size:>=0} && remote is {Size:>=0} && local.IsFolder==remote.IsFolder &&
            (remote.IsFolder || remote is {Rev:not null,Hash:not null}) ? ExplorerMarks.Badge(pair,unticked,s.Op,path,local,remote) : local,remote);
#else
        Done(s,local,remote);
#endif
    private async Task<Task<Recorded>?> ApplyLocal(Step s,WorkingFile file,bool caught,bool ownedRoot,CancellationToken ct,Func<Exception,bool> diskFull,CancellationToken spaceExhausted,Dictionary<string,bool>? staged=null)
    {
        var r=s.Row;
#if WINDOWS
        if(s.Op==Op.Release) return await PooledRelease(s,file,ct,spaceExhausted);
        if(ownedRoot && r.Base is {IsFolder:false} b && r.Local is {IsFolder:false} l && l.FileId==b.LocalFileId && LocalNative.IsReparsePoint(l.Cloud) &&
            (s.Op==Op.DeleteLocal || s.Op is Op.Download or Op.PlaceOnline && r.Remote?.Hash!=b.RemoteHash)) ExplorerMarks.Badge(pair,unticked,s.Op,On(r,Side.Local),l,null,b);
#endif
        if(s.Op!=Op.Download) return One(s,file,caught,ct,diskFull,ownedRoot:ownedRoot,staged:staged);
#if WINDOWS
        if(LocalFacts.IsPointer(r.Local))
        {
            using var reading=PairActivitySlot.Show(new(PairActivityKind.Download,Side.Remote,Side.Local,On(r,Side.Remote),On(r,Side.Local))
                {Reason=Text.Get(TextKey.ReasonKeep)});
            file.Start(r.Local!.Cloud.HasFlag(LocalFacts.Pinned)?Op.Keep:s.Op,On(r,Side.Local));
            await Keep(s,file,ct); return null;
        }
#endif
        return await Download(s,file,caught,ct,ownedRoot,diskFull,spaceExhausted);
    }
    // One function: the opened content and the shown activity go on to the placing or are closed here, on every way out, and what is replaced belongs to this same checked row.
    private async Task<Task<Recorded>?> Download(Step s,WorkingFile file,bool caught,CancellationToken ct,bool ownedRoot,Func<Exception,bool> diskFull,CancellationToken spaceExhausted)
    {
        var r=s.Row; var l=r.Local; var remote=r.Remote; var path=On(r,Side.Local);
        files.CheckName(path);
        if(remote is not {IsFolder:false,Rev:not null,Hash:not null,Size:>=0}) return Task.FromResult(Status(s,RecordKind.Failed,nameof(TextKey.FailRemoteUnreadable)));
        // A folder that has to stay is known before its file is fetched or room is made for it. It is asked again after that, as something left out can move in meanwhile.
        if(l is {IsFolder:true} && MayHoldLeftOut(r)) return Task.FromResult(Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers)));
        if(await BothChanged(r,Side.Local,ct)) s=s with {Note=nameof(TextKey.InfoTieRemoteWon)};
        if (await Restore(s, path, remote, ownedRoot, Replacing, ct, spaceExhausted) is {} restored) return Task.FromResult(restored);
        if (spaceExhausted.IsCancellationRequested) return null;
        // A Keep of a changed version is started already and stays the same row under its own operation.
        if(file.Sequence==0) file.Start(s.Op,path,total:remote.Size);
        else file.Total=remote.Size;
        var reading=Show(new(PairActivityKind.Download,Side.Remote,Side.Local,On(r,Side.Remote),path,BytesTotal:remote.Size,FileSize:remote.Size)
            {Reason=Text.Get(l==null?TextKey.ReasonAddLocal:TextKey.ReasonUpdateLocal)});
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
        if(Excluded(s)) { reading?.Dispose(); await body.DisposeAsync(); return Task.FromResult(Status(s,RecordKind.Refused)); } // Left out while it waited.
        return Place(s, path, remote, ownedRoot, Replacing, reading, body, ct, file);
        async Task<bool> Replacing()
        {
            await SaveBeforeReplacing(s,ct);
            if(Stale) throw new ChangedUnderneathException(path); // Left out while the new version was read or the row was saved.
            if(!l!.IsFolder)
            {
                // The checked PC file is replaced by the recorded Dropbox version (a who-wins choice): drop the record first, or a stop
                // between recycling it and installing would read as a PC delete of a synced file and delete Dropbox's copy.
                if(r.Base is {IsFolder:false} saved && saved.RemoteHash==remote.Hash) await store.RecordAsync(pair.Id,[Status(s,RecordKind.Unbase,r.LastError)],ct);
                return true;
            }
            var result=await FolderDelete(new(Op.DeleteLocal,r),Side.Local,caught,ct,diskFull);
            if (result.Kind is RecordKind.Unbase or RecordKind.Synced) Report(new(Op.DeleteLocal,r),Side.Local,result);
            else if (result.Kind != RecordKind.Waiting || result.Note != null) log.Result(nameof(Op.DeleteLocal), result.Kind.ToString(), path, result.Note ?? "");
            if(result.Kind==RecordKind.Failed && result.Note==nameof(TextKey.RecycleFailed)) throw new ItemFailedException(path,TextKey.RecycleFailed,null);
            // Something in the folder could not go yet and keeps its own reason; the kinds do not stand in the way.
            if(result.Kind is RecordKind.Waiting or RecordKind.Refused) throw new ChangedUnderneathException(path);
            return result.Local==null && result.Kind is RecordKind.Unbase or RecordKind.Synced && result.Note!=nameof(TextKey.InfoFolderKept);
        }
    }
    private async Task<Recorded> Place(Step s, string path, RemoteFacts remote, bool ownedRoot, Func<Task<bool>> replacing,
        OperationScope? reading, Stream body, CancellationToken ct, WorkingFile file)
    {
        using var transferring = reading; await using var stream = body; using var hash = reader.NewHash();
        var (facts, kept) = await files.Place(pair, path, remote, s.Row.Local, stream, hash, replacing, ct, reader.NewHash, bytes => {
            file.Update(bytes);
            reading?.Update(bytes);
        });
        return Naming(kept, Settle(s, ownedRoot, path, facts, remote));
    }
    // A notice that this device's version was replaced names its bin entry, so that the user can take that version back.
    private static Recorded Naming(string? kept, Recorded done) => kept != null && NoticeKeys.ReplacedLocal(done.Note) ? done with { Note = SavedNotice.Of(done.Note!, kept) } : done;
}
