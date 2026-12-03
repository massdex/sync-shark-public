using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>
/// The window shell: the workspace pages, the shared connection state, the startup banner and the
/// host-change refresh loop. It owns no product state; everything shown comes from one status read.
/// </summary>
public sealed class ShellViewModel : ViewModelBase, IWorkspace
{
    private readonly IHostClient _host;
    private readonly IStructuredHost releaseHost;
    private readonly IUiDispatcher _dispatcher;
    private NavigationItem? _selectedNavigation;
    private object? _currentViewModel;
    private bool _isConnecting = true;
    private bool _isStarting;
    private bool _showConnectionPanel;
    private string? _connectionTitle;
    private string? _connectionDetail;
    private bool _showStartButton;
    private bool _showCheckAgainButton;
    private string? _bannerText;
    private bool _refreshing;
    private bool _refreshPending;
    private bool _disposed;
    private bool _hostUsable;
    private HostStartResult? _pendingStartResult;
    private readonly FreshnessGate _statusFreshness;

    /// <summary>Creates the shell with its services and builds the workspace and tray.</summary>
    public ShellViewModel(IHostClient host, IUiDispatcher dispatcher, IDialogService dialogs,
        IExternalActions external, IStructuredHost released, ThemeService? themes = null)
    {
        _host = host; releaseHost = released;
        _dispatcher = dispatcher;
        _statusFreshness = new FreshnessGate(dispatcher);
        Runs = new RunsViewModel(host, dispatcher, released);
        var runsItem = new NavigationItem(DesktopText.Get("ActivityTab"), "activity", Runs);
        released.Changed += OnReleasedChanged;
        var notices = new Notices.NoticesViewModel(released, dialogs);
        var connections = new Connections.ConnectionsViewModel(released);
        var pairs = new PairsViewModel(released, dialogs, external, connections);
        PairsPage = pairs;
        Tray = new TrayViewModel(host, dispatcher, released, OpenMainWindow, OpenRuns, OpenPairFromTray,
            () => { if (PairsPage.ResolveDraft()) QuitRequested?.Invoke(); }, PairsPage.ResolveDraft);
        Navigation = new() { runsItem, new(DesktopText.Get("NavFolderPairs"), "folder", pairs) };
        var home = new Home.HomeViewModel(released, id => { SelectView(pairs); pairs.SelectPair(id); }, id => { SelectView(Runs); if (id != null) Runs.SelectPair(id); }, id => { notices.Pair = released.Pairs.FirstOrDefault(p => p.Id == id); SelectView(notices); });
        Navigation.Insert(0, new(DesktopText.Get("HomePage"), NavGlyph.home.ToString(), home));
        Navigation.Add(new(DesktopText.Get("NeedsAttentionTab"), NavGlyph.attention.ToString(), notices));
        Navigation.Add(new(DesktopText.Get("ConnectionsPage"), NavGlyph.cloud.ToString(), connections));
        if (themes != null) Navigation.Add(new(DesktopText.Get("SettingsPage"), NavGlyph.settings.ToString(), new Settings.SettingsViewModel(themes)));
        _selectedNavigation = Navigation[0]; _currentViewModel = home; home.Refresh();
        navigate = Command<NavigationItem>(value => {
            if (_currentViewModel == PairsPage && !PairsPage.ResolveDraft()) { OnPropertyChanged(nameof(SelectedNavigation)); return; }
            if (SetProperty(ref _selectedNavigation, value, nameof(SelectedNavigation)) && value is not null)
            {
                CurrentViewModel = value.ViewModel;
                OnPropertyChanged(nameof(ActivityRetryVisible));
                if (CurrentViewModel is Home.HomeViewModel home) home.Refresh();
                if (CurrentViewModel is Notices.NoticesViewModel notices) notices.Refresh();
                if (CurrentViewModel == connections) connections.Refresh();
            }
        });
        HideWindow = Command<Action>(hide => { if (PairsPage.ResolveDraft()) hide(); });
        ConnectionsPage = Command(() => SelectView(connections));
        Tray.ConnectionsPage = Command(() => { SelectView(connections); ShowWindowRequested?.Invoke(); });
        if (themes != null)
        {
            var settings = Navigation.Single(n => n.ViewModel is Settings.SettingsViewModel).ViewModel;
            Tray.SettingsPage = Command(() => { SelectView(settings); ShowWindowRequested?.Invoke(); });
        }
        StartHostCommand = Command(async () => await StartHostInternalAsync(),
            () => !IsStarting && ShowStartButton);
        CheckAgainCommand = Command(RefreshAsync, () => !IsStarting);
        host.HostChanged += OnHostChanged;
    }

    /// <summary>Raised when the tray asks for the window to come forward.</summary>
    public event Action? ShowWindowRequested;

    /// <summary>Raised when the user chooses Quit; the host keeps syncing.</summary>
    public event Action? QuitRequested;

    /// <summary>The Runs screen.</summary>
    public RunsViewModel Runs { get; }

    /// <summary>The tray state and actions.</summary>
    public TrayViewModel Tray { get; }

    /// <summary>The released pair editor whose unsaved draft guards navigation and quit.</summary>
    public PairsViewModel PairsPage { get; }
    /// <summary>Opens the workspace page for connection IDs.</summary>
    public AsyncRelayCommand? ConnectionsPage { get; }

    /// <summary>The sidebar entries.</summary>
    public ObservableCollection<NavigationItem> Navigation { get; }

    private readonly AsyncRelayCommand navigate;
    /// <summary>Resolve edits before hiding the window.</summary>
    public AsyncRelayCommand HideWindow { get; }

    /// <summary>The selected sidebar entry.</summary>
    public NavigationItem? SelectedNavigation
    {
        get => _selectedNavigation;
        set
        {
            navigate.Execute(value);
        }
    }

    /// <summary>The screen shown in the content area.</summary>
    public object? CurrentViewModel
    {
        get => _currentViewModel;
        private set => SetProperty(ref _currentViewModel, value);
    }

    /// <summary>Whether the first status read is running.</summary>
    public bool IsConnecting
    {
        get => _isConnecting;
        private set
        {
            if (SetProperty(ref _isConnecting, value))
            {
                OnPropertyChanged(nameof(IsInteractionEnabled));
                OnPropertyChanged(nameof(ActivityRetryVisible));
            }
        }
    }

    /// <summary>Whether the Desktop asked the host to start and it has not answered.</summary>
    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (SetProperty(ref _isStarting, value))
            {
                OnPropertyChanged(nameof(IsInteractionEnabled));
                OnPropertyChanged(nameof(ActivityRetryVisible));
            }
        }
    }

    /// <summary>Whether the connection panel replaces the screens.</summary>
    public bool ShowConnectionPanel
    {
        get => _showConnectionPanel;
        private set
        {
            if (SetProperty(ref _showConnectionPanel, value))
            {
                OnPropertyChanged(nameof(IsInteractionEnabled));
                OnPropertyChanged(nameof(ActivityRetryVisible));
            }
        }
    }

    /// <summary>The reachability title.</summary>
    public string? ConnectionTitle
    {
        get => _connectionTitle;
        private set => SetProperty(ref _connectionTitle, value);
    }

    /// <summary>The reachability detail.</summary>
    public string? ConnectionDetail
    {
        get => _connectionDetail;
        private set => SetProperty(ref _connectionDetail, value);
    }

    /// <summary>Whether Start Sync Shark applies.</summary>
    public bool ShowStartButton
    {
        get => _showStartButton;
        private set
        {
            if (SetProperty(ref _showStartButton, value))
            {
                StartHostCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Whether Check again applies.</summary>
    public bool ShowCheckAgainButton
    {
        get => _showCheckAgainButton;
        private set
        {
            if (SetProperty(ref _showCheckAgainButton, value))
            {
                CheckAgainCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The host's startup refusal or warning banner, or a compatibility message.</summary>
    public string? BannerText
    {
        get => _bannerText;
        private set
        {
            if (SetProperty(ref _bannerText, value))
            {
                OnPropertyChanged(nameof(HasBanner));
            }
        }
    }

    /// <summary>Whether a banner is shown.</summary>
    public bool HasBanner => !string.IsNullOrEmpty(_bannerText);

    /// <summary>Whether Activity can offer its read-only retry while mutations are disabled.</summary>
    public bool ActivityRetryVisible => CurrentViewModel == Runs && Runs.Unavailable && !IsConnecting && !ShowConnectionPanel && !IsStarting;

    /// <summary>Whether changing actions are enabled for the workspace.</summary>
    public bool IsInteractionEnabled => !IsConnecting && !IsStarting && !ShowConnectionPanel && _hostUsable;

    /// <summary>Starts an absent host.</summary>
    public AsyncRelayCommand StartHostCommand { get; }

    /// <summary>Reads status again.</summary>
    public AsyncRelayCommand CheckAgainCommand { get; }

    /// <summary>Performs the first status read; the window shows Connecting until it ends.</summary>
    public async Task LoadAsync()
    {
        IsConnecting = true;
        await RefreshAsync();
        IsConnecting = false;
    }

    /// <summary>Reads status and applies it; signals during a read coalesce into one more read.</summary>
    public async Task RefreshAsync()
    {
        if (_refreshing)
        {
            _refreshPending = true;
            return;
        }

        _refreshing = true;
        long generation = _statusFreshness.Generation;
        try
        {
            do
            {
                _refreshPending = false;
                generation = _statusFreshness.Advance();
                var reply = releaseHost.Execute("status");
                var status = await _host.GetStatusAsync(CancellationToken.None);
                if (status.Reachability is not (HostReachability.NotTrusted or HostReachability.VersionMismatch))
                {
                    if (!reply.Succeeded) status = status with
                    {
                        StartupNotice = HostOutcomeText.Display(reply), StartupRefused = reply.State == ReplyState.Refused,
                        Reachability = reply.State switch
                        {
                            ReplyState.NotSent => HostReachability.NotRunning,
                            ReplyState.Refused => HostReachability.Ok,
                            _ => HostReachability.NoAnswer,
                        },
                    };
                    else status = status with { Pairs = releaseHost.Pairs.Select(p => ProjectPair(p,status.Pairs.FirstOrDefault(x => x.PairId == p.Id))).ToArray() };
                }
                _statusFreshness.Apply(generation, status, ApplyStatus);
            }
            while (_refreshPending);
        }
        catch (Exception exception)
        {
            _statusFreshness.Apply(generation, exception, ApplyStatusFailure);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyStatusFailure(Exception exception)
    {
        ErrorMessage = exception.Message;
        SetHostUsable(false);
        _pendingStartResult = null;
        BannerText = null;
        var unavailable = new HostStatusResult(HostReachability.NoAnswer, null, null, false, false,
            HostCompatibility.Compatible, null, []);
        Tray.ApplyStatus(unavailable, false, false);
        Runs.ApplyStatus(unavailable, false, false);
        ShowConnectionPanel = true;
        ConnectionTitle = DesktopText.Get("ConnectionFailedTitle");
        ConnectionDetail = exception.Message;
        ShowStartButton = false;
        ShowCheckAgainButton = true;
    }

    /// <summary>Stops host signals and releases the screens' subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.HostChanged -= OnHostChanged;
        releaseHost.Changed -= OnReleasedChanged;
        Runs.Dispose();
        Tray.Dispose();
    }

    private void ApplyStatus(HostStatusResult status)
    {
        IsConnecting = false;
        var connection = HostConnectionStateMapper.Map(status);
        var hostUsable = HostConnectionStateMapper.IsUsable(connection);
        SetHostUsable(hostUsable);
        var consumerStatus = connection is HostConnectionState.Incompatible or HostConnectionState.StartupRefused
            ? status with { Reachability = HostReachability.NoAnswer, Pairs = [] }
            : status;
        Tray.ApplyStatus(consumerStatus, IsStarting, hostUsable);
        Runs.ApplyStatus(consumerStatus, IsStarting, hostUsable);
        OnPropertyChanged(nameof(ActivityRetryVisible));

        if (!hostUsable && _pendingStartResult is { } pending &&
            pending.Status is not (HostStartStatus.Ready or HostStartStatus.ReadyButRefused) &&
            connection is not (HostConnectionState.Incompatible or HostConnectionState.StartupRefused or
                HostConnectionState.NotTrusted))
        {
            ApplyStartResult(pending);
            return;
        }

        if (connection == HostConnectionState.Incompatible)
        {
            ShowConnectionPanel = true;
            ConnectionTitle = DesktopText.Get("ConnectionIncompatibleTitle");
            ConnectionDetail = status.CompatibilityMessage;
            ShowStartButton = false;
            ShowCheckAgainButton = false;
            BannerText = null;
            return;
        }

        if (connection == HostConnectionState.StartupRefused)
        {
            ShowConnectionPanel = false;
            ShowStartButton = false;
            ShowCheckAgainButton = false;
            BannerText = status.StartupNotice;
            return;
        }

        if (status.Reachability != HostReachability.Ok)
        {
            ShowConnectionPanel = true;
            ShowStartButton = status.Reachability == HostReachability.NotRunning;
            ShowCheckAgainButton = status.Reachability == HostReachability.NoAnswer;
            ConnectionTitle = status.Reachability switch
            {
                HostReachability.NotRunning => DesktopText.Get("ConnectionNotRunningTitle"),
                HostReachability.NoAnswer => DesktopText.Get("ConnectionNoAnswerTitle"),
                HostReachability.NotTrusted => DesktopText.Get("ConnectionNotTrustedTitle"),
                HostReachability.VersionMismatch =>
                    status.CompatibilityMessage ?? DesktopText.Get("ConnectionVersionMismatchText"),
                _ => DesktopText.Get("ConnectionNoAnswerTitle"),
            };
            ConnectionDetail = status.Reachability switch
            {
                HostReachability.NotRunning => DesktopText.Get("ConnectionNotRunningDetail"),
                HostReachability.NoAnswer => DesktopText.Get("ConnectionNoAnswerDetail"),
                HostReachability.NotTrusted => null,
                HostReachability.VersionMismatch =>
                    status.CompatibilityMessage ?? DesktopText.Get("ConnectionVersionMismatchText"),
                _ => null,
            };
            BannerText = null;
            return;
        }

        ShowConnectionPanel = false;
        ShowStartButton = false;
        ShowCheckAgainButton = false;
        BannerText = status.StartupRefused || !string.IsNullOrEmpty(status.StartupNotice)
            ? status.StartupNotice
            : null;
    }

    private void SetHostUsable(bool usable)
    {
        if (_hostUsable == usable)
        {
            return;
        }

        _hostUsable = usable;
        OnPropertyChanged(nameof(IsInteractionEnabled));
    }

    private async Task<HostStartResult> StartHostInternalAsync()
    {
        if (IsStarting)
        {
            return new HostStartResult(HostStartStatus.Failed, DesktopText.Get("HostStartInProgress"));
        }

        IsStarting = true;
        BannerText = null;
        Tray.SetStarting();
        HostStartResult result;
        try
        {
            result = await _host.StartHostAsync(CancellationToken.None);
            _pendingStartResult = result;
            HandleStartResult(result);
        }
        finally
        {
            IsStarting = false;
        }

        await RefreshAsync();
        _pendingStartResult = null;
        return result;
    }

    private void HandleStartResult(HostStartResult result)
    {
        switch (result.Status)
        {
            case HostStartStatus.Ready:
                break;
            case HostStartStatus.ReadyButRefused:
                BannerText = result.Message;
                break;
            case HostStartStatus.Uncertain:
                ApplyStartResult(result);
                break;
            case HostStartStatus.Failed:
                ApplyStartResult(result);
                break;
            case HostStartStatus.NotTrusted:
                ApplyStartResult(result);
                break;
            case HostStartStatus.Incompatible:
                ApplyStartResult(result);
                break;
        }
    }

    private void ApplyStartResult(HostStartResult result)
    {
        switch (result.Status)
        {
            case HostStartStatus.Uncertain:
                ShowConnectionPanel = true;
                ConnectionTitle = DesktopText.Get("StartUncertainTitle");
                ConnectionDetail = result.Message ?? DesktopText.Get("StartUncertainDetail");
                ShowStartButton = false;
                ShowCheckAgainButton = true;
                BannerText = null;
                break;
            case HostStartStatus.Failed:
                ShowConnectionPanel = true;
                ConnectionTitle = DesktopText.Get("ConnectionFailedTitle");
                ConnectionDetail = result.Message ?? DesktopText.Get("ConnectionFailedFallback");
                ShowStartButton = true;
                ShowCheckAgainButton = true;
                BannerText = null;
                break;
            case HostStartStatus.NotTrusted:
                ShowConnectionPanel = true;
                ConnectionTitle = DesktopText.Get("ConnectionNotTrustedTitle");
                ConnectionDetail = null;
                ShowStartButton = false;
                ShowCheckAgainButton = false;
                BannerText = null;
                break;
            case HostStartStatus.Incompatible:
                ShowConnectionPanel = true;
                ConnectionTitle = DesktopText.Get("ConnectionIncompatibleTitle");
                ConnectionDetail = result.Message;
                ShowStartButton = false;
                ShowCheckAgainButton = false;
                BannerText = null;
                break;
        }
    }

    private void OpenMainWindow()
    {
        SelectView(PairsPage);
        ShowWindowRequested?.Invoke();
    }

    private void OpenRuns()
    {
        SelectView(Runs);
        ShowWindowRequested?.Invoke();
    }

    private void OpenPairFromTray(string pairId)
    {
        SelectView(PairsPage); PairsPage.SelectPair(pairId);
        ShowWindowRequested?.Invoke();
    }

    private void SelectView(object viewModel)
    {
        var item = Navigation.FirstOrDefault(entry => ReferenceEquals(entry.ViewModel, viewModel));
        if (item is not null)
        {
            SelectedNavigation = item;
        }
    }

    private static PairStatus ProjectPair(ReleasedPair p, PairStatus? fixture)
    {
        var state = fixture == null ? null : !p.Enabled ? SyncState.Off : p.Paused ? SyncState.Paused : fixture.State;
        var policy = p.FirstSync switch { "pc" => FirstSyncRule.ThisPcWins, "dropbox" => FirstSyncRule.DropboxWins, _ => FirstSyncRule.NewestWins };
        return new(p.Id,p.Name,p.Account,p.Account,p.Local,p.Remote,policy,p.Enabled,state,p.Paused,p.Paused ? PauseScope.Pair : PauseScope.None,fixture?.LastRepairFinished,p.OpenNoticeCount,fixture?.WaitsForNoticeDecision,fixture?.ChangesWaitingToThisPc,fixture?.ChangesWaitingToDropbox);
    }
    private void OnReleasedChanged() => _dispatcher.Invoke(() => _ = RefreshAsync());

    private void OnHostChanged(object? sender, EventArgs e)
    {
        OnReleasedChanged();
    }
}
