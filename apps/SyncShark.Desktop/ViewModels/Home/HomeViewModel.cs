using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Presents the selected pair's status and links Home actions to their target pages.</summary>
public sealed partial class HomeViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    internal IExternalActions External {get;init;} = new WpfExternalActions();
    private readonly Func<string?,Task> openPair;
    private readonly FreshnessGate history = new(new WpfUiDispatcher());
    private readonly IHostClient? reader;
    private StatusRead status = new(new(ApiResult.Unavailable), null, []);
    private bool starting;
    private int previewCapacity;
    private (string? Pair,string Show,string Period,int Capacity,DateTime Day) shown;
    public int PreviewCapacity { get => previewCapacity; set { if(SetProperty(ref previewCapacity,value)) Reload(); } }
    private string period=ActivityFilter.DefaultPeriod, show=ActivityFilter.DefaultShow, progress=string.Empty;
    /// <summary>The selected pair's first page of notices, each row with its own actions; the Notices page holds the rest.</summary>
    public NoticesViewModel Notices { get; }
    public string Period { get => period; set { if (SetProperty(ref period,value)) Reload(); } }
    public string Show { get => show; set { if (SetProperty(ref show,value)) Reload(); } }
    public bool Reading => Progress==DesktopText.Get("HomeCounting");
    private bool hasCounts;
    /// <summary>Show the Changes loader only until this scope has counts.</summary>
    public bool LoadingCounts => Reading && !hasCounts;
    /// <summary>The partial-result message while counts are incomplete; null while counting or complete.</summary>
    public string? PartialStatus => Reading || Progress.Length==0 ? null : Progress;
    public string Progress { get => progress; private set { if(SetProperty(ref progress,value)) { OnPropertyChanged(nameof(Reading)); OnPropertyChanged(nameof(LoadingCounts)); OnPropertyChanged(nameof(PartialStatus)); } } }
    /// <summary>The period's completed changes by category, in category order, each the link to Activity filtered to that category.</summary>
    public IReadOnlyList<HomeCount> Counts { get; } = HomeChanges.Categories
        .Select(count => new HomeCount(count.Category,ClientText.Get(count.Label))).ToArray();
    private void ShowCounts(HomeChanges? counts) {
        foreach(var count in Counts) count.Count=counts?[count.Category] ?? 0;
        SetProperty(ref hasCounts, counts != null, nameof(LoadingCounts));
    }
    public IReadOnlyList<object> Recent { get; private set; } = [];
    public AsyncRelayCommand OpenCount { get; }
    public AsyncRelayCommand TogglePause { get; }
    public string PauseLabel => DesktopText.Format(Selected?.Definition.Rules.Paused == true ? "HomeResumePair" : "HomePausePair",Selected?.Definition.Name);
    private IReadOnlyList<PairInfo> displayed = [];
    private string? selectedId;
    /// <summary>Pair-only commands have a real target.</summary>
    public bool SinglePair => Selected != null;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Func<string?,Task> openPairs, Action<string?> openRuns, Action<string?> openNotices, Action<string?,string,string,int?>? openActivity=null, IHostClient? reader=null)
    {
        this.host = host; this.reader=reader ?? host as IHostClient; openPair=openPairs;
        Notices=new NoticesViewModel(host,new WpfDialogService(),hasPicker:false) { PreviewPairs=()=>displayed };
        OpenCount=Command<int>(category=>openActivity?.Invoke(SelectedPairId,ActivityFilter.FileChanges,Period,category),()=>openActivity!=null);
        TogglePause=Bind(duration=>PausePair(Selected?.Definition.Rules.Paused != true, duration), _=>Selected!=null);
        var pairs=host.Pairs; var first=pairs.FirstOrDefault(); selectedId=first?.Definition.Id; displayed=first==null ? [] : [first]; PairOptions=Runs.PairOption.For([],pairs,SelectedPairId,true);
        countdown.Tick+=(_,_)=>UpdateActivity();
        Sync = Command(async () => { if(Selected is {} p) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); },()=>SinglePair);
        RunsPage = Command(() => { if (openActivity != null) openActivity(SelectedPairId,Show,Period,null); else openRuns(SelectedPairId); }); NoticesPage = Command(() => openNotices(SelectedPairId),()=>SinglePair);
    }
    /// <summary>The choices shown in the pair picker.</summary>
    public IReadOnlyList<Runs.PairOption> PairOptions { get; private set; }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected => selectedId is { Length:>0 } ? displayed.FirstOrDefault() : null;
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>selectedId;
        set {
            if(value==null || value==selectedId || !PairOptions.Any(o=>o.PairId==value)) return;
            selectedId=value; RefreshSelection(host.Pairs,true);
        }
    }
    /// <summary>The selected pair's open-notice count in words.</summary>
    public string? NoticeCountText => displayed.Sum(p=>p.Notices) switch {
        1 => DesktopText.Get("OneOpenNotice"), > 1 and var count => DesktopText.Format("OpenNoticeCount",count), _ => null };
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => Card?.Headline ?? PairStateMapper.StateText(State, Selected);
    public TrayState State => Card?.Mark ?? Coarse;
    private TrayState Coarse => TrayStateMapper.Map(status,starting,displayed);
    public void ApplyStatus(StatusRead value,bool isStarting,bool refreshNotices=false) { status=value; starting=isStarting; Refresh(refreshNotices); }
    public string LastRepair {
        get {
            var owner=Selected ?? displayed.MaxBy(p=>p.LastEndedFull?.EndTime);
            return owner==null || !SinglePair && displayed.Any(p=>!p.HistoryReadable)
                ? DesktopText.Get("NotAvailableYet") : RunLineText.LastRepair(owner);
        }
    }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a terminal Repair for the selected pair.</summary>
    public AsyncRelayCommand Sync { get; }
    /// <summary>Opens the Runs page for the selected pair.</summary>
    public AsyncRelayCommand RunsPage { get; }
    /// <summary>Opens the selected pair's notices.</summary>
    public AsyncRelayCommand NoticesPage { get; }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool refreshNotices=false) {
        RefreshSelection(host.Pairs,false,refreshNotices);
    }
    private void RefreshSelection(IReadOnlyCollection<PairInfo> pairs,bool picked,bool refreshNotices=false) {
        var next=selectedId==string.Empty && pairs.Count!=0 ? string.Empty : (pairs.FirstOrDefault(p=>p.Definition.Id==selectedId) ?? pairs.FirstOrDefault())?.Definition.Id;
        bool newId=picked || next!=selectedId;
        var rows=pairs.Where(p=>next==string.Empty || p.Definition.Id==next).ToArray();
        bool membershipChanged=!displayed.Select(p=>p.Definition.Id).SequenceEqual(rows.Select(p=>p.Definition.Id));
        bool changed=newId || membershipChanged || displayed.Zip(rows).Any(x=>x.First.Definition.Name!=x.Second.Definition.Name ||
            x.Second.CurrentLog!=null && x.Second.CurrentLog!=x.First.CurrentLog);
        bool noticesChanged=!displayed.Select(p=>(p.Definition.Name,p.Notices)).SequenceEqual(rows.Select(p=>(p.Definition.Name,p.Notices)));
        displayed=rows; selectedId=next; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(SinglePair));
        var options=Runs.PairOption.For(PairOptions,pairs,next,true); bool newOptions=!ReferenceEquals(options,PairOptions);
        if(newOptions) { PairOptions=options; OnPropertyChanged(nameof(PairOptions)); }
        if(newOptions || newId) OnPropertyChanged(nameof(SelectedPairId));
        NotifySelectedFacts();
        if(membershipChanged) shown=default;
        if (changed || shown.Day!=default && shown.Day!=DateTime.Today || Progress==DesktopText.Get("HomePartial")) Reload();
        else if (shownHome && (refreshNotices || noticesChanged)) Notices.Refresh();
    }
    private void NotifySelectedFacts() { UpdateActivity(); OnPropertyChanged(nameof(NoticeCountText)); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(LastRepair)); OnPropertyChanged(nameof(PauseLabel)); TogglePause.RaiseCanExecuteChanged(); Sync.RaiseCanExecuteChanged(); NoticesPage.RaiseCanExecuteChanged(); }
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is {} p) { Output = await SyncAllCoordinator.Pause(host,p,paused,duration); Refresh(); } }

    private Action? resume;
    private void PauseHistory() { history.Advance(); Notices.StopPreview(); if(reader is LiveHost live) live.FollowHome([]); }
    internal void StopHistory() { PauseHistory(); resume=null; }

    internal void Reload()
    {
        ClearError();
        StopHistory(); var generation=history.Generation;
        if(!shownHome) return;
        Notices.Refresh();
        var scope=(Pair: SelectedPairId,Show,Period,PreviewCapacity,Day: DateTime.Today);
        if ((shown.Pair,shown.Period,shown.Day)!=(scope.Pair,scope.Period,scope.Day)) ShowCounts(null);
        if(shown!=scope) { shown=scope; Recent=[]; OnPropertyChanged(nameof(Recent)); }
        Progress=DesktopText.Get("HomeCounting");
        if (reader != null && displayed.Count!=0) _=ReadHistory(reader,displayed,generation);
        else Progress=string.Empty;
    }

    // The snapshot and its resumed tail share one projection, generation and cursor per log so a resumed page cannot double-count rows.
    private async Task ReadHistory(IHostClient source,IReadOnlyList<PairInfo> pairs,long generation)
    {
        var rows=new SortedSet<Runs.RunLineRowViewModel>(Comparer<Runs.RunLineRowViewModel>.Create((a,b)=>RunLine.Order(a.Line,b.Line))); bool partial=false;
        var (since,until)=ActivityFilter.Bounds(DateTime.Today,ActivityFilter.Days(Period));
        var counts=new HomeChanges(since,until);
        List<(RunLines Target,LiveHost.Display Reader)> logs=[];
        void Follow() {
            if(status.Host is not {} peer || !peer.Methods.Contains(HostMethods.HostWatch)) return;
            generation=history.Generation;
            if(reader is LiveHost live) live.FollowHome(logs);
            else foreach(var (target,display) in logs) _=LiveHost.WatchLog(host,source,peer.Generation,target,[display],history.Token,followActivity:peer.SupportsActivityWatch ? false : null);
        }
        foreach(var pair in pairs) {
            if(!history.IsCurrent(generation)) return;
            var pairLink=Command(()=>openPair(pair.Definition.Id)); var option=new Runs.PairOption(pair.Definition.Id,pair.Definition.Name,false);
            try {
                var stopped=await history.ReadLogsAsync(source,generation,pair.Definition.Id,since,log=>{
                    var projection=new ActivityHistory<Runs.RunLineRowViewModel>(log.Current);
                    return history.ReadHistoryAsync(source,generation,ActivityFilter.PeriodRead(pair.Definition.Id,log.Log,Show,since,until), (result,page)=> {
                        partial |= !result.IsOk();
                        if(page.Count!=0) Accept(page,projection,rows,counts,pair,option,pairLink,since,until);
                    }, atEnd: log.Log==pair.CurrentLog ? (position,ordinal)=> {
                        var display=new LiveHost.Display {Log=log.Log,Position=position,Ordinal=ordinal};
                        display.Deliver=e=>history.Apply(generation,e,append=>{
                            if(append.Closed)return;
                            if(append.Error!=null) {partial=true;Progress=DesktopText.Get("HomePartial");}
                            Accept(append.Lines,projection,rows,counts,pair,option,pairLink,since,until);
                        });
                        logs.Add((new(pair.Definition.Id,log.Log),display));
                    } : null);
                });
                if(!history.IsCurrent(generation)) return;
                if(stopped!=null) partial=true;
            } catch(Exception ex) { if(!history.IsCurrent(generation)) return; partial=true; ErrorMessage=ex.Message; }
        }
        await history.FinishReadAsync(generation,()=>FinishHistory(partial,counts,rows,Follow));
    }
    private void Accept(IReadOnlyList<RunLine> page, ActivityHistory<Runs.RunLineRowViewModel> projection, SortedSet<Runs.RunLineRowViewModel> rows,
        HomeChanges counts, PairInfo pair, Runs.PairOption option, AsyncRelayCommand pairLink, DateTime since, DateTime until) {
        foreach(var line in page) {
            counts.Add(line);
            var row=projection.Project(line,Show,(shown,run)=>new(shown,option,run),prior=>rows.Remove(prior));
            if(row == null || !ActivityFilter.InPeriod(line,row.Run,since,until) || PreviewCapacity==0) continue;
            row.OpenPairCommand=pairLink;rows.Add(row.WithPathActions(pair.Definition,External));
            if(rows.Count>PreviewCapacity) rows.Remove(rows.Max!);
        }
        ShowCounts(counts);
        if(!rows.SequenceEqual(Recent)) { Recent=rows.ToArray(); OnPropertyChanged(nameof(Recent)); } // A new list rebuilds every row: publish only a changed set.
    }
    private void FinishHistory(bool partial, HomeChanges counts, SortedSet<Runs.RunLineRowViewModel> rows, Action follow)
    {
        if(!partial){ShowCounts(counts);Recent=rows.ToArray();OnPropertyChanged(nameof(Recent));}
        Progress=partial?DesktopText.Get("HomePartial"):string.Empty;
        if(!partial) resume=follow;
        follow();
    }
}
