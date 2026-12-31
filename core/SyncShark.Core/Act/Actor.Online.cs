using Microsoft.Win32.SafeHandles;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using FileVersion = (string Rev, string Hash, long Size);
using Request = (long Connection, long Transfer, long RequestKey);

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    internal static FileVersion Version(RemoteFacts? remote, string path) => remote is { IsFolder:false, Rev:{} rev, Hash:{} hash, Size:>=0 }
        ? (rev,hash,remote.Size) : throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);

    private System.Collections.Concurrent.ConcurrentQueue<(string Path,Exception Error)> unticked=new(); // Ticks that failed in this batch.
    /// <summary>Restore missing managed names from the last completed local observation before Repair.</summary>
    public async Task RestoreAsync(CancellationToken ct)
    {
        List<Recorded> results=[];
        // The rows all come from the commit before the first one was read, so none comes twice or is left out because a portion was saved meanwhile.
        await foreach(var row in store.RestoreRowsAsync(pair.Id,ct))
        {
            if(results.Count>=settings.StoreBatchRows) await Save();
            var path=On(row,Side.Local);
            LocalFacts? now=null;
            try
            {
                now=LocalStat.Read(pair,path).Facts;
                // What the rules leave out stays away, and no file can be put back under a name Windows refuses. Without its record it is a file only
                // in Dropbox, which gets the notice of such a name; with the record, its absence would count as a deletion on the PC.
                if(now==null && (scope().Excludes(path,null,false) || !CanName(path)))
                {
                    results.Add(Status(new(Op.PlaceOnline,row),RecordKind.Unbase,row.LastError));
                    continue;
                }
                now??=PutBack(row,path);
                // A new name that Dropbox does not have yet comes with the record of its old name. With the number of the file put back that record still
                // tells of the move, not of a deletion. When another file or version came to the new name, even just now, the old one is a file only in Dropbox.
                if(row.Remote==null || now.FileId==row.Base!.LocalFileId || PathNames.Key(path) is var key && key==row.Key) continue;
                results.Add(LocalFacts.IsPointer(now) && row.Base is {RemoteId:{} id,RemoteSize:{} size} b && Label(path,now)==(b.RemoteRev,b.RemoteHash,size)
                    ? new(row with {Remote=null},RecordKind.Synced,now,new(false,id,b.RemoteRev,b.RemoteHash,size,b.RemoteModified ?? 0),null,row.LastError,0)
                    : Status(new(Op.PlaceOnline,row),RecordKind.Unbase,row.LastError));
                // The new name gets the number in the same save: with its old one the two would not be matched when the link is lost again before the listing.
                if(results[^1].Kind==RecordKind.Synced && await observed.SubtreeAsync(pair.Id,key,ct).FirstOrDefaultAsync(ct) is {Base:null} at) results.Add(new(at,RecordKind.Unbase,now,at.Remote,null,at.LastError,0));
            }
            // It cannot be looked at, its version included, or the folder it goes into cannot be opened: the same, and the others go on. One that is still there
            // gets its record again from its equal version. The pair's own folder, a full disk and an unknown error at placing a file still end the session.
            catch(Exception e) when(LocalErrors.IsFileFailure(e) && !InsufficientSpaceException.IsDiskFull(e) || e is ChangedUnderneathException changed && changed.Path!=pair.LocalRoot)
            {
                appLog.Result(nameof(RestoreAsync),nameof(RecordKind.Failed),path,pair.Id,e);
                results.Add(Status(new(Op.PlaceOnline,row),RecordKind.Unbase,row.LastError));
            }
        }
        if(results.Count!=0) await Save();
        async Task Save()
        {
            await store.RecordAsync(pair.Id,results,ct);
            string[] gone=[..results.Where(r=>r is {Kind:RecordKind.Unbase,Read.Base:not null}).Select(r=>r.Read.Key)];
            if(gone.Length!=0) await store.ForgetAsync(pair.Id,gone,ct); // Under a rule nothing was recorded, and the rules can have changed since.
            results.Clear();
        }
    }
    private LocalFacts PutBack(ItemRow row,string path)
    {
        using var target=new HeldTarget(pair,path,true);
        if(target.Lookup(LocalStat.Read) is {} met) return met;
        if(row.Base is not {IsFolder:false,RemoteRev:{} rev,RemoteHash:{} hash,RemoteSize:>=0,LocalMtimeTicks:{} ticks} b) throw new ChangedUnderneathException(path);
        Create(target,(rev,hash,b.RemoteSize.Value),new DateTimeOffset(ticks,TimeSpan.Zero));
        appLog.Result(nameof(RestoreAsync),nameof(Outcome.Done),path,pair.Id);
        return LocalStat.Read(target.Full) ?? throw new ChangedUnderneathException(path);
    }
    private static void Create(HeldTarget target,FileVersion version,DateTimeOffset modified) =>
        CloudFiles.CfCreatePlaceholders(Path.GetDirectoryName(target.Full)!,Path.GetFileName(target.Full),version,modified);

    /// <summary>Make all physically present owned placeholders resident; throw naming the blocking item, or the disk-full error unchanged.
    /// Returns what stays online-only: without <paramref name="download"/> nothing is fetched, and it is every placeholder and their size together.</summary>
    public Task<(long Files,long Bytes)> MaterializeAsync(CancellationToken ct,bool download=true) => MaterializeAsync(pair,ct,download,appLog);

    internal static async Task<(long Files,long Bytes)> MaterializeAsync(PairDef pair,CancellationToken ct,bool download,ILog? appLog)
    {
        long files=0,bytes=0;
        var roots=pair.Roots ?? throw new ItemFailedException(pair.LocalRoot,TextKey.FailRootUnbound,null);
        await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,roots,ct))
        {
            if(batch.Item2.Count!=0) throw new ChangedUnderneathException(batch.Item2[0].Path);
            foreach(var name in batch.Item1.Where(n=>LocalFacts.IsPointer(n.Facts)))
            {
                ct.ThrowIfCancellationRequested();
                if(!download) { files++; bytes+=name.Facts!.Size; continue; }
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
        return (files,bytes);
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

    /// <summary>Whether Windows may move this file. An online-only file that <paramref name="leaves"/> sync is downloaded first; it is held until the caller has answered.
    /// Filled is null when no download ran, and otherwise says whether the contents arrived.</summary>
    internal static (bool Allowed,bool? Filled,IDisposable? Held,Exception? Error) LeaveSync(PairDef pair,string path,long fileId,Func<bool> leaves,CancellationToken ct)
    {
        bool online=false; bool? filled=null; SafeFileHandle? held=null;
        bool Resident()=>LocalNative.Facts(held!) is {Size:>=0} now ? !LocalFacts.IsOnlineOnlyAttributes(now.Cloud) : throw new ChangedUnderneathException(path);
        try
        {
            var roots=pair.Roots ?? throw new ItemFailedException(pair.LocalRoot,TextKey.FailRootUnbound,null);
            held=LocalWalk.OpenOnlineOnly(pair.LocalRoot,roots,path,fileId,()=>{ online=true; return leaves(); });
            if(held!=null && !Resident())
            {
                ct.ThrowIfCancellationRequested();
                filled=false;
                CloudFiles.CfHydratePlaceholder(held); // The connected fetch verifies the contents.
                if(!Resident()) throw new ChangedUnderneathException(path);
                filled=true;
                ct.ThrowIfCancellationRequested(); // The fetch has a token of its own and can end well after this move was cancelled.
            }
            return (true,filled,held,null);
        }
        // Nothing holds a move up until the file is known to be online-only. From then on a failure keeps it where it is.
        catch(Exception e) { return (!online,filled,held,e); }
    }

    // Where an item that is missing at its name stands now, if it was moved to a left-out place of the pair. Null: it counts as deleted.
    private string? LeftOutPlace(ItemRow r,CancellationToken ct)
    {
        if(r is not {Local:null,Remote:{} remote,Base:{LocalFileId:{} id and not 0} saved} || saved.IsFolder!=remote.IsFolder) return null;
        try { return LocalWalk.PlaceOf(pair,id,ct) is {} place && !StageNames.IsStage(PathNames.Name(place)) && scope().ExcludesOutsideBin(place,saved.IsFolder) ? place : null; }
        catch(Exception e) when(!ct.IsCancellationRequested) { throw new ItemFailedException(On(r,Side.Local),TextKey.FailLocalUnreadable,e); }
    }

    // Dropbox's copy of a file moved to a left-out place goes only once the contents are there.
    private void FillLeftOut(ItemRow r,CancellationToken ct)
    {
        if(LeftOutPlace(r,ct) is not {} place) return;
        var (_,filled,held,error)=LeaveSync(pair,place,r.Base!.LocalFileId!.Value,
            ()=>files.MakeRoom(pair,2*r.Remote!.Size,ct) ? true : throw new ItemFailedException(place,TextKey.FailLocalNoSpace,null),ct);
        held?.Dispose();
        ct.ThrowIfCancellationRequested();
        if(error!=null) throw error is ItemFailedException {Cause:TextKey.FailLocalNoSpace} || InsufficientSpaceException.IsDiskFull(error) ? error
            : new ItemFailedException(place,filled==null ? TextKey.FailLocalUnreadable : TextKey.DownloadIncomplete,error);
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
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadAttributes|LocalNative.WriteData,FileShare.Read),t.Full,row.Local);
        if(CloudFiles.CfGetPlaceholderInfo(h).Version==null) throw new ChangedUnderneathException(path);
        CloudFiles.CfUpdatePlaceholder(h,v,modified,true);
        return Done(s,LocalNative.Facts(h),row.Remote);
    }

    internal bool Covered => Covering is not null;

    private async Task Keep(Step s,PairActivitySlot.WorkingFile file,CancellationToken ct)
    {
        if(await Hydrate(s,ct)) return;
        // A changed version replaces the online-only file the way every download does: a complete, verified stage is renamed into place.
        var placement=await Download(s,file,true,ct,!Covered,InsufficientSpaceException.IsDiskFull,default);
        var record=await placement!;
        if(record is not {Kind:RecordKind.Synced,Local:{} local})
        {
            await Record([Report(s,Side.Local,record)],ct);
            return;
        }
        var pinned=!Covered && s.Row.Local!.Cloud.HasFlag(LocalFacts.Pinned);
        if(pinned)
        {
            ExplorerMarks.Pin(pair,scope(),On(s.Row,Side.Local),true);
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

    // The version an online-only file names, read without fetching it.
    private FileVersion Label(string path,LocalFacts? expected)
    {
        using var t=new HeldTarget(pair,path);
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadAttributes,FileShare.Read),t.Full,expected,out var version);
        return version ?? throw new ChangedUnderneathException(t.Full);
    }

    // Fills an online-only file with the version it names and checks the bytes; null when another version is wanted.
    private async Task<LocalFacts?> Fetched(string path,LocalFacts? expected,FileVersion? wanted,CancellationToken ct)
    {
        using var t=new HeldTarget(pair,path);
        // Opening for data can fetch the file before its identity and available space are checked.
        using var h=LocalWrites.Hold(t.Open(LocalNative.ReadAttributes,FileShare.Read),t.Full,expected);
        var v=CloudFiles.CfGetPlaceholderInfo(h).Version ?? throw new ChangedUnderneathException(path);
        if(wanted is {} other && other!=v) return null;
        // The fetch stages the whole file and then fills this one, so both must fit.
        if(!files.MakeRoom(pair,2*v.Size,ct)) throw new ItemFailedException(path,TextKey.FailLocalNoSpace,null);
        CloudFiles.CfHydratePlaceholder(h); // The connected fetch verifies and stages this exact revision.
        var local=LocalNative.Facts(h);
        using var resident=files.Source(pair,path,local);
        using var hash=reader.NewHash();
        if(LocalFacts.IsPointer(local) || local.Size!=v.Size || !await ContentDigest.Matches(resident,hash,v.Hash,ct)) throw new ChangedUnderneathException(path);
        return local;
    }
}
