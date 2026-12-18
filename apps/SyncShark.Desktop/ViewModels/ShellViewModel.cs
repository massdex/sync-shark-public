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
public sealed partial class ShellViewModel : ViewModelBase, IWorkspace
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
        Runs.ProgressVisible=page==Runs;
        Runs.SampleVisible();
        filesPage.SetVisible(page==filesPage && filesItem.IsEnabled);
    }
    private readonly Notices.NoticesViewModel noticesPage;
    private sealed class AccountHost(IStructuredHost source, Func<string> account) : IStructuredHost
    {
        public string? UnavailableReason => source.UnavailableReason;
        /// <inheritdoc/>
        public Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() => source.BindNoticeAction();
        public event Action? Changed { add => source.Changed += value; remove => source.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => InAccount(source.Pairs, account());
        public Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => source.StreamAsync(method,input,output,ct);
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
    private Task _accountRead = Task.CompletedTask;
    private bool _disposed;
    private bool _hostUsable;
    private IReadOnlyList<PairInfo> StatusPairs => _hostUsable ? lastStatus.Pairs : [];
    private HostStartResult? _pendingStartResult;
    private readonly FreshnessGate _statusFreshness;

    /// <summary>Creates the shell with its services and builds the workspace and tray.</summary>
    public ShellViewModel(IHostClient host, IUiDispatcher dispatcher, IDialogService dialogs,
        IExternalActions external, IStructuredHost released, ThemeService? themes = null, bool fixture=false)
    {
        _host = host; releaseHost = released;
        _dispatcher = dispatcher;
        _statusFreshness = new FreshnessGate(dispatcher);
        Runs = new RunsViewModel(host, dispatcher, released,fixture) { External = external, Account = () => SelectedAccountId };
        var runsItem = new NavigationItem(DesktopText.Get("ActivityTab"), "activity", Runs);
        var scoped = new AccountHost(released, () => SelectedAccountId);
        var notices = noticesPage = new Notices.NoticesViewModel(scoped, dialogs, external) { IsShown = () => _hostUsable && CurrentViewModel == noticesPage && releaseHost.UnavailableReason == null };
        // One read: navigating to the page refreshes it; when it is already shown, refresh it here.
        void OpenNotices(string? id) { notices.ShowVisible(released.Pairs.FirstOrDefault(p => p.Definition.Id == id)); if (_hostUsable && CurrentViewModel == notices) notices.Refresh(); else SelectView(notices); }
        var connections = Accounts = new Connections.ConnectionsViewModel(released, external, () => SelectedAccountId);
        filesPage=new(released,Accounts,external,()=>SelectView(connections),()=>SelectedAccountId=string.Empty,dialogs);
        filesItem=new(DesktopText.Get("FilesTab"),"folder",filesPage);
        Accounts.PropertyChanged += (_, e) =>
        {
            if(e.PropertyName is nameof(Accounts.Rows) or nameof(Accounts.ReadFailure) or nameof(Accounts.Reading))filesPage.AccountsChanged();
            if (e.PropertyName != nameof(Accounts.Names)) return;
            if (!Accounts.Names.ContainsKey(SelectedAccountId)) SelectedAccountId = string.Empty;
            OnPropertyChanged(nameof(AccountOptions));
            OnPropertyChanged(nameof(SelectedAccountId));
        };
        var pairs = new PairsViewModel(scoped, dialogs, external, connections, () => released.Pairs);
        PairsPage = pairs;
        Tray = new TrayViewModel(host, dispatcher, released, OpenMainWindow, OpenRuns, OpenPairFromTray,
            () => QuitRequested?.Invoke(), PairsPage.ResolveDraft,fixture) {External=external};
        Navigation = new() { runsItem, new(DesktopText.Get("Pairs"), "folder", pairs) };
        Runs.SetVisible(false);
        Runs.OpenPair = id => OpenPair(id);
        var home = homePage = new Home.HomeViewModel(scoped, id => OpenPair(id), id => { SelectView(Runs, id); }, OpenNotices, (id, show, period, kind) => { Runs.SetHomeFilters(show, period, kind); SelectView(Runs, id ?? PairOption.All.PairId); }, reader: host) {External=external, Live=released as LiveHost, Account=()=>SelectedAccountId};
        Navigation.Insert(0, new(DesktopText.Get("HomePage"), NavGlyph.home.ToString(), home));
        Navigation.Add(new(DesktopText.Get("NoticesPage"), NavGlyph.attention.ToString(), notices));
        Navigation.Add(new(DesktopText.Get("ConnectionsPage"), NavGlyph.cloud.ToString(), connections));
        if (themes != null) Navigation.Add(new(DesktopText.Get("SettingsPage"), NavGlyph.settings.ToString(), new Settings.SettingsViewModel(themes, external, released, connections)));
        _selectedNavigation = Navigation[0]; _currentViewModel = home; home.Refresh();
        navigate = Bind(async item => {
            var (value,pairId)=item is ValueTuple<NavigationItem,string> request ? request : ((NavigationItem)item!,null);
            await Navigate(value,pairId,null);
        },item => item is NavigationItem or ValueTuple<NavigationItem,string>);
        HideWindow = Bind(async hide => { if (await PairsPage.ResolveDraft()) ((Action)hide!)(); },hide=>hide is Action);
        Tray.Account = () => SelectedAccountId.Length == 0 ? null : AccountName.Label(Accounts.Names, SelectedAccountId);
        Tray.ConnectionsPage = Command(() => { SelectView(connections); ShowWindowRequested?.Invoke(); });
        if (Settings is {} settings) Tray.SettingsPage = Command(() => { SelectView(settings); ShowWindowRequested?.Invoke(); });
        StartHostCommand = Command(async () => await StartHostInternalAsync(),
            () => !IsStarting && ShowStartButton);
        CheckAgainCommand = Command(() => RefreshAsync(true), () => !IsStarting);
        ListenToHost();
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

    /// <summary>Connects an account without changing the active workspace scope.</summary>
    public AsyncRelayCommand ConnectAccount => Accounts.Connect;

    /// <summary>The sidebar entries.</summary>
    public ObservableCollection<NavigationItem> Navigation { get; }

    private readonly AsyncRelayCommand navigate;
    public Settings.SettingsViewModel? Settings => Navigation.Select(n => n.ViewModel).OfType<Settings.SettingsViewModel>().FirstOrDefault();
    private string selectedAccountId = string.Empty;
    /// <summary>The empty ID means all accounts; page selection is not an account action.</summary>
    public string SelectedAccountId
    {
        get => selectedAccountId;
        set { if (value != null && value != selectedAccountId) _ = ChangeAccount(value); }
    }
    // An account switch is a navigation: the editor's draft is resolved first, and Cancel keeps the old scope (false).
    private async Task<bool> ChangeAccount(string value)
    {
        if (!await PairsPage.ResolveDraft()) { OnPropertyChanged(nameof(SelectedAccountId)); return false; }
        ApplyAccount(value, readActivity: true);
        return true;
    }
    // Applies a scope whose draft question is already answered; a caller that goes on to read Activity itself skips the read here.
    private void ApplyAccount(string value, bool readActivity)
    {
        if (!SetProperty(ref selectedAccountId, value, nameof(SelectedAccountId))) return;
        Accounts.ScopeChanged();
        filesPage.Scope(value);
        ApplyTrayStatus(lastStatus with { Pairs = StatusPairs }, _hostUsable);
        if (CurrentViewModel == homePage) homePage.Refresh();
        if (_hostUsable && CurrentViewModel == noticesPage) noticesPage.Refresh();
        PairsPage.Refresh(false);
        Runs.OperationCategory = null;
        if (readActivity && CurrentViewModel == Runs) _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true);
    }
    // The tray shows the chosen account's pairs.
    private void ApplyTrayStatus(StatusRead status, bool hostUsable) => Tray.ApplyStatus(status, IsStarting, hostUsable, ScopedPairs);
    /// <summary>Connected accounts keyed by ID, independent of the pair or account selected for an action.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => Accounts.Names.Prepend(new(string.Empty, DesktopText.Get("AllAccounts")));
    private IReadOnlyCollection<PairInfo> ScopedPairs => InAccount(StatusPairs, SelectedAccountId);
    // The empty account ID is every account's scope.
    private static IReadOnlyCollection<PairInfo> InAccount(IReadOnlyCollection<PairInfo> pairs, string account) =>
        account.Length == 0 ? pairs : pairs.Where(p => p.Definition.ConnectionId == account).ToArray();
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
            if (SetProperty(ref _isConnecting, value)) InteractionChanged();
        }
    }

    /// <summary>Whether the Desktop asked the host to start and it has not answered.</summary>
    public bool IsStarting
    {
        get => _isStarting;
        private set
        {
            if (SetProperty(ref _isStarting, value)) InteractionChanged();
        }
    }

    /// <summary>Whether the connection panel replaces the screens.</summary>
    public bool ShowConnectionPanel
    {
        get => _showConnectionPanel;
        private set
        {
            if (SetProperty(ref _showConnectionPanel, value)) InteractionChanged();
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
        // Only the cold open waits for its account read, here at its caller, so no status read ever waits on Dropbox.
        await _accountRead;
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
                var wasUsable = _hostUsable;
                _statusFreshness.Apply(generation, status, s=>ApplyStatus(s,refreshHistory));
                // The one account read: when the host becomes usable (cold open included) or on an explicit Check again.
                if (_hostUsable && (!wasUsable || refreshHistory)) _accountRead = Accounts.LoadAccounts();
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
        _hostUsable = false;
        InteractionChanged();
        _pendingStartResult = null;
        StatusRead unavailable=new(new(ApiResult.Unknown),null,[]);
        lastStatus = unavailable;
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting);
        Tray.ApplyStatus(unavailable, false, false);
        if(Runs.CanAct) _=Runs.ApplyPairsAsync([],false);
        ShowConnectionProblem(ClientText.Get(ClientKey.HostUnavailableHeading), exception.Message, start: false, checkAgain: true);
    }

    // The connection panel replaces the screens with one reachability problem and the buttons that apply to it; no banner shows.
    private void ShowConnectionProblem(string title, string? detail, bool start, bool checkAgain)
    {
        ShowConnectionPanel = true;
        ConnectionTitle = title;
        ConnectionDetail = detail;
        ShowStartButton = start;
        ShowCheckAgainButton = checkAgain;
        BannerText = null;
    }

    /// <summary>Stops host signals and releases the screens' subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopListeningToHost();
        WindowShown(false);
        homePage.StopHistory();
        (_host as IDisposable)?.Dispose();
        Runs.Dispose();
        Tray.Dispose();
    }

    private bool ApplyFilesCapability(StatusRead status, HostConnectionState connection) {
        // Only a ready host or a definite incompatibility can change the last known capability.
        var supported = _hostUsable && status.Host is {} info && HostMethods.Required.All(info.Methods.Contains);
        if (!supported && (_hostUsable || connection == HostConnectionState.Incompatible)) {
            if (CurrentViewModel == filesPage) SelectView(homePage);
            return Navigation.Remove(filesItem);
        }
        if (!supported || Navigation.Contains(filesItem)) return false;
        Navigation.Insert(Navigation.IndexOf(Navigation.Single(n => n.ViewModel == PairsPage)) + 1, filesItem);
        return true;
    }

    private void ApplyStatus(StatusRead status,bool refreshHistory) {
        var connection = HostConnectionStateMapper.Map(status);
        var wasUsable = _hostUsable;
        _hostUsable = HostConnectionStateMapper.IsUsable(connection);
        var replaced=lastStatus.Host?.Instance!=status.Host?.Instance;
        lastStatus = status;
        var filesChanged = ApplyFilesCapability(status, connection);
        IsConnecting = false;
        if (wasUsable != _hostUsable || filesChanged) InteractionChanged();
        PairsPage.Refresh();
        if (_hostUsable) noticesPage.ApplyPairs(CurrentViewModel == noticesPage, force: !wasUsable);
        Accounts.Refresh();
        Settings?.ApplyStatus(status);
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting, refreshHistory);
        ApplyTrayStatus(status with { Pairs = StatusPairs }, _hostUsable);
        _=Runs.ApplyPairsAsync(ScopedPairs,_hostUsable && !IsStarting,refreshHistory && CurrentViewModel==Runs,replaced:replaced);
        OnPropertyChanged(nameof(ActivityRetryVisible));

        if (_pendingStartResult is { } pending && HostConnectionStateMapper.StartAnswerStands(pending.Status, connection)) {
            ApplyStartResult(pending);
            return;
        }

        if (connection == HostConnectionState.Incompatible) {
            ShowConnectionProblem(DesktopText.Get("HostIncompatibleHeading"), (status.Host?.Reason??status.Reply.Reason) ?? DesktopText.Get("ConnectionVersionMismatchText"), start: false, checkAgain: false);
            return;
        }

        if (connection is not (HostConnectionState.Connected or HostConnectionState.StartupRefused)) {
            ShowConnectionPanel = true;
            ShowStartButton = connection == HostConnectionState.NotRunning;
            ShowCheckAgainButton = connection == HostConnectionState.NoAnswer;
            ConnectionTitle = connection switch
            {
                HostConnectionState.Updating => DesktopText.Get("UpdateInProgress"),
                HostConnectionState.NotRunning => DesktopText.Get("HostNotRunningHeading"),
                HostConnectionState.NoAnswer => DesktopText.Get("HostUnavailableHeading"),
                HostConnectionState.NotTrusted => DesktopText.Get("HostNotTrustedHeading"),
                _ => DesktopText.Get("HostUnavailableHeading"),
            };
            ConnectionDetail = connection switch
            {
                HostConnectionState.NotRunning => DesktopText.Get("ConnectionNotRunningDetail"),
                HostConnectionState.NoAnswer => status.Host?.State == HostInfo.Starting ? DesktopText.Get("StartingHint") : DesktopText.Get("ConnectionNoAnswerDetail"),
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

    private void InteractionChanged()
    {
        filesItem.IsEnabled = IsInteractionEnabled && Navigation.Contains(filesItem);
        if (CurrentViewModel == filesPage) WindowShown(windowShown);
        OnPropertyChanged(nameof(IsInteractionEnabled));
        OnPropertyChanged(nameof(ActivityRetryVisible));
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
            global::SyncShark.Cli.Shared.LogFiles.Result(nameof(StartHostCommand),result.Status.ToString());
            _pendingStartResult = result;
            if (result.Status == HostStartStatus.ReadyButRefused) BannerText = result.Message; else ApplyStartResult(result);
        }
        catch (Exception error) { global::SyncShark.Cli.Shared.LogFiles.Result(nameof(StartHostCommand),error.GetType().Name); throw; }
        finally
        {
            IsStarting = false;
        }

        await RefreshAsync();
        _pendingStartResult = null;
        return result;
    }

    private void ApplyStartResult(HostStartResult result)
    {
        switch (result.Status)
        {
            case HostStartStatus.Uncertain:
                ShowConnectionProblem(DesktopText.Get("StartUncertainTitle"), result.Message ?? DesktopText.Get("StartUncertainDetail"), start: false, checkAgain: true);
                break;
            case HostStartStatus.Failed:
                ShowConnectionProblem(ClientText.Get(ClientKey.HostUnavailableHeading), result.Message ?? DesktopText.Get("ConnectionFailedFallback"), start: true, checkAgain: true);
                break;
            case HostStartStatus.NotTrusted:
                ShowConnectionProblem(DesktopText.Get("HostNotTrustedHeading"), null, start: false, checkAgain: false);
                break;
            case HostStartStatus.Incompatible:
                ShowConnectionProblem(DesktopText.Get("HostIncompatibleHeading"), result.Message, start: false, checkAgain: false);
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

    private Task OpenPairFromTray(string pairId)
    {
        ShowWindowRequested?.Invoke();
        return OpenPair(pairId);
    }

    // The one route that opens a pair, or its history at a path, from Home, Activity, the tray or Explorer. The draft question is
    // asked once, first (Cancel or a failed Save stops before anything changes); then a pair outside the chosen account widens the
    // scope to all accounts, and the page opens on the final pair and path, so Activity is read once, already targeted.
    private async Task OpenPair(string? pairId, (string Path,bool Folder)? scope = null)
    {
        if (!await PairsPage.ResolveDraft()) return;
        if (SelectedAccountId.Length!=0 && !ScopedPairs.Any(p=>p.Definition.Id==pairId)) ApplyAccount(string.Empty, readActivity: false);
        object target = scope == null ? PairsPage : Runs;
        await Navigate(Navigation.Single(n=>n.ViewModel==target),pairId,scope,draftResolved: true);
        if (target==PairsPage) PairsPage.SelectPair(pairId);
    }

    private async Task<bool> Navigate(NavigationItem? value,string? pairId,(string Path,bool Folder)? scope,bool draftResolved=false)
    {
        if (value != null && value.ViewModel != CurrentViewModel) global::SyncShark.Cli.Shared.LogFiles.Result(global::SyncShark.Cli.Shared.LogFiles.Navigate,global::SyncShark.Cli.Shared.LogFiles.Requested,value.ViewModel.GetType().Name);
        if (value is { IsEnabled: false } || (!draftResolved && _currentViewModel == PairsPage && !await PairsPage.ResolveDraft()))
        {
            OnPropertyChanged(nameof(SelectedNavigation));
            return false;
        }
        if (value?.ViewModel == Runs && CurrentViewModel == Runs && (Runs.OperationCategory != null || scope != null))
        { Runs.OperationCategory = null; _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true, pairId,scope); }
        if (SetProperty(ref _selectedNavigation, value, nameof(SelectedNavigation)) && value is not null)
        {
            if(CurrentViewModel==Runs) Runs.SetVisible(false);
            CurrentViewModel = value.ViewModel;
            OnPropertyChanged(nameof(ActivityRetryVisible));
            if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting,refreshNotices:true);
            WindowShown(windowShown);
            if (_hostUsable && CurrentViewModel == noticesPage) noticesPage.Refresh();
            if (CurrentViewModel == Runs) {
                _=Runs.ApplyPairsAsync(ScopedPairs,_hostUsable && !IsStarting,false,pairId,scope,keepRows:pairId==null && scope==null);
                Runs.SetVisible(true);
            }
            if (CurrentViewModel == Accounts) await Accounts.LoadAccounts();
        }
        return true;
    }
    internal async Task<IReadOnlyList<PairInfo>> ReadCurrentPairsAsync()
    {
        await RefreshAsync();
        if (!_hostUsable) throw new InvalidOperationException(ConnectionDetail ?? ClientText.Get(ClientKey.ConnectionFailedTitle));
        return lastStatus.Pairs;
    }

    public async Task ShowItemHistory(string pairId,string relativePath,bool isFolder)
    {
        ShowWindowRequested?.Invoke();
        await OpenPair(pairId,relativePath.Length==0?null:(relativePath,isFolder));
    }

    private void SelectView(object viewModel,string? pairId=null)
    {
        var item = Navigation.FirstOrDefault(entry => ReferenceEquals(entry.ViewModel, viewModel));
        if (item is not null)
        {
            if(pairId==null) SelectedNavigation=item; else navigate.Execute((item,pairId));
        }
    }

}
