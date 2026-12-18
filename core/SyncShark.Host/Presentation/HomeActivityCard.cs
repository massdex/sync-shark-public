using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using static SyncShark.Host.Presentation.ClientText;
using C = SyncShark.Host.Presentation.ClientKey;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Host.Presentation;

/// <summary>Projects one observed operation into accessible Home text, never a history entry.</summary>
public sealed record HomeActivityCard(
    string Headline,
    TrayState Mark,
    string? Operation=null,
    string? Note=null,
    string? Contents=null,
    string? Reason=null,
    string? ProgressText=null,
    double Percent=0,
    string? ProgressName=null)
{
    /// <summary>Leaf-first alternative for narrow displays; Note retains the full item path.</summary>
    public string? CompactNote { get; init; }

    /// <summary>
    /// Builds the card for one observed operation of the pair at the given time. <paramref name="localName"/> is the
    /// client's word for its own side (Desktop "This PC") and <paramref name="device"/> its device noun (Desktop "PC").
    /// </summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device) {
        var mark=pair.Notices>0?TrayState.NeedsAttention:a.Kind==K.Idle && !PairStateMapper.Watched(pair)?TrayState.Off:PairStateMapper.ActivityState(a.Kind);
        var path=a.ReadPath is {Length:>0}?a.ReadPath:a.WritePath;
        var name=path is {Length:>0}?PathNames.Name(path):null;
        bool both=a.ReadPath is {Length:>0} && a.WritePath is {Length:>0};
        bool rename=a.Kind==K.Move && both && PathNames.Same(PathNames.Parent(a.ReadPath!),PathNames.Parent(a.WritePath!));
        var (headline,operation)=Title(a,pair,mark,name,rename,localName,device);
        if(a.Kind is K.Idle or K.Starting) return new(headline,mark);
        string? note=null,compact=null;
        if(name!=null && a.Kind!=K.Apply) {
            var label=a.Kind switch {
                K.CreateFolder=>C.FilesFolder,
                K.Move or K.Delete when a.IsFolder!=null=>a.IsFolder.Value?C.FilesFolder:C.FilesFile,
                K.Upload or K.FinishUpload or K.Download or K.ReadFile or K.FreeSpace or K.PlaceOnline=>C.FilesFile,
                _=>C.HomeCurrentItem };
            bool arrow=both && (a.Kind==K.Move || a.Kind is K.Upload or K.FinishUpload or K.Download && a.ReadPath!=a.WritePath);
            note=Line(label,arrow?Text.Get(TextKey.NoticeRenameLine,(TextArg.Path,a.ReadPath!),(TextArg.Value,a.WritePath!)):path);
            if(rename) compact=Line(label,Text.Get(TextKey.NoticeRenameLine,(TextArg.Path,name),(TextArg.Value,PathNames.Name(a.WritePath!))));
            else if(a.Kind!=K.Move && (arrow || path!=name)) compact=Line(label,name);
        }
        string? reason=a.Kind switch {
            K.WaitForDropbox=>Join(Get(C.HomeWaitForDropbox),a.ReadSide==Side.Local?Get(C.HomeScanContinues):null),
            K.WaitForRetry=>a.WaitReason,
            K.Apply or K.WaitForObservations=>null,
            _=>a.Reason };
        var card=new HomeActivityCard(headline,mark,Line(C.ActivityOperation,operation),note,Reason:Line(C.NoticeReason,reason)) {CompactNote=compact};
        return Progress(card,a,now,device,name);
    }

    private static (string,string?) Title(PairActivityInfo a,PairInfo pair,TrayState mark,string? name,bool rename,string localName,string device) {
        var named=name is {Length:>0};
        var side=a.Kind is K.ReadFile or K.WaitForRetry or K.WaitForObservations?a.ReadSide:a.WriteSide;
        var endpoint=side==null?null:SideName(side,localName);
        var remote=Get(C.Dropbox);
        var folder=a.RepairFolder;
        (string title,C? verb,string? target) action=a.Kind switch {
            K.Idle=>(mark!=TrayState.Watching?PairStateMapper.StateText(mark):Get(pair.Notices==0 && pair.Definition.FirstSyncDone?C.HomeIdle:C.HomeWatching), (C?)null,null),
            K.Starting=>(Get(C.HomeStarting),null,null),
            K.CheckRemote=>(Get(C.HomeCheckRemote),C.HomeReadAction,remote),
            K.ReadLocal=>(Format(C.HomeReadLocal,device),C.HomeReadAction,localName),
            K.ReadBoth=>(Format(C.HomeReadBoth,device),C.HomeReadAction,Format(C.HomeBothSides,localName)),
            K.Compare when folder!=null=>(Format(folder.Length==0?C.HomeCompareRoot:C.HomeCompareFolder,folder),C.HomeCompareAction,Get(C.AppName)),
            K.Compare=>(Get(C.HomeCompare),C.HomeCompareAction,Format(C.HomeBothSides,localName)),
            K.ReadFile=>(Format(named?C.HomeReadFileFile:C.HomeReadFile,name),C.HomeReadAction,endpoint),
            K.Upload=>(Format(named?C.HomeUploadFile:C.HomeUpload,name),C.FilterUpload,Text.Get(TextKey.HumanDirectionUpload)),
            K.Download=>(Format(named?C.HomeDownloadFile:C.HomeDownload,name),C.FilterDownload,Text.Get(TextKey.HumanDirectionDownload)),
            K.FinishUpload=>(Format(named?C.HomeFinishUploadFile:C.HomeFinishUpload,name),C.HomeFinishAction,remote),
            K.CreateFolder=>(Format(named?C.HomeCreateFolderFile:C.HomeCreateFolder,name),C.HomeCreateAction,endpoint),
            K.Move=>(Format(rename?C.HomeRenameFile:named?C.HomeMoveFile:C.HomeMove,name),rename?C.Rename:C.FilterMove,endpoint),
            K.Delete=>(Format(named?C.HomeDeleteFile:C.HomeDelete,name),C.FilesDelete,endpoint),
            K.FreeSpace=>(Format(named?C.HomeFreeSpaceFile:C.HomeFreeSpace,name),C.HomeFreeAction,localName),
            K.PlaceOnline=>(Format(named?C.HomePlaceOnlineFile:C.HomePlaceOnline,name),C.FreeSpace,localName),
            K.Apply=>(Get(C.HomeProcessBatch),C.HomeProcessPlan,null),
            K.Record=>(Get(C.HomeRecord),C.SaveFolderChoices,Get(C.AppName)),
            K.WaitForObservations=>(Format(a.ReadSide switch { Side.Remote=>C.HomeWaitForRemote,Side.Local=>C.HomeWaitForObservations,_=>C.HomeObservations },device),C.HomeWaitAction,endpoint),
            K.WaitForDropbox=>(Get(C.ActivityRateWait),C.HomeWaitAction,remote),
            K.WaitForRetry=>(Get(C.HomeWaitForRetry),C.HomeWaitAction,endpoint),
            _=>(Get(C.HomeLiveUnavailable),null,null) };
        var (title,verb,target)=action;
        if(folder!=null && a.Kind is K.CheckRemote or K.ReadLocal or K.ReadBoth)
            title=Format(folder.Length==0?C.HomeRepairRoot:C.HomeRepairFolder,folder);
        return (title,verb==null?null:target==null?Get(verb.Value):Format(C.HomeOperation,Get(verb.Value),target));
    }

    private static HomeActivityCard Progress(HomeActivityCard card,PairActivityInfo a,DateTimeOffset now,string device,string? name) {
        if(a.Kind is K.WaitForDropbox or K.WaitForRetry) {
            var seconds=a.RetryAtUtc is {} at?Math.Ceiling((at-now).TotalSeconds):0;
            return card with {ProgressText=seconds>0?Format(C.HomeRetryIn,seconds):null};
        }
        var count=a.ItemCount;
        var contents=a.Kind switch {
            K.ReadLocal or K.ReadBoth when a.RepairFolder==null && count>=0=>Format(C.HomeJournal,count),
            K.Compare when count>=0=>Format(a.RepairFolder==null?C.HomeCompareCount:C.HomeScanRows,count),
            K.Download when a.FileSize>=0=>Format(C.HomeFileSize,FormatSize((ulong)a.FileSize)),
            K.Upload or K.FinishUpload when a.ItemIndex>0 && a.ItemIndex<=count=>Format(C.HomeBatch,a.ItemIndex,count),
            K.FinishUpload when a.ItemIndex==null && count>1=>Format(C.HomeRequestFiles,count),
            K.CreateFolder when count>1=>Format(C.HomeRequestFolders,count),
            K.Move or K.Delete when count>1=>Format(C.HomeRequestItems,count),
            K.Record when count>=0=>Format(C.HomeRecordCount,count),
            _=>null };
        string? progress=null,automation=null; double percent=0;
        if(a.Kind is K.ReadLocal or K.ReadBoth && a.RepairFolder!=null && count>=0) progress=Format(C.HomeRepairSeen,count,device);
        if(a.Kind is K.CheckRemote or K.ReadBoth && a.DropboxPage>0) progress=Join(progress,Format(C.HomeRemotePage,a.DropboxPage));
        if(a.Kind is K.Apply or K.Upload or K.FinishUpload or K.Download or K.CreateFolder or K.Move or K.Delete or K.FreeSpace or K.PlaceOnline or K.ReadFile) {
            var plan=a.ProcessedChanges; var total=a.PlannedChanges;
            var fraction=plan>=0 && total>0 && plan<=total;
            if(plan>=0) progress=fraction?Format(C.HomePlanProgress,plan,total):Format(C.HomeProcessed,plan);
            bool transfer=name!=null && a.Kind is K.Upload or K.FinishUpload;
            if(transfer && a.BytesDone is long done && done>=0 && a.BytesTotal is long size && size>0 && done<=size) {
                contents=Join(contents,progress);
                progress=Format(C.HomeBytes,FormatSize((ulong)done),FormatSize((ulong)size));
                automation=Format(C.HomeTransferProgress,name); percent=100*((double)done/size);
            } else if(fraction) {
                automation=progress; percent=100*((double)plan!.Value/total!.Value);
            } else if(transfer && a.BytesDone>=0) progress=Format(C.HomeUploaded,FormatSize((ulong)a.BytesDone));
        }
        return card with {Contents=Line(C.HomeContents,contents),ProgressText=Line(C.HomeProgress,progress),Percent=percent,ProgressName=automation};
    }

    private static string? Line(C label,string? value) => string.IsNullOrEmpty(value)?null:Format(C.HomeLine,Get(label),value);
    private static string? Join(string? left,string? right) => left==null?right:right==null?left:Format(C.HomeJoined,left,right);
}
