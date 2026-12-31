using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Home;

/// <summary>Presents the picked pairs' status and links Home actions to their target pages; <see cref="HomeHistory"/> owns the counts and rows.</summary>
public sealed class HomeViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly IDialogService dialogs;
    private readonly HomeHistory history;
    private readonly DeviceChoice? devices;
    private StatusRead status = new(new(ApiResult.Unavailable), null, []);
    private bool starting, shownHome;
    private IReadOnlyList<PairInfo> displayed = [];
    private string? selectedId;
    private string period=ActivityFilter.DefaultPeriod, show=ActivityFilter.DefaultShow, output=string.Empty;

    /// <summary>Binds Home actions and navigation to the supplied host and page callbacks.</summary>
    public HomeViewModel(IStructuredHost host, Func<string?,Task> openPairs, Action<string?> openRuns, Action<string?> openNotices, IDialogService dialogs, IUiDispatcher dispatcher, IExternalActions external, Action<string?,string,string,int?>? openActivity=null, IHostClient? reader=null, global::SyncShark.Core.Contracts.EngineSettings? settings=null, DeviceChoice? devices=null)
    {
        this.host = host; this.dialogs=dialogs; this.devices=devices;
        history=new(host,reader ?? host as IHostClient,dispatcher,
            ()=>new(SelectedPairId,displayed,Show,Period,Account(),status.Host,shownHome && !starting && Usable),
            pair=>{ var open=Away ? null : Command(()=>openPairs(pair.Definition.Id)); var here=Away ? null : pair.Definition; return row=>{row.OpenPairCommand=open;row.WithPathActions(here,external);}; },
            error=>ErrorMessage=error,devices);
        history.PropertyChanged+=(_,e)=>{
            OnPropertyChanged(e.PropertyName); OnPropertyChanged(nameof(EmptyText));
        };
        history.NeedsReload+=Reload;
        history.WorkRead+=UpdateActivity;
        RetryHistory = Command(() => {
            global::SyncShark.Cli.Shared.LogFiles.Result(global::SyncShark.Cli.Shared.LogFiles.Navigate, global::SyncShark.Cli.Shared.LogFiles.Requested, ClientKey.Retry.ToString());
            Reload();
        });
        if(devices!=null) devices.PropertyChanged+=(_,e)=>{
            if(e.PropertyName==nameof(devices.WaitReason) && !CountdownEnabled) UpdateActivity(); // The one clock also counts the picked device's wait, on every page.
            if (e.PropertyName is not (nameof(devices.Loading) or nameof(devices.Message))) return;
            foreach(var name in new[]{nameof(PairState),nameof(EmptyText),nameof(FirstRead),nameof(RefreshingCounts),nameof(PartialStatus)}) OnPropertyChanged(name);
        };
        Notices=new NoticesViewModel(host,dialogs,external,hasPicker:false,settings:settings) { Devices=devices, PreviewPairs=()=>shownHome ? displayed : null };
        OpenCount=Command<int>(category=>openActivity?.Invoke(SelectedPairId,ActivityFilter.FileChanges,Period,category),()=>openActivity!=null);
        TogglePause=Bind(duration=>PausePair(Selected?.Definition.Rules.Paused != true, duration), _=>CanPause);
        var pairs=host.Pairs; selectedId=StartingPair(pairs); displayed=InPicker(pairs,selectedId); PairOptions=PairOption.For([],pairs,SelectedPairId,true);
        countdown.Tick+=(_,_)=>UpdateActivity();
        RunsPage = Command(() => { if (openActivity != null) openActivity(SelectedPairId,Show,Period,null); else openRuns(SelectedPairId); });
        NoticesPage = Command(() => openNotices(SelectedPairId));
    }

    internal Func<string> Account {get;init;}=()=>string.Empty;
    internal LogWatch? Logs { init => history.Logs=value; }
    internal TimeProvider Clock { init => history.Clock=value; }
    private bool Usable => HostConnectionStateMapper.IsUsable(HostConnectionStateMapper.Map(status));

    private bool Away => devices?.Away==true;
    /// <summary>The window's choice of device.</summary>
    public DeviceChoice? Devices => devices;
    /// <summary>Whether nothing of another device is here to show while it is still being read.</summary>
    public bool FirstRead => devices?.Loading==true && displayed.Count==0;
    /// <summary>The first shown day.</summary>
    internal DateTime Since => history.Since;
    /// <summary>What an empty list of activity says; of another device it claims no match only once everything of the period was read.</summary>
    public string EmptyText => !Away ? ClientText.Get(ClientKey.ActivityNoMatch)
        : devices!.LastReport!=null && (devices.Message!=null || history.ReadState!=HomeReadState.Settled) ? string.Empty : devices.EmptyText(ClientKey.DeviceNoMatch);

    public int PreviewCapacity { get => history.PreviewCapacity; set => history.PreviewCapacity=value; }
    /// <summary>The selected pair's first page of notices, each row with its own actions; the Notices page holds the rest.</summary>
    public NoticesViewModel Notices { get; }
    public string Period { get => period; set { if (SetProperty(ref period,value)) Reload(); } }
    public string Show { get => show; set { if (SetProperty(ref show,value)) Reload(); } }
    public bool Reading => history.Reading;
    /// <summary>Reads this page again without asking the other device to send anything.</summary>
    public AsyncRelayCommand RetryHistory { get; }
    /// <summary>Show the Changes loader only until this scope has counts.</summary>
    public bool LoadingCounts => history.LoadingCounts;
    /// <summary>Show the header loader while a read replaces counts shown before it started, and while more of another device is read behind them.</summary>
    public bool RefreshingCounts => history.RefreshingCounts || devices?.Loading==true && displayed.Count!=0 && !LoadingCounts;
    /// <summary>The partial-result message while counts are incomplete; null while counting or complete.</summary>
    public string? PartialStatus => history.ReadState==HomeReadState.Partial && devices?.Loading!=true && (!Away || !HasError && devices?.Message==null) ? ClientText.Get(ClientKey.HomePartial) : null;
    public string Progress => Reading ? ClientText.Get(ClientKey.HomeCounting) : PartialStatus ?? string.Empty;
    /// <summary>The period's completed changes by category, in category order, each the link to Activity filtered to that category.</summary>
    public IReadOnlyList<HomeCount> Counts => history.Counts;
    public IReadOnlyList<object> Recent => history.Recent;
    public AsyncRelayCommand OpenCount { get; }
    public AsyncRelayCommand TogglePause { get; }
    /// <summary>Opens the Runs page for the selected pair.</summary>
    public AsyncRelayCommand RunsPage { get; }
    /// <summary>Opens Notices with the same pair filter as Home.</summary>
    public AsyncRelayCommand NoticesPage { get; }
    public string PauseLabel => ClientText.Format(Selected?.Definition.Rules.Paused == true ? ClientKey.HomeResumePair : ClientKey.HomePausePair,Selected?.Definition.Name);
    /// <summary>The returned command text displayed on this page; a failure that comes while another device is shown is told after the return.</summary>
    public string Output { get => Away ? string.Empty : output; private set => SetProperty(ref output, value); }

    /// <summary>The choices shown in the pair picker.</summary>
    public IReadOnlyList<PairOption> PairOptions { get; private set; }
    /// <summary>The currently selected target for the page's commands.</summary>
    public PairInfo? Selected => selectedId is { Length:>0 } ? displayed.FirstOrDefault() : null;
    /// <summary>Pair-only commands have a real target.</summary>
    public bool SinglePair => Selected != null;
    /// <summary>Whether the selected pair is one of this device.</summary>
    public bool CanPause => SinglePair && !Away;
    /// <summary>Setting a null, unknown or unchanged pair ID leaves the selection unchanged.</summary>
    public string? SelectedPairId {
        get=>selectedId;
        set {
            if(value==null || value==selectedId || !PairOptions.Any(o=>o.PairId==value)) return;
            selectedId=value; RefreshSelection(host.Pairs,true);
        }
    }
    // Home starts on All pairs when there is a choice; a selected pair that is gone starts it again.
    private static string? StartingPair(IReadOnlyCollection<PairInfo> pairs) => pairs.Count>1 ? PairOption.All.PairId : pairs.FirstOrDefault()?.Definition.Id;
    private static PairInfo[] InPicker(IEnumerable<PairInfo> pairs,string? id) => pairs.Where(p=>id==PairOption.All.PairId || p.Definition.Id==id).ToArray();
    /// <summary>The displayed pairs' open-notice count in words, the unknown mark while one pair's count is unknown, or null when there are none.</summary>
    public string? NoticeCountText => displayed.Count==0 ? null
        : PairStateMapper.NoticeCount(displayed) is {} count ? ClientText.OpenNotices(count) : ClientText.Get(ClientKey.UnknownCount);
    /// <summary>Reports the selected pair's known configuration and notice state, not an inferred transfer outcome.</summary>
    public string PairState => Card?.Headline ?? (Away && displayed.Count==0 ? devices!.EmptyText(ClientKey.EmptyPairs) : StateText(displayed, Selected));
    private string StateText(IReadOnlyList<PairInfo> pairs, PairInfo? pair) {
        var state=TrayStateMapper.Map(status,starting,pairs);
        if(state==TrayState.Paused && pair!=null) return PausedText(pair);
        var word=Away ? OtherDevices.StateText(state, pair) : PairStateMapper.StateText(state, pair);
        return pair?.Definition.Rules is {Paused:true,ResumeAt:not null} && word==ClientText.Get(ClientKey.Notices) ? ClientText.Format(ClientKey.HomeJoined,word,PausedText(pair)) : word;
    }
    // The state word, with the end of a timed pause; the date only when it ends on another day.
    private static string PausedText(PairInfo pair) {
        var word=ClientText.Get(ClientKey.PausedState);
        if(pair.Definition.Rules.ResumeAt?.LocalDateTime is not {} end) return word;
        var time=end.ToShortTimeString();
        return ClientText.Format(ClientKey.PauseEnds,word,end.Date==DateTime.Today ? time : ClientText.Format(ClientKey.RowNameFormat,end.ToShortDateString(),time));
    }
    // The row of a pair that is paused, held or failed, in this order; null for a pair at rest.
    private static (int Rank,HomeActivityCard Card)? Halted(PairInfo pair,string word) {
        var paused=pair.Definition.Rules.Paused;
        if(!PairStateMapper.ShowsActivity(pair) && (!paused || PairStateMapper.Map([pair with {Notices=0}])==TrayState.NeedsAttention))
            return (2,new(word,Contents:pair.ProblemText,Reason:pair.ProblemText));
        if(paused) return (0,new(PausedText(pair)));
        return !pair.Running && pair.HoldReason is {} hold ? (1,new(hold)) : null;
    }
    public TrayState State => TrayStateMapper.Map(status,starting,displayed);

    public void ApplyStatus(StatusRead value,bool isStarting,bool refreshNotices=false) {
        if(status.Host?.Instance!=value.Host?.Instance) history.ResetSampling();
        status=value;
        starting=isStarting;
        Refresh(refreshNotices);
    }
    /// <summary>Refreshes the page's displayed values after a command or selection change.</summary>
    public void Refresh(bool refreshNotices=false) {
        RefreshSelection(host.Pairs,false,refreshNotices);
    }
    /// <summary>Empties the page for another device's pairs.</summary>
    internal void Clear(bool leaves) {
        ClearError(); if(leaves) Output=string.Empty; OnPropertyChanged(nameof(Output)); selectedId=null;
        ShowActivity(false); history.Forget(); Notices.Clear(leaves);
    }
    private void RefreshSelection(IReadOnlyCollection<PairInfo> pairs,bool picked,bool refreshNotices=false) {
        var next=selectedId==PairOption.All.PairId && pairs.Count!=0 || pairs.Any(p=>p.Definition.Id==selectedId) ? selectedId : StartingPair(pairs);
        bool newId=picked || next!=selectedId;
        var rows=InPicker(pairs,next);
        bool membershipChanged=!displayed.Select(p=>(p.Definition.Id,p.Definition.ConnectionId)).SequenceEqual(rows.Select(p=>(p.Definition.Id,p.Definition.ConnectionId)));
        bool changed=newId || membershipChanged || displayed.Zip(rows).Any(x=>x.First.Definition.Name!=x.Second.Definition.Name ||
            x.Second.CurrentLog!=null && x.Second.CurrentLog!=x.First.CurrentLog);
        bool noticesChanged=!displayed.Select(p=>(p.Definition.Name,p.Notices)).SequenceEqual(rows.Select(p=>(p.Definition.Name,p.Notices)));
        displayed=rows; selectedId=next; OnPropertyChanged(nameof(Selected)); OnPropertyChanged(nameof(SinglePair)); OnPropertyChanged(nameof(CanPause)); OnPropertyChanged(nameof(EmptyText)); OnPropertyChanged(nameof(FirstRead)); OnPropertyChanged(nameof(RefreshingCounts));
        var options=PairOption.For(PairOptions,pairs,next,true); bool newOptions=!ReferenceEquals(options,PairOptions);
        if(newOptions) { PairOptions=options; OnPropertyChanged(nameof(PairOptions)); }
        if(newOptions || newId) OnPropertyChanged(nameof(SelectedPairId));
        UpdateActivity(); OnPropertyChanged(nameof(NoticeCountText)); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State)); OnPropertyChanged(nameof(PauseLabel)); TogglePause.RaiseCanExecuteChanged(); Notices.RaiseActions();
        if(membershipChanged) history.Forget();
        // A status fire reads a partial catch-up again; the same status read re-follows a whole one from its cursor.
        if (changed || history.Outdated) Reload();
        else {
            if (shownHome && (refreshNotices || noticesChanged || Notices.ReadError!=null)) Notices.Refresh();
            history.FollowFiles();
        }
    }
    private async Task PausePair(bool paused, object? duration=null) { if (Selected is not {} p) return; var failure = await PairActions.Pause(host,p,paused,dialogs,duration,failuresOnly:true); Output = Away || failure.Length!=0 ? failure : HostOutcomeText.ForPair(p.Definition.Name,ApiResult.Success); Refresh(); }

    internal void StopHistory() { history.Stop(); Notices.StopPreview(); }
    internal void Reload()
    {
        if (!Away) ClearError();
        StopHistory();
        if(!shownHome) return;
        Notices.Refresh();
        history.Read();
        devices?.Widen();
    }

    // The status card.
    private readonly System.Windows.Threading.DispatcherTimer countdown=new() {Interval=TimeSpan.FromTicks(TimeSpan.TicksPerSecond)};
    private Dictionary<string,string> headlines = [];
    private HomeActivityCard? card;
    internal event Action<string>? Announce;
    internal bool CountdownEnabled => countdown.IsEnabled;
    /// <summary>The observed operations in picker order, each with its pair label; All pairs adds the paused, held and failed pairs below them.</summary>
    public IReadOnlyList<KeyValuePair<string,HomeActivityCard>> Operations { get; private set; } = [];
    public HomeActivityCard? Card { get=>card; private set {
        var old=card; if(!SetProperty(ref card,value)) return;
        if(old?.Headline!=value?.Headline) OnPropertyChanged(nameof(PairState));
    } }
    internal void RefreshActivity() {
        displayed=InPicker(host.Pairs,selectedId);
        history.FollowFiles();
        UpdateActivity(); OnPropertyChanged(nameof(PairState)); OnPropertyChanged(nameof(State));
    }
    internal void ShowActivity(bool visible) {
        if(shownHome==visible) return;
        shownHome=visible; UpdateActivity();
        if(!visible) { history.Pause(); Notices.StopPreview(); }
        else if(history.Resume()) Notices.Refresh();
        else Reload();
    }
    internal void UpdateActivity() => UpdateActivity(DateTimeOffset.UtcNow);
    internal void UpdateActivity(DateTimeOffset now) {
        var visible=shownHome && !starting && Usable;
        var cards=new List<KeyValuePair<string,HomeActivityCard>>();
        var halted=new List<(int Rank,KeyValuePair<string,HomeActivityCard> Row)>();
        var next=new Dictionary<string,string>();
        var changed=new List<string>();
        bool ticking=devices?.Wait(now)==true;
        var working=Recent.OfType<RunLineRowViewModel>().Where(row=>row.Line.IsWorking).ToLookup(row=>row.Line.Pair,row=>row.Line);
        if(visible) foreach(var pair in displayed) {
            string headline;
            var latest=HomeActivityCard.Latest(pair,working[pair.Definition.Id],history.SamplingFailed,history.MoreWork);
            if(HomeActivityCard.Summary(latest,now,ClientText.Format(ClientKey.ThisDevice,DesktopText.Device),DesktopText.Device) is {} operation) {
                headline=operation.Headline;
                if(SinglePair || pair.Activity!.Kind!=global::SyncShark.Core.Contracts.PairActivityKind.Idle) cards.Add(new(pair.Definition.Name,operation));
                ticking |= operation.Running!=null || HomeActivityCard.CountsDown(pair,now);
            }
            else {
                headline=StateText([pair],pair);
                if(!SinglePair && Halted(pair,headline) is {} row) halted.Add((row.Rank,new(pair.Definition.Name,row.Card)));
            }
            var label=HostOutcomeText.ForPair(pair.Definition.Name,headline);
            next.Add(pair.Definition.Id,label);
            if(headlines.GetValueOrDefault(pair.Definition.Id)!=label) changed.Add(label);
        }
        cards.AddRange(halted.OrderBy(h=>h.Rank).Select(h=>h.Row));
        Card=SinglePair && cards.Count!=0 ? cards[0].Value : null;
        if(!Operations.SequenceEqual(cards)) { Operations=cards; OnPropertyChanged(nameof(Operations)); }
        countdown.IsEnabled=ticking;
        if(visible && Announce is {} announce) {
            headlines=next;
            if(changed.Count!=0) announce(string.Join(Environment.NewLine,changed));
        }
    }
}
