using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Host.Presentation;

/// <summary>Projects one observed operation into accessible Home text, never a history entry.</summary>
public sealed record HomeActivityCard(
    string Headline,
    TrayState Mark,
    string? Read=null,
    string? Write=null,
    string? Note=null,
    string? Batch=null,
    string? Bytes=null,
    double Percent=0,
    string? ProgressName=null)
{
    /// <summary>Leaf-first alternative for narrow displays; Note retains the full item path.</summary>
    public string? CompactNote { get; init; }

    /// <summary>
    /// Builds the card for one observed operation of the pair at the given time. <paramref name="localName"/> is the
    /// client's word for its own side (Desktop "This PC") and <paramref name="device"/> its device noun (Desktop "PC").
    /// </summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device) => From(a,pair,now,localName,device,out _);

    /// <summary>Also returns the observed operation before it is grouped under an Apply heading.</summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device,out string operation) {
        string? path=a.ReadPath??a.WritePath; var name=path==null?null:PathNames.Name(path);
        bool scan=a.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth;
        bool wait=a.Kind is K.WaitForDropbox or K.WaitForRetry or K.WaitForObservations;
        var named=name is {Length:>0};
        var mark=pair.Notices>0?TrayState.NeedsAttention:a.Kind==K.Idle && !PairStateMapper.Watched(pair)?TrayState.Off:PairStateMapper.ActivityState(a.Kind);
        var title=operation=Title(a,pair,mark,name,localName,device);
        string? read=scan?ClientText.Format(ClientKey.HomeMetadata,a.Kind==K.ReadBoth?ClientText.Format(ClientKey.HomeBothSides,localName):ClientText.SideName(a.Kind==K.ReadLocal?Side.Local:Side.Remote,localName)):
            !wait?Endpoint(ClientKey.HomeReading,a.ReadSide,a.ReadPath,localName):null;
        string? note=wait?Wait(a,now):named?ClientText.Get(ClientKey.HomeOneActive):null;
        if(a.Kind==K.ReadBoth && a.ItemCount!=null && a.DropboxPage>0) read=ClientText.Format(ClientKey.HomeDetailPair,ClientText.Format(ClientKey.HomeLocalCount,a.ItemCount,device),ClientText.Format(ClientKey.HomeRemotePage,a.DropboxPage));
        if(a.RepairFolder!=null) { var folder=ClientText.Format(ClientKey.HomeRepairFolder,a.RepairFolder); read=read==null?folder:ClientText.Format(ClientKey.HomeDetailPair,folder,read); }
        if(a.PlannedChanges!=null && a.Kind is not (K.Record or K.Apply or K.FinishUpload)) { note=title; title=ClientText.Format(ClientKey.HomeApplyCount,a.PlannedChanges); }
        if(a.Kind==K.Download && a.FileSize is >=0) note=ClientText.Format(ClientKey.HomeDetailPair,note,ClientText.Format(ClientKey.HomeFileSize,ClientText.FormatSize((ulong)a.FileSize)));
        string? compactNote=null;
        if(path is {Length:>0} && (scan || wait || a.Kind is K.Compare or K.Record)) {
            var suffix=wait?note:null;
            string Item(string value) {
                var item=ClientText.Format(ClientKey.HomeCurrentItem,value);
                return suffix==null?item:ClientText.Format(ClientKey.HomeDetailPair,item,suffix);
            }
            if(named && name!=path) compactNote=Item(name!);
            note=Item(path);
        }
        var card=new HomeActivityCard(title,mark,read,Endpoint(ClientKey.HomeWriting,a.WriteSide,a.WritePath,localName),note,Progress(a)) {CompactNote=compactNote};
        if((a.Kind!=K.Upload && !(a.Kind==K.FinishUpload && named)) || a.BytesDone is not long done || a.BytesTotal is not long total || total<=0 || done<0 || done>total) return card;
        var fraction=(double)done/total;
        return card with {Percent=100*fraction,Bytes=ClientText.Format(ClientKey.HomeBytes,fraction,ClientText.FormatSize((ulong)done),ClientText.FormatSize((ulong)total)),ProgressName=ClientText.Format(ClientKey.HomeTransferProgress,name)};
    }
    private static string Title(PairActivityInfo a,PairInfo pair,TrayState mark,string? name,string localName,string device) {
        var named=name is {Length:>0};
        return a.Kind switch {
            K.Idle=>mark!=TrayState.Watching?PairStateMapper.StateText(mark):ClientText.Get(pair.Notices==0 && pair.Definition.FirstSyncDone?ClientKey.HomeIdle:ClientKey.HomeWatching),
            K.ReadLocal when a.ItemCount!=null=>ClientText.Format(ClientKey.HomeLocalCount,a.ItemCount,device),
            K.CheckRemote when a.DropboxPage>0=>ClientText.Format(ClientKey.HomeRemotePage,a.DropboxPage),
            K.Compare when a.ItemCount!=null=>ClientText.Format(ClientKey.HomeCompareCount,a.ItemCount),
            K.CreateFolder when !named && a.ItemCount>1=>ClientText.Format(ClientKey.HomeCreateFolderGroup,a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Move when !named && a.ItemCount>1=>ClientText.Format(ClientKey.HomeMoveGroup,a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Delete when !named && a.ItemCount>1=>ClientText.Format(ClientKey.HomeDeleteGroup,a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Upload=>ClientText.Format(named?ClientKey.HomeUploadFile:ClientKey.HomeUpload,name),
            K.Download=>ClientText.Format(named?ClientKey.HomeDownloadFile:ClientKey.HomeDownload,name),
            K.ReadFile=>ClientText.Format(named?ClientKey.HomeReadFileFile:ClientKey.HomeReadFile,name),
            K.FinishUpload=>ClientText.Format(named?ClientKey.HomeFinishUploadFile:ClientKey.HomeFinishUpload,name),
            K.CreateFolder=>ClientText.Format(named?ClientKey.HomeCreateFolderFile:ClientKey.HomeCreateFolder,name),
            K.Move=>ClientText.Format(named?ClientKey.HomeMoveFile:ClientKey.HomeMove,name),
            K.Delete=>ClientText.Format(named?ClientKey.HomeDeleteFile:ClientKey.HomeDelete,name),
            K.FreeSpace=>ClientText.Format(named?ClientKey.HomeFreeSpaceFile:ClientKey.HomeFreeSpace,name),
            K.PlaceOnline=>ClientText.Format(named?ClientKey.HomePlaceOnlineFile:ClientKey.HomePlaceOnline,name),
            K.Starting=>ClientText.Get(ClientKey.HomeStarting),
            K.CheckRemote=>ClientText.Get(ClientKey.HomeCheckRemote),
            K.ReadLocal=>ClientText.Get(ClientKey.HomeReadLocal),
            K.ReadBoth=>ClientText.Get(ClientKey.HomeReadBoth),
            K.Compare=>ClientText.Get(ClientKey.HomeCompare),
            K.Apply when a.PlannedChanges!=null=>ClientText.Format(ClientKey.HomeApplyCount,a.PlannedChanges),
            K.Record when a.ItemCount!=null=>ClientText.Format(ClientKey.HomeRecordCount,a.ItemCount),
            K.Record=>named?ClientText.Format(ClientKey.HomeRecordFile,name):ClientText.Get(ClientKey.HomeRecord),
            K.WaitForObservations=>ClientText.Get(a.ReadSide==Side.Remote?ClientKey.HomeWaitForRemote:ClientKey.HomeWaitForObservations),
            K.WaitForDropbox=>ClientText.Get(ClientKey.HomeWaitForDropbox),
            K.WaitForRetry=>a.WaitReason is {} reason?ClientText.Format(ClientKey.HomeDetailPair,ClientText.Get(ClientKey.HomeWaitForRetry),reason):ClientText.Get(ClientKey.HomeRetryScheduled),
            _=>ClientText.Get(ClientKey.HomeLiveUnavailable) };
    }
    private static string? Progress(PairActivityInfo a) {
        string? plan=a.ProcessedChanges!=null && a.PlannedChanges!=null?ClientText.Format(ClientKey.HomePlanProgress,a.ProcessedChanges,a.PlannedChanges):null;
        if(a.ItemIndex is not >0 || !(a.ItemIndex<=a.ItemCount)) return plan;
        var item=ClientText.Format(ClientKey.HomeBatch,a.ItemIndex,a.ItemCount);
        return plan==null?item:ClientText.Format(ClientKey.HomeDetailPair,plan,item);
    }
    private static string? Wait(PairActivityInfo a,DateTimeOffset now) {
        var seconds=a.RetryAtUtc is {} at ? Math.Ceiling((at-now).TotalSeconds) : 0;
        var countdown=seconds>0?ClientText.Format(ClientKey.HomeRetryIn,seconds):null;
        if(a.Kind!=K.WaitForDropbox) return countdown;
        var note=ClientText.Get(a.ReadSide==Side.Local?ClientKey.HomeOneWaitWithScan:ClientKey.HomeOneWait);
        return countdown==null?note:ClientText.Format(ClientKey.RowNameFormat,note,countdown);
    }
    private static string? Endpoint(ClientKey key,Side? side,string? path,string localName) => side==null?null:path==null?
        ClientText.Format(ClientKey.HomeEndpoint,ClientText.Get(key),ClientText.SideName(side,localName)):ClientText.Format(ClientKey.HomePath,ClientText.Get(key),ClientText.SideName(side,localName),path);
}
