using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using static SyncShark.Host.Presentation.ClientText;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Host.Presentation;

/// <summary>Projects one observed operation into accessible Home text, never a history entry.</summary>
public sealed record HomeActivityCard(
    string Headline,
    string? Operation=null,
    string? Note=null,
    string? Contents=null,
    string? Reason=null,
    string? ProgressText=null,
    double Percent=0,
    string? ProgressName=null)
{
    /// <summary>The side a transfer starts on, or the only side an operation affects.</summary>
    public Side? Source { get; init; }
    /// <summary>Only a transfer has a second endpoint.</summary>
    public Side? Destination { get; init; }

    /// <summary>The live Home card, or null when the pair should show its state instead.</summary>
    public static HomeActivityCard? Summary(PairInfo pair,DateTimeOffset now,string localName,string device) =>
        pair is { Running:true, CurrentLog:not null, Activity:{} activity } && PairStateMapper.ShowsActivity(pair)
            ? From(activity,pair,now,localName,device,summary:true) : null;

    /// <summary>Whether the pair waits for a time still to come, so that its card counts the seconds down.</summary>
    public static bool CountsDown(PairInfo pair,DateTimeOffset now) =>
        pair.Activity is { Kind:K.WaitForRetry or K.WaitForDropbox,RetryAtUtc:{} due } && due>now;

    /// <summary>
    /// Builds the card for one observed operation of the pair at the given time. <paramref name="localName"/> is the
    /// client's word for its own side (Desktop "This PC") and <paramref name="device"/> its device noun (Desktop "PC").
    /// </summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device,bool summary=false) {
        var path=a.ReadPath is {Length:>0}?a.ReadPath:a.WritePath;
        var name=path is {Length:>0}?PathNames.Name(path):null;
        bool both=a.ReadPath is {Length:>0} && a.WritePath is {Length:>0};
        bool rename=a.Kind==K.Move && both && PathNames.Same(PathNames.Parent(a.ReadPath!),PathNames.Parent(a.WritePath!));
        var (headline,operation)=Title(a,pair,summary?Quantity(a):name,rename,localName,device,summary);
        if(a.Kind is K.Idle or K.Starting) return new(headline);
        if(summary) {
            var source=a.Kind switch {
                K.Upload or K.FinishUpload or K.ReadLocal or K.FreeSpace or K.PlaceOnline=>Side.Local,
                K.Download or K.CheckRemote or K.WaitForDropbox=>Side.Remote,
                _=>a.WriteSide??a.ReadSide };
            var target=a.Kind switch { K.Upload or K.FinishUpload=>(Side?)Side.Remote,K.Download=>Side.Local,_=>null };
            var row=new HomeActivityCard(headline,operation) {Source=source,Destination=target};
            return Progress(row,a,now,device,name,summary);
        }
        string? note=null;
        if(name!=null && a.Kind!=K.Apply) {
            var label=a.Kind switch {
                K.CreateFolder=>ClientKey.FilesFolder,
                K.Move or K.Delete when a.IsFolder!=null=>a.IsFolder.Value?ClientKey.FilesFolder:ClientKey.FilesFile,
                K.Upload or K.FinishUpload or K.Download or K.ReadFile or K.FreeSpace or K.PlaceOnline=>ClientKey.FilesFile,
                _=>ClientKey.HomeCurrentItem };
            bool arrow=both && (a.Kind==K.Move || a.Kind is K.Upload or K.FinishUpload or K.Download && a.ReadPath!=a.WritePath);
            note=Line(label,arrow?Text.Get(TextKey.NoticeRenameLine,(TextArg.Path,a.ReadPath!),(TextArg.Value,a.WritePath!)):path);
        }
        string? reason=a.Kind switch {
            K.WaitForDropbox=>Join(Get(ClientKey.HomeWaitForDropbox),a.ReadSide==Side.Local?Get(ClientKey.HomeScanContinues):null),
            K.WaitForRetry=>a.WaitReason,
            K.Apply or K.WaitForObservations=>null,
            _=>a.Reason };
        var card=new HomeActivityCard(headline,Line(ClientKey.ActivityOperation,operation),note,Reason:Line(ClientKey.NoticeReason,reason));
        return Progress(card,a,now,device,name,summary);
    }

    private static string? Quantity(PairActivityInfo a) {
        // A single-file operation has no batch count; the plan can include unrelated operations.
        var count=a.ItemCount??1;
        return a.Kind switch {
            K.Upload or K.FinishUpload or K.Download or K.ReadFile or K.FreeSpace or K.PlaceOnline=>
                Format(count==1?ClientKey.HomeOneFile:ClientKey.HomeFileCount,count),
            K.CreateFolder=>Format(count==1?ClientKey.HomeOneFolder:ClientKey.HomeFolderCount,count),
            K.Move or K.Delete=>Format(count==1?ClientKey.HomeOneItem:ClientKey.NoticeItemCount,count),
            _=>null };
    }

    private static (string,string?) Title(PairActivityInfo a,PairInfo pair,string? name,bool rename,string localName,string device,bool summary) {
        var named=name is {Length:>0};
        var side=a.Kind is K.ReadFile or K.WaitForRetry or K.WaitForObservations?a.ReadSide:a.WriteSide;
        var endpoint=side==null?null:SideName(side,localName);
        var remote=Get(ClientKey.Dropbox);
        var folder=a.RepairFolder;
        (string title,ClientKey? verb,string? target) action=a.Kind switch {
            K.Idle=>(PairStateMapper.Word(pair),(ClientKey?)null,null),
            K.Starting=>(Get(ClientKey.HomeStarting),null,null),
            K.CheckRemote=>(Get(ClientKey.HomeCheckRemote),ClientKey.HomeReadAction,remote),
            K.ReadLocal=>(Format(ClientKey.HomeReadLocal,device),ClientKey.HomeReadAction,localName),
            K.ReadBoth=>(Format(ClientKey.HomeReadBoth,device),ClientKey.HomeReadAction,Format(ClientKey.HomeBothSides,localName)),
            K.Compare when folder!=null=>(Format(folder.Length==0?ClientKey.HomeCompareRoot:ClientKey.HomeCompareFolder,folder),ClientKey.HomeCompareAction,Get(ClientKey.AppName)),
            K.Compare=>(Get(ClientKey.HomeCompare),ClientKey.HomeCompareAction,Format(ClientKey.HomeBothSides,localName)),
            K.ReadFile=>(Format(named?ClientKey.HomeReadFileFile:ClientKey.HomeReadFile,name),ClientKey.HomeReadAction,endpoint),
            K.Upload=>(Format(named?ClientKey.HomeUploadFile:ClientKey.HomeUpload,name),ClientKey.FilterUpload,Text.Get(TextKey.HumanDirectionUpload)),
            K.Download=>(Format(named?ClientKey.HomeDownloadFile:ClientKey.HomeDownload,name),ClientKey.FilterDownload,Text.Get(TextKey.HumanDirectionDownload)),
            K.FinishUpload=>(Format(named?ClientKey.HomeFinishUploadFile:ClientKey.HomeFinishUpload,name),ClientKey.HomeFinishAction,remote),
            K.CreateFolder=>(Format(summary?ClientKey.HomeCreateCount:named?ClientKey.HomeCreateFolderFile:ClientKey.HomeCreateFolder,name),ClientKey.HomeCreateAction,endpoint),
            K.Move=>(Format(rename?ClientKey.HomeRenameFile:named?ClientKey.HomeMoveFile:ClientKey.HomeMove,name),rename?ClientKey.Rename:ClientKey.FilterMove,endpoint),
            K.Delete=>(Format(named?ClientKey.HomeDeleteFile:ClientKey.HomeDelete,name),ClientKey.FilesDelete,endpoint),
            K.FreeSpace=>(Format(named?ClientKey.HomeFreeSpaceFile:ClientKey.HomeFreeSpace,name),ClientKey.HomeFreeAction,localName),
            K.PlaceOnline=>(Format(named?ClientKey.HomePlaceOnlineFile:ClientKey.HomePlaceOnline,name),ClientKey.FreeSpace,localName),
            K.Apply=>(Get(ClientKey.HomeProcessBatch),ClientKey.HomeProcessPlan,null),
            K.Record=>(Get(ClientKey.HomeRecord),ClientKey.Save,Get(ClientKey.AppName)),
            K.WaitForObservations=>(Format(a.ReadSide switch { Side.Remote=>ClientKey.HomeWaitForRemote,Side.Local=>ClientKey.HomeWaitForObservations,_=>ClientKey.HomeObservations },device),ClientKey.HomeWaitAction,endpoint),
            K.WaitForDropbox=>(Get(ClientKey.ActivityRateWait),ClientKey.HomeWaitAction,remote),
            K.WaitForRetry=>(Get(ClientKey.HomeWaitForRetry),ClientKey.HomeWaitAction,endpoint),
            _=>(Get(ClientKey.HomeLiveUnavailable),null,null) };
        var (title,verb,target)=action;
        if(folder!=null && a.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth)
            title=Format(folder.Length==0?ClientKey.HomeRepairRoot:ClientKey.HomeRepairFolder,folder);
        return (title,verb==null?null:target==null?Get(verb.Value):Format(ClientKey.HomeOperation,Get(verb.Value),target));
    }

    private static HomeActivityCard Progress(HomeActivityCard card,PairActivityInfo a,DateTimeOffset now,string device,string? name,bool summary) {
        if(a.Kind is K.WaitForDropbox or K.WaitForRetry) {
            var seconds=a.RetryAtUtc is {} at?Math.Ceiling((at-now).TotalSeconds):0;
            // Other waits carry the address of a folder or of a whole failed session; only a known file is named.
            var file=summary && a is {Kind:K.WaitForRetry,IsFolder:false}?name:null;
            var reason=summary && a.Kind==K.WaitForRetry && a.WaitReason==Text.Get(TextKey.WaitActivityWrite)?a.WaitReason:null;
            return card with {ProgressText=Join(seconds>0?Format(ClientKey.HomeRetryIn,seconds):null,file??reason)};
        }
        var count=a.ItemCount;
        var contents=summary?null:a.Kind switch {
            K.ReadLocal or K.ReadBoth when a.RepairFolder==null && count>=0=>Format(ClientKey.HomeJournal,count),
            K.Compare when count>=0=>Format(a.RepairFolder==null?ClientKey.HomeCompareCount:ClientKey.HomeScanRows,count),
            K.Download when a.FileSize>=0=>Format(ClientKey.HomeFileSize,FormatSize((ulong)a.FileSize)),
            K.Upload or K.FinishUpload when a.ItemIndex>0 && a.ItemIndex<=count=>Format(ClientKey.HomeBatch,a.ItemIndex,count),
            K.FinishUpload when a.ItemIndex==null && count>1=>Format(ClientKey.HomeRequestFiles,count),
            K.CreateFolder when count>1=>Format(ClientKey.HomeRequestFolders,count),
            K.Move or K.Delete when count>1=>Format(ClientKey.HomeRequestItems,count),
            K.Record when count>=0=>Format(ClientKey.HomeRecordCount,count),
            _=>null };
        string? progress=null,automation=null; double percent=0;
        if(a.Kind is K.ReadLocal or K.ReadBoth && a.RepairFolder!=null && count>=0) progress=Format(ClientKey.HomeRepairSeen,count,device);
        if(a.Kind is K.CheckRemote or K.ReadBoth && a.DropboxPage>0) progress=Join(progress,Format(ClientKey.HomeRemotePage,a.DropboxPage));
        if(a.Kind is K.Apply or K.Upload or K.FinishUpload or K.Download or K.CreateFolder or K.Move or K.Delete or K.FreeSpace or K.PlaceOnline or K.ReadFile) {
            var plan=a.ProcessedChanges; var total=a.PlannedChanges;
            var fraction=plan>=0 && total>0 && plan<=total;
            if(plan>=0) progress=fraction?Format(ClientKey.HomePlanProgress,plan,total):Format(ClientKey.HomeProcessed,plan);
            bool transfer=name!=null && a.Kind is K.Upload or K.FinishUpload;
            if(transfer && !(summary && fraction) && a.BytesDone is long done && done>=0 && a.BytesTotal is long size && size>0 && done<=size) {
                contents=Join(contents,progress);
                progress=Format(summary?ClientKey.HomeTransferCount:ClientKey.HomeBytes,FormatSize((ulong)done),FormatSize((ulong)size));
                automation=Format(ClientKey.HomeTransferProgress,name);
                percent=100*((double)done/size);
            } else if(fraction) {
                automation=progress;
                if(summary) progress=Format(ClientKey.HomeFraction,plan,total);
                percent=100*((double)plan!.Value/total!.Value);
            } else if(transfer && a.BytesDone>=0) progress=Format(ClientKey.HomeUploaded,FormatSize((ulong)a.BytesDone));
        }
        return card with {Contents=Line(ClientKey.HomeContents,contents),ProgressText=summary?progress:Line(ClientKey.HomeProgress,progress),Percent=percent,ProgressName=automation};
    }

    private static string? Line(ClientKey label,string? value) => string.IsNullOrEmpty(value)?null:Format(ClientKey.HomeLine,Get(label),value);
    private static string? Join(string? left,string? right) => left==null?right:right==null?left:Format(ClientKey.HomeJoined,left,right);
}
