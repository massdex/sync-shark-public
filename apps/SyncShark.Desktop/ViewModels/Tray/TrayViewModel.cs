using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.SyncAll;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>
/// The tray's one state derivation, its pair rows and its actions. It reads the same host status and run
/// values the window uses, and never watches a timer: the host signal drives every re-read (design 2.2 R1-R5).
/// </summary>
public sealed class TrayViewModel : ViewModelBase, IDisposable
{
    private readonly IHostClient? _host;
    private readonly IUiDispatcher _dispatcher;
    private readonly IStructuredHost? _released;
    private TrayState _state = TrayState.Unreachable;
    private string _stateText = DesktopText.Get("Unavailable");
    private string _tooltip = DesktopText.Format("SyncSharkTrayFormat", DesktopText.Get("Unavailable"));
    private string? _lastOutcome;
    private bool _isStarting;
    private bool _canAct;
    private bool _isWorking;
    private bool _hostUsable;
    private TrayPairItem? _currentPair;
    private string? activityRun;
    private readonly FreshnessGate activityReads;
    private List<RunLine>? pendingActivity;

    /// <summary>Creates the tray view model with the callbacks its menu uses.</summary>
    public TrayViewModel(IHostClient? host, IUiDispatcher dispatcher, IStructuredHost? released,
        Action openMain, Action openRuns, Action<string> openPair, Action quit, Func<Task<bool>>? resolveDraft = null, bool fixture = false)
    {
        HasFixtureData=fixture;
        feedReads = new(dispatcher);
        NoticeActions = released == null ? null : new NoticesViewModel(released, new WpfDialogService());
        openPairById = openPair;
        ToggleNotices = Command(() => { ShowingNotices = !ShowingNotices; RefreshFeed(); });
        RetryFeed = Command(RefreshFeed);
        Activity = CollectionViewSource.GetDefaultView(history);
        Activity.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HistoryRow.Day)));
        Activity.SortDescriptions.Add(new SortDescription(nameof(HistoryRow.At), ListSortDirection.Descending));

        CurrentNotices = CollectionViewSource.GetDefaultView(notices);
        CurrentNotices.Filter = value => value is NoticeRow row && Matches(row.Target.PairId,row.PairName,row.Target.Item.Path,row.Target.Item.Text);
        _host = host;
        activityReads = new(dispatcher);
        _dispatcher = dispatcher;
        _released = released;
        Pairs = [];
        NeedsAttention = [];
        PauseResumeCommand = Bind(PauseResume, _ => CanAct);
        SyncAllCommand = Command(async () => { if (resolveDraft==null || await resolveDraft()) LastOutcome = await SyncAllCoordinator.RepairEnabledPairs(_released!); }, () => CanAct);
        OpenSyncSharkCommand = Command(openMain);
        OpenRunsCommand = Command(openRuns);
        QuitCommand = Command(async () => { if(resolveDraft==null || await resolveDraft()) quit(); });
        OpenPairCommand = Command<TrayPairItem>(pair => openPair(pair.PairId));
        SyncNowPair = Bind(async value => { if (value is TrayPairItem pair && (resolveDraft==null || await resolveDraft())) RecordOutcome(await SyncAllCoordinator.Repair(_released!,pair.PairId,pair.Name)); }, value => value is TrayPairItem && CanAct);
        foreach (var changing in new[] { SyncNowPair, PauseResumeCommand, SyncAllCommand })
            changing.CanExecuteChanged += (_, _) => UpdateCanAct();
        if (host != null) host.LiveLinesReceived += OnLiveLinesReceived;
    }

    private readonly Action<string> openPairById;
    private readonly FreshnessGate feedReads;
    private readonly ObservableCollection<HistoryRow> history = [];
    private readonly ObservableCollection<NoticeRow> notices = [];
    private bool feedOpen, showingNotices;
    private string search = "", show = "FileChanges", period = "Today";
    private PairOption? selectedPair;
    private string? feedError;
    public ICollectionView Activity { get; }
    public ICollectionView CurrentNotices { get; }
    public NoticesViewModel? NoticeActions { get; }
    public AsyncRelayCommand ToggleNotices { get; }
    public AsyncRelayCommand RetryFeed { get; }
    public long? NoticeCount { get; private set; }
    public bool BellVisible => NoticeCount != 0;
    public bool ShowingNotices { get => showingNotices; private set => SetProperty(ref showingNotices,value); }
    public string? FeedError { get => feedError; private set => SetProperty(ref feedError,value); }
    public string StatusBrush => TrayStateMapper.BrushKey(State);
    public string StatusGlyph => State switch { TrayState.Watching => "check", TrayState.Working => "sync", TrayState.Paused or TrayState.Off => "pause", TrayState.Starting or TrayState.Waiting => "history", _ => "attention" };
    public string Show { get => show; set { if (SetProperty(ref show,value) && feedOpen && !ShowingNotices) RefreshFeed(); } }
    public string Period { get => period; set { if (SetProperty(ref period,value) && feedOpen && !ShowingNotices) RefreshFeed(); } }
    public string Search { get => search; set { if (SetProperty(ref search,value)) ApplyFilter(); } }
    public PairOption? SelectedPair { get => selectedPair; set { if (SetProperty(ref selectedPair,value)) ApplyFilter(); } }
    public IReadOnlyList<PairOption> PairOptions { get; private set; } = [];
    private bool InPeriod(RunLine line) => line.At?.LocalDateTime.Date >= DateTime.Today.AddDays(1 - (Period switch { "ThirtyDays" => 30, "SevenDays" => 7, _ => 1 }));
    private void ApplyFilter() { if (feedOpen && !ShowingNotices) RefreshFeed(); else CurrentNotices.Refresh(); }
    private bool Matches(string id,params string?[] words) => (string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == id) &&
        (Search.Length == 0 || words.Any(w => w?.Contains(Search,StringComparison.OrdinalIgnoreCase) == true));

    private sealed record NoticeRow(NoticeTarget Target,AsyncRelayCommand OpenPairCommand)
    {
        public string PairName => Target.PairName;
        public string Title => Target.Item.Path ?? DesktopText.Get("Notices");
        public string? Subtitle => Target.Item.Text;
        public string IconName => "attention";
    }

    private sealed record HistoryRow(RunLine Line,string PairId,string PairName,AsyncRelayCommand OpenPairCommand)
    {
        public DateTimeOffset? At => Line.At;
        public DateTime? Day => At?.LocalDateTime.Date;
        public string? TimeText => At?.LocalDateTime.ToShortTimeString();
        public string Title => string.IsNullOrEmpty(Line.Event.Path) ? Line.Event.What : Line.Event.Path;
        public string? FileName => Line.IsPerFile ? Line.Event.Path : null;
        public string IconName => Line.IsPerFile ? "file" : "activity";
        public string Subtitle => string.Join(" ", new[]{Title == Line.Event.What ? null : Line.Event.What,Line.Event.Outcome}.Where(v=>!string.IsNullOrWhiteSpace(v)));
        public string DetailText => Line.Event.Detail;
    }

    internal void SetFeedOpen(bool open) { feedOpen = open; RefreshFeed(); }

    private void RefreshFeed()
    {
        var generation = feedReads.Advance();
        history.Clear(); notices.Clear(); FeedError = null;
        if (!feedOpen) return;
        if (!_hostUsable || (ShowingNotices ? _released == null : _host == null)) FeedError = DesktopText.Get("Unavailable");
        else _ = ReadFeed(generation);
    }

    private async Task ReadFeed(long generation)
    {
        try
        {
            foreach (var pair in Pairs.Where(p => ShowingNotices || string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == p.PairId).ToArray())
            {
                var openPair = Command(() => openPairById(pair.PairId));
                string? after = null;
                do
                {
                    if (!feedReads.IsCurrent(generation)) return;
                    var reply = ShowingNotices && _released != null
                        ? await _released.Call("item.list",new ItemList(pair.PairId,ItemList.Notices,after))
                        : await _host!.ListLogsAsync(new(pair.PairId,after),CancellationToken.None);
                    if (!feedReads.IsCurrent(generation)) return;
                    if (!reply.IsOk()) { FeedError = reply.Reason ?? reply.Status; break; }
                    if (ShowingNotices && HostOutcomeText.Data<Page<ItemInfo>>(reply) is {} items)
                    {
                        foreach (var item in items.Items) notices.Add(new(new(pair.PairId,pair.Name,item,false),openPair));
                        after = items.Next;
                    }
                    else if (!ShowingNotices && HostOutcomeText.Data<Page<RunInfo>>(reply) is {} logs)
                    {
                        foreach (var log in logs.Items)
                        {
                            if (!feedReads.IsCurrent(generation)) return;
                            await feedReads.ReadHistoryAsync(_host!,generation,new(pair.PairId,log.Log,ShowFiles:true),(result,lines) => {
                                if (!result.IsOk()) FeedError = result.Reason ?? result.Status;
                                foreach (var line in lines.Where(l => InPeriod(l) && (Show == "AllActivity" || l.IsPerFile == (Show == "FileChanges")) && Matches(pair.PairId,pair.Name,l.Text)))
                                    history.Add(new(line,pair.PairId,pair.Name,openPair));
                            });
                        }
                        after = logs.Next;
                    }
                    else { FeedError = ApiResult.Malformed; break; }
                } while (after != null);
            }
        }
        catch (Exception e) { if (feedReads.IsCurrent(generation)) FeedError = e.Message; }
    }

    /// <summary>Whether this status projects richer offline fixture observations.</summary>
    public bool HasFixtureData { get; }

    /// <summary>The pairs as the host last reported them.</summary>
    public ObservableCollection<TrayPairItem> Pairs { get; }

    /// <summary>The pairs with open notices, for the Needs Attention tab.</summary>
    public ObservableCollection<TrayPairItem> NeedsAttention { get; }

    /// <summary>The current log or latest retained Repair lines, marked by run.</summary>
    public ObservableCollection<KeyValuePair<long, string>> ActivityLines { get; } = [];

    /// <summary>The one tray state.</summary>
    public TrayState State
    {
        get => _state;
        private set
        {
            SetProperty(ref _state, value);
        }
    }

    /// <summary>The state word.</summary>
    public string StateText
    {
        get => _stateText;
        private set
        {
            if (SetProperty(ref _stateText, value))
            {
                OnPropertyChanged(nameof(MenuStateLine));
            }
        }
    }

    /// <summary>The tooltip text.</summary>
    public string Tooltip
    {
        get => _tooltip;
        private set => SetProperty(ref _tooltip, value);
    }

    /// <summary>The last action outcome, shown in the menu state line and status card.</summary>
    public string? LastOutcome
    {
        get => _lastOutcome;
        private set
        {
            if (SetProperty(ref _lastOutcome, value))
            {
                OnPropertyChanged(nameof(HasLastOutcome));
                OnPropertyChanged(nameof(MenuStateLine));
            }
        }
    }

    /// <summary>Whether an action outcome is shown.</summary>
    public bool HasLastOutcome => !string.IsNullOrEmpty(_lastOutcome);

    /// <summary>The menu's state line.</summary>
    public string MenuStateLine => HasError ? ErrorMessage! : HasLastOutcome ? StateText + " - " + LastOutcome : StateText;

    /// <summary>Whether the host is starting.</summary>
    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (SetProperty(ref _isStarting, value))
            {
                UpdateCanAct();
                RaiseCommandStates();
            }
        }
    }

    /// <summary>Whether changing actions are allowed.</summary>
    public bool CanAct
    {
        get => _canAct;
        private set
        {
            if (SetProperty(ref _canAct, value))
            {
                OnPropertyChanged(nameof(DisabledReason));
                RaiseCommandStates();
            }
        }
    }

    /// <summary>Why the changing actions are disabled, or null when they are enabled.</summary>
    public string? DisabledReason => CanAct ? null : DesktopText.Get("DisabledReason");

    /// <summary>Whether work is running now, for the flyout's indeterminate bar.</summary>
    public bool IsWorking
    {
        get => _isWorking;
        private set => SetProperty(ref _isWorking, value);
    }

    /// <summary>The pair the flyout links to.</summary>
    public TrayPairItem? CurrentPair
    {
        get => _currentPair;
        private set => SetProperty(ref _currentPair,value);
    }

    /// <summary>The flyout's header status sentence.</summary>
    public string StatusDescription => DesktopText.Get(State switch
    {
        TrayState.NeedsAttention => "AttentionHint", TrayState.Paused => "PausedHint", TrayState.Off => "OffHint",
        TrayState.Working => "WorkingHint", TrayState.Starting => "StartingHint", TrayState.Watching => "WatchingHint", _ => "UnavailableHint"
    });

    /// <summary>Opens the Connections workspace when it is available.</summary>
    public AsyncRelayCommand? ConnectionsPage { get; internal set; }
    /// <summary>Opens the Settings workspace when it is available.</summary>
    public AsyncRelayCommand? SettingsPage { get; internal set; }
    /// <summary>Whether everything is paused.</summary>
    public bool GlobalPaused { get; private set; }

    /// <summary>The Pause / Resume label.</summary>
    public string PauseResumeText => GlobalPaused
        ? DesktopText.Get("TrayResumeAll")
        : DesktopText.Get("TrayPauseAll");

    /// <summary>The Pause / Resume command glyph name.</summary>
    public string PauseResumeGlyph => GlobalPaused ? "play" : "pause";

    /// <summary>Pauses or resumes everything.</summary>
    public AsyncRelayCommand PauseResumeCommand { get; }

    /// <summary>Sync Now for every pair that is on.</summary>
    public AsyncRelayCommand SyncAllCommand { get; }

    /// <summary>Opens the main window.</summary>
    public AsyncRelayCommand OpenSyncSharkCommand { get; }

    /// <summary>Opens the Runs screen.</summary>
    public AsyncRelayCommand OpenRunsCommand { get; }

    /// <summary>Quits the Desktop; the host keeps syncing.</summary>
    public AsyncRelayCommand QuitCommand { get; }

    /// <summary>Opens one pair's panel.</summary>
    public AsyncRelayCommand OpenPairCommand { get; }

    /// <summary>Shows the black starting state while the Desktop waits for the host's ready signal.</summary>
    public void SetStarting()
    {
        IsStarting = true;
        ApplyState(TrayState.Starting);
    }

    /// <summary>Applies one status read; the effective host usability gates every mutation.</summary>
    public void ApplyStatus(StatusRead status, bool starting, bool hostUsable)
    {
        _hostUsable = hostUsable;
        IsStarting = starting;
        var active = status.Pairs.Where(p => p.CurrentLog != null).MaxBy(p => (p.Phase is not (null or "Idle"), p.LastEndedFull?.EndTime))?.CurrentLog
            ?? (status.Pairs.Select(p => p.RunningFull).FirstOrDefault(s => s != null) is {} repair ? LiveHost.SpanKey(repair) : null);
        var activity = active ?? (status.Pairs.Select(p => p.LastEndedFull).OfType<RepairSpan>().MaxBy(s => s.EndTime) is {} last ? LiveHost.SpanKey(last) : null);
        SelectActivityRun(hostUsable ? activity : null, active != null);
        Pairs.Clear();
        if (status.Reply.IsOk())
        {
            foreach (var pair in status.Pairs)
            {
                Pairs.Add(new TrayPairItem(pair));
            }
        }

        NeedsAttention.Clear();
        foreach (var pair in Pairs.Where(pair => pair.HasNotices))
        {
            NeedsAttention.Add(pair);
        }

        var options = Pairs.Select(p => new PairOption(p.PairId,p.Name,HasFixtureData)).Prepend(new("",DesktopText.Get("TrayAllPairs"),false)).ToArray();
        if (!PairOptions.SequenceEqual(options))
        {
            var selected = SelectedPair?.PairId;
            PairOptions = options; OnPropertyChanged(nameof(PairOptions));
            SelectedPair = options.FirstOrDefault(p => p.PairId == selected) ?? options[0];
        }
        NoticeCount = hostUsable && status.Reply.IsOk() ? TrayStateMapper.NoticeCount(status.Pairs) : null;
        if (!BellVisible) ShowingNotices = false;
        OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(BellVisible));
        if (feedOpen) RefreshFeed();
        GlobalPaused = TrayStateMapper.EveryPairPaused(status);
        var state = TrayStateMapper.Map(status, starting);
        ApplyState(!hostUsable && state == TrayState.Watching ? TrayState.Unreachable : state);
        IsWorking = state == TrayState.Working;
        CurrentPair = Pairs.FirstOrDefault(pair => pair.Status.Running && pair.Status.Phase is not (null or "Idle"))
            ?? Pairs.FirstOrDefault(pair => pair.HasNotices)
            ?? Pairs.FirstOrDefault();
        OnPropertyChanged(nameof(GlobalPaused));
        OnPropertyChanged(nameof(PauseResumeText));
        OnPropertyChanged(nameof(PauseResumeGlyph));
        OnPropertyChanged(nameof(HasFixtureData));
        UpdateCanAct();
        RaiseCommandStates();
    }

    /// <summary>Sync Now for one pair from its tray submenu.</summary>
    public AsyncRelayCommand SyncNowPair { get; }

    /// <summary>Stops listening to live lines.</summary>
    public void Dispose()
    {
        feedReads.Advance();
        activityReads.Advance();
        if (_host != null) _host.LiveLinesReceived -= OnLiveLinesReceived;
    }

    private async Task PauseResume(object? duration)
    {
        var reply = await _released!.Call("pair.setPaused",new SetPaused(!GlobalPaused, ResumeAt: GlobalPaused ? null : Home.HomeViewModel.ResumeAt(duration)));
        RecordOutcome(HostOutcomeText.Display(reply));
    }

    private void OnLiveLinesReceived(object? sender, LiveLinesEventArgs e)
    {
        _dispatcher.Invoke(() => {
            if (activityRun != e.RunId) return;
            if (feedOpen && !ShowingNotices && e.Lines.Count != 0) RefreshFeed();
            pendingActivity?.AddRange(e.Lines);
            AppendLines(e.RunId, e.Lines);
        });
    }

    private void SelectActivityRun(string? run, bool follow)
    {
        if (run == activityRun) return;
        var generation = activityReads.Advance();
        if (_host is LiveHost previous) previous.Follow(previous.Activity,null);
        activityRun = run;
        pendingActivity = null;
        ActivityLines.Clear();
        ClearError();
        if (run == null || _host == null) return;
        List<RunLine> pending = pendingActivity = [];
        _ = activityReads.ReadRunAsync(_host, generation, run, RunLineDetail.Detailed, pending,
            (answer, rows, ordinal) => {
                if(answer.Value is not LinePage {Next:not null}) pendingActivity = null;
                if (!answer.IsOk()) ErrorMessage = answer.Reason ?? (answer.Status == ApiResult.Missing ? DesktopText.Get("LastRepairUnavailable") : answer.Status);
                if (follow && _host is LiveHost live && answer.IsOk() && answer.Value is LinePage {Next:null} page) {
                    live.Activity.Select(run,page.Position,ordinal); live.Follow(live.Activity,e=>{ if(e.Error is {} error) ErrorMessage=error; else OnLiveLinesReceived(this,e); });
                }
                AppendLines(run, rows);
            }, error => { pendingActivity = null; ErrorMessage = error.Message; });
    }

    private void AppendLines(string run, IEnumerable<RunLine> lines)
    {
        foreach (var line in lines)
        {
            line.InsertInto(ActivityLines, row => row.Key.CompareTo(line.Sequence),
                () => new(line.Sequence, DesktopText.Format("TrayActivityRunFormat", run, line.Text)));
        }
    }

    private void RecordOutcome(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        LastOutcome = message;
    }

    private void ApplyState(TrayState state)
    {
        State = state; OnPropertyChanged(nameof(StatusGlyph)); OnPropertyChanged(nameof(StatusBrush));
        var text = TrayStateMapper.StateText(state);
        StateText = text;
        Tooltip = DesktopText.Format("SyncSharkTrayFormat", text);
        OnPropertyChanged(nameof(StatusDescription));
    }

    private void UpdateCanAct()
    {
        CanAct = _released != null && _hostUsable && !_isStarting && !PauseResumeCommand.IsExecuting && !SyncAllCommand.IsExecuting && !SyncNowPair.IsExecuting;
    }

    private void RaiseCommandStates()
    {
        PauseResumeCommand.RaiseCanExecuteChanged();
        SyncAllCommand.RaiseCanExecuteChanged();
    }
}
