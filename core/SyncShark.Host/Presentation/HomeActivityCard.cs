using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using static SyncShark.Host.Presentation.ClientText;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace SyncShark.Host.Presentation;

/// <summary>Projects one observed operation into accessible Home text, never a history entry.</summary>
public sealed record HomeActivityCard(
    string Headline,
    string? Operation=null,
    // The name of the file or folder, with its new name at a move and its size when only that is known.
    string? Note=null,
    // What the line of the name and the reason can cut: the whole paths and the reason.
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
    /// <summary>The service on the pair's remote side.</summary>
    public ClientKey Service { get; init; } = ClientKey.Dropbox;

    /// <summary>While both sides are read and compared: what this device does and has found, 100 percent once it was read to its end.</summary>
    public HomeActivityCard? Local { get; init; }
    /// <summary>The same of the service; null while only this device is read.</summary>
    public HomeActivityCard? Remote { get; init; }
    /// <summary>The comparison that follows the reading.</summary>
    public HomeActivityCard? Both { get; init; }
    /// <summary>How long ago the first sync or the Repair began, until the pair has nothing left to do.</summary>
    public string? Running { get; init; }

    /// <summary>Downloads count from the first reading, even at zero bytes. Uploads count unread files. With a clipped list, the status count is unchanged for uploads and is a floor for downloads.</summary>
    public static PairInfo Latest(PairInfo pair,IEnumerable<RunLine> rows,bool samplingFailed,bool moreWork) {
        if(samplingFailed || pair.Activity is not {} activity) return pair;
        bool upload=activity.Kind==K.Upload;
        if(upload && moreWork) return pair;
        var files=rows.Where(row=>(upload || row.BytesDone!=null) &&
            PairActivitySlot.Carries(activity.Kind,Enum.Parse<Op>(row.Event.What))).ToArray();
        if(files.Length==0) return pair;
        var moving=upload ? files.Count(row=>!(row.BytesDone>=row.Event.Size)) : files.Length;
        return pair with {Activity=activity with {ItemCount=moreWork || moving==0 ? Math.Max(activity.ItemCount??1,moving) : moving}};
    }

    /// <summary>The live Home card, or null when the pair should show its state instead.</summary>
    public static HomeActivityCard? Summary(PairInfo pair,DateTimeOffset now,string localName,string device) =>
        pair is { Running:true, CurrentLog:not null, Activity:{} activity } && PairStateMapper.ShowsActivity(pair)
            ? From(activity,pair,now,localName,device) with {Running=Elapsed(activity.RepairStartedAtUtc,now)} : null;

    /// <summary>Whether the pair waits for a time still to come, so that its card counts the seconds down.</summary>
    public static bool CountsDown(PairInfo pair,DateTimeOffset now) =>
        pair.Activity is { Kind:K.WaitForRetry or K.WaitForDropbox,RetryAtUtc:{} due } && due>now;

    /// <summary>
    /// Builds the card for one observed operation of the pair at the given time. <paramref name="localName"/> is the
    /// client's word for its own side (Desktop "This PC") and <paramref name="device"/> its device noun (Desktop "PC").
    /// The title counts the items; with <paramref name="nameInTitle"/> it names the one, for a client that shows only the title.
    /// </summary>
    public static HomeActivityCard From(PairActivityInfo a,PairInfo pair,DateTimeOffset now,string localName,string device,bool nameInTitle=false) {
        var path=Item(a,pair.Definition);
        var name=path is {Length:>0}?PathNames.Name(path):null;
        var target=a.Kind==K.Move && a.ReadPath is {Length:>0} && a.WritePath is {Length:>0}?InPair(a.WritePath,pair.Definition):null;
        bool rename=target!=null && PathNames.Same(PathNames.Parent(path!),PathNames.Parent(target));
        var service=ClientText.Service(pair.Definition);
        var (headline,operation)=Title(a,pair,service,nameInTitle?name:Quantity(a),rename,localName,device,nameInTitle);
        if(a.RepairLocalRows!=null) return Scan(a.Kind is K.WaitForDropbox or K.WaitForRetry?headline:null,a,pair.Definition,service,device,now);
        if(a.Kind is K.Idle or K.Starting) return new(headline);
        var source=a.Kind switch {
            K.Upload or K.FinishUpload or K.ReadLocal or K.FreeSpace or K.PlaceOnline=>Side.Local,
            K.Download or K.CheckRemote or K.WaitForDropbox=>Side.Remote,
            _=>a.WriteSide??a.ReadSide };
        var destination=a.Kind switch { K.Upload or K.FinishUpload=>(Side?)Side.Remote,K.Download=>Side.Local,_=>null };
        // Several files can move at once, so a transfer names none: each has its own activity row.
        if(destination!=null) return Progress(new(headline,operation) {Source=source,Destination=destination,Service=service},a,now);
        var note=name;
        if(name!=null && target!=null) note=Renamed(name,rename?PathNames.Name(target):target);
        else if(name!=null && (a.FileSize??a.BytesTotal) is >=0 and var size) note=Format(ClientKey.HomeOperation,name,FormatSize((ulong)size));
        var reason=a.Kind switch {
            K.WaitForDropbox=>Get(ClientKey.HomeWaitForDropbox),
            // The notice of a single file has its reason.
            K.WaitForRetry=>a.IsFolder==false?null:a.WaitReason,
            K.CheckRemote or K.ReadLocal or K.ReadBoth or K.WaitForObservations=>ReadFrom(source),
            _=>a.Reason };
        var whole=name==null?null:target==null?path:Renamed(path!,target);
        return Progress(new(headline,operation,note,whole==null || reason==null?whole??reason:whole+Environment.NewLine+reason,reason)
            {Source=source,Service=service},a,now);
    }

    // The two sides that a first sync or a Repair reads and then compares; it names no file. A wait gives its own title.
    private static HomeActivityCard Scan(string? wait,PairActivityInfo a,PairDef pair,ClientKey service,string device,DateTimeOffset now) {
        var title=Get(a.RepairFirstSync==true?ClientKey.HomeFirstSync:ClientKey.RunKindRepair);
        if(InPair(a.RepairFolder,pair) is {Length:>0} folder) title=Format(ClientKey.HomeLine,title,folder);
        else if(a.RepairRemoteRows==null && a.RepairFirstSync!=true) title=Format(ClientKey.HomeReadLocal,device); // Only this device is walked.
        bool compares=a.Kind==K.Compare;
        var step=compares?Get(ClientKey.HomeStepCompare):a.DropboxPage==null?Get(ClientKey.HomeStepRead):Format(ClientKey.HomeStepPage,Get(service),a.DropboxPage);
        return new(wait??title,ProgressText:(wait==null?null:Countdown(a,now))??step) {
            Local=Line(Side.Local,a.RepairLocalRows,a.RepairLocalComplete==true,ClientKey.HomeReadingFiles,ClientKey.HomeFilesRead),
            Remote=Line(Side.Remote,a.RepairRemoteRows,a.RepairRemoteComplete==true,ClientKey.HomeReadingList,ClientKey.HomeListRead),
            Both=compares?new(Get(ClientKey.HomeCompareBoth)):null };

        HomeActivityCard? Line(Side side,long? found,bool ended,ClientKey reading,ClientKey read) => found==null?null
            : new(Get(ended?read:reading),ProgressText:Format(ended?ClientKey.HomeFound:ClientKey.HomeFoundSoFar,found),Percent:ended?100:0) {Source=side,Service=service};
    }

    // The path of the item the card names.
    private static string? Item(PairActivityInfo a,PairDef pair) {
        // Other waits carry the address of a folder or of a whole failed session.
        if(a.Kind==K.WaitForRetry && a.IsFolder!=false) return null;
        return InPair(a.ReadPath is {Length:>0}?a.ReadPath:a.WritePath,pair);
    }

    // An address as a path in the pair: empty for the pair itself, which the engine writes as either of its two roots.
    private static string? InPair(string? path,PairDef pair) {
        if(path==null) return null;
        var root=PathNames.TrimDropboxRoot(pair.RemoteRoot);
        if(PathNames.Same(path,pair.LocalRoot) || PathNames.Same(path,root)) return string.Empty;
        return PathNames.RelativeUnderDropboxRoot(root,path) ?? path;
    }

    private static string Renamed(string from,string to) => Text.Get(TextKey.NoticeRenameLine,(TextArg.Path,from),(TextArg.Value,to));

    // The list that tells what changed on a side, or both lists while both sides are read.
    private static string? ReadFrom(Side? side) {
        string? journal=null;
#if WINDOWS
        if(side!=Side.Remote) journal=Get(ClientKey.HomeChangeJournal);
#endif
        return Join(journal,side==Side.Local?null:Get(ClientKey.HomeChangeList));
    }

    private static string? Quantity(PairActivityInfo a) {
        // A single-file operation has no batch count; the plan can include unrelated operations. A finished upload with an ordinal is one file.
        var count=a.Kind==K.FinishUpload && a.ItemIndex!=null?1:a.ItemCount??1;
        return a.Kind switch {
            K.Upload or K.FinishUpload or K.Download or K.ReadFile or K.FreeSpace or K.PlaceOnline=>
                Format(count==1?ClientKey.HomeOneFile:ClientKey.HomeFileCount,count),
            K.CreateFolder=>Format(count==1?ClientKey.HomeOneFolder:ClientKey.HomeFolderCount,count),
            K.Move or K.Delete=>Format(count==1?ClientKey.HomeOneItem:ClientKey.NoticeItemCount,count),
            _=>null };
    }

    private static (string,string?) Title(PairActivityInfo a,PairInfo pair,ClientKey service,string? name,bool rename,string localName,string device,bool nameInTitle) {
        var named=name is {Length:>0};
        var side=a.Kind is K.ReadFile or K.WaitForRetry or K.WaitForObservations?a.ReadSide:a.WriteSide;
        var endpoint=side==null?null:SideName(side,localName,service);
        var remote=Get(service);
        (string title,ClientKey? verb,string? target) action=a.Kind switch {
            K.Idle=>(PairStateMapper.Word(pair),(ClientKey?)null,null),
            K.Starting=>(Get(ClientKey.HomeStarting),null,null),
            K.CheckRemote=>(Get(ClientKey.HomeCheckRemote),ClientKey.HomeReadAction,remote),
            K.ReadLocal=>(Format(ClientKey.HomeReadLocal,device),ClientKey.HomeReadAction,localName),
            K.ReadBoth=>(Format(ClientKey.HomeReadBoth,device),ClientKey.HomeReadAction,Format(ClientKey.HomeBothSides,localName)),
            K.Compare=>(Get(ClientKey.HomeCompare),ClientKey.HomeCompareAction,Format(ClientKey.HomeBothSides,localName)),
            K.ReadFile=>(Format(named?ClientKey.HomeReadFileFile:ClientKey.HomeReadFile,name),ClientKey.HomeReadAction,endpoint),
            K.Upload=>(Format(named?ClientKey.HomeUploadFile:ClientKey.HomeUpload,name),ClientKey.FilterUpload,Text.Get(TextKey.HumanDirectionUpload)),
            K.Download=>(Format(named?ClientKey.HomeDownloadFile:ClientKey.HomeDownload,name),ClientKey.FilterDownload,Text.Get(TextKey.HumanDirectionDownload)),
            K.FinishUpload=>(Format(named?ClientKey.HomeFinishUploadFile:ClientKey.HomeFinishUpload,name),ClientKey.HomeFinishAction,remote),
            K.CreateFolder=>(Format(!nameInTitle?ClientKey.HomeCreateCount:named?ClientKey.HomeCreateFolderFile:ClientKey.HomeCreateFolder,name),ClientKey.HomeCreateAction,endpoint),
            K.Move=>(Format(rename?ClientKey.HomeRenameFile:named?ClientKey.HomeMoveFile:ClientKey.HomeMove,name),rename?ClientKey.Rename:ClientKey.FilterMove,endpoint),
            K.Delete=>(Format(named?ClientKey.HomeDeleteFile:ClientKey.HomeDelete,name),ClientKey.FilesDelete,endpoint),
            K.FreeSpace=>(Format(named?ClientKey.HomeFreeSpaceFile:ClientKey.HomeFreeSpace,name),ClientKey.HomeFreeAction,localName),
            K.PlaceOnline=>(Format(named?ClientKey.HomePlaceOnlineFile:ClientKey.HomePlaceOnline,name),ClientKey.FreeSpace,localName),
            K.Apply=>(Get(ClientKey.HomeProcessBatch),ClientKey.HomeProcessPlan,null),
            K.Record=>(Get(ClientKey.HomeRecord),ClientKey.Save,Get(ClientKey.AppName)),
            K.WaitForObservations=>(Format(a.ReadSide switch { Side.Remote=>ClientKey.HomeWaitForRemote,Side.Local=>ClientKey.HomeWaitForObservations,_=>ClientKey.HomeObservations },device),ClientKey.HomeWaitAction,endpoint),
            K.WaitForDropbox=>(Get(a.WriteSide==Side.Remote?ClientKey.HomeWaitToSend:ClientKey.HomeWaitToRead),ClientKey.HomeWaitAction,remote),
            K.WaitForRetry=>(Get(ClientKey.HomeWaitForRetry),ClientKey.HomeWaitAction,endpoint),
            _=>(Get(ClientKey.HomeLiveUnavailable),null,null) };
        var (title,verb,target)=action;
        return (title,verb==null?null:target==null?Get(verb.Value):Format(ClientKey.HomeOperation,Get(verb.Value),target));
    }

    /// <summary>Seconds left on the shared countdown, rounded up until the deadline.</summary>
    public static double SecondsLeft(DateTimeOffset? until, DateTimeOffset now) => until is { } at ? Math.Ceiling((at - now).TotalSeconds) : 0;

    private static string? Countdown(PairActivityInfo a,DateTimeOffset now) =>
        a.Kind is K.WaitForDropbox or K.WaitForRetry && a.RetryAtUtc>now?Format(ClientKey.HomeRetryingIn,SecondsLeft(a.RetryAtUtc,now)):null;

    // The start can come from the clock of another device, so it can lie ahead of this one.
    private static string? Elapsed(DateTimeOffset? began,DateTimeOffset now) {
        if(began is not {} start) return null;
        var time=now>start?now-start:TimeSpan.Zero;
        var hours=(long)time.TotalHours;
        return Format(ClientKey.HomeRunning,hours>0?Format(ClientKey.HomeHours,hours,time.Minutes)
            :time.Minutes>0?Format(ClientKey.HomeMinutes,time.Minutes):Format(ClientKey.HomeSeconds,time.Seconds));
    }

    private static HomeActivityCard Progress(HomeActivityCard card,PairActivityInfo a,DateTimeOffset now) {
        var countdown=Countdown(a,now);
        if(a.Kind==K.WaitForRetry) return card with {ProgressText=countdown};
        var count=a.ItemCount;
        string? progress=null;
        if(a.Kind is K.ReadLocal or K.ReadBoth && count>0) progress=Format(ClientKey.HomeJournal,count);
        if(a.Kind is K.CheckRemote or K.ReadBoth && a.DropboxPage>0) progress=Join(progress,Format(ClientKey.HomeRemotePage,a.DropboxPage));
        var plan=a.ProcessedChanges;
        var total=a.PlannedChanges;
        var fraction=plan>=0 && total>0 && plan<=total;
        if(plan>=0) progress=fraction?Format(ClientKey.HomePlanProgress,plan,total):Format(ClientKey.HomeProcessed,plan);
        if(!fraction) return card with {ProgressText=Join(countdown,progress)};
        return card with {ProgressText=Join(countdown,Format(ClientKey.HomeFraction,plan,total)),Percent=100*((double)plan!.Value/total!.Value),ProgressName=progress};
    }

    private static string? Join(string? left,string? right) => left==null?right:right==null?left:Format(ClientKey.HomeJoined,left,right);
}
