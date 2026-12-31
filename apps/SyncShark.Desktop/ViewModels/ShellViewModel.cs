using SyncShark.Core.Contracts;
using System.Collections.ObjectModel;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>
/// The window shell: the workspace pages, the shared connection state, the startup banner and the
/// host-change refresh loop. It owns no product state; the pairs' status comes from one status read
/// or, for another device, from its reports; the accounts and Activity are read on their own.
/// </summary>
// One type: the pages, the tray, the connection panel and the navigation all follow that status read and those reports; a split would need new notifications between its parts.
public sealed partial class ShellViewModel : ViewModelBase, IDisposable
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
        Runs.SetVisible(page==Runs);
        Runs.Devices.SetVisible(ShowsDevice(page));
        filesPage.SetVisible(page==filesPage && filesItem.IsEnabled);
    }
    // The pages that change with the device; Files, Accounts and Settings do not.
    private bool ShowsDevice(object? page) => page!=null && (page==homePage || page==PairsPage || page==noticesPage || page==Runs);
    private readonly Notices.NoticesViewModel noticesPage;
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
    // One construction: the pages refer to each other and to this shell, so they are made, wired and listed in the one order in which each has what it needs.
    internal ShellViewModel(IHostClient host, IUiDispatcher dispatcher, IDialogService dialogs,
        IExternalActions external, IStructuredHost released, ThemeService? themes = null, EngineSettings? settings=null, global::SyncShark.Cli.Shared.ReleaseUpdates? updates = null)
    {
        _host = host;
        releaseHost = released;
        _dispatcher = dispatcher;
        settings ??= SettingsParser.Load();
        _statusFreshness = new FreshnessGate(dispatcher);
        Runs = new RunsViewModel(dispatcher, released,external,settings) { Account = () => SelectedAccountId, AccountNames = () => Accounts?.Names };
        Runs.Devices.ResolveDraft = ResolveDrafts;
        Runs.Devices.Switched = SwitchDevice;
        Runs.Devices.ReportArrived = reported => {
            if (reported) ShowPages(home: false);
            homePage!.Refresh(refreshNotices: reported);
        };
        Runs.Devices.HomeSince = () => CurrentViewModel == homePage ? homePage!.Since : null;
        Runs.Devices.AccountMissing = account => Accounts!.LoadAccounts(account);
        Runs.SetVisible(false);
        Runs.Devices.SetVisible(false);
        var runsItem = new NavigationItem(ClientText.Get(ClientKey.ActivityTab), "activity", Runs);
        var scoped = Runs.Host;
        var deviceDialogs = new DeviceDialogs(dialogs, Runs.Devices);
        var ownDialogs = new DeviceDialogs(dialogs, Runs.Devices, () => ShowsDevice(CurrentViewModel));
        var connections = Accounts = new Connections.ConnectionsViewModel(released, external, () => SelectedAccountId, ownDialogs);
        var notices = noticesPage = new Notices.NoticesViewModel(scoped, deviceDialogs, external, accounts: connections, settings: settings) { Devices = Runs.Devices, IsShown = () => _hostUsable && CurrentViewModel == noticesPage && releaseHost.UnavailableReason == null };
        filesPage=new(released,Accounts,external,()=>SelectView(connections),()=>SelectedAccountId=string.Empty,ownDialogs);
        filesItem=new(ClientText.Get(ClientKey.FilesTab),"folder",filesPage);
        Accounts.PropertyChanged += AccountsChanged;
        var pairs = new PairsViewModel(scoped, deviceDialogs, external, connections, () => released.Pairs) { Devices = Runs.Devices, EditInSettings = Command(async () => {
            if (!await ResolveDrafts()) return;
            Settings!.SelectedTab = 1;
            await Navigate(Navigation!.First(item => ReferenceEquals(item.ViewModel, Settings)), null, null, draftResolved: true);
        }) };
        PairsPage = pairs;
        Tray = new TrayViewModel(host, dispatcher, released, () => ShowWindowRequested?.Invoke(), OpenPairFromTray,
            () => QuitRequested?.Invoke(), dialogs, external, ResolveDrafts, settings) {Account=() => SelectedAccountId.Length == 0 ? null : AccountName.Label(Accounts.Names, SelectedAccountId)};
        Navigation = new() { runsItem, new(ClientText.Get(ClientKey.Pairs), NavGlyph.link.ToString(), pairs) };
        Runs.OpenPair = id => OpenPair(id);
        filesPage.SearchActivity = name => {
            Runs.SetHomeFilters(ActivityFilter.AllActivity, Runs.HistoryPeriod, null, name);
            Runs.Detail = null;
            SelectView(Runs, PairOption.All.PairId);
        };
        var home = homePage = CreateHome(scoped,notices,external,host,released,deviceDialogs,settings);
        Navigation.Insert(0, new(ClientText.Get(ClientKey.HomePage), NavGlyph.home.ToString(), home));
        Navigation.Add(new(ClientText.Get(ClientKey.Notices), NavGlyph.attention.ToString(), notices));
        var accountPage = new NavigationItem(ClientText.Get(ClientKey.ConnectionsPage), NavGlyph.cloud.ToString(), connections);
        Navigation.Add(accountPage);
        Accounts.EnterConnections = async () => {
            ShowWindowRequested?.Invoke();
            return await ResolveDrafts() && await Navigate(accountPage, null, null, draftResolved: true);
        };
        Accounts.AllAccounts = () => ApplyAccount(string.Empty, readActivity: true);
        if (themes != null) Navigation.Add(new(ClientText.Get(ClientKey.SettingsPage), NavGlyph.settings.ToString(), new Settings.SettingsViewModel(themes, external, released, connections, ownDialogs, settings, updates: updates, resolveDrafts: ResolveDraftsOnWindow)));
        _selectedNavigation = Navigation[0];
        _currentViewModel = home;
        home.Refresh();
        navigate = Bind(NavigateItem,item => item is NavigationItem or ValueTuple<NavigationItem,string>);
        HideWindow = Bind(async hide => { if (await ResolveDrafts()) { Accounts.Leave(); ((Action)hide!)(); } },hide=>hide is Action);
        StartHostCommand = Command(StartHostAsync,
            () => !IsStarting && ShowStartButton);
        ListenToHost();
    }

    // Every way out asks here: about the open pair, then about the ignore rules for all pairs.
    private async Task<bool> ResolveDrafts() => await PairsPage.ResolveDraft() && (Settings?.Rules is not { } rules || await rules.ResolveList());
    // The update asks from the thread of its download; the question belongs on the window's.
    private async Task<bool> ResolveDraftsOnWindow()
    {
        var asked = new TaskCompletionSource<Task<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Invoke(() => asked.SetResult(ResolveDrafts()));
        return await await asked.Task;
    }

    private async Task NavigateItem(object? item)
    {
        var (value,pairId)=item is ValueTuple<NavigationItem,string> request ? request : ((NavigationItem)item!,null);
        await Navigate(value,pairId,null);
    }

    private Home.HomeViewModel CreateHome(AccountHost scoped, Notices.NoticesViewModel notices, IExternalActions external,
        IHostClient host, IStructuredHost released, IDialogService dialogs, EngineSettings settings)
    {
        // One read: navigating to the page refreshes it; when it is already shown, refresh it here.
        void OpenNotices(string? id) {
            notices.ShowVisible(scoped.Pairs.FirstOrDefault(p => p.Definition.Id == id));
            if (_hostUsable && CurrentViewModel == notices) notices.Refresh();
            else SelectView(notices);
        }
        return new Home.HomeViewModel(scoped, id => OpenPair(id), id => {
            SelectView(Runs, id);
        }, OpenNotices, dialogs, _dispatcher, external, (id, show, period, kind) => {
            Runs.SetHomeFilters(show, period, kind);
            SelectView(Runs, id ?? PairOption.All.PairId);
        }, reader: host, settings: settings, devices: Runs.Devices) {Account=()=>SelectedAccountId, Logs=(released as LiveHost)?.Logs};
    }

    private void AccountsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(Accounts.Rows) or nameof(Accounts.ReadFailure) or nameof(Accounts.Reading))filesPage.AccountsChanged();
        if (e.PropertyName != nameof(Accounts.Names)) return;
        if (SelectedAccountId.Length != 0 && !Accounts.Names.ContainsKey(SelectedAccountId)) _ = ChangeAccount(string.Empty, chosen: false);
        OnPropertyChanged(nameof(AccountOptions));
        if (Runs.Devices.KeepIn(SelectedAccountId)) _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting);
        OnPropertyChanged(nameof(SelectedAccountId));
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
    // The log keeps that an account was chosen, never which one; an account that is gone is left without a choice.
    private async Task<bool> ChangeAccount(string value, bool chosen = true)
    {
        if (!await ResolveDrafts()) { OnPropertyChanged(nameof(SelectedAccountId)); return false; }
        if (chosen) global::SyncShark.Cli.Shared.LogFiles.Result(global::SyncShark.Cli.Shared.LogFiles.Navigate, global::SyncShark.Cli.Shared.LogFiles.Requested, ClientKey.Account.ToString());
        ApplyAccount(value, readActivity: true);
        return true;
    }
    // Applies a scope whose draft question is already answered; a caller that goes on to read Activity itself skips the read here.
    private void ApplyAccount(string value, bool readActivity)
    {
        if (!SetProperty(ref selectedAccountId, value, nameof(SelectedAccountId))) return;
        Accounts.Leave(); Accounts.ScopeChanged();
        filesPage.Scope(value);
        ApplyTrayStatus(lastStatus with { Pairs = StatusPairs }, _hostUsable);
        Runs.OperationCategory = null;
        if (!Runs.Devices.KeepIn(value)) ShowPages(); // A return to this device has shown them.
        if (readActivity) _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true);
    }
    private void ShowPages(bool home = true)
    {
        if (home && CurrentViewModel == homePage) homePage.Refresh();
        if (_hostUsable && CurrentViewModel == noticesPage) noticesPage.Refresh();
        PairsPage.Refresh(false);
    }
    // One change of the source: what the pages held of the device before goes, then they read the new one. A device brings its account.
    private bool SwitchDevice(bool leaves)
    {
        homePage.Clear(leaves); noticesPage.Clear(leaves); PairsPage.Clear(leaves);
        var account = Runs.Devices.Chosen?.Account ?? SelectedAccountId;
        bool moves = account != SelectedAccountId;
        if (moves) ApplyAccount(account, readActivity: true); else ShowPages();
        WindowShown(windowShown);
        return moves;
    }
    // The tray and Explorer ask for a pair of this device; the question comes before the return to this device.
    private async Task<bool> ReturnHere()
    {
        ShowWindowRequested?.Invoke();
        if (!await ResolveDrafts()) return false;
        if (!Runs.Devices.Away) return true;
        Runs.Devices.Leave();
        _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting);
        return true;
    }
    // The tray shows the chosen account's pairs.
    private void ApplyTrayStatus(StatusRead status, bool hostUsable) => Tray.ApplyStatus(status, IsStarting, hostUsable, ScopedPairs);
    /// <summary>Connected accounts keyed by ID, independent of the pair or account selected for an action.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => Accounts.Names.Keys.Select(id => new KeyValuePair<string,string>(id, AccountName.Label(Accounts.Names, id))).Prepend(new(string.Empty, ClientText.Get(ClientKey.AllAccounts)));
    private IReadOnlyCollection<PairInfo> ScopedPairs => AccountHost.InAccount(StatusPairs, SelectedAccountId);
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

    /// <summary>Whether changing actions are enabled for the workspace.</summary>
    public bool IsInteractionEnabled => !IsConnecting && !IsStarting && !ShowConnectionPanel && _hostUsable;

    /// <summary>Starts an absent host.</summary>
    public AsyncRelayCommand StartHostCommand { get; }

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
    public async Task RefreshAsync()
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
                _statusFreshness.Apply(generation, status, ApplyStatus);
                // The one account read: when the host becomes usable (cold open included).
                if (_hostUsable && !wasUsable) _accountRead = Accounts.LoadAccounts();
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
        _hostUsable = false;
        InteractionChanged();
        _pendingStartResult = null;
        StatusRead unavailable=new(new(ApiResult.Unknown),null,[]);
        lastStatus = unavailable;
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting);
        Tray.ApplyStatus(unavailable, false, false);
        if(Runs.CanAct) _=Runs.ApplyPairsAsync([],false);
        ShowConnectionProblem(ClientText.Get(ClientKey.HostUnavailableHeading), Report(exception), start: false);
    }

    // The connection panel replaces the screens with one reachability problem and Start where it applies; no banner shows.
    private void ShowConnectionProblem(string title, string? detail, bool start)
    {
        ShowConnectionPanel = true;
        ConnectionTitle = title;
        ConnectionDetail = detail;
        ShowStartButton = start;
        BannerText = null;
    }

    /// <summary>Stops host signals and releases the screens' subscriptions.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true; Accounts.Leave();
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

    private void ApplyStatus(StatusRead status) {
        var connection = HostConnectionStateMapper.Map(status);
        var wasUsable = _hostUsable;
        _hostUsable = HostConnectionStateMapper.IsUsable(connection);
        bool replaced=lastStatus.Host?.Instance!=status.Host?.Instance;
        if (replaced) Accounts.Leave();
        lastStatus = status;
        var filesChanged = ApplyFilesCapability(status, connection);
        IsConnecting = false;
        if (wasUsable != _hostUsable || filesChanged) InteractionChanged();
        PairsPage.Refresh();
        if (_hostUsable) noticesPage.ApplyPairs(CurrentViewModel == noticesPage, force: !wasUsable);
        Accounts.Refresh();
        Settings?.ApplyStatus(status);
        if (status.Host?.Settings is { } saved) PairsPage.Inherited = saved.Ignores;
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting);
        ApplyTrayStatus(status with { Pairs = StatusPairs }, _hostUsable);
        _=Runs.ApplyPairsAsync(ScopedPairs,_hostUsable && !IsStarting,replace:replaced);

        if (_pendingStartResult is { } pending && HostConnectionStateMapper.StartAnswerStands(pending.Status, status)) {
            ApplyStartResult(pending);
            return;
        }
        _pendingStartResult = null;

        if (connection == HostConnectionState.Incompatible) {
            ShowConnectionProblem(ClientText.Get(ClientKey.HostIncompatibleHeading), (status.Host?.Reason??status.Reply.Reason) ?? ClientText.Get(ClientKey.ConnectionVersionMismatchText), start: false);
            return;
        }

        if (connection is not (HostConnectionState.Connected or HostConnectionState.StartupRefused)) {
            ShowNotConnected(status, connection);
            return;
        }

        ShowConnectionPanel = false;
        ShowStartButton = false;
        BannerText = status.Host?.Reason;
    }

    private void ShowNotConnected(StatusRead status, HostConnectionState connection)
    {
        var title = connection switch
        {
            HostConnectionState.Updating => ClientText.Get(ClientKey.UpdateInProgress),
            HostConnectionState.NotRunning => ClientText.Get(ClientKey.HostNotRunningHeading),
            HostConnectionState.NotTrusted => ClientText.Get(ClientKey.HostNotTrustedHeading),
            _ => ClientText.Get(ClientKey.HostUnavailableHeading),
        };
        var detail = connection switch
        {
            HostConnectionState.NotRunning => ClientText.Get(ClientKey.ConnectionNotRunningDetail),
            HostConnectionState.NoAnswer => status.Host?.Reason ?? (status.Host?.State == HostInfo.Starting ? ClientText.Get(ClientKey.StartingHint) : ClientText.Get(ClientKey.ConnectionNoAnswerDetail)),
            _ => null,
        };
        ShowConnectionProblem(title, detail, start: connection == HostConnectionState.NotRunning);
    }

    private void InteractionChanged()
    {
        filesItem.IsEnabled = IsInteractionEnabled && Navigation.Contains(filesItem);
        if (!IsInteractionEnabled) Accounts.Leave();
        if (CurrentViewModel == filesPage) WindowShown(windowShown);
        OnPropertyChanged(nameof(IsInteractionEnabled));
    }

    // The command is off while a start runs.
    private async Task StartHostAsync()
    {
        _pendingStartResult = null;
        ShowNotConnected(lastStatus, HostConnectionStateMapper.Map(lastStatus));
        IsStarting = true;
        BannerText = null;
        if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, true);
        Tray.SetStarting();
        try
        {
            var result = await _host.StartHostAsync(CancellationToken.None);
            global::SyncShark.Cli.Shared.LogFiles.Result(nameof(StartHostCommand),result.Status.ToString());
            if (HostConnectionStateMapper.StartAnswerStands(result.Status, lastStatus)) {
                _pendingStartResult = result;
                ApplyStartResult(result);
            }
        }
        finally
        {
            IsStarting = false;
        }

        await RefreshAsync();
    }

    private void ApplyStartResult(HostStartResult result)
    {
        switch (result.Status)
        {
            case HostStartStatus.Uncertain:
                ShowConnectionProblem(ClientText.Get(ClientKey.StartUncertainTitle), result.Message ?? ClientText.Get(ClientKey.StartUncertainDetail), start: true);
                break;
            case HostStartStatus.Failed:
                ShowConnectionProblem(ClientText.Get(ClientKey.HostUnavailableHeading), result.Message ?? ClientText.Get(ClientKey.ConnectionFailedFallback), start: true);
                break;
        }
    }

    private async Task OpenPairFromTray(string pairId)
    {
        if (await ReturnHere()) await OpenPair(pairId, draftResolved: true);
    }

    // The one route that opens a pair, or its history at a path, from Home, Activity, the tray or Explorer. The draft question is
    // asked once, first (Cancel or a failed Save stops before anything changes); then a pair outside the chosen account widens the
    // scope to all accounts, and the page opens on the final pair and path, so Activity is read once, already targeted.
    private async Task OpenPair(string? pairId, (string Path,bool Folder)? scope = null, bool draftResolved = false)
    {
        if (!draftResolved && !await ResolveDrafts()) return;
        if (SelectedAccountId.Length!=0 && !ScopedPairs.Any(p=>p.Definition.Id==pairId)) ApplyAccount(string.Empty, readActivity: false);
        object target = scope == null ? PairsPage : Runs;
        await Navigate(Navigation.Single(n=>n.ViewModel==target),pairId,scope,draftResolved: true);
        if (target==PairsPage) PairsPage.SelectPair(pairId);
    }

    private async Task<bool> Navigate(NavigationItem? value,string? pairId,(string Path,bool Folder)? scope,bool draftResolved=false)
    {
        if (value != null && value.ViewModel != CurrentViewModel) global::SyncShark.Cli.Shared.LogFiles.Result(global::SyncShark.Cli.Shared.LogFiles.Navigate,global::SyncShark.Cli.Shared.LogFiles.Requested,value.ViewModel.GetType().Name);
        if (value is { IsEnabled: false } || (!draftResolved && (_currentViewModel == PairsPage || _currentViewModel == Settings) && !await ResolveDrafts()))
        {
            OnPropertyChanged(nameof(SelectedNavigation));
            return false;
        }
        if (value?.ViewModel == Runs && CurrentViewModel == Runs && (Runs.OperationCategory != null || scope != null))
        { Runs.OperationCategory = null; _ = Runs.ApplyPairsAsync(ScopedPairs, _hostUsable && !IsStarting, true, pairId,scope); }
        if (SetProperty(ref _selectedNavigation, value, nameof(SelectedNavigation)) && value is not null)
        {
            if(CurrentViewModel==Runs) Runs.SetVisible(false);
            if (CurrentViewModel == Accounts) Accounts.Leave();
            CurrentViewModel = value.ViewModel;
            if (CurrentViewModel == homePage) homePage.ApplyStatus(lastStatus, IsStarting,refreshNotices:true);
            if (_hostUsable && CurrentViewModel == noticesPage) noticesPage.Refresh();
            if (CurrentViewModel == Runs) {
                _=Runs.ApplyPairsAsync(ScopedPairs,_hostUsable && !IsStarting,false,pairId,scope);
            }
            WindowShown(windowShown);
            // Not awaited: the navigate command must stay free for the next click while Dropbox answers.
            if (CurrentViewModel == Accounts) _ = Accounts.LoadAccounts();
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
        if (await ReturnHere()) await OpenPair(pairId,relativePath.Length==0?null:(relativePath,isFolder), draftResolved: true);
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
