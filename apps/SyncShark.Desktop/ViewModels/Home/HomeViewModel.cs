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
    private readonly Action<string?,string,string,string?>? openActivity;
    private readonly FreshnessGate history = new(new WpfUiDispatcher());
    private readonly IHostClient? reader;
    private StatusRead status = new(new(ApiResult.Unavailable), null, []);
    private bool starting;
    private int previewCapacity;
    private (string? Pair,string Show,string Period,int Capacity,DateTime Day) shown;
    public int PreviewCapacity { get => previewCapacity; set { if(SetProperty(ref previewCapacity,value)) Reload(); } }
    private string period=Runs.ActivityFilter.DefaultPeriod, show=Runs.ActivityFilter.DefaultShow, progress=string.Empty;
    private readonly long[] totals = new long[4];
    /// <summary>The selected pair's first page of notices, each row with its own actions; the Notices page holds the rest.</summary>
    public NoticesViewModel Notices { get; }
    public string Period { get => period; set { if (SetProperty(ref period,value)) Reload(); } }
    public string Show { get => show; set { if (SetProperty(ref show,value)) Reload(); } }
    public bool Reading => Progress==DesktopText.Get("HomeCounting");
    public string Progress { get => progress; private set { if(SetProperty(ref progress,value)) OnPropertyChanged(nameof(Reading)); } }
    public IReadOnlyList<long> Counts => totals;
    public IReadOnlyList<object> Recent { get; private set; } = [];
    public AsyncRelayCommand OpenCount { get; }
    public AsyncRelayCommand TogglePause { get; }
    public string PauseLabel => DesktopText.Format(Selected?.Definition.Rules.Paused == true ? "HomeResumePair" : "HomePausePair",Selected?.Definition.Name);
    private PairInfo? selected;
    private bool rebinding;
    private string output = string.Empty;
    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Action<string?> openPairs, Action<string?> openRuns, Action<string?> openNotices, Action<string?,string,string,string?>? openActivity=null, IHostClient? reader=null)
    {
        this.host = host; this.reader=reader ?? host as IHostClient; if(this.reader is LiveHost live) SampleActivity=live.Sample; openPair=openPairs; this.openActivity=openActivity;
        Notices=new NoticesViewModel(host,new WpfDialogService());
        OpenCount=Command<string>(kind=>openActivity?.Invoke(Selected?.Definition.Id,"FileChanges",Period,kind),()=>openActivity!=null);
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
    public string PairState => Card?.Headline ?? (State == TrayState.Waiting && Selected?.Phase == "DiskFull" ? DesktopText.Get("WaitingForDiskSpace") : TrayStateMapper.StateText(State));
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
    internal static DateTimeOffset? ResumeAt(object? duration) => duration switch {
        "HalfHour" => DateTimeOffset.Now.AddMinutes(30), "Tomorrow" => new DateTimeOffset(DateTime.Today.AddDays(1)), _ => null };
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is {} p) { Output = HostOutcomeText.ForPair(p.Definition.Name,await host.Call("pair.setPaused",new SetPaused(paused,p.Definition.Id,paused ? ResumeAt(duration) : null))); Refresh(); } }



    internal void StopHistory() { history.Advance(); if(reader is LiveHost live) live.Follow(live.Home,null); }

    internal void Reload()
    {
        ClearError();
        StopHistory(); var generation=history.Generation;
        if (Notices.Pair == Selected) Notices.Refresh(); else Notices.Pair=Selected;
        var scope=(Selected?.Definition.Id,Show,Period,PreviewCapacity,DateTime.Today);
        if(shown!=scope) { shown=scope; Array.Clear(totals); Recent=[]; OnPropertyChanged(nameof(Counts)); OnPropertyChanged(nameof(Recent)); }
        Progress=DesktopText.Get("HomeCounting");
        if (reader != null && Selected is {} pair) _=ReadHistory(reader,pair,generation);
        else Progress=string.Empty;
    }

    private async Task ReadHistory(IHostClient source,PairInfo pair,long generation)
    {
        var rows=new SortedSet<Runs.RunLineRowViewModel>(Comparer<Runs.RunLineRowViewModel>.Create((a,b)=>Runs.RunsViewModel.Order(a.Line,b.Line))); var counts=new long[4]; bool partial=false;
        var until=DateTime.Today.AddDays(1);
        var since=until.AddDays(-Runs.ActivityFilter.Days(Period));
        var pairLink=Command(()=>openPair(pair.Definition.Id));
        void Accept(IReadOnlyList<RunLine> page, Runs.ActivityHistory projection) {
            foreach(var line in page) {
                if(line.At is not {} at) continue;
                bool inPeriod=at.LocalDateTime >= since && at.LocalDateTime < until;
                var item=line.Event; int kind=RunHistory.Category(item); if(inPeriod && kind>=0) counts[kind]++;
                var row=projection.Project(line,Show,prior=>rows.Remove(prior));
                if(row == null || !(row.Run?.InWindow(at,since,until,row.Run.Outcome==RunHistory.Running) ?? inPeriod) || PreviewCapacity==0) continue;
                row.OpenPairCommand=pairLink;rows.Add(row.WithPathActions(pair.Definition,External));
                if(rows.Count>PreviewCapacity) rows.Remove(rows.Max!);
            }
            counts.CopyTo(totals,0); OnPropertyChanged(nameof(Counts));
            // A new list rebuilds every row, so only publish when a row was added or removed.
            if(!rows.SequenceEqual(Recent)) { Recent=rows.ToArray(); OnPropertyChanged(nameof(Recent)); }
        }
        try {
            string? after=null;
            do {
                var reply=await source.ListLogsAsync(new(pair.Definition.Id,after,since.ToUniversalTime()),history.Token);
                if (!history.IsCurrent(generation)) return;
                if (!reply.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(reply) is not {} logs) {partial=true; break;}
                foreach(var log in logs.Items) {
                    if(log.PreviousUtc.HasValue) continue;
                    var projection=new Runs.ActivityHistory(new(pair.Definition.Id,pair.Definition.Name,false),log.Log==pair.CurrentLog);
                    await history.ReadHistoryAsync(source,generation,new(pair.Definition.Id,log.Log,Since:since.ToUniversalTime(),Until:until.ToUniversalTime(),RunWindow:Show!="FileChanges"), (result,page)=> {
                        partial |= !result.IsOk();
                        if(page.Count!=0) Accept(page,projection);
                        if(log.Log==pair.CurrentLog && source is LiveHost live && result.IsOk() && HostOutcomeText.Data<LinePage>(result) is {Next:null} end) {
                            live.Home.Select(log.Log,end.Position,page.LastOrDefault()?.Sequence??0);
                            live.Follow(live.Home,e=>history.Apply(generation,e,append=>{
                                if(append.Error!=null) {partial=true;Progress=DesktopText.Get("HomePartial");}
                                Accept(append.Lines,projection);
                            }));
                        }
                    });
                    if(!history.IsCurrent(generation)) return;
                }
                after=logs.Next;
            } while(after!=null);
        } catch(Exception ex) { if(!history.IsCurrent(generation)) return; partial=true; ErrorMessage=ex.Message; }
        await history.FinishReadAsync(generation,()=>{
            if(!partial){counts.CopyTo(totals,0);Recent=rows.ToArray();OnPropertyChanged(nameof(Counts));OnPropertyChanged(nameof(Recent));}
            Progress=partial?DesktopText.Get("HomePartial"):string.Empty;
        });
    }
}
