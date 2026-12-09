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
    private readonly Action<string?> openPair;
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
    public IReadOnlyList<HomeCount> Counts { get; } = new[] { (RunHistory.Upload,"HomeUploads"), (RunHistory.Download,"HomeDownloads"), (RunHistory.Deletion,"HomeDeletions"), (RunHistory.Move,"HomeMoves") }
        .Select(count => new HomeCount(count.Item1,DesktopText.Get(count.Item2))).ToArray();
    private void ShowCounts(long[] counts) { foreach(var count in Counts) count.Count=counts[count.Category]; }
    public IReadOnlyList<object> Recent { get; private set; } = [];
    public AsyncRelayCommand OpenCount { get; }
    public AsyncRelayCommand TogglePause { get; }
    public string PauseLabel => DesktopText.Format(Selected?.Definition.Rules.Paused == true ? "HomeResumePair" : "HomePausePair",Selected?.Definition.Name);
    private PairInfo? selected;
    private bool rebinding;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Action<string?> openPairs, Action<string?> openRuns, Action<string?> openNotices, Action<string?,string,string,int?>? openActivity=null, IHostClient? reader=null)
    {
        this.host = host; this.reader=reader ?? host as IHostClient; if(this.reader is LiveHost live) SampleActivity=live.Sample; openPair=openPairs; this.openActivity=openActivity;
        Notices=new NoticesViewModel(host,new WpfDialogService());
        OpenCount=Command<int>(category=>openActivity?.Invoke(Selected?.Definition.Id,ActivityFilter.FileChanges,Period,category),()=>openActivity!=null);
        TogglePause=Bind(duration=>PausePair(Selected?.Definition.Rules.Paused != true, duration), _=>Selected!=null);
        Pairs = host.Pairs;
        selected = Pairs.FirstOrDefault();
        SyncAll = Command(async () => Output = await SyncAllCoordinator.RepairSyncingPairs(host));
        Sync = Command(async () => { if(Selected is {} p) Output=await SyncAllCoordinator.Repair(host,p.Definition.Id,p.Definition.Name); }); Pause = Command(()=>PausePair(true)); Resume=Command(()=>PausePair(false));
        RunsPage = Command(() => { if (this.openActivity != null) this.openActivity(Selected?.Definition.Id,Show,Period,null); else openRuns(Selected?.Definition.Id); }); NoticesPage = Command(() => openNotices(Selected?.Definition.Id));
    }
    /// <summary>The configured pairs available for display or command targeting.</summary>
    public IReadOnlyCollection<PairInfo> Pairs { get; private set; }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected { get => selected; set { if(rebinding) return; var prior=selected?.Definition.Id; if(SetProperty(ref selected,value)) { NotifySelectedFacts(); if(prior!=value?.Definition.Id) Reload(); } } }
    /// <summary>The selected pair's open-notice count in words.</summary>
    public string? NoticeCountText => Selected?.Notices switch {
        1 => DesktopText.Get("OneOpenNotice"), > 1 and var count => DesktopText.Format("OpenNoticeCount",count), _ => null };
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => Card?.Headline ?? PairStateMapper.StateText(State, Selected);
    public TrayState State => Card?.Mark ?? Coarse;
    private TrayState Coarse => TrayStateMapper.Map(status,starting,Selected is {} p ? [p] : []);
    public void ApplyStatus(StatusRead value,bool isStarting,bool refreshNotices=false) { status=value; starting=isStarting; Refresh(refreshNotices); }
    public string LastRepair => Selected?.LastEndedFull is {EndTime: {} at} span ? DesktopText.Format("HomeLastFullRepair",Selected.Definition.Name,at.ToLocalTime().ToString("g"),DesktopText.Get(span.Successful switch {true=>"RunOutcomeCompleted",false=>"RunOutcomeFailed",_=>"NotAvailableYet"})) : DesktopText.Get(Selected?.HistoryReadable==true?"NoRepairYet":"NotAvailableYet");
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a terminal Repair for the selected pair.</summary>
    public AsyncRelayCommand Sync { get; }
    public AsyncRelayCommand SyncAll { get; }
    /// <summary>Requests a pause for the selected pair.</summary>
    public AsyncRelayCommand Pause { get; }
    /// <summary>Requests resumption for the selected pair.</summary>
    public AsyncRelayCommand Resume { get; }
    /// <summary>Opens the Runs page for the selected pair.</summary>
    public AsyncRelayCommand RunsPage { get; }
    /// <summary>Opens the selected pair's notices.</summary>
    public AsyncRelayCommand NoticesPage { get; }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool refreshNotices=false) {
        Pairs = host.Pairs;
        var next = Pairs.FirstOrDefault(p=>p.Definition.Id==selected?.Definition.Id) ?? Pairs.FirstOrDefault();
        bool changed = selected?.Definition.Id != next?.Definition.Id || selected?.CurrentLog != next?.CurrentLog, noticesChanged = selected?.Notices != next?.Notices;
        rebinding=true;
        try {
            selected=null; OnPropertyChanged(nameof(Selected));
            OnPropertyChanged(nameof(Pairs));
            selected=next; OnPropertyChanged(nameof(Selected));
        } finally { rebinding=false; }
        NotifySelectedFacts();
        if (changed || shown.Day!=default && shown.Day!=DateTime.Today || Progress==DesktopText.Get("HomePartial")) Reload();
        else if (refreshNotices || noticesChanged) Notices.Refresh();
    }
    private void NotifySelectedFacts() { UpdateActivity(); OnPropertyChanged(nameof(NoticeCountText)); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(LastRepair)); OnPropertyChanged(nameof(PauseLabel)); TogglePause.RaiseCanExecuteChanged(); }
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is {} p) { Output = HostOutcomeText.ForPair(p.Definition.Name,await host.Call(HostMethods.PairSetPaused,new SetPaused(paused,p.Definition.Id,paused ? PauseChoice.ResumeAt(duration) : null))); Refresh(); } }



    internal void StopHistory() { history.Advance(); if(reader is LiveHost live) live.Follow(live.Home,null); }

    internal void Reload()
    {
        ClearError();
        StopHistory(); var generation=history.Generation;
        if (Notices.Pair == Selected) Notices.Refresh(); else Notices.Pair=Selected;
        var scope=(Selected?.Definition.Id,Show,Period,PreviewCapacity,DateTime.Today);
        if(shown!=scope) { shown=scope; ShowCounts(new long[Counts.Count]); Recent=[]; OnPropertyChanged(nameof(Recent)); }
        Progress=DesktopText.Get("HomeCounting");
        if (reader != null && Selected is {} pair) _=ReadHistory(reader,pair,generation);
        else Progress=string.Empty;
    }

    private async Task ReadHistory(IHostClient source,PairInfo pair,long generation)
    {
        var rows=new SortedSet<Runs.RunLineRowViewModel>(Comparer<Runs.RunLineRowViewModel>.Create((a,b)=>RunLine.Order(a.Line,b.Line))); var counts=new long[Counts.Count]; bool partial=false;
        var until=DateTime.Today.AddDays(1);
        var since=until.AddDays(-ActivityFilter.Days(Period));
        var pairLink=Command(()=>openPair(pair.Definition.Id)); var option=new Runs.PairOption(pair.Definition.Id,pair.Definition.Name,false);
        void Accept(IReadOnlyList<RunLine> page, ActivityHistory<Runs.RunLineRowViewModel> projection) {
            foreach(var line in page) {
                int kind=RunHistory.Category(line.Event); if(kind>=0 && kind<counts.Length && ActivityFilter.InPeriod(line,null,since,until)) counts[kind]++;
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
