using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using SyncShark.Cli.Shared;
using Op = SyncShark.Core.Contracts.Op;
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
    private readonly Action<string?,string,string,int?>? openActivity;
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
    public string Progress { get => progress; private set { if(SetProperty(ref progress,value)) OnPropertyChanged(nameof(Reading)); } }
    /// <summary>The period's completed changes by category, in category order, each the link to Activity filtered to that category.</summary>
    public IReadOnlyList<HomeCount> Counts { get; } = HomeChanges.Categories
        .Select(count => new HomeCount(count.Category,ClientText.Get(count.Label))).ToArray();
    private void ShowCounts(HomeChanges? counts) { foreach(var count in Counts) count.Count=counts?[count.Category] ?? 0; }
    public IReadOnlyList<object> Recent { get; private set; } = [];
    public AsyncRelayCommand OpenCount { get; }
    public AsyncRelayCommand TogglePause { get; }
    public string PauseLabel => DesktopText.Format(Selected?.Definition.Rules.Paused == true ? "HomeResumePair" : "HomePausePair",Selected?.Definition.Name);
    private PairInfo? selected;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Func<string?,Task> openPairs, Action<string?> openRuns, Action<string?> openNotices, Action<string?,string,string,int?>? openActivity=null, IHostClient? reader=null)
    {
        this.host = host; this.reader=reader ?? host as IHostClient; openPair=openPairs; this.openActivity=openActivity;
        Notices=new NoticesViewModel(host,new WpfDialogService(),hasPicker:false);
        OpenCount=Command<int>(category=>openActivity?.Invoke(Selected?.Definition.Id,ActivityFilter.FileChanges,Period,category),()=>openActivity!=null);
        TogglePause=Bind(duration=>PausePair(Selected?.Definition.Rules.Paused != true, duration), _=>Selected!=null);
        var pairs=host.Pairs; selected=pairs.FirstOrDefault(); PairOptions=Runs.PairOption.For([],pairs,SelectedPairId);
        countdown.Tick+=(_,_)=>UpdateActivity();
        Sync = Command(async () => { if(Selected is {} p) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); });
        RunsPage = Command(() => { if (this.openActivity != null) this.openActivity(Selected?.Definition.Id,Show,Period,null); else openRuns(Selected?.Definition.Id); }); NoticesPage = Command(() => openNotices(Selected?.Definition.Id));
    }
    /// <summary>The choices shown in the pair picker.</summary>
    public IReadOnlyList<Runs.PairOption> PairOptions { get; private set; }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected => selected;
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>selected?.Definition.Id;
        set {
            if(value==null || value==SelectedPairId || host.Pairs.FirstOrDefault(p=>p.Definition.Id==value) is not {} next) return;
            selected=next; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(SelectedPairId)); NotifySelectedFacts(); Reload();
        }
    }
    /// <summary>The selected pair's open-notice count in words.</summary>
    public string? NoticeCountText => Selected?.Notices switch {
        1 => DesktopText.Get("OneOpenNotice"), > 1 and var count => DesktopText.Format("OpenNoticeCount",count), _ => null };
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => Card?.Headline ?? PairStateMapper.StateText(State, Selected);
    public TrayState State => Card?.Mark ?? Coarse;
    private TrayState Coarse => TrayStateMapper.Map(status,starting,Selected is {} p ? [p] : []);
    public void ApplyStatus(StatusRead value,bool isStarting,bool refreshNotices=false) { status=value; starting=isStarting; Refresh(refreshNotices); }
    public string LastRepair => Selected is {} p ? RunLineText.LastRepair(p) : DesktopText.Get("NotAvailableYet");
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
        var pairs=host.Pairs;
        var next=pairs.FirstOrDefault(p=>p.Definition.Id==SelectedPairId) ?? pairs.FirstOrDefault();
        bool newId=SelectedPairId!=next?.Definition.Id;
        bool changed=newId || selected?.CurrentLog!=next?.CurrentLog, noticesChanged=selected?.Notices!=next?.Notices;
        selected=next; OnPropertyChanged(nameof(Selected));
        var options=Runs.PairOption.For(PairOptions,pairs,next?.Definition.Id); bool newOptions=!ReferenceEquals(options,PairOptions);
        if(newOptions) { PairOptions=options; OnPropertyChanged(nameof(PairOptions)); }
        if(newOptions || newId) OnPropertyChanged(nameof(SelectedPairId));
        NotifySelectedFacts();
        if (changed || shown.Day!=default && shown.Day!=DateTime.Today || Progress==DesktopText.Get("HomePartial")) Reload();
        else if (refreshNotices || noticesChanged) Notices.Refresh();
    }
    private void NotifySelectedFacts() { UpdateActivity(); OnPropertyChanged(nameof(NoticeCountText)); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(LastRepair)); OnPropertyChanged(nameof(PauseLabel)); TogglePause.RaiseCanExecuteChanged(); }
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is {} p) { Output = await SyncAllCoordinator.Pause(host,p,paused,duration); Refresh(); } }



    internal void StopHistory() { history.Advance(); if(reader is LiveHost live) live.Follow(live.Home,null); }

    internal void Reload()
    {
        ClearError();
        StopHistory(); var generation=history.Generation;
        if (Notices.Pair == Selected) Notices.Refresh(); else Notices.Pair=Selected;
        var scope=(Selected?.Definition.Id,Show,Period,PreviewCapacity,DateTime.Today);
        if(shown!=scope) { shown=scope; ShowCounts(null); Recent=[]; OnPropertyChanged(nameof(Recent)); }
        Progress=DesktopText.Get("HomeCounting");
        if (reader != null && Selected is {} pair) _=ReadHistory(reader,pair,generation);
        else Progress=string.Empty;
    }

    private async Task ReadHistory(IHostClient source,PairInfo pair,long generation)
    {
        var rows=new SortedSet<Runs.RunLineRowViewModel>(Comparer<Runs.RunLineRowViewModel>.Create((a,b)=>RunLine.Order(a.Line,b.Line))); bool partial=false;
        var (since,until)=ActivityFilter.Bounds(DateTime.Today,ActivityFilter.Days(Period));
        var counts=new HomeChanges(since,until);
        var pairLink=Command(()=>openPair(pair.Definition.Id)); var option=new Runs.PairOption(pair.Definition.Id,pair.Definition.Name,false);
        void Accept(IReadOnlyList<RunLine> page, ActivityHistory<Runs.RunLineRowViewModel> projection) {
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
        try {
            var stopped=await history.ReadLogsAsync(source,generation,pair.Definition.Id,since,log=>{
                var projection=new ActivityHistory<Runs.RunLineRowViewModel>(log.Current);
                return history.ReadHistoryAsync(source,generation,ActivityFilter.PeriodRead(pair.Definition.Id,log.Log,Show,since,until), (result,page)=> {
                    partial |= !result.IsOk();
                    if(page.Count!=0) Accept(page,projection);
                }, atEnd: log.Log==pair.CurrentLog && source is LiveHost live ? (position,ordinal)=> {
                    live.Home.Select(log.Log,position,ordinal);
                    live.Follow(live.Home,e=>history.Apply(generation,e,append=>{
                        if(append.Error!=null) {partial=true;Progress=DesktopText.Get("HomePartial");}
                        Accept(append.Lines,projection);
                    }));
                } : null);
            });
            if(!history.IsCurrent(generation)) return;
            if(stopped!=null) partial=true;
        } catch(Exception ex) { if(!history.IsCurrent(generation)) return; partial=true; ErrorMessage=ex.Message; }
        await history.FinishReadAsync(generation,()=>{
            if(!partial){ShowCounts(counts);Recent=rows.ToArray();OnPropertyChanged(nameof(Recent));}
            Progress=partial?DesktopText.Get("HomePartial"):string.Empty;
        });
    }
}
