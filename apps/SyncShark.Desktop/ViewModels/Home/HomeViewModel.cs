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
    /// <summary>The live host that follows Home's logs; by default the reader when it is one.</summary>
    internal LiveHost? Live { get; init; }
    private StatusRead status = new(new(ApiResult.Unavailable), null, []);
    private bool starting;
    internal Func<string> Account {get;init;}=()=>string.Empty;
    private CancellationTokenSource? sampling;
    private HistoryRow[] display=[];
    private bool moreWork;
    private Runs.RunLineRowViewModel[] recorded=[];
    private int previewCapacity;
    private (string? Pair,string Show,string Period,DateTime Day) shown;
    // Rows already read still cover a smaller list; only a list the old capacity may have cut short needs a read, and a running read has kept only the old capacity.
    public int PreviewCapacity { get => previewCapacity; set { var old=previewCapacity; if(SetProperty(ref previewCapacity,value) && (Reading ? value>old : value>recorded.Length && recorded.Length>=old)) Reload(); } }
    private string period=ActivityFilter.DefaultPeriod, show=ActivityFilter.DefaultShow, progress=string.Empty;
    /// <summary>The selected pair's first page of notices, each row with its own actions; the Notices page holds the rest.</summary>
    public NoticesViewModel Notices { get; }
    public string Period { get => period; set { if (SetProperty(ref period,value)) Reload(); } }
    public string Show { get => show; set { if (SetProperty(ref show,value)) Reload(); } }
    public bool Reading => Progress==DesktopText.Get("HomeCounting");
    private bool hasCounts;
    /// <summary>Show the Changes loader only until this scope has counts.</summary>
    public bool LoadingCounts => Reading && !hasCounts;
    // Decided when a read starts: it streams into empty counts, or holds the shown ones until it completes.
    private bool streamCounts;
    /// <summary>Show the header loader while a read replaces counts shown before it started.</summary>
    public bool RefreshingCounts => Reading && !streamCounts;
    /// <summary>The partial-result message while counts are incomplete; null while counting or complete.</summary>
    public string? PartialStatus => Reading || Progress.Length==0 ? null : Progress;
    public string Progress { get => progress; private set { if(SetProperty(ref progress,value)) { OnPropertyChanged(nameof(Reading)); OnPropertyChanged(nameof(LoadingCounts)); OnPropertyChanged(nameof(RefreshingCounts)); OnPropertyChanged(nameof(PartialStatus)); } } }
    /// <summary>The period's completed changes by category, in category order, each the link to Activity filtered to that category.</summary>
    public IReadOnlyList<HomeCount> Counts { get; } = HomeChanges.Categories
        .Select(count => new HomeCount(count.Category,ClientText.Get(count.Label))).ToArray();
    private void ShowCounts(HomeChanges? counts) {
        foreach(var count in Counts) count.Count=counts?[count.Category] ?? 0;
        SetProperty(ref hasCounts, counts != null, nameof(LoadingCounts));
    }
    /// <summary>Completed items in the current Activity preview, in display order.</summary>
    public IEnumerable<Runs.RunLineRowViewModel> Completed => Recent.OfType<Runs.RunLineRowViewModel>()
        .Where(r=>r.IsCompletedEffect && r.Line.Event.Path.Length!=0);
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
        this.host = host; this.reader=reader ?? host as IHostClient; Live=this.reader as LiveHost; openPair=openPairs;
        Notices=new NoticesViewModel(host,new WpfDialogService(),hasPicker:false) { PreviewPairs=()=>shownHome ? displayed : null };
        OpenCount=Command<int>(category=>openActivity?.Invoke(SelectedPairId,ActivityFilter.FileChanges,Period,category),()=>openActivity!=null);
        TogglePause=Bind(duration=>PausePair(Selected?.Definition.Rules.Paused != true, duration), _=>Selected!=null);
        var pairs=host.Pairs; var first=pairs.FirstOrDefault(); selectedId=first?.Definition.Id; displayed=first==null ? [] : [first]; PairOptions=Runs.PairOption.For([],pairs,SelectedPairId,true);
        countdown.Tick+=(_,_)=>UpdateActivity();
        Sync = SyncAllCoordinator.PairAction(host,target=>target as PairInfo ?? Selected,text=>Output=text,canStart:()=>!Sync!.IsExecuting);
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
    public void ApplyStatus(StatusRead value,bool isStarting,bool refreshNotices=false) { if(status.Host?.Instance!=value.Host?.Instance) sampling?.Cancel(); status=value; starting=isStarting; Refresh(refreshNotices); }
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
        bool membershipChanged=!displayed.Select(p=>(p.Definition.Id,p.Definition.ConnectionId)).SequenceEqual(rows.Select(p=>(p.Definition.Id,p.Definition.ConnectionId)));
        bool changed=newId || membershipChanged || displayed.Zip(rows).Any(x=>x.First.Definition.Name!=x.Second.Definition.Name ||
            x.Second.CurrentLog!=null && x.Second.CurrentLog!=x.First.CurrentLog);
        bool noticesChanged=!displayed.Select(p=>(p.Definition.Name,p.Notices)).SequenceEqual(rows.Select(p=>(p.Definition.Name,p.Notices)));
        displayed=rows; selectedId=next; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(SinglePair));
        var options=Runs.PairOption.For(PairOptions,pairs,next,true); bool newOptions=!ReferenceEquals(options,PairOptions);
        if(newOptions) { PairOptions=options; OnPropertyChanged(nameof(PairOptions)); }
        if(newOptions || newId) OnPropertyChanged(nameof(SelectedPairId));
        NotifySelectedFacts();
        if(membershipChanged) shown=default;
        // A status fire reads again only a catch-up that never completed; the same status read re-follows a completed one from its cursor.
        if (changed || shown.Day!=default && shown.Day!=DateTime.Today || Progress==DesktopText.Get("HomePartial") && resume==null) Reload();
        else { if (shownHome && (refreshNotices || noticesChanged || Notices.ReadError!=null)) Notices.Refresh(); FollowFiles(); }
    }
    private void NotifySelectedFacts() { UpdateActivity(); OnPropertyChanged(nameof(NoticeCountText)); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(LastRepair)); OnPropertyChanged(nameof(PauseLabel)); TogglePause.RaiseCanExecuteChanged(); Sync.RaiseCanExecuteChanged(); NoticesPage.RaiseCanExecuteChanged(); }
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is {} p) { Output = await SyncAllCoordinator.Pause(host,p,paused,duration); Refresh(); } }

    private Action? resume;
    private void PauseHistory() { sampling?.Cancel(); history.Advance(); Notices.StopPreview(); Live?.FollowHome([]); }
    internal void StopHistory() { PauseHistory(); resume=null; }

    internal void Reload()
    {
        ClearError();
        StopHistory(); var generation=history.Generation;
        if(!shownHome) return;
        Notices.Refresh();
        var scope=(Pair: SelectedPairId,Show,Period,Day: DateTime.Today);
        if ((shown.Pair,shown.Period,shown.Day)!=(scope.Pair,scope.Period,scope.Day)) ShowCounts(null);
        if(shown!=scope) { shown=scope; recorded=[]; display=[]; moreWork=false; Recent=[]; OnPropertyChanged(nameof(Recent)); OnPropertyChanged(nameof(Completed)); }
        SetProperty(ref streamCounts,!hasCounts,nameof(RefreshingCounts)); Progress=DesktopText.Get("HomeCounting");
        FollowFiles();
        if (reader != null && displayed.Count!=0) _=ReadHistory(reader,displayed,generation);
        else Progress=string.Empty;
    }

    // The snapshot and its resumed tail share one projection, generation and cursor per log so a resumed page cannot double-count rows.
    private async Task ReadHistory(IHostClient source,IReadOnlyList<PairInfo> pairs,long generation)
    {
        var rows=new List<Runs.RunLineRowViewModel>(); bool partial=false;
        var (since,until)=ActivityFilter.Bounds(DateTime.Today,ActivityFilter.Days(Period));
        var counts=new HomeChanges(since,until);
        // A read streams into a panel that was empty when it started; a shown panel changes only to a complete read or by its tail's own lines.
        bool streamRows=recorded is []; int gaps=0;
        List<(RunLines Target,LogReader Reader)> logs=[];
        void Follow() {
            if(status.Host is not {} peer || !peer.Methods.Contains(HostMethods.HostWatch)) return;
            generation=history.Generation;
            if(Live is {} live) live.FollowHome(logs);
            else foreach(var (target,display) in logs) _=LogReader.WatchLog(host,source,peer.Generation,target,[display],history.Token,followActivity:peer.SupportsActivityWatch ? false : null);
        }
        foreach(var pair in pairs) {
            if(!history.IsCurrent(generation)) return;
            var pairLink=Command(()=>openPair(pair.Definition.Id)); var option=new Runs.PairOption(pair.Definition.Id,pair.Definition.Name,false);
            try {
                var stopped=await history.ReadLogsAsync(source,generation,pair.Definition.Id,since,log=>{
                    var projection=new ActivityHistory<Runs.RunLineRowViewModel>(log.Current);
                    return history.ReadHistoryAsync(source,generation,ActivityFilter.PeriodRead(pair.Definition.Id,log.Log,Show,since,until), (result,page)=> {
                        partial |= !result.IsOk();
                        if(page.Count!=0) { Accept(page,projection,rows,counts,pair,option,pairLink,since,until); Publish(false,streamRows,counts,rows); }
                    }, atEnd: log.Log==pair.CurrentLog ? (position,ordinal)=> {
                        var display=new LogReader {Log=log.Log,Position=position,Ordinal=ordinal}; bool gap=false;
                        display.Deliver=e=>history.Apply(generation,e,append=>{
                            if(append.Closed)return;
                            // The status read re-follows a faulted tail from its cursor; the log's next delivered page ends its gap.
                            if(gap!=(append.Error!=null)) { gap=!gap; gaps+=gap ? 1 : -1; Progress=partial || gaps!=0 ? DesktopText.Get("HomePartial") : string.Empty; }
                            AcceptTail(partial,counts,rows,()=>Accept(append.Lines,projection,rows,counts,pair,option,pairLink,since,until));
                        });
                        logs.Add((new(pair.Definition.Id,log.Log),display));
                    } : null);
                });
                if(!history.IsCurrent(generation)) return;
                if(stopped!=null) partial=true;
            } catch(Exception ex) { if(!history.IsCurrent(generation)) return; partial=true; ErrorMessage=ex.Message; }
        }
        await history.FinishReadAsync(generation,()=>FinishHistory(partial,streamRows,counts,rows,Follow));
    }
    private void Publish(bool complete,bool streamRows,HomeChanges counts,List<Runs.RunLineRowViewModel> rows) {
        if(complete || streamCounts) ShowCounts(counts);
        // A new list rebuilds every row: publish only a changed set, cut to the current capacity even when it shrank during a read.
        while(rows.Count>PreviewCapacity) rows.RemoveAt(rows.Count-1);
        if(complete || streamRows) ShowRows(rows);
    }
    private void FinishHistory(bool partial,bool streamRows,HomeChanges counts,List<Runs.RunLineRowViewModel> rows,Action follow) {
        Publish(!partial,streamRows,counts,rows);
        Progress=partial ? DesktopText.Get("HomePartial") : string.Empty;
        if(!partial) resume=follow; // Only a complete catch-up is resumed; the status listener reads a partial one again.
        // The tail adds its lines to what is shown, so a partial catch-up keeps following without showing a lower prefix.
        if(partial) { rows.Clear(); rows.AddRange(recorded); }
        follow();
    }
    // A partial catch-up's shown counts include lines its own tally lacks; a tail page adds to the shown counts, keeping that difference.
    private void AcceptTail(bool partial,HomeChanges counts,List<Runs.RunLineRowViewModel> rows,Action accept) {
        Span<long> held=stackalloc long[Counts.Count];
        if(partial) for(int i=0;i<held.Length;i++) held[i]=Counts[i].Count-counts[Counts[i].Category];
        accept();
        for(int i=0;i<held.Length;i++) Counts[i].Count=counts[Counts[i].Category]+held[i];
        ShowRows(rows);
    }
    private void Accept(IReadOnlyList<RunLine> page, ActivityHistory<Runs.RunLineRowViewModel> projection, List<Runs.RunLineRowViewModel> rows,
        HomeChanges counts, PairInfo pair, Runs.PairOption option, AsyncRelayCommand pairLink, DateTime since, DateTime until) {
        Func<RunLine,RunHistory?,Runs.RunLineRowViewModel> create=(shown,run)=>new(shown,option,run);
        Func<Runs.RunLineRowViewModel,bool> ready=row=>{row.OpenPairCommand=pairLink;row.WithPathActions(pair.Definition,External);return true;};
        foreach(var line in page) {
            counts.Add(line);
            projection.Accept(line,Show,since,until,rows,PreviewCapacity,r=>r.Line,create,ready);
        }
    }
    private void FollowFiles() {
        var (since,until)=ActivityFilter.Bounds(DateTime.Today,ActivityFilter.Days(Period));
        var selection=new ActivityRequest(ActivityRead.Open,new(since,until,Show,"",[],[]),Account() is {Length:>0} account?account:null,selectedId is {Length:>0}?selectedId:null);
        _=ActivityReader.FollowProgress(ref sampling,history.Token,()=> (shownHome && !starting && HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status))?selection:null,displayed,PreviewCapacity,0,PreviewCapacity,display,null,moreWork),
            host.Call,(work,_,more)=>{if(ErrorMessage==ClientText.Get(ClientKey.ActivityUnreadable)) ClearError(); ShowRows(recorded,work,more);},()=>ErrorMessage=ClientText.Get(ClientKey.ActivityUnreadable));
    }
    private void ShowRows(IEnumerable<Runs.RunLineRowViewModel> rows,HistoryRow[]? work=null,bool more=false) {
        if(work!=null) moreWork=more;
        recorded=rows as Runs.RunLineRowViewModel[] ?? rows.ToArray();
        display=ActivityReader.Display(work??display,recorded.Select(r=>new HistoryRow(r.Line,r.Run,r.PairName)),(work??display).FirstOrDefault()?.Line.IsWorking==true?PreviewCapacity:Math.Max(recorded.Length,PreviewCapacity),moreWork);
        var kept=Recent.Cast<Runs.RunLineRowViewModel>().Where(r=>r.Line.IsWorking).Concat(recorded).ToDictionary(r=>r.Line.DisplayKey);
        var next=display.Select(r=>{if(!kept.TryGetValue(r.Line.DisplayKey,out var vm) || vm.PairName!=r.PairName) return new Runs.RunLineRowViewModel(r.Line,new(r.Line.Pair!,r.PairName,false));
            vm.UpdateProgress(r.Line);return vm;}).ToArray();
        if(!next.SequenceEqual(Recent)) { Recent=next; OnPropertyChanged(nameof(Recent)); OnPropertyChanged(nameof(Completed)); }
    }
}
