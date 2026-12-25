using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);
using Request = (long Connection, long Transfer, long RequestKey);

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    private static FileVersion Version(RemoteFacts? remote, string path) => remote is { IsFolder:false, Rev:{} rev, Hash:{} hash, Size:>=0 }
        ? (rev,hash,remote.Size) : throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);

    private System.Collections.Concurrent.ConcurrentQueue<(string Path,Exception Error)> unticked=new(); // Ticks that failed in this batch.
    private LocalFacts Badge(Op op,string path,LocalFacts local,RemoteFacts? remote,BaseFacts? clear=null)
    {
        try
        {
            using var t=new HeldTarget(pair,path);
            using var read=t.Open(LocalNative.ReadAttributes,FileShare.Read);
            var info=LocalNative.Info(read);
            bool linked=LocalNative.IsReparsePoint(info.Attributes);
            // Only an agreement record adopts a resident file observed with foreign pin intent masked.
            if(info.Links!=1 || (op!=Op.Record && linked!=LocalNative.IsReparsePoint(local.Cloud))) return local;
            bool synced=false, ownedFolder=false;
            var previous=linked ? CloudFiles.CfGetPlaceholderInfo(read,out synced,out ownedFolder).Version : null;
            if(linked && local.IsFolder && !ownedFolder) return local;
            FileVersion? version=clear!=null || local.IsFolder ? null : Version(remote,path);
            if(clear!=null ? !synced || previous is not {} old || old.Hash!=clear.RemoteHash || old.Size!=clear.RemoteSize :
                synced && previous==version) return local;
            using var h=LocalWrites.Hold(t.Full,LocalNative.MarkAccess,local);
            if(clear!=null) CloudFiles.CfSetInSyncState(h,false);
            else if(!linked) CloudFiles.CfConvertToPlaceholder(h,version,dehydrate:false);
            else CloudFiles.CfUpdatePlaceholder(h,version);
            return LocalNative.Facts(h);
        }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)) { unticked.Enqueue((path,e)); return local; } // Explorer status cannot fail a sync effect.
    }
    // Waiting items carry their own pending state; the root's mark covers only the root itself.
    internal static void MarkAgreedRoot(PairDef pair,ILog log)
    {
        try
        {
            using var h=NativeWrites.Open(pair.LocalRoot,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite);
            if(LocalNative.Info(h).Identity!=LocalWalk.Expected(pair.Roots!)) throw new ChangedUnderneathException(pair.LocalRoot);
            CloudFiles.CfGetPlaceholderInfo(h,out var synced);
            if(!synced) CloudFiles.CfSetInSyncState(h,true);
        }
        catch(Exception e) when(e is not OutOfMemoryException)
        { log.Line(LogLine.Of(LogLine.EffectKind,nameof(MarkAgreedRoot),pair.LocalRoot,"",nameof(RecordKind.Failed),e)); }
    }
    /// <summary>Restore missing managed names from the last completed local observation before Repair.</summary>
    public async Task RestoreAsync(CancellationToken ct)
    {
        List<Recorded> refused=[];
        await foreach(var row in store.RestoreRowsAsync(pair.Id,ct))
        {
            var path=On(row,Side.Local);
            if(!Gone(path)) continue;
            // No file can be put back under a name Windows refuses. Without its record it is a file only in Dropbox, which gets the notice of
            // such a name; with the record, its absence would count as a deletion on the PC.
            if(!CanName(path))
            {
                refused.Add(Status(new(Op.PlaceOnline,row),RecordKind.Unbase,row.LastError));
                continue;
            }
            try
            {
                using var target=new HeldTarget(pair,path,true);
                if(target.Lookup(LocalStat.Read)!=null) continue;
                if(row.Base is not {IsFolder:false,RemoteRev:{} rev,RemoteHash:{} hash,RemoteSize:>=0,LocalMtimeTicks:{} ticks} b) throw new ChangedUnderneathException(path);
                Create(target,(rev,hash,b.RemoteSize.Value),new DateTimeOffset(ticks,TimeSpan.Zero));
            }
            // The folder it goes into cannot be opened, for one: the same, and the others go on. The pair's own folder and a full disk still end the session.
            catch(Exception e) when(LocalErrors.IsFileFailure(e) && !InsufficientSpaceException.IsDiskFull(e) || e is ChangedUnderneathException changed && changed.Path!=pair.LocalRoot)
            {
                appLog.Result(nameof(RestoreAsync),nameof(RecordKind.Failed),path,pair.Id,e);
                refused.Add(Status(new(Op.PlaceOnline,row),RecordKind.Unbase,row.LastError));
                continue;
            }
            appLog.Result(nameof(RestoreAsync),nameof(Outcome.Done),path,pair.Id);
        }
        if(refused.Count!=0) await store.RecordAsync(pair.Id,refused,ct);
    }
    // An item that cannot be looked at is not known to be gone.
    private bool Gone(string path)
    {
        try { return LocalStat.Read(pair,path).Facts==null; }
        catch(Exception e) when(LocalErrors.IsFileFailure(e)) { return false; }
    }
    private static void Create(HeldTarget target,FileVersion version,DateTimeOffset modified) =>
        CloudFiles.CfCreatePlaceholders(Path.GetDirectoryName(target.Full)!,Path.GetFileName(target.Full),version,modified);

    /// <summary>Make all physically present owned placeholders resident; throw naming the blocking item, or the disk-full error unchanged.</summary>
    public async Task MaterializeAsync(CancellationToken ct)
    {
        var roots=pair.Roots ?? throw new ItemFailedException(pair.LocalRoot,TextKey.FailRootUnbound,null);
        await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,roots,ct))
        {
            if(batch.Item2.Count!=0) throw new ChangedUnderneathException(batch.Item2[0].Path);
            foreach(var name in batch.Item1.Where(n=>LocalFacts.IsPointer(n.Facts)))
            {
                ct.ThrowIfCancellationRequested();
                using var target=new HeldTarget(pair,name.Path);
                using var h=LocalWrites.Hold(target.Full,LocalNative.ReadAttributes,name.Facts,FileShare.ReadWrite);
                try
                {
                    CloudFiles.CfHydratePlaceholder(h);
                    var after=LocalNative.Facts(h);
                    if(after.Size<0 || name.Facts!.Size!=0 && LocalFacts.IsPointer(after)) throw new ChangedUnderneathException(name.Path);
                    appLog.Result(nameof(MaterializeAsync),nameof(Outcome.Done),name.Path,pair.Id);
                }
                catch(Exception e) when(!InsufficientSpaceException.IsDiskFull(e)) { throw new InvalidDataException(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,name.Path),(TextArg.Message,e.Message)),e); }
            }
        }
    }

    // A callback never looks up a row. No consumer sees the stage until its complete body is verified.
    private async Task WithBody(string path,FileVersion version,Func<FileStream,Task> consume,CancellationToken ct,Action<long,long>? progress=null)
    {
        LocalWrites.CheckName(path);
        await using var body=await reader.DownloadAsync(Remote(path),version.Rev,ct);
        using var root=new HeldTarget(pair,Path.GetFileName(StageNames.For(pair)));
        using var stage=new DownloadStage(root.Full,FileAccess.ReadWrite);
        using var hash=reader.NewHash();
        await ContentDigest.VerifyBody(path,version.Size,version.Hash,body,hash,stage.File,ct,
            progress is null ? null : ()=>progress(version.Size,stage.File.Position));
        ct.ThrowIfCancellationRequested();
        await consume(stage.File);
    }

    /// <summary>Complete a Windows fetch for a pair-relative path and the exact identity supplied by the callback.</summary>
    public async Task FetchAsync(Request request,string path,FileVersion? version,long offset,long length,CancellationToken ct)
    {
        bool delivered=await TransferAsync(path,version,offset,length,(at,count,bytes,error)=>CloudFiles.CfExecute(request,at,count,bytes,error),ct,
            (total,completed)=>CloudFiles.CfReportProviderProgress(request.Connection,request.Transfer,total,completed));

        // A Keep and an ordinary open use the same fetch. Only the pinned file belongs in Keep history.
        if(delivered && version is {} v)
        {
            var file=new FileInfo(Path.Combine(pair.LocalRoot,path));
            if(file.Exists && (file.Attributes & LocalFacts.Excluded)==LocalFacts.Pinned &&
                (length==v.Size || !LocalFacts.IsOnlineOnlyAttributes(file.Attributes)))
                log.Line(LogLine.Effect(nameof(Op.Keep),path,"",nameof(Side.Local),v.Size));
            else appLog.Result(nameof(FetchAsync),nameof(Outcome.Done),path,pair.Id);
        }
    }

    internal async Task<bool> TransferAsync(string path,FileVersion? version,long offset,long length,Action<long,long,byte[]?,Exception?> transfer,CancellationToken ct,Action<long,long>? progress=null)
    {
        long sent=0;
        try
        {
            if(version is not {} v || offset<0 || length<0 || offset>v.Size-length) throw new InvalidDataException();
            if(!files.MakeRoom(pair,v.Size+length,ct)) throw new InsufficientSpaceException(new IOException(path));
            await WithBody(path,v,async stage=>
            {
                stage.Position=offset;
                var bytes=new byte[(int)Math.Min(settings.StreamCopyBufferBytes,length)];
                do
                {
                    int count=(int)Math.Min(length-sent,bytes.Length);
                    await stage.ReadExactlyAsync(bytes.AsMemory(0,count),ct);
                    ct.ThrowIfCancellationRequested();
                    transfer(offset+sent,count,bytes,null);
                    sent+=count;
                } while(sent<length);
            },ct,progress);
            return true;
        }
        catch(Exception e)
        {
            try { transfer(offset+sent,length-sent,null,e); }
            finally { log.Line(LogLine.Effect(LogLine.Fetch,path,"",nameof(RecordKind.Failed),version?.Size,error:e)); }
            return false;
        }
    }

    // Explorer status is best effort; only change the listed object, never its content or sync state.
    internal static void ReconcilePin(PairDef pair,string path,long id,bool excluded,ILog log)
    {
        try { SetPin(pair,path,id,excluded ? PinState.Excluded : PinState.Unspecified); }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException))
        { log.Line(LogLine.Of(LogLine.EffectKind,nameof(ReconcilePin),path,"",nameof(RecordKind.Failed),e)); }
    }

    /// <summary>Mark the relative file or folder with the requested pin intent.</summary>
    public void Pin(string path,bool pinned) => Pin(pair,scope(),path,pinned);

    internal static void Pin(PairDef pair,PathScope scope,string path,bool pinned) =>
        SetPin(pair,PathNames.Composed(path),null,pinned ? PinState.Pinned : PinState.Unpinned,scope);

    private static void SetPin(PairDef pair,string path,long? id,PinState state,PathScope? scope=null)
    {
        using var t=new HeldTarget(pair,path);
        const uint access=LocalNative.WriteAttributes|LocalNative.ReadAttributes;
        using var h=id==null ? t.Open(access,FileShare.ReadWrite) : NativeWrites.Open(t.Full,access,FileShare.ReadWrite);
        var info=LocalNative.Info(h);
        var facts=LocalNative.Facts(h,info);
        if(facts.Size<0 || id!=null && (facts.FileId!=id || info.Links!=1) || LocalNative.IsReparsePoint(info.Attributes)!=LocalNative.IsReparsePoint(facts.Cloud))
            throw new ChangedUnderneathException(path);
        bool excluded=info.Attributes.HasFlag(LocalFacts.Excluded);
        if(scope!=null && (excluded || scope.Excludes(path,null,info.Folder))) return;
        if(scope==null && excluded==(state==PinState.Excluded)) return;
        CloudFiles.CfSetPinState(h,state);
    }

    // Runs one Release inside the provider's transfer pool, like a download; a full disk stops releases not yet admitted.
    private async Task<Task<Recorded>?> PooledRelease(Step s,PairActivitySlot.WorkingFile work,CancellationToken ct,CancellationToken spaceExhausted)
    {
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(ct,spaceExhausted);
        try { return Task.FromResult(await reader.WithTransferAsync(()=>Release(s,work,ct),opening.Token)); }
        catch(OperationCanceledException) when(spaceExhausted.IsCancellationRequested && !ct.IsCancellationRequested) { return null; }
        catch(HttpRequestException e) { return Task.FromResult(Waiting(s,e)); }
    }

    private async Task<Recorded> Release(Step s,PairActivitySlot.WorkingFile work,CancellationToken ct)
    {
        var row=s.Row;
        var path=On(row,Side.Local);
        work.Start(s.Op,path);
        using var activity=PairActivitySlot.Show(new(PairActivityKind.FreeSpace,WriteSide:Side.Local,WritePath:path));
        var fresh=(await reader.ReadOneAsync(Remote(On(row,Side.Remote)),ct)).Facts ?? throw new ChangedUnderneathException(path);
        var v=Version(fresh,path);
        if(row.Base is not {IsFolder:false} b || fresh.Id!=b.RemoteId || v.Rev!=b.RemoteRev || v.Hash!=b.RemoteHash || v.Size!=b.RemoteSize ||
           row.Local is not { IsFolder:false } local || LocalFacts.IsPointer(local) || (local.Cloud & LocalFacts.Excluded)!=LocalFacts.Unpinned) throw new ChangedUnderneathException(path);
        using var t=new HeldTarget(pair,path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,local);
        using var file=new FileStream(h,FileAccess.Read);
        using var hash=reader.NewHash();
        if(file.Length!=v.Size || !await ContentDigest.Matches(file,hash,v.Hash,ct)) throw new ChangedUnderneathException(path);
        ct.ThrowIfCancellationRequested();
        if(local.Cloud.HasFlag(FileAttributes.ReparsePoint)) CloudFiles.CfUpdatePlaceholder(h,v,DateTimeOffset.FromUnixTimeSeconds(fresh.Modified),true);
        else CloudFiles.CfConvertToPlaceholder(h,v,dehydrate:true);
        return Done(s,LocalNative.Facts(h),fresh);
    }

    private Recorded PlaceOnline(Step s)
    {
        var row=s.Row;
        var path=On(row,Side.Local);
        var v=Version(row.Remote,path);
        var modified=DateTimeOffset.FromUnixTimeSeconds(row.Remote!.Modified);
        using var t=new HeldTarget(pair,path,true);
        if(row.Local==null)
        {
            LocalWrites.Check(t,null);
            Create(t,v,modified);
            return Done(s,LocalStat.Read(t.Full) ?? throw new ChangedUnderneathException(path),row.Remote);
        }
        if(!LocalFacts.IsPointer(row.Local)) throw new ChangedUnderneathException(path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,row.Local);
        if(CloudFiles.CfGetPlaceholderInfo(h).Version==null) throw new ChangedUnderneathException(path);
        CloudFiles.CfUpdatePlaceholder(h,v,modified,true);
        return Done(s,LocalNative.Facts(h),row.Remote);
    }

    private async Task Keep(Step s,PairActivitySlot.WorkingFile file,CancellationToken ct)
    {
        if(await Hydrate(s,ct)) return;
        // A changed version replaces the online-only file the way every download does: a complete, verified stage is renamed into place.
        var placement=await Download(s,file,true,ct,true,InsufficientSpaceException.IsDiskFull,default);
        var record=await placement!;
        if(record is not {Kind:RecordKind.Synced,Local:{} local})
        {
            await Record([Report(s,Side.Local,record)],ct);
            return;
        }
        var pinned=s.Row.Local!.Cloud.HasFlag(LocalFacts.Pinned);
        if(pinned)
        {
            Pin(On(s.Row,Side.Local),true);
            record=record with {Local=local with {Cloud=local.Cloud|LocalFacts.Pinned}};
        }
        await Record([record],ct);
        log.Line(EffectLine(pinned ? Op.Keep : Op.Download,Side.Local,record));
    }

    // Downloads the version the online-only file already names; false when Dropbox has another one.
    private async Task<bool> Hydrate(Step s,CancellationToken ct)
    {
        var row=s.Row;
        var path=On(row,Side.Local);
        if(await Fetched(path,row.Local,Version(row.Remote,path),ct) is not {} local) return false;
        var record=Done(s,local,row.Remote);
        await Record([record],ct);
        // The connected fetch reports a pinned file's Keep.
        if(!local.Cloud.HasFlag(LocalFacts.Pinned)) log.Line(EffectLine(Op.Download,Side.Local,record));
        return true;
    }

    // Fills an online-only file with the version it names and checks the bytes; null when another version is wanted.
    private async Task<LocalFacts?> Fetched(string path,LocalFacts? expected,FileVersion? wanted,CancellationToken ct)
    {
        using var t=new HeldTarget(pair,path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,expected);
        var v=CloudFiles.CfGetPlaceholderInfo(h).Version ?? throw new ChangedUnderneathException(path);
        if(wanted is {} other && other!=v) return null;
        // The fetch stages the whole file and then fills this one, so both must fit.
        if(!files.MakeRoom(pair,2*v.Size,ct)) throw new ItemFailedException(path,TextKey.FailLocalNoSpace,null);
        CloudFiles.CfHydratePlaceholder(h); // The connected fetch verifies and stages this exact revision.
        var local=LocalNative.Facts(h);
        using var resident=new FileStream(h,FileAccess.Read);
        using var hash=reader.NewHash();
        if(LocalFacts.IsPointer(local) || local.Size!=v.Size || !await ContentDigest.Matches(resident,hash,v.Hash,ct)) throw new ChangedUnderneathException(path);
        return local;
    }
}
