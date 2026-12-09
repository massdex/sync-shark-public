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
    private StatusRead lastStatus = new(new(ApiResult.Unavailable), null, []);
    private readonly NavigationItem filesItem;
    private readonly Files.FilesViewModel filesPage;
    private readonly Home.HomeViewModel homePage;
    private bool windowShown;
    internal void WindowShown(bool shown)
    {
        windowShown=shown;
        var page=shown && !_disposed ? CurrentViewModel : null;
        homePage.ShowActivity(page==homePage);
        filesPage.SetVisible(page==filesPage);
    }
    private readonly Notices.NoticesViewModel noticesPage;
    private sealed class AccountHost(IStructuredHost source, Func<string> account) : IStructuredHost
    {
        public string? UnavailableReason => source.UnavailableReason;
        public event Action? Changed { add => source.Changed += value; remove => source.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => account() is { Length: > 0 } id ? source.Pairs.Where(p => p.Definition.ConnectionId == id).ToArray() : source.Pairs;
        public Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => source.StreamAsync(method,input,output,ct);
        public Task<ApiResult> RepairAsync(RepairPair pair, Action<RunLine> progress, CancellationToken ct) => source.RepairAsync(pair,progress,ct);
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) => source.Call(method,input,ct);
    }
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
    private TaskCompletionSource? _refreshing;
    private bool _refreshPending;
    private bool _disposed;
    private bool _hostUsable;
    private IReadOnlyList<PairInfo> statusPairs = [];
    private HostStartResult? _pendingStartResult;
    private readonly FreshnessGate _statusFreshness;

    /// <summary>Creates the shell with its services and builds the workspace and tray.</summary>
    public ShellViewModel(IHostClient host, IUiDispatcher dispatcher, IDialogService dialogs,
        IExternalActions external, IStructuredHost released, ThemeService? themes = null, bool fixture=false)
    {
        _host = host; releaseHost = released;
        _dispatcher = dispatcher;
        _statusFreshness = new FreshnessGate(dispatcher);
        Runs = new RunsViewModel(host, dispatcher, released,fixture) { External = external };
        var runsItem = new NavigationItem(DesktopText.Get("ActivityTab"), "activity", Runs);
        released.Changed += OnReleasedChanged;
        var scoped = new AccountHost(released, () => SelectedAccountId);
        var notices = noticesPage = new Notices.NoticesViewModel(scoped, dialogs, external);
        // One read: navigating to the page refreshes it; when it is already shown, refresh it here.
        void OpenNotices(string? id) { notices.ShowVisible(released.Pairs.FirstOrDefault(p => p.Definition.Id == id)); if (CurrentViewModel == notices) notices.Refresh(); else SelectView(notices); }
        var connections = Accounts = new Connections.ConnectionsViewModel(released, external, () => SelectedAccountId);
        filesPage=new(released,Accounts,external,()=>SelectView(connections),()=>SelectedAccountId=string.Empty);
        filesItem=new(DesktopText.Get("FilesTab"),"folder",filesPage);
        Accounts.PropertyChanged += (_, e) =>
        {
            if(e.PropertyName is nameof(Accounts.Rows) or nameof(Accounts.ReadFailure) or nameof(Accounts.Reading))filesPage.AccountsChanged();
            if (e.PropertyName != nameof(Accounts.Names)) return;
            if (!Accounts.Names.ContainsKey(SelectedAccountId)) SelectedAccountId = string.Empty;
            OnPropertyChanged(nameof(AccountOptions));
            OnPropertyChanged(nameof(SelectedAccountId));
        };
        var pairs = new PairsViewModel(scoped, dialogs, external, connections);
        PairsPage = pairs;
        Tray = new TrayViewModel(host, dispatcher, released, OpenMainWindow, OpenRuns, OpenPairFromTray,
            () => QuitRequested?.Invoke(), PairsPage.ResolveDraft,fixture) {External=external};
        Navigation = new() { runsItem, new(DesktopText.Get("Pairs"), "folder", pairs) };
        var home = homePage = new Home.HomeViewModel(scoped, id => { SelectView(pairs); pairs.SelectPair(id); }, id => { SelectView(Runs, id); }, OpenNotices, (id, show, period, kind) => { Runs.SetHomeFilters(show, period, kind); SelectView(Runs, id); }, reader: host) {External=external};
        Navigation.Insert(0, new(DesktopText.Get("HomePage"), NavGlyph.home.ToString(), home));
        Navigation.Add(new(DesktopText.Get("NoticesPage"), NavGlyph.attention.ToString(), notices));
        Navigation.Add(new(DesktopText.Get("ConnectionsPage"), NavGlyph.cloud.ToString(), connections));
        if (themes != null) Navigation.Add(new(DesktopText.Get("SettingsPage"), NavGlyph.settings.ToString(), new Settings.SettingsViewModel(themes, released)));
        _selectedNavigation = Navigation[0]; _currentViewModel = home; home.Refresh();
        navigate = Bind(async item => {
            var (value,pairId)=item is ValueTuple<NavigationItem,string> request ? request : ((NavigationItem)item!,null);
            await Navigate(value,pairId,null);
        },item => item is NavigationItem or ValueTuple<NavigationItem,string>);
        HideWindow = Bind(async hide => { if (await PairsPage.ResolveDraft()) ((Action)hide!)(); },hide=>hide is Action);
        Tray.ConnectionsPage = Command(() => { SelectView(connections); ShowWindowRequested?.Invoke(); });
        Tray.PairNoticesPage = Command<TrayPairItem>(pair => { OpenNotices(pair.PairId); ShowWindowRequested?.Invoke(); });
        if (themes != null)
        {
            var settings = Navigation.Single(n => n.ViewModel is Settings.SettingsViewModel).ViewModel;
            Tray.SettingsPage = Command(() => { SelectView(settings); ShowWindowRequested?.Invoke(); });
        }
        StartHostCommand = Command(async () => await StartHostInternalAsync(),
            () => !IsStarting && ShowStartButton);
        CheckAgainCommand = Command(() => RefreshAsync(true), () => !IsStarting);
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
    /// <summary>The account directory shared by the workspace selectors.</summary>
    public Connections.ConnectionsViewModel Accounts { get; }

    /// <summary>The sidebar entries.</summary>
    public ObservableCollection<NavigationItem> Navigation { get; }

    private readonly AsyncRelayCommand navigate;
    public Settings.SettingsViewModel? Settings => Navigation.Select(n => n.ViewModel).OfType<Settings.SettingsViewModel>().FirstOrDefault();
    private string selectedAccountId = string.Empty;
    /// <summary>The empty ID means all accounts; page selection is not an account action.</summary>
    public string SelectedAccountId
    {
        get => selectedAccountId;
        set
        {
            if (value == null || !SetProperty(ref selectedAccountId, value)) return;
            Accounts.ScopeChanged();
            filesPage.Scope(value);
            Tray.ApplyStatus(lastStatus with { Pairs = statusPairs }, IsStarting, _hostUsable, SelectedAccountId);
            if (CurrentViewModel == homePage) homePage.Refresh();
            if (CurrentViewModel == noticesPage) noticesPage.Refresh();
            PairsPage.Refresh(false);
            Runs.OperationCategory = null;
            if (CurrentViewModel == Runs) _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true);
        }
    }
    /// <summary>Connected accounts keyed by ID, independent of the pair or account selected for an action.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => Accounts.Names.Prepend(new(string.Empty, DesktopText.Get("AllAccounts")));
    private IReadOnlyCollection<PairInfo> ScopedPairs => SelectedAccountId.Length == 0 ? statusPairs :
        statusPairs.Where(p => p.Definition.ConnectionId == SelectedAccountId).ToArray();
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
        if (_hostUsable) await Accounts.LoadAccounts();
        IsConnecting = false;
    }

    /// <summary>Reads status and applies it; signals during a read coalesce into one more read.</summary>
    public async Task RefreshAsync(bool refreshHistory=false)
    {
        if (_refreshing is {} running)
        {
            _refreshPending = true;
            await running.Task;
            return;
        }

        var done = _refreshing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        long generation = _statusFreshness.Generation;
        try
        {
            do
            {
                _refreshPending = false;
                generation = _statusFreshness.Advance();
                var status = await _host.GetStatusAsync(CancellationToken.None);
                _statusFreshness.Apply(generation, status, s=>ApplyStatus(s,refreshHistory));
                if (_hostUsable && refreshHistory) _ = Accounts.LoadAccounts();
                refreshHistory=false;
            }
            while (_refreshPending);
        }
        catch (Exception exception)
        {
            _statusFreshness.Apply(generation, exception, ApplyStatusFailure);
        }
        finally
        {
            _refreshing = null;
            done.TrySetResult();
        }
    }

    private void ApplyStatusFailure(Exception exception)
    {
        ErrorMessage = exception.Message;
        SetHostUsable(false);
        _pendingStartResult = null;
        BannerText = null;
        StatusRead unavailable=new(new(ApiResult.Unknown),null,[]);
        statusPairs = [];
        lastStatus = unavailable;
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting);
        Tray.ApplyStatus(unavailable, false, false);
        if(Runs.CanAct) _=Runs.ApplyPairsAsync([],false);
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
        WindowShown(false);
        homePage.StopHistory();
        (_host as IDisposable)?.Dispose();
        Runs.Dispose();
        Tray.Dispose();
    }

    private void ApplyStatus(StatusRead status,bool refreshHistory)
    {
        IsConnecting = false;
        PairsPage.Refresh();
        if(CurrentViewModel is Notices.NoticesViewModel notices) notices.Refresh();
        Accounts.Refresh();
        var connection = HostConnectionStateMapper.Map(status);
        var hostUsable = HostConnectionStateMapper.IsUsable(connection);
        SetHostUsable(hostUsable);
        StatusRead consumerStatus = !hostUsable
            ? status with { Pairs = [] }
            : status;
        statusPairs = consumerStatus.Pairs;
        lastStatus = status;
        bool filesAvailable=hostUsable && status.Host is {} hostInfo && HostMethods.Required.All(hostInfo.Methods.Contains);
        if(filesAvailable && !Navigation.Contains(filesItem))Navigation.Insert(Navigation.IndexOf(Navigation.Single(n=>n.ViewModel==PairsPage))+1,filesItem);
        else if(!filesAvailable && Navigation.Contains(filesItem)){if(CurrentViewModel==filesPage)SelectView(homePage);Navigation.Remove(filesItem);}
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting);
        Tray.ApplyStatus(consumerStatus, IsStarting, hostUsable, SelectedAccountId);
        if(CurrentViewModel==Runs || Runs.CanAct && (!hostUsable || IsStarting)) _=Runs.ApplyPairsAsync(ScopedPairs,hostUsable && !IsStarting,refreshHistory);
        OnPropertyChanged(nameof(ActivityRetryVisible));

        if (!hostUsable && _pendingStartResult is { } pending &&
            pending.Status is not (HostStartStatus.Ready or HostStartStatus.ReadyButRefused or HostStartStatus.Updating) &&
            connection is not (HostConnectionState.Incompatible or HostConnectionState.StartupRefused or
                HostConnectionState.NotTrusted or HostConnectionState.Updating))
        {
            ApplyStartResult(pending);
            return;
        }

        if (connection == HostConnectionState.Incompatible)
        {
            ShowConnectionPanel = true;
            ConnectionTitle = DesktopText.Get("ConnectionIncompatibleTitle");
            ConnectionDetail = (status.Host?.Reason??status.Reply.Reason);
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
            BannerText = status.Host?.Reason;
            return;
        }

        if (connection != HostConnectionState.Connected)
        {
            ShowConnectionPanel = true;
            ShowStartButton = connection == HostConnectionState.NotRunning;
            ShowCheckAgainButton = connection == HostConnectionState.NoAnswer;
            ConnectionTitle = connection switch
            {
                HostConnectionState.Updating => DesktopText.Get("UpdateInProgress"),
                HostConnectionState.NotRunning => DesktopText.Get("ConnectionNotRunningTitle"),
                HostConnectionState.NoAnswer => DesktopText.Get("ConnectionNoAnswerTitle"),
                HostConnectionState.NotTrusted => DesktopText.Get("ConnectionNotTrustedTitle"),
                HostConnectionState.Incompatible =>
                    (status.Host?.Reason??status.Reply.Reason) ?? DesktopText.Get("ConnectionVersionMismatchText"),
                _ => DesktopText.Get("ConnectionNoAnswerTitle"),
            };
            ConnectionDetail = connection switch
            {
                HostConnectionState.NotRunning => DesktopText.Get("ConnectionNotRunningDetail"),
                HostConnectionState.NoAnswer => status.Host?.State == HostInfo.Starting ? DesktopText.Get("StartingHint") : DesktopText.Get("ConnectionNoAnswerDetail"),
                HostConnectionState.NotTrusted => null,
                HostConnectionState.Incompatible =>
                    (status.Host?.Reason??status.Reply.Reason) ?? DesktopText.Get("ConnectionVersionMismatchText"),
                _ => null,
            };
            BannerText = null;
            return;
        }

        ShowConnectionPanel = false;
        ShowStartButton = false;
        ShowCheckAgainButton = false;
        BannerText = status.Host?.Reason;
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
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, true);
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

    private async Task<bool> Navigate(NavigationItem? value,string? pairId,(string Path,bool Folder)? scope)
    {
        if (_currentViewModel == PairsPage && !await PairsPage.ResolveDraft()) { OnPropertyChanged(nameof(SelectedNavigation)); return false; }
        if (value?.ViewModel == Runs && CurrentViewModel == Runs && (Runs.OperationCategory != null || scope != null))
        { Runs.OperationCategory = null; _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true, pairId,scope); }
        if (SetProperty(ref _selectedNavigation, value, nameof(SelectedNavigation)) && value is not null)
        {
            Runs.SetVisible(value.ViewModel==Runs);
            CurrentViewModel = value.ViewModel;
            OnPropertyChanged(nameof(ActivityRetryVisible));
            if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting,refreshNotices:true);
            WindowShown(windowShown);
            if (CurrentViewModel is Notices.NoticesViewModel notices) notices.Refresh();
            if (CurrentViewModel == Runs) _=Runs.ApplyPairsAsync(ScopedPairs,_hostUsable && !IsStarting,pairId!=null || scope!=null || !Runs.Reading,pairId,scope,keepRows:pairId==null && scope==null);
            if (CurrentViewModel == Accounts) await Accounts.LoadAccounts();
        }
        return true;
    }
    internal async Task<IReadOnlyList<PairInfo>> ReadCurrentPairsAsync()
    {
        await RefreshAsync();
        if (!_hostUsable) throw new InvalidOperationException(ConnectionDetail ?? DesktopText.Get("ConnectionFailedTitle"));
        return lastStatus.Pairs;
    }

    public async Task ShowItemHistory(string pairId,string relativePath,bool isFolder)
    {
        ShowWindowRequested?.Invoke();
        if (SelectedAccountId.Length!=0 && !ScopedPairs.Any(p=>p.Definition.Id==pairId)) SelectedAccountId=string.Empty;
        object target=relativePath.Length==0 ? PairsPage : Runs;
        var navigated = await Navigate(Navigation.Single(n=>n.ViewModel==target),pairId,relativePath.Length==0?null:(relativePath,isFolder));
        if (navigated && target==PairsPage) PairsPage.SelectPair(pairId);
    }

    private void SelectView(object viewModel,string? pairId=null)
    {
        var item = Navigation.FirstOrDefault(entry => ReferenceEquals(entry.ViewModel, viewModel));
        if (item is not null)
        {
            if(pairId==null) SelectedNavigation=item; else navigate.Execute((item,pairId));
        }
    }

    private void OnReleasedChanged() => _dispatcher.Invoke(() => _ = RefreshAsync());

    private void OnHostChanged(object? sender, EventArgs e)
    {
        OnReleasedChanged();
    }
}
