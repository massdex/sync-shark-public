using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);
using Request = (long Connection, long Transfer, long RequestKey);

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    private static FileVersion Version(RemoteFacts? remote, string path) => remote is { IsFolder:false, Rev:{} rev, Hash:{} hash, Size:>=0 }
        ? (rev,hash,remote.Size) : throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);

    private LocalFacts Badge(Op op,string path,LocalFacts local,RemoteFacts? remote,BaseFacts? clear=null)
    {
        try
        {
            using var t=new LocalWrites.Target(pair,path);
            using var read=t.Open(LocalNative.ReadAttributes,FileShare.Read);
            var info=LocalNative.Info(read);
            bool linked=LocalNative.IsLink(info.Attributes);
            // Only an agreement record adopts a resident file observed with foreign pin intent masked.
            if(info.Links!=1 || (op!=Op.Record && linked!=LocalNative.IsLink(local.Cloud))) return local;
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
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException)) { return local; } // Explorer status cannot fail a sync effect.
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
        { log.Line(LogLine.Of("Effect",nameof(MarkAgreedRoot),pair.LocalRoot,"","Failed",e)); }
    }
    /// <summary>Restore missing managed names from the last completed local observation before Repair.</summary>
    public async Task RestoreAsync(CancellationToken ct)
    {
        await foreach(var row in store.RestoreRowsAsync(pair.Id,ct))
        {
            if(row.Local is not {IsFolder:false,Size:>=0} local || !(LocalFacts.IsPointer(local) || local.Cloud.HasFlag(LocalFacts.Unpinned))) continue;
            var path=On(row,Side.Local);
            using var target=new LocalWrites.Target(pair,path,true);
            if(target.Lookup(LocalStat.Read)!=null) continue;
            if(row.Base is not {IsFolder:false,RemoteRev:{} rev,RemoteHash:{} hash,RemoteSize:>=0,LocalMtimeTicks:{} ticks} b) throw new ChangedUnderneathException(path);
            Create(target,(rev,hash,b.RemoteSize.Value),new DateTimeOffset(ticks,TimeSpan.Zero));
            appLog.Result(nameof(RestoreAsync),nameof(Outcome.Done),path,pair.Id);
        }
    }
    private static void Create(LocalWrites.Target target,FileVersion version,DateTimeOffset modified) =>
        CloudFiles.CfCreatePlaceholders(Path.GetDirectoryName(target.Full)!,Path.GetFileName(target.Full),version,modified);

    /// <summary>Make all physically present owned placeholders resident; throw naming the blocking item, or the disk-full error unchanged.</summary>
    public async Task MaterializeAsync(CancellationToken ct, string? under = null)
    {
        var roots=pair.Roots ?? throw new ItemFailedException(pair.LocalRoot,TextKey.FailRootUnbound,null);
        // Under a folder, the same physical walk without any rules or name ignores: every file kept on the PC must hold its bytes.
        var walk=under==null ? LocalWalk.WalkAsync(pair.LocalRoot,roots,ct) : Under(PathNames.NormalizeRelative(under),roots,ct);
        await foreach(var batch in walk)
        {
            if(batch.Item2.Count!=0) throw new ChangedUnderneathException(batch.Item2[0].Key);
            foreach(var name in batch.Item1.Where(n=>LocalFacts.IsPointer(n.Facts)))
            {
                ct.ThrowIfCancellationRequested();
                using var target=new LocalWrites.Target(pair,name.Path);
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

    // A file root is checked on its own; a folder is walked physically below it. Kept on the PC needs every item readable: an item whose
    // metadata cannot be read, or that Sync Shark never reads through (a link), is never taken as resident.
    private IAsyncEnumerable<(IReadOnlyList<LocalSeen>,IReadOnlyList<(string Key,bool IsFolder)>)> Under(string under,RootIds roots,CancellationToken ct)
    {
        var selected = LocalStat.Read(pair, under);
        if (selected.Facts is not { Size: >= 0 } facts) throw Unread(under);
        return !facts.IsFolder ? new[]{((IReadOnlyList<LocalSeen>)[selected],(IReadOnlyList<(string,bool)>)[])}.ToAsyncEnumerable()
            : LocalWalk.WalkAsync(pair.LocalRoot,roots,null,selected,ct).Select(b=>b.Seen.FirstOrDefault(n=>n.Facts?.Size<0) is {} unread ? throw Unread(unread.Path) : (b.Seen,b.Unread));
    }
    private static InvalidDataException Unread(string path) => new(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,path),(TextArg.Message,"")));
    // A callback never looks up a row. No consumer sees the stage until its complete body is verified.
    private async Task WithBody(string path,FileVersion version,Func<FileStream,Task> consume,CancellationToken ct,Action<long,long>? progress=null)
    {
        LocalWrites.CheckName(path);
        await using var body=await reader.DownloadAsync(Remote(path),version.Rev,ct);
        using var root=new LocalWrites.Target(pair,Path.GetFileName(StageNames.For(pair)));
        using var stage=new DownloadStage(root.Full,FileAccess.ReadWrite);
        using var hash=reader.NewHash();
        await ContentDigest.VerifyBody(path,version.Size,version.Hash,body,hash,stage.File,ct,
            progress is null ? null : ()=>progress(version.Size,stage.File.Position));
        ct.ThrowIfCancellationRequested(); await consume(stage.File);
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
            await WithBody(path,v,async stage=>
            {
                stage.Position=offset;
                var bytes=new byte[(int)Math.Min(EngineSettings.StreamCopyBufferBytes,length)];
                do
                {
                    int count=(int)Math.Min(length-sent,bytes.Length);
                    await stage.ReadExactlyAsync(bytes.AsMemory(0,count),ct);
                    ct.ThrowIfCancellationRequested();
                    transfer(offset+sent,count,bytes,null); sent+=count;
                } while(sent<length);
            },ct,progress);
            return true;
        }
        catch(Exception e)
        {
            try { transfer(offset+sent,length-sent,null,e); }
            finally { log.Line(LogLine.Effect("Fetch",path,"","Failed",version?.Size,error:e)); }
            return false;
        }
    }

    // Explorer status is best effort; only change the listed object, never its content or sync state.
    internal static void ReconcilePin(PairDef pair,string path,long id,bool excluded,ILog log)
    {
        try { SetPin(pair,path,id,excluded ? PinState.Excluded : PinState.Unspecified); }
        catch(Exception e) when(e is not (OutOfMemoryException or OperationCanceledException))
        { log.Line(LogLine.Of("Effect",nameof(ReconcilePin),path,"","Failed",e)); }
    }

    /// <summary>Mark the relative file or folder with the requested pin intent.</summary>
    public void Pin(string path,bool pinned) => Pin(pair,scope(),path,pinned);

    internal static void Pin(PairDef pair,PathScope scope,string path,bool pinned) =>
        SetPin(pair,PathNames.Composed(path),null,pinned ? PinState.Pinned : PinState.Unpinned,scope);

    private static void SetPin(PairDef pair,string path,long? id,PinState state,PathScope? scope=null)
    {
        using var t=new LocalWrites.Target(pair,path);
        const uint access=LocalNative.WriteAttributes|LocalNative.ReadAttributes;
        using var h=id==null ? t.Open(access,FileShare.ReadWrite) : NativeWrites.Open(t.Full,access,FileShare.ReadWrite);
        var info=LocalNative.Info(h); var facts=LocalNative.Facts(h,info);
        if(facts.Size<0 || id!=null && (facts.FileId!=id || info.Links!=1) || LocalNative.IsLink(info.Attributes)!=LocalNative.IsLink(facts.Cloud))
            throw new ChangedUnderneathException(path);
        bool excluded=info.Attributes.HasFlag(LocalFacts.Excluded);
        if(scope!=null && (excluded || scope.Excludes(path,null,info.Folder))) return;
        if(scope==null && excluded==(state==PinState.Excluded)) return;
        CloudFiles.CfSetPinState(h,state);
    }

    // Runs one Release inside the provider's transfer pool, like a download; a full disk stops releases not yet admitted.
    private async Task<Task<Recorded>?> PooledRelease(Step s,CancellationToken ct,CancellationToken spaceExhausted,PairActivitySlot.WorkingFile? file)
    {
        using var opening=CancellationTokenSource.CreateLinkedTokenSource(ct,spaceExhausted);
        try { return Task.FromResult(await reader.WithTransferAsync(()=>Release(s,ct,file),opening.Token)); }
        catch(OperationCanceledException) when(spaceExhausted.IsCancellationRequested && !ct.IsCancellationRequested) { return null; }
        catch(Exception e) when(!ct.IsCancellationRequested && !InsufficientSpaceException.IsDiskFull(e)) { return Task.FromResult(Status(s,RecordKind.Refused)); }
    }

    private async Task<Recorded> Release(Step s,CancellationToken ct,PairActivitySlot.WorkingFile? working)
    {
        var row=s.Row; var path=On(row,Side.Local);
        if(row.Local?.IsFolder==false) working?.Start(s.Op,path);
        using var activity=PairActivitySlot.Show(new(PairActivityKind.FreeSpace,WriteSide:Side.Local,WritePath:path));
        var fresh=(await reader.ReadOneAsync(Remote(On(row,Side.Remote)),ct)).Facts;
        var v=Version(fresh,path);
        if(row.Base is not {IsFolder:false} b || fresh!.Id!=b.RemoteId || v.Rev!=b.RemoteRev || v.Hash!=b.RemoteHash || v.Size!=b.RemoteSize ||
           row.Local is not { IsFolder:false } local || LocalFacts.IsPointer(local) || (local.Cloud & LocalFacts.Excluded)!=LocalFacts.Unpinned) throw new ChangedUnderneathException(path);
        using var t=new LocalWrites.Target(pair,path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,local);
        using var file=new FileStream(h,FileAccess.Read); using var hash=reader.NewHash();
        if(file.Length!=v.Size || !StringComparer.OrdinalIgnoreCase.Equals(await ContentDigest.Digest(file,hash,null,ct),v.Hash)) throw new ChangedUnderneathException(path);
        ct.ThrowIfCancellationRequested();
        if(local.Cloud.HasFlag(FileAttributes.ReparsePoint)) CloudFiles.CfUpdatePlaceholder(h,v,DateTimeOffset.FromUnixTimeSeconds(fresh.Modified),true);
        else CloudFiles.CfConvertToPlaceholder(h,v,dehydrate:true);
        return Done(s,LocalNative.Facts(h),fresh);
    }

    private Recorded PlaceOnline(Step s)
    {
        var row=s.Row; var path=On(row,Side.Local); var v=Version(row.Remote,path);
        var modified=DateTimeOffset.FromUnixTimeSeconds(row.Remote!.Modified);
        using var t=new LocalWrites.Target(pair,path,true);
        if(row.Local==null) { LocalWrites.Check(t,null); Create(t,v,modified); return Done(s,LocalStat.Read(t.Full) ?? throw new ChangedUnderneathException(path),row.Remote); }
        if(!LocalFacts.IsPointer(row.Local)) throw new ChangedUnderneathException(path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,row.Local);
        if(CloudFiles.CfGetPlaceholderInfo(h).Version==null) throw new ChangedUnderneathException(path);
        CloudFiles.CfUpdatePlaceholder(h,v,modified,true);
        return Done(s,LocalNative.Facts(h),row.Remote);
    }

    private async Task Keep(Step s,CancellationToken ct)
    {
        var row=s.Row; var path=On(row,Side.Local); var v=Version(row.Remote,path);
        using var t=new LocalWrites.Target(pair,path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadData|LocalNative.WriteData,FileShare.Read),t.Full,row.Local);
        var previous=CloudFiles.CfGetPlaceholderInfo(h).Version ?? throw new ChangedUnderneathException(path);
        using var resident=new FileStream(h,FileAccess.ReadWrite);
        if(previous==v) CloudFiles.CfHydratePlaceholder(h); // The connected fetch verifies and stages this exact revision.
        else
        {
            await WithBody(On(row,Side.Remote),v,async stage=>
            {
                // Keep the old identity until the new resident body has a committed Record.
                await stage.CopyToAsync(resident);
                resident.SetLength(v.Size); resident.Flush(true);
                File.SetLastWriteTimeUtc(h,DateTimeOffset.FromUnixTimeSeconds(row.Remote!.Modified).UtcDateTime);
            },ct);
        }
        var local=LocalNative.Facts(h);
        resident.Position=0; using var hash=reader.NewHash();
        if(LocalFacts.IsPointer(local) || local.Size!=v.Size || !StringComparer.OrdinalIgnoreCase.Equals(await ContentDigest.Digest(resident,hash,null,ct),v.Hash)) throw new ChangedUnderneathException(path);
        var record=Done(s,local,row.Remote);
        await Record([record],ct);
        var pinned=local.Cloud.HasFlag(LocalFacts.Pinned);
        if(previous!=v)
        {
            // Record is conditional: a completed store call can have affected zero rows.
            await using var rows=observed.SubtreeAsync(pair.Id,row.Key,ct).GetAsyncEnumerator(ct);
            if(!await rows.MoveNextAsync() || rows.Current.Key!=row.Key || rows.Current.Local!=local || rows.Current.Base is not {} b ||
                b.RemoteId!=row.Remote!.Id || b.RemoteRev!=v.Rev || b.RemoteHash!=v.Hash || b.RemoteSize!=v.Size) throw new ChangedUnderneathException(path);
            CloudFiles.CfUpdatePlaceholder(h,v,DateTimeOffset.FromUnixTimeSeconds(row.Remote.Modified),false);
        }
        else if(pinned) return; // The connected fetch reports a same-revision Keep.
        log.Line(EffectLine(pinned ? Op.Keep : Op.Download,Side.Local,record));
    }
}
