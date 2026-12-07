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
        var state=wait?TrayState.Waiting:a.Kind==K.Idle?TrayState.Watching:TrayState.Working;
        var named=name is {Length:>0};
        var title=a.Kind switch {
            K.Idle=>DesktopText.Get(pair.Notices>0?"NeedsAttention":pair.Notices==0 && pair.Definition.FirstSyncDone?"HomeIdle":"HomeWatching"),
            K.Compare when a.ItemCount>0=>DesktopText.Format("HomeCompareCount",a.ItemCount),
            K.CreateFolder when !named && a.ItemCount>1=>DesktopText.Format("HomeCreateFolderGroup",a.ItemCount,SideText(a.WriteSide)),
            K.Move when !named && a.ItemCount>1=>DesktopText.Format("HomeMoveGroup",a.ItemCount,SideText(a.WriteSide)),
            K.Delete when !named && a.ItemCount>1=>DesktopText.Format("HomeDeleteGroup",a.ItemCount,SideText(a.WriteSide)),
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
            K.Apply=>DesktopText.Get("HomeApply"),
            K.Record=>DesktopText.Get("HomeRecord"),
            K.WaitForObservations=>DesktopText.Get(a.ReadSide==Side.Remote?"HomeWaitForRemote":"HomeWaitForObservations"),
            K.WaitForDropbox=>DesktopText.Get("HomeWaitForDropbox"),
            K.WaitForRetry=>DesktopText.Get("HomeWaitForRetry"),
            _=>DesktopText.Get("HomeLiveUnavailable") };
        string? read=scan?DesktopText.Format("HomeMetadata",a.Kind==K.ReadBoth?DesktopText.Get("HomeBothSides"):SideText(a.Kind==K.ReadLocal?Side.Local:Side.Remote)):
            !wait?Endpoint("HomeReading",a.ReadSide,a.ReadPath):null;
        string? note=wait?Wait(a,now):named?DesktopText.Get("HomeOneActive"):null;
        var batch=a.Kind==K.Upload && a.ItemIndex is >0 && a.ItemIndex<=a.ItemCount?DesktopText.Format("HomeBatch",a.ItemIndex,a.ItemCount):null;
        var card=new HomeActivityCard(title,pair.Notices>0?TrayState.NeedsAttention:state,read,Endpoint("HomeWriting",a.WriteSide,a.WritePath),note,batch);
        if(a.Kind!=K.Upload || a.BytesDone is not long done || a.BytesTotal is not long total || total<=0 || done<0 || done>total) return card;
        var fraction=(double)done/total;
        return card with {Percent=100*fraction,Bytes=DesktopText.Format("HomeBytes",fraction,BinarySize(done),BinarySize(total)),ProgressName=DesktopText.Format("HomeTransferProgress",name)};
    }
    private static string? Wait(PairActivityInfo a,DateTimeOffset now) {
        var seconds=a.RetryAtUtc is {} at ? Math.Ceiling((at-now).TotalSeconds) : 0;
        var retry=seconds>0?DesktopText.Format("HomeRetryIn",seconds):null;
        if(a.Kind!=K.WaitForDropbox) return retry;
        var note=DesktopText.Get(a.ReadSide==Side.Local?"HomeOneWaitWithScan":"HomeOneWait");
        return retry==null?note:DesktopText.Format("RowNameFormat",note,retry);
    }
    private static string? Endpoint(string key,Side? side,string? path) => side==null?null:path==null?
        DesktopText.Format("HomeEndpoint",DesktopText.Get(key),SideText(side)):DesktopText.Format("HomePath",DesktopText.Get(key),SideText(side),path);
    private static string SideText(Side? side) => DesktopText.Get(side==Side.Local?"ThisPc":"Dropbox");
    private static string BinarySize(long bytes) {
        ReadOnlySpan<string> units=["SizeB","HomeKiB","HomeMiB","HomeGiB","HomeTiB","HomePiB","HomeEiB"];
        decimal size=bytes; int unit=0; while(size>=1024) { size/=1024; unit++; }
        return DesktopText.Format("HomeSize",size,DesktopText.Get(units[unit]));
    }
}
