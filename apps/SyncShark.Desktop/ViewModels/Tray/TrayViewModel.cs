using System.Collections.ObjectModel;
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
    private TrayState _state = TrayState.Watching;
    private string _stateText = DesktopText.Get("Watching");
    private string _tooltip = DesktopText.Format("SyncSharkTrayFormat", DesktopText.Get("Watching"));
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
        _host = host;
        activityReads = new(dispatcher);
        _dispatcher = dispatcher;
        _released = released;
        Pairs = [];
        NeedsAttention = [];
        PauseResumeCommand = Command(PauseResume, () => CanAct);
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
        ? DesktopText.Get("ResumeEverything")
        : DesktopText.Get("PauseEverything");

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

        GlobalPaused = TrayStateMapper.EveryPairPaused(status);
        var state = TrayStateMapper.Map(status, starting);
        ApplyState(state);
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
        activityReads.Advance();
        if (_host != null) _host.LiveLinesReceived -= OnLiveLinesReceived;
    }

    private async Task PauseResume()
    {
        var reply = await _released!.Call("pair.setPaused",new SetPaused(!GlobalPaused));
        RecordOutcome(HostOutcomeText.Display(reply));
    }

    private void OnLiveLinesReceived(object? sender, LiveLinesEventArgs e)
    {
        _dispatcher.Invoke(() => {
            if (activityRun != e.RunId) return;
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
        State = state;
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
