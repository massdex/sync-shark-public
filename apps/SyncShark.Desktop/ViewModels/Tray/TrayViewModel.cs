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

    /// <summary>Creates the tray view model with the callbacks its menu uses.</summary>
    public TrayViewModel(IHostClient? host, IUiDispatcher dispatcher, IStructuredHost? released,
        Action openMain, Action openRuns, Action<string> openPair, Action quit, Func<Task<bool>>? resolveDraft = null, bool fixture = false)
    {
        HasFixtureData=fixture;
        feedReads = new(dispatcher);
        NoticeActions = released == null ? null : new NoticesViewModel(released, new WpfDialogService());
        openPairById = openPair;
        ToggleNotices = Command(() => { ShowingNotices = !ShowingNotices; RefreshFeed(); });
        Choices = new(() => { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        ClearFilters = Command(() => { Choices.Clear(); search=""; show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; selectedPair=PairOptions.FirstOrDefault();
            OnPropertyChanged(nameof(Search)); OnPropertyChanged(nameof(Show)); OnPropertyChanged(nameof(Period)); OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        RetryFeed = Command(RefreshFeed);
        Activity = CollectionViewSource.GetDefaultView(history);
        Activity.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RunLineRowViewModel.Day)));
        Activity.SortDescriptions.Add(new SortDescription(nameof(RunLineRowViewModel.At), ListSortDirection.Descending));

        _host = host;
        _dispatcher = dispatcher;
        _released = released;
        Pairs = [];
        NeedsAttention = [];
        CurrentNotices = CollectionViewSource.GetDefaultView(notices);
        CurrentNotices.Filter = value => value is NoticeRow row && Matches(row.Target.PairId,row.PairName,row.Target.Item.Path,row.Target.Item.Text);
        PauseResumeCommand = Bind(PauseResume, _ => CanAct);
        SyncAllCommand = Command(async () => { if (resolveDraft==null || await resolveDraft()) LastOutcome = await SyncAllCoordinator.RepairSyncingPairs(_released!); }, () => CanAct);
        OpenSyncSharkCommand = Command(openMain);
        OpenRunsCommand = Command(openRuns);
        QuitCommand = Command(async () => { if(resolveDraft==null || await resolveDraft()) quit(); });
        SyncNowPair = Bind(async value => { if (value is TrayPairItem pair && (resolveDraft==null || await resolveDraft())) RecordOutcome(await SyncAllCoordinator.Repair(_released!,pair.PairId,pair.Name)); }, value => value is TrayPairItem && CanAct);
        foreach (var changing in new[] { SyncNowPair, PauseResumeCommand, SyncAllCommand })
            changing.CanExecuteChanged += (_, _) => UpdateCanAct();
        if (host != null) host.LiveLinesReceived += OnLiveLinesReceived;
    }

    private readonly Action<string> openPairById;
    private readonly FreshnessGate feedReads;
    private readonly ObservableCollection<RunLineRowViewModel> history = [];
    private readonly ObservableCollection<NoticeRow> notices = [];
    private bool reading;
    public bool Reading { get => reading; private set => SetProperty(ref reading,value); }
    private bool feedOpen, showingNotices;
    private string search = "", show = ActivityFilter.DefaultShow, period = ActivityFilter.DefaultPeriod;
    private PairOption? selectedPair;
    private string? feedError;
    public ICollectionView Activity { get; }
    public ICollectionView CurrentNotices { get; }
    /// <summary>The actions of the shown notice rows, which hold each pair's first page only.</summary>
    public NoticesViewModel? NoticeActions { get; }
    public AsyncRelayCommand ToggleNotices { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RetryFeed { get; }
    public long? NoticeCount { get; private set; }
    public bool BellVisible => NoticeCount != 0;
    public bool ShowingNotices { get => showingNotices; private set => SetProperty(ref showingNotices,value); }
    public string? FeedError { get => feedError; private set { if (SetProperty(ref feedError,value)) OnPropertyChanged(nameof(HeaderStatus)); } }
    public string HeaderStatus => FeedError ?? StateText;
    public ActivityChoices Choices { get; }
    public bool FilterActive => Choices.Active || Search.Length != 0 || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId);
    public string Show { get => show; set { if (SetProperty(ref show,value)) { OnPropertyChanged(nameof(FilterActive)); if (feedOpen && !ShowingNotices) RefreshFeed(); } } }
    public string Period { get => period; set { if (SetProperty(ref period,value)) { OnPropertyChanged(nameof(FilterActive)); if (feedOpen && !ShowingNotices) RefreshFeed(); } } }
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public PairOption? SelectedPair { get => selectedPair; set { if (SetProperty(ref selectedPair,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public IReadOnlyList<PairOption> PairOptions { get; private set; } = [];
    private bool InPeriod(RunLine line) => line.At?.LocalDateTime.Date >= PeriodStart;
    private DateTime PeriodStart => DateTime.Today.AddDays(1 - ActivityFilter.Days(Period));
    private void ApplyFilter() { CurrentNotices.Refresh(); if (feedOpen && !ShowingNotices) RefreshFeed(); }
    private bool Matches(string id,params string?[] words) => (string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == id) &&
        (Search.Length == 0 || words.Any(w => w?.Contains(Search,StringComparison.OrdinalIgnoreCase) == true));

    internal IExternalActions External {get;init;} = new WpfExternalActions();
    private Action<RunLine>? appendLine;

    internal void SetFeedOpen(bool open) { feedOpen = open; RefreshFeed(); }

    private void RefreshFeed()
    {
        var generation = feedReads.Advance();
        if (_host is LiveHost live) live.Follow(live.Activity,null);
        appendLine=null;history.Clear(); notices.Clear(); FeedError = null;
        Reading=false;
        if (!feedOpen || IsUpdating) return;
        if (!_hostUsable || (ShowingNotices ? _released == null : _host == null)) FeedError = DesktopText.Get("Unavailable");
        else { Reading=true; _ = ShowingNotices ? ReadNotices(generation) : ReadFeed(generation); }
    }

    // Each pair's first page of notices only; its row link opens that pair's Notices page in Desktop for the rest.
    private async Task ReadNotices(long generation)
    {
        try
        {
            foreach (var pair in Pairs.ToArray())
            {
                var reply = await _released!.Call("item.list",new ItemList(pair.PairId,ItemList.Notices));
                if (!feedReads.IsCurrent(generation)) return;
                if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} page) { FeedError = reply.Reason ?? reply.Status; continue; }
                var open = Command(() => PairNoticesPage?.ExecuteAsync(pair) ?? Task.CompletedTask);
                // The flyout hides when a dialog opens, so its rows offer only the one-click actions; the rest are on the Notices page.
                foreach (var item in page.Items) notices.Add(new(new(pair.PairId,pair.Name,item with { Actions = [.. item.Actions?.Where(a => a is "retry" or "ignore") ?? []] },false),open,NoticeActions));
            }
        }
        catch (Exception e) { if (feedReads.IsCurrent(generation)) FeedError = e.Message; }
        finally { if(feedReads.IsCurrent(generation)) Reading=false; }
    }

    private async Task ReadFeed(long generation)
    {
        try
        {
            foreach (var pair in Pairs.Where(p => string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == p.PairId).ToArray())
            {
                var openPair = Command(() => openPairById(pair.PairId));
                string? after = null;
                do
                {
                    if (!feedReads.IsCurrent(generation)) return;
                    var reply = await _host!.ListLogsAsync(new(pair.PairId,after),CancellationToken.None);
                    if (!feedReads.IsCurrent(generation)) return;
                    if (!reply.IsOk()) { FeedError = reply.Reason ?? reply.Status; break; }
                    if (HostOutcomeText.Data<Page<RunInfo>>(reply) is {} logs)
                    {
                        foreach (var log in logs.Items)
                        {
                            if (!feedReads.IsCurrent(generation)) return;
                            var projection=new ActivityHistory(new(pair.PairId,pair.Name,HasFixtureData),log.Current,Choices);
                            void Accept(RunLine line) {
                                var row=projection.Project(line,Show,prior=>history.Remove(prior));
                                if(row==null || !(row.Run?.InWindow(line.At,PeriodStart,DateTime.Today.AddDays(1),row.Run.Outcome==global::SyncShark.Cli.Shared.RunHistory.Running) ?? InPeriod(line)) || !Matches(pair.PairId,pair.Name,row.Title,row.Subtitle,line.Text)) return;
                                if(history.Count==RunsViewModel.DisplayLimit && RunsViewModel.Order(line,history[^1].Line)>=0) return;
                                row.OpenPairCommand=openPair;row.WithPathActions(pair.Status.Definition,External);
                                line.InsertInto(history,other=>RunsViewModel.Order(other.Line,line),()=>row);
                                if(history.Count>RunsViewModel.DisplayLimit) history.RemoveAt(RunsViewModel.DisplayLimit);
                            }
                            if(log.Log==activityRun) appendLine=Accept;
                            await feedReads.ReadHistoryAsync(_host!,generation,new(pair.PairId,log.Log,ShowFiles:true),(result,lines) => {
                                if (!result.IsOk()) FeedError = result.Reason ?? result.Status;
                                foreach (var line in lines) Accept(line);
                                if (_host is LiveHost live && log.Log==activityRun && result.IsOk() && HostOutcomeText.Data<LinePage>(result) is {Next:null} end) {
                                    live.Activity.Select(log.Log,end.Position,lines.LastOrDefault()?.Sequence ?? 0);
                                    live.Follow(live.Activity,e=>OnLiveLinesReceived(live,e));
                                }
                            });
                        }
                        after = logs.Next;
                    }
                    else { FeedError = ApiResult.Malformed; break; }
                } while (after != null);
            }
        }
        catch (Exception e) { if (feedReads.IsCurrent(generation)) FeedError = e.Message; }
        finally { if(feedReads.IsCurrent(generation)) Reading=false; }
    }

    /// <summary>Whether this status projects richer offline fixture observations.</summary>
    public bool HasFixtureData { get; }

    /// <summary>The pairs as the host last reported them.</summary>
    public ObservableCollection<TrayPairItem> Pairs { get; }

    /// <summary>The pairs with open notices, for the Needs Attention tab.</summary>
    public ObservableCollection<TrayPairItem> NeedsAttention { get; }

    /// <summary>The one tray state.</summary>
    public TrayState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value)) OnPropertyChanged(nameof(IsUpdating));
        }
    }

    public bool IsUpdating => State == TrayState.Updating;

    /// <summary>The state word.</summary>
    public string StateText
    {
        get => _stateText;
        private set
        {
            if (SetProperty(ref _stateText, value))
            {
                OnPropertyChanged(nameof(HeaderStatus));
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
    public string MenuStateLine => IsUpdating ? StateText : HasError ? ErrorMessage! : HasLastOutcome ? StateText + " - " + LastOutcome : StateText;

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
        TrayState.Updating => "UpdateInProgress", TrayState.NeedsAttention => "AttentionHint", TrayState.Paused => "PausedHint", TrayState.Off => "OffHint",
        TrayState.Working => "WorkingHint", TrayState.Waiting => "ActivityWaitTitle", TrayState.Starting => "StartingHint", TrayState.Watching => "WatchingHint", _ => "UnavailableHint"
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

    /// <summary>Opens the Desktop Notices page for one pair; the flyout hides when a confirmation opens, so it cannot host that page.</summary>
    public AsyncRelayCommand? PairNoticesPage { get; internal set; }

    /// <summary>Shows the black starting state while the Desktop waits for the host's ready signal.</summary>
    public void SetStarting()
    {
        IsStarting = true;
        ApplyState(TrayState.Starting);
    }

    /// <summary>Applies one status read; the effective host usability gates every mutation.</summary>
    public void ApplyStatus(StatusRead status, bool starting, bool hostUsable, string account = "")
    {
        bool refresh = _hostUsable != hostUsable;
        _hostUsable = hostUsable;
        IsStarting = starting;
        var scoped = account.Length == 0 ? status.Pairs : status.Pairs.Where(p => p.Definition.ConnectionId == account).ToArray();
        var active = scoped.Where(p => p.CurrentLog != null).MaxBy(p => (p.Phase is not (null or "Idle"), p.LastEndedFull?.EndTime))?.CurrentLog
            ?? (scoped.Select(p => p.RunningFull).FirstOrDefault(s => s != null) is {} repair ? repair.Log : null);
        refresh |= activityRun != active;
        activityRun = active;
        Pairs.Clear();
        if (status.Reply.IsOk())
        {
            foreach (var pair in scoped)
            {
                Pairs.Add(new TrayPairItem(pair, TrayStateMapper.Map(status, starting, [pair])));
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
            selectedPair = options.FirstOrDefault(p => p.PairId == selected) ?? options[0];
            OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive)); refresh = true;
        }
        var oldCount=NoticeCount;
        NoticeCount = hostUsable && status.Reply.IsOk() ? TrayStateMapper.NoticeCount(scoped) : null;
        if (!BellVisible) ShowingNotices = false;
        OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(BellVisible));
        GlobalPaused = TrayStateMapper.EveryPairPaused(status);
        var state = TrayStateMapper.Map(status, starting);
        refresh |= (state == TrayState.Updating) != (State == TrayState.Updating);
        ApplyState(!hostUsable && state == TrayState.Watching ? TrayState.Unreachable : state, status.Pairs);
        if (feedOpen && (refresh || oldCount != NoticeCount && (ShowingNotices || !BellVisible))) RefreshFeed();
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
        if (_host is LiveHost live) live.Follow(live.Activity,null);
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
            if (!feedOpen || ShowingNotices || activityRun != e.RunId) return;
            if(e.Error!=null) { FeedError=e.Error; return; }
            foreach(var line in e.Lines) appendLine?.Invoke(line);
        });
    }

    private void RecordOutcome(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        LastOutcome = message;
    }

    private void ApplyState(TrayState state, IReadOnlyList<PairInfo>? pairs = null)
    {
        State = state;
        var text = TrayStateMapper.StateText(state);
        StateText = text;
        Tooltip = DesktopText.Format("SyncSharkTrayFormat", TooltipText(state, text, pairs));
        OnPropertyChanged(nameof(StatusDescription));
    }

    private static string TooltipText(TrayState state, string fallback, IReadOnlyList<PairInfo>? pairs)
    {
        if (state is not (TrayState.Working or TrayState.Waiting)) return fallback;
        var pair = pairs?.FirstOrDefault(p => p.Running && p.Activity is {} a && TrayStateMapper.ActivityState(a.Kind) == state);
        return pair?.Activity is {} activity ? Home.HomeActivityCard.From(activity, pair, DateTimeOffset.Now).Headline
            : state == TrayState.Working ? DesktopText.Get("HomeLiveUnavailable") : fallback;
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
