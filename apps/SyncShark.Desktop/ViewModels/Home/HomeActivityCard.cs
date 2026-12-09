using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Projects one observed operation into accessible Home text, never a history entry.</summary>
public sealed record HomeActivityCard(string Headline, TrayState Mark,string? Read=null,string? Write=null,string? Note=null,
    string? Batch=null,string? Bytes=null,double Percent=0,string? ProgressName=null)
{
    internal static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now) {
        string? path=a.ReadPath??a.WritePath; var name=path==null?null:PathNames.Name(path);
        bool scan=a.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth;
        bool wait=a.Kind is K.WaitForDropbox or K.WaitForRetry or K.WaitForObservations;
        var state=TrayStateMapper.ActivityState(a.Kind);
        var named=name is {Length:>0};
        var title=a.Kind switch {
            K.Idle=>DesktopText.Get(pair.Notices>0?"NeedsAttention":pair.Notices==0 && pair.Definition.FirstSyncDone?"HomeIdle":"HomeWatching"),
            K.ReadLocal when a.ItemCount!=null=>DesktopText.Format("HomeLocalCount",a.ItemCount),
            K.CheckRemote when a.DropboxPage>0=>DesktopText.Format("HomeRemotePage",a.DropboxPage),
            K.Compare when a.ItemCount!=null=>DesktopText.Format("HomeCompareCount",a.ItemCount),
            K.CreateFolder when !named && a.ItemCount>1=>DesktopText.Format("HomeCreateFolderGroup",a.ItemCount,DesktopText.SideName(a.WriteSide)),
            K.Move when !named && a.ItemCount>1=>DesktopText.Format("HomeMoveGroup",a.ItemCount,DesktopText.SideName(a.WriteSide)),
            K.Delete when !named && a.ItemCount>1=>DesktopText.Format("HomeDeleteGroup",a.ItemCount,DesktopText.SideName(a.WriteSide)),
            K.Upload=>DesktopText.Format(named?"HomeUploadFile":"HomeUpload",name),
            K.Download=>DesktopText.Format(named?"HomeDownloadFile":"HomeDownload",name),
            K.ReadFile=>DesktopText.Format(named?"HomeReadFileFile":"HomeReadFile",name),
            K.FinishUpload=>DesktopText.Format(named?"HomeFinishUploadFile":"HomeFinishUpload",name),
            K.CreateFolder=>DesktopText.Format(named?"HomeCreateFolderFile":"HomeCreateFolder",name),
            K.Move=>DesktopText.Format(named?"HomeMoveFile":"HomeMove",name),
            K.Delete=>DesktopText.Format(named?"HomeDeleteFile":"HomeDelete",name),
            K.FreeSpace=>DesktopText.Format(named?"HomeFreeSpaceFile":"HomeFreeSpace",name),
            K.PlaceOnline=>DesktopText.Format(named?"HomePlaceOnlineFile":"HomePlaceOnline",name),
            K.Starting=>DesktopText.Get("HomeStarting"),
            K.CheckRemote=>DesktopText.Get("HomeCheckRemote"),
            K.ReadLocal=>DesktopText.Get("HomeReadLocal"),
            K.ReadBoth=>DesktopText.Get("HomeReadBoth"),
            K.Compare=>DesktopText.Get("HomeCompare"),
            K.Apply when a.PlannedChanges!=null=>DesktopText.Format("HomeApplyCount",a.PlannedChanges),
            K.Record when a.ItemCount!=null=>DesktopText.Format("HomeRecordCount",a.ItemCount),
            K.Record=>named?DesktopText.Format("HomeRecordFile",name):DesktopText.Get("HomeRecord"),
            K.WaitForObservations=>DesktopText.Get(a.ReadSide==Side.Remote?"HomeWaitForRemote":"HomeWaitForObservations"),
            K.WaitForDropbox=>DesktopText.Get("HomeWaitForDropbox"),
            K.WaitForRetry=>a.WaitReason is {} reason?DesktopText.Format("HomeDetailPair",DesktopText.Get("HomeWaitForRetry"),reason):DesktopText.Get("HomeRetryScheduled"),
            _=>DesktopText.Get("HomeLiveUnavailable") };
        string? read=scan?DesktopText.Format("HomeMetadata",a.Kind==K.ReadBoth?DesktopText.Get("HomeBothSides"):DesktopText.SideName(a.Kind==K.ReadLocal?Side.Local:Side.Remote)):
            !wait?Endpoint("HomeReading",a.ReadSide,a.ReadPath):null;
        string? note=wait?Wait(a,now):named?DesktopText.Get("HomeOneActive"):null;
        if(a.Kind==K.ReadBoth && a.ItemCount!=null && a.DropboxPage>0) read=DesktopText.Format("HomeDetailPair",DesktopText.Format("HomeLocalCount",a.ItemCount),DesktopText.Format("HomeRemotePage",a.DropboxPage));
        if(a.RepairFolder!=null) { var folder=DesktopText.Format("HomeRepairFolder",a.RepairFolder); read=read==null?folder:DesktopText.Format("HomeDetailPair",folder,read); }
        if(a.PlannedChanges!=null && a.Kind is not (K.Record or K.Apply)) { note=title; title=DesktopText.Format("HomeApplyCount",a.PlannedChanges); }
        if(a.Kind==K.Download && a.FileSize is >=0) note=DesktopText.Format("HomeDetailPair",note,DesktopText.Format("HomeFileSize",DesktopText.FormatSize((ulong)a.FileSize)));
        if(path is {Length:>0} && (scan || wait || a.Kind is K.Compare or K.Record)) {
            var item=DesktopText.Format("HomeCurrentItem",path);
            note=wait && note!=null?DesktopText.Format("HomeDetailPair",item,note):item;
        }
        var batch= a.ItemIndex is >0 && a.ItemIndex<=a.ItemCount?DesktopText.Format("HomeBatch",a.ItemIndex,a.ItemCount):null;
        if(a.ProcessedChanges!=null && a.PlannedChanges!=null) {
            var progress=DesktopText.Format("HomePlanProgress",a.ProcessedChanges,a.PlannedChanges);
            batch=batch==null?progress:DesktopText.Format("HomeDetailPair",progress,batch);
        }
        var card=new HomeActivityCard(title,pair.Notices>0?TrayState.NeedsAttention:state,read,Endpoint("HomeWriting",a.WriteSide,a.WritePath),note,batch);
        if(a.Kind!=K.Upload || a.BytesDone is not long done || a.BytesTotal is not long total || total<=0 || done<0 || done>total) return card;
        var fraction=(double)done/total;
        return card with {Percent=100*fraction,Bytes=DesktopText.Format("HomeBytes",fraction,DesktopText.FormatSize((ulong)done),DesktopText.FormatSize((ulong)total)),ProgressName=DesktopText.Format("HomeTransferProgress",name)};
    }
    private static string? Wait(PairActivityInfo a,DateTimeOffset now) {
        var seconds=a.RetryAtUtc is {} at ? Math.Ceiling((at-now).TotalSeconds) : 0;
        var retry=seconds>0?DesktopText.Format("HomeRetryIn",seconds):null;
        if(a.Kind!=K.WaitForDropbox) return retry;
        var note=DesktopText.Get(a.ReadSide==Side.Local?"HomeOneWaitWithScan":"HomeOneWait");
        return retry==null?note:DesktopText.Format("RowNameFormat",note,retry);
    }
    private static string? Endpoint(string key,Side? side,string? path) => side==null?null:path==null?
        DesktopText.Format("HomeEndpoint",DesktopText.Get(key),DesktopText.SideName(side)):DesktopText.Format("HomePath",DesktopText.Get(key),DesktopText.SideName(side),path);
}
