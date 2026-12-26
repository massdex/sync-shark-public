using System.Collections.ObjectModel;
using System.ComponentModel;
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
/// Host signals drive tray status and pair updates. While the flyout is open, its Activity
/// list also follows working files on the shared Activity progress interval.
/// </summary>
public sealed partial class TrayViewModel : ViewModelBase, IDisposable
{
    private readonly TrayActivityFeed feed;
    private readonly IStructuredHost? _released;
    private TrayState _state = TrayState.Unreachable;
    private string _stateText = DesktopText.Get("Unavailable");
    private string _tooltip = DesktopText.Format("SyncSharkTrayFormat", DesktopText.Get("Unavailable"));
    private string? _lastOutcome;
    private bool _isStarting;
    private bool _canAct;
    internal bool HostUsable { get; private set; }

    /// <summary>Creates the tray view model with the callbacks its menu uses.</summary>
    public TrayViewModel(IHostClient? host, IUiDispatcher dispatcher, IStructuredHost? released,
        Action openMain, Action openRuns, Func<string,Task> openPair, Action quit, Func<Task<bool>>? resolveDraft = null, bool fixture = false)
    {
        HasFixtureData=fixture;
        openPairById = openPair;
        feed = new(this, host, dispatcher, released);
        ToggleNotices = Command(() => { ShowingNotices = !ShowingNotices; feed.RefreshFeed(); });
        Choices = new(() => { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        // Notices offer only the search and the pair, so clearing them leaves the hidden Activity choices as they were.
        ClearFilters = Command(() => { if (!ShowingNotices) { Choices.Clear(); show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; } search=""; selectedPair=PairOptions.FirstOrDefault();
            OnPropertyChanged(nameof(Search)); OnPropertyChanged(nameof(Show)); OnPropertyChanged(nameof(Period)); OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        RetryFeed = Command(feed.RefreshFeed);
        _released = released;
        Pairs = [];
        Notices = released == null ? null : new NoticesViewModel(released, new WpfDialogService(),hasPicker:false)
            { PreviewPairs = () => feed.Open && ShowingNotices && HostUsable && !IsUpdating ? [.. Pairs.Where(p => Chosen(p.PairId)).Select(p => p.Status)] : [], Offers = OneClick, OpenPair = openPair };
        PauseResumeCommand = Bind(PauseResume, _ => CanAct);
        SyncAllCommand = Command(async () => { if (resolveDraft==null || await resolveDraft()) LastOutcome = await SyncAllCoordinator.RepairSyncingPairs(_released!,Pairs.Select(p=>p.Status).ToArray()); }, () => CanAct);
        OpenSyncSharkCommand = Command(openMain);
        OpenRunsCommand = Command(openRuns);
        QuitCommand = Command(async () => { if(resolveDraft==null || await resolveDraft()) quit(); });
        SyncNowPair = released == null ? Bind(_=>Task.CompletedTask,_=>false) :
            SyncAllCoordinator.PairAction(released,value=>(value as TrayPairItem)?.Status,RecordOutcome,resolveDraft,()=>HostUsable && !IsStarting,()=>CanAct);
        foreach (var changing in new[] { SyncNowPair, PauseResumeCommand, SyncAllCommand })
            changing.CanExecuteChanged += (_, _) => UpdateCanAct();
        if (host != null) host.LiveLinesReceived += feed.OnLiveLinesReceived;
    }

    private readonly Func<string,Task> openPairById;
    internal AsyncRelayCommand OpenPairCommand(TrayPairItem pair) => Command(() => openPairById(pair.PairId));
    private bool reading;
    public bool Reading { get => reading; internal set => SetProperty(ref reading,value); }
    private bool showingNotices;
    private string search = "", show = ActivityFilter.DefaultShow, period = ActivityFilter.DefaultPeriod;
    private PairOption? selectedPair;
    private string? feedError;
    public ICollectionView Activity => feed.Activity;
    /// <summary>The shown notices, each chosen pair's first page, read and acted on as Home's are.</summary>
    public NoticesViewModel? Notices { get; }
    public AsyncRelayCommand ToggleNotices { get; }
    public AsyncRelayCommand ClearFilters { get; }
    public AsyncRelayCommand RetryFeed { get; }
    public long? NoticeCount { get; private set; }
    public bool BellVisible => NoticeCount != 0;
    public bool ShowingNotices { get => showingNotices; private set { if (SetProperty(ref showingNotices,value)) OnPropertyChanged(nameof(FilterActive)); } }
    public string? FeedError { get => feedError; internal set { if (SetProperty(ref feedError,value)) OnPropertyChanged(nameof(HeaderStatus)); } }
    public string HeaderStatus => FeedError ?? StateText;
    public ActivityChoices Choices { get; }
    /// <summary>Whether a filter the shown list applies is set: notices apply only the pair and the search.</summary>
    public bool FilterActive => Search.Length != 0 || (ShowingNotices ? !string.IsNullOrEmpty(SelectedPair?.PairId) : Choices.Active || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId));
    public string Show { get => show; set { if (SetProperty(ref show,value)) { OnPropertyChanged(nameof(FilterActive)); if (feed.Open && !ShowingNotices) feed.RefreshFeed(); } } }
    public string Period { get => period; set { if (SetProperty(ref period,value)) { OnPropertyChanged(nameof(FilterActive)); if (feed.Open && !ShowingNotices) feed.RefreshFeed(); } } }
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public PairOption? SelectedPair { get => selectedPair; set { if (SetProperty(ref selectedPair,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public IReadOnlyList<PairOption> PairOptions { get; private set; } = [];
    private void ApplyFilter() { if (feed.Open) feed.RefreshFeed(); }
    internal bool Chosen(string id) => string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == id;

    internal IExternalActions External {get;init;} = new WpfExternalActions();
    internal TimeProvider Clock {get;init;} = TimeProvider.System;

    internal void SetFeedOpen(bool open) => feed.SetFeedOpen(open);

    // The flyout hides when a dialog opens, so its rows offer only the one-click actions; the rest are on the Notices page.
    private static readonly string[] OneClick = [NoticeOffer.Retry, NoticeOffer.Ignore];

    /// <summary>Whether this status projects richer offline fixture observations.</summary>
    public bool HasFixtureData { get; }

    /// <summary>The pairs as the host last reported them.</summary>
    public ObservableCollection<TrayPairItem> Pairs { get; }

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

    /// <summary>Sync Now for every pair that is on among the pairs shown.</summary>
    public AsyncRelayCommand SyncAllCommand { get; }

    /// <summary>The shell's chosen account name, read when the menu opens; null for all accounts.</summary>
    internal Func<string?> Account { get; set; } = () => null;

    /// <summary>The Sync all label: it names the chosen account when the shown pairs are one account's.</summary>
    public string SyncAllText => Account() is {} account ? DesktopText.Format("PairAccountFormat", DesktopText.Get("SyncAllNow"), account) : DesktopText.Get("SyncAllNow");

    /// <summary>Opens the main window.</summary>
    public AsyncRelayCommand OpenSyncSharkCommand { get; }

    /// <summary>Opens the Runs screen.</summary>
    public AsyncRelayCommand OpenRunsCommand { get; }

    /// <summary>Quits the Desktop; the host keeps syncing.</summary>
    public AsyncRelayCommand QuitCommand { get; }

    /// <summary>Shows the black starting state while the Desktop waits for the host's ready signal.</summary>
    public void SetStarting()
    {
        IsStarting = true;
        ApplyState(TrayState.Starting);
        feed.FollowFiles();
    }

    /// <summary>Applies one status read and the pairs the shell's account scope shows (all pairs by default); the effective host usability gates every mutation.</summary>
    public void ApplyStatus(StatusRead status, bool starting, bool hostUsable, IReadOnlyCollection<PairInfo>? shown = null)
    {
        bool refresh = HostUsable != hostUsable;
        HostUsable = hostUsable;
        IsStarting = starting;
        var scoped = shown ?? status.Pairs;
        refresh |= feed.SelectRun(scoped);
        refresh |= ListPairs(status, starting, scoped);
        var oldCount=NoticeCount;
        NoticeCount = hostUsable && status.Reply.IsOk() ? PairStateMapper.NoticeCount(scoped) : null;
        if (!BellVisible) ShowingNotices = false;
        OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(BellVisible));
        GlobalPaused = PairStateMapper.AllPaused(status.Pairs);
        var state = TrayStateMapper.Map(status, starting);
        refresh |= (state == TrayState.Updating) != (State == TrayState.Updating);
        ApplyState(!hostUsable && state == TrayState.Watching ? TrayState.Unreachable : state, status.Pairs);
        if (feed.Open && (refresh || oldCount != NoticeCount && (ShowingNotices || !BellVisible))) feed.RefreshFeed();
        else feed.FollowFiles();
        OnPropertyChanged(nameof(GlobalPaused));
        OnPropertyChanged(nameof(PauseResumeText));
        OnPropertyChanged(nameof(PauseResumeGlyph));
        UpdateCanAct();
        RaiseCommandStates();
    }

    // Lists the shown pairs and keeps the pair filter's choices in step with them; true when the choices changed.
    private bool ListPairs(StatusRead status, bool starting, IReadOnlyCollection<PairInfo> scoped)
    {
        Pairs.Clear();
        if (status.Reply.IsOk()) foreach (var pair in scoped) Pairs.Add(new TrayPairItem(pair, TrayStateMapper.Map(status, starting, [pair])));
        var options = Pairs.Select(p => new PairOption(p.PairId,p.Name,HasFixtureData)).Prepend(new("",DesktopText.Get("TrayAllPairs"),false)).ToArray();
        if (PairOptions.SequenceEqual(options)) return false;
        var selected = SelectedPair?.PairId;
        PairOptions = options; OnPropertyChanged(nameof(PairOptions));
        selectedPair = options.FirstOrDefault(p => p.PairId == selected) ?? options[0];
        OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive));
        return true;
    }

    /// <summary>Sync Now for one pair from its tray submenu.</summary>
    public AsyncRelayCommand SyncNowPair { get; }

    /// <summary>Stops listening to live lines.</summary>
    public void Dispose() => feed.Dispose();

    private async Task PauseResume(object? duration)
    {
        RecordOutcome(await SyncAllCoordinator.Pause(_released!, null, !GlobalPaused, duration));
    }

    private void RecordOutcome(string? message)
    {
        if (string.IsNullOrEmpty(message)) return;
        LastOutcome = message;
    }

    private void UpdateCanAct()
    {
        CanAct = _released != null && HostUsable && !_isStarting && !PauseResumeCommand.IsExecuting && !SyncAllCommand.IsExecuting && !SyncNowPair.IsExecuting;
    }

    private void RaiseCommandStates()
    {
        SyncNowPair.RaiseCanExecuteChanged();
        PauseResumeCommand.RaiseCanExecuteChanged();
        SyncAllCommand.RaiseCanExecuteChanged();
    }
}
