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
    /// <summary>
    /// Builds the card for one observed operation of the pair at the given time. <paramref name="localName"/> is the
    /// client's word for its own side (Desktop "This PC") and <paramref name="device"/> its device noun (Desktop "PC").
    /// </summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device) {
        string? path=a.ReadPath??a.WritePath; var name=path==null?null:PathNames.Name(path);
        bool scan=a.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth;
        bool wait=a.Kind is K.WaitForDropbox or K.WaitForRetry or K.WaitForObservations;
        var named=name is {Length:>0};
        var title=Title(a,pair,name,localName,device);
        string? read=scan?ClientText.Format("HomeMetadata",a.Kind==K.ReadBoth?ClientText.Format("HomeBothSides",localName):ClientText.SideName(a.Kind==K.ReadLocal?Side.Local:Side.Remote,localName)):
            !wait?Endpoint("HomeReading",a.ReadSide,a.ReadPath,localName):null;
        string? note=wait?Wait(a,now):named?ClientText.Get("HomeOneActive"):null;
        if(a.Kind==K.ReadBoth && a.ItemCount!=null && a.DropboxPage>0) read=ClientText.Format("HomeDetailPair",ClientText.Format("HomeLocalCount",a.ItemCount,device),ClientText.Format("HomeRemotePage",a.DropboxPage));
        if(a.RepairFolder!=null) { var folder=ClientText.Format("HomeRepairFolder",a.RepairFolder); read=read==null?folder:ClientText.Format("HomeDetailPair",folder,read); }
        if(a.PlannedChanges!=null && a.Kind is not (K.Record or K.Apply)) { note=title; title=ClientText.Format("HomeApplyCount",a.PlannedChanges); }
        if(a.Kind==K.Download && a.FileSize is >=0) note=ClientText.Format("HomeDetailPair",note,ClientText.Format("HomeFileSize",ClientText.FormatSize((ulong)a.FileSize)));
        if(path is {Length:>0} && (scan || wait || a.Kind is K.Compare or K.Record)) {
            var item=ClientText.Format("HomeCurrentItem",path);
            note=wait && note!=null?ClientText.Format("HomeDetailPair",item,note):item;
        }
        var card=new HomeActivityCard(title,pair.Notices>0?TrayState.NeedsAttention:PairStateMapper.ActivityState(a.Kind),read,Endpoint("HomeWriting",a.WriteSide,a.WritePath,localName),note,Progress(a));
        if(a.Kind!=K.Upload || a.BytesDone is not long done || a.BytesTotal is not long total || total<=0 || done<0 || done>total) return card;
        var fraction=(double)done/total;
        return card with {Percent=100*fraction,Bytes=ClientText.Format("HomeBytes",fraction,ClientText.FormatSize((ulong)done),ClientText.FormatSize((ulong)total)),ProgressName=ClientText.Format("HomeTransferProgress",name)};
    }
    private static string Title(PairActivityInfo a,PairInfo pair,string? name,string localName,string device) {
        var named=name is {Length:>0};
        return a.Kind switch {
            K.Idle=>ClientText.Get(pair.Notices>0?"NeedsAttention":pair.Notices==0 && pair.Definition.FirstSyncDone?"HomeIdle":"HomeWatching"),
            K.ReadLocal when a.ItemCount!=null=>ClientText.Format("HomeLocalCount",a.ItemCount,device),
            K.CheckRemote when a.DropboxPage>0=>ClientText.Format("HomeRemotePage",a.DropboxPage),
            K.Compare when a.ItemCount!=null=>ClientText.Format("HomeCompareCount",a.ItemCount),
            K.CreateFolder when !named && a.ItemCount>1=>ClientText.Format("HomeCreateFolderGroup",a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Move when !named && a.ItemCount>1=>ClientText.Format("HomeMoveGroup",a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Delete when !named && a.ItemCount>1=>ClientText.Format("HomeDeleteGroup",a.ItemCount,ClientText.SideName(a.WriteSide,localName)),
            K.Upload=>ClientText.Format(named?"HomeUploadFile":"HomeUpload",name),
            K.Download=>ClientText.Format(named?"HomeDownloadFile":"HomeDownload",name),
            K.ReadFile=>ClientText.Format(named?"HomeReadFileFile":"HomeReadFile",name),
            K.FinishUpload=>ClientText.Format(named?"HomeFinishUploadFile":"HomeFinishUpload",name),
            K.CreateFolder=>ClientText.Format(named?"HomeCreateFolderFile":"HomeCreateFolder",name),
            K.Move=>ClientText.Format(named?"HomeMoveFile":"HomeMove",name),
            K.Delete=>ClientText.Format(named?"HomeDeleteFile":"HomeDelete",name),
            K.FreeSpace=>ClientText.Format(named?"HomeFreeSpaceFile":"HomeFreeSpace",name),
            K.PlaceOnline=>ClientText.Format(named?"HomePlaceOnlineFile":"HomePlaceOnline",name),
            K.Starting=>ClientText.Get("HomeStarting"),
            K.CheckRemote=>ClientText.Get("HomeCheckRemote"),
            K.ReadLocal=>ClientText.Get("HomeReadLocal"),
            K.ReadBoth=>ClientText.Get("HomeReadBoth"),
            K.Compare=>ClientText.Get("HomeCompare"),
            K.Apply when a.PlannedChanges!=null=>ClientText.Format("HomeApplyCount",a.PlannedChanges),
            K.Record when a.ItemCount!=null=>ClientText.Format("HomeRecordCount",a.ItemCount),
            K.Record=>named?ClientText.Format("HomeRecordFile",name):ClientText.Get("HomeRecord"),
            K.WaitForObservations=>ClientText.Get(a.ReadSide==Side.Remote?"HomeWaitForRemote":"HomeWaitForObservations"),
            K.WaitForDropbox=>ClientText.Get("HomeWaitForDropbox"),
            K.WaitForRetry=>a.WaitReason is {} reason?ClientText.Format("HomeDetailPair",ClientText.Get("HomeWaitForRetry"),reason):ClientText.Get("HomeRetryScheduled"),
            _=>ClientText.Get("HomeLiveUnavailable") };
    }
    private static string? Progress(PairActivityInfo a) {
        string? plan=a.ProcessedChanges!=null && a.PlannedChanges!=null?ClientText.Format("HomePlanProgress",a.ProcessedChanges,a.PlannedChanges):null;
        if(a.ItemIndex is not >0 || !(a.ItemIndex<=a.ItemCount)) return plan;
        var item=ClientText.Format("HomeBatch",a.ItemIndex,a.ItemCount);
        return plan==null?item:ClientText.Format("HomeDetailPair",plan,item);
    }
    private static string? Wait(PairActivityInfo a,DateTimeOffset now) {
        var seconds=a.RetryAtUtc is {} at ? Math.Ceiling((at-now).TotalSeconds) : 0;
        var countdown=seconds>0?ClientText.Format("HomeRetryIn",seconds):null;
        if(a.Kind!=K.WaitForDropbox) return countdown;
        var note=ClientText.Get(a.ReadSide==Side.Local?"HomeOneWaitWithScan":"HomeOneWait");
        return countdown==null?note:ClientText.Format("RowNameFormat",note,countdown);
    }
    private static string? Endpoint(string key,Side? side,string? path,string localName) => side==null?null:path==null?
        ClientText.Format("HomeEndpoint",ClientText.Get(key),ClientText.SideName(side,localName)):ClientText.Format("HomePath",ClientText.Get(key),ClientText.SideName(side,localName),path);
}
