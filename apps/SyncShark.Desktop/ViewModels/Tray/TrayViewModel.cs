using SyncShark.Core.Contracts;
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
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Tray;

/// <summary>
/// Host signals drive tray status and pair updates. While the flyout is open, its Activity
/// list also follows working files on the shared Activity progress interval.
/// </summary>
// One type for the menu, the state and the filters: the shared filter and header templates bind them all on one data context.
public sealed class TrayViewModel : ViewModelBase, IDisposable
{
    private readonly TrayActivityFeed feed;
    private readonly IStructuredHost? _released;
    private readonly IDialogService dialogs;
    private readonly bool readable;
    private bool feedOpen;
    private TrayState _state = TrayState.Unreachable;
    private string _stateText = ClientText.Get(ClientKey.Unavailable);
    private string _tooltip = ClientText.Format(ClientKey.SyncSharkTrayFormat, ClientText.Get(ClientKey.Unavailable));
    private string? _lastOutcome;
    private bool _isStarting;
    private bool _canAct;
    internal bool HostUsable { get; private set; }

    /// <summary>Creates the tray view model with the callbacks its menu uses.</summary>
    public TrayViewModel(IHostClient? host, IUiDispatcher dispatcher, IStructuredHost? released,
        Action openMain, Func<string,Task> openPair, Action quit, IDialogService dialogs, IExternalActions external, Func<Task<bool>>? resolveDraft = null, EngineSettings? settings = null)
    {
        openPairById = openPair;
        settings ??= SettingsParser.Load();
        this.dialogs = dialogs;
        this.external = external;
        readable = host != null && released != null;
        feed = new(host, dispatcher, released, new(Row), FeedInput, ShowFeedState, settings.StoragePageSize);
        ToggleNotices = Command(() => { ShowingNotices = !ShowingNotices; RefreshFeed(); });
        Choices = new(() => { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        // Notices offer only the search and the pair, so clearing them leaves the hidden Activity choices as they were.
        ClearFilters = Command(() => { if (!ShowingNotices) { Choices.Clear(); show=ActivityFilter.DefaultShow; period=ActivityFilter.DefaultPeriod; } search=""; selectedPair=PairOptions.FirstOrDefault();
            OnPropertyChanged(nameof(Search)); OnPropertyChanged(nameof(Show)); OnPropertyChanged(nameof(Period)); OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); });
        RetryFeed = Command(() => { LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString()); RefreshFeed(); });
        _released = released;
        Pairs = [];
        Notices = released == null ? null : new NoticesViewModel(released, dialogs,external,hasPicker:false,settings:settings)
            { PreviewPairs = () => feedOpen && ShowingNotices && HostUsable && !IsUpdating ? [.. Pairs.Where(p => Chosen(p.PairId)).Select(p => p.Status)] : [], Offers = OneClick, OpenPair = openPair };
        PauseResumeCommand = Bind(PauseResume, _ => CanAct);
        SyncAllCommand = Command(async () => { if (resolveDraft==null || await resolveDraft()) LastOutcome = await SyncAllCoordinator.RepairSyncingPairs(_released!,Pairs.Select(p=>p.Status).ToArray()); }, () => CanAct);
        OpenSyncSharkCommand = Command(openMain);
        QuitCommand = Command(async () => { if(resolveDraft==null || await resolveDraft()) quit(); });
        SyncNowPair = released == null ? Bind(_=>Task.CompletedTask,_=>false) :
            PairActions.PairAction(released,value=>(value as TrayPairItem)?.Status,RecordOutcome,resolveDraft,()=>HostUsable && !IsStarting,()=>CanAct);
        foreach (var changing in new[] { SyncNowPair, PauseResumeCommand, SyncAllCommand })
            changing.CanExecuteChanged += (_, _) => UpdateCanAct();
    }

    private readonly Func<string,Task> openPairById;
    private RunLineRowViewModel Row(HistoryRow row, PairInfo? pair)
    {
        var shown = new RunLineRowViewModel(row.Line, new(row.Line.Pair!, row.PairName), row.Run);
        if (!row.Line.IsWorking) shown.OpenPairCommand = Command(() => openPairById(row.Line.Pair!));
        return shown.WithPathActions(pair?.Definition, external);
    }
    private bool reading;
    public bool Reading { get => reading; private set => SetProperty(ref reading,value); }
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
    public string? FeedError { get => feedError; private set { if (SetProperty(ref feedError,value)) OnPropertyChanged(nameof(HeaderStatus)); } }
    public string HeaderStatus => FeedError ?? StateText;
    public ActivityChoices Choices { get; }
    /// <summary>Whether a filter the shown list applies is set: notices apply only the pair and the search.</summary>
    public bool FilterActive => Search.Length != 0 || (ShowingNotices ? !string.IsNullOrEmpty(SelectedPair?.PairId) : Choices.Active || ActivityFilter.IsActive(Show, Period, SelectedPair?.PairId));
    public string Show { get => show; set { if (SetProperty(ref show,value)) { OnPropertyChanged(nameof(FilterActive)); if (!ShowingNotices) ApplyFilter(); } } }
    public string Period { get => period; set { if (SetProperty(ref period,value)) { OnPropertyChanged(nameof(FilterActive)); if (!ShowingNotices) ApplyFilter(); } } }
    public string Search { get => search; set { if (SetProperty(ref search,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public PairOption? SelectedPair { get => selectedPair; set { if (SetProperty(ref selectedPair,value)) { OnPropertyChanged(nameof(FilterActive)); ApplyFilter(); } } }
    public IReadOnlyList<PairOption> PairOptions { get; private set; } = [];
    private void ApplyFilter() { if (feedOpen) RefreshFeed(); }
    private bool Chosen(string id) => string.IsNullOrEmpty(SelectedPair?.PairId) || SelectedPair.PairId == id;

    private readonly IExternalActions external;
    internal TimeProvider Clock {get;init;} = TimeProvider.System;

    internal (int First,int Count) Viewport;

    internal void SetFeedOpen(bool open)
    {
        feedOpen = open;
        RefreshFeed();
    }

    // Reads the shown list again. A hidden Activity list only pauses; one the host cannot serve is emptied.
    private void RefreshFeed()
    {
        // Changing the notice search already refreshes its preview.
        if (Notices is {} notices)
        {
            if (notices.Search != Search) notices.Search = Search;
            else notices.Refresh();
        }
        if (HostUsable && !IsUpdating && (!feedOpen || ShowingNotices)) feed.Pause();
        else feed.Load();
        ShowFeedState();
    }

    private TrayFeedInput? FeedInput()
    {
        if (!readable || !feedOpen || ShowingNotices || !HostUsable || IsUpdating || IsStarting || Pairs.Count == 0) return null;
        var (since, until) = ActivityFilter.Bounds(Clock.GetLocalNow().Date, ActivityFilter.Days(Period));
        var account = Pairs[0].Status.Definition.ConnectionId;
        return new(new(ActivityRead.Open, new(since, until, Show, Search, [.. Choices.SelectedOperations], [.. Choices.SelectedTypes]),
            Pairs.All(p => p.Status.Definition.ConnectionId == account) ? account : null,
            SelectedPair?.PairId is { Length: > 0 } id ? id : null), [.. Pairs.Select(p => p.Status)], Viewport);
    }

    private void ShowFeedState()
    {
        Reading = feed.Reading;
        FeedError = !feedOpen || IsUpdating ? null
            : !HostUsable || (ShowingNotices ? Notices == null : !readable) ? ClientText.Get(ClientKey.Unavailable)
            : !ShowingNotices && feed.Unreadable ? ClientText.Get(ClientKey.ActivityUnreadable) : null;
    }

    // The flyout hides when a dialog opens, so its rows offer only the one-click actions; the rest are on the Notices page.
    private static readonly string[] OneClick = [NoticeOffer.Retry, NoticeOffer.Ignore];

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
    public string MenuStateLine => IsUpdating ? StateText : HasError ? ErrorMessage! : HasLastOutcome ? ClientText.Format(ClientKey.TrayMenuFormat, StateText, LastOutcome) : StateText;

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
    public string? DisabledReason => CanAct ? null : ClientText.Get(ClientKey.DisabledReason);

    /// <summary>Whether everything is paused.</summary>
    public bool GlobalPaused { get; private set; }

    /// <summary>The Pause / Resume label.</summary>
    public string PauseResumeText => GlobalPaused
        ? ClientText.Get(ClientKey.ResumeAll)
        : ClientText.Get(ClientKey.PauseAll);

    /// <summary>The Pause / Resume command glyph name.</summary>
    public string PauseResumeGlyph => GlobalPaused ? "play" : "pause";

    /// <summary>Pauses or resumes everything.</summary>
    public AsyncRelayCommand PauseResumeCommand { get; }

    /// <summary>Repair for every pair that is on among the pairs shown.</summary>
    public AsyncRelayCommand SyncAllCommand { get; }

    /// <summary>The shell's chosen account name, read when the menu opens; null for all accounts.</summary>
    internal Func<string?> Account { get; init; } = () => null;

    /// <summary>The Repair All label: it names the chosen account when the shown pairs are one account's.</summary>
    public string SyncAllText => Account() is {} account ? ClientText.Format(ClientKey.PairAccountFormat, ClientText.Get(ClientKey.SyncAllNow), account) : ClientText.Get(ClientKey.SyncAllNow);

    /// <summary>Opens the main window.</summary>
    public AsyncRelayCommand OpenSyncSharkCommand { get; }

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
        refresh |= ListPairs(status, starting, scoped);
        var oldCount=NoticeCount;
        NoticeCount = hostUsable && status.Reply.IsOk() ? PairStateMapper.NoticeCount(scoped) : null;
        if (!BellVisible) ShowingNotices = false;
        OnPropertyChanged(nameof(NoticeCount)); OnPropertyChanged(nameof(BellVisible));
        GlobalPaused = PairStateMapper.AllPaused(status.Pairs);
        var state = TrayStateMapper.Map(status, starting);
        refresh |= (state == TrayState.Updating) != (State == TrayState.Updating);
        ApplyState(!hostUsable && state == TrayState.Watching ? TrayState.Unreachable : state, status.Pairs);
        // A notice can change, or another can take its place, while the number stays, so shown notices are read at every status.
        if (feedOpen && (refresh || feed.RunChanged || ShowingNotices || oldCount != NoticeCount && !BellVisible)) RefreshFeed();
        else feed.FollowFiles();
        OnPropertyChanged(nameof(GlobalPaused));
        OnPropertyChanged(nameof(PauseResumeText));
        OnPropertyChanged(nameof(PauseResumeGlyph));
        UpdateCanAct();
        RaiseCommandStates();
    }

    internal void RefreshActivity(StatusRead status,bool starting,IReadOnlyCollection<PairInfo> scoped) {
        int i=0;
        foreach(var row in scoped) {
            var state=TrayStateMapper.Map(status,starting,[row]);
            if(Pairs[i].State!=state || Pairs[i].Status.Activity!=row.Activity) Pairs[i]=new(row,state);
            i++;
        }
        ApplyState(TrayStateMapper.Map(status,starting),status.Pairs);
        feed.FollowFiles();
    }

    private void ApplyState(TrayState state, IReadOnlyList<PairInfo>? pairs = null)
    {
        State = state;
        var text = PairStateMapper.StateText(state);
        StateText = text;
        Tooltip = ClientText.Format(ClientKey.SyncSharkTrayFormat, TooltipText(state, text, pairs));
    }

    private static string TooltipText(TrayState state, string fallback, IReadOnlyList<PairInfo>? pairs)
    {
        if (state is not (TrayState.Working or TrayState.Waiting)) return fallback;
        var pair = pairs?.FirstOrDefault(p => p.Running && p.Activity is {} a && PairStateMapper.ActivityState(a.Kind) == state);
        return pair?.Activity is {} activity ? HomeActivityCard.From(activity, pair, DateTimeOffset.Now, ClientText.Format(ClientKey.ThisDevice, DesktopText.Device), DesktopText.Device, nameInTitle: true).Headline
            : state == TrayState.Working ? ClientText.Get(ClientKey.HomeLiveUnavailable) : fallback;
    }

    // Lists the shown pairs and keeps the pair filter's choices in step with them; true when the choices changed.
    private bool ListPairs(StatusRead status, bool starting, IReadOnlyCollection<PairInfo> scoped)
    {
        Pairs.Clear();
        if (status.Reply.IsOk()) foreach (var pair in scoped) Pairs.Add(new TrayPairItem(pair, TrayStateMapper.Map(status, starting, [pair])));
        var selected = SelectedPair?.PairId;
        var options = PairOption.For(PairOptions, [.. Pairs.Select(p => p.Status)], selected, includeAll: true);
        if (ReferenceEquals(options, PairOptions)) return false;
        PairOptions = options; OnPropertyChanged(nameof(PairOptions));
        selectedPair = options.FirstOrDefault(p => p.PairId == selected) ?? options.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedPair)); OnPropertyChanged(nameof(FilterActive));
        return true;
    }

    /// <summary>Repair for one pair from its tray submenu.</summary>
    public AsyncRelayCommand SyncNowPair { get; }

    /// <summary>Stops listening to live lines.</summary>
    public void Dispose() => feed.Dispose();

    private async Task PauseResume(object? duration)
    {
        RecordOutcome(await PairActions.Pause(_released!, null, !GlobalPaused, dialogs, duration));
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
