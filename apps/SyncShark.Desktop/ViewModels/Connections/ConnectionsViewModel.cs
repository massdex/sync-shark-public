using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using CliSyntax = SyncShark.Cli.Shared.CliSyntax;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly Func<string> accountScope;
    private IReadOnlyDictionary<string,AccountInfo> facts = new Dictionary<string,AccountInfo>();
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host, Services.IExternalActions external, Func<string>? accountScope = null, IDialogService? dialogs = null)
    {
        this.accountScope = accountScope ?? (() => string.Empty);
        CopyId = Command<string>(external.CopyText);
        Manage = Bind(target => { external.OpenLink(DropboxFolderLink.Account); return Task.CompletedTask; },
            target => target is string id && Names.ContainsKey(id));
        RefreshAccount = Bind(target => {
            // Retry after a failed read asks for every account, so it passes none.
            LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, (target == null ? ClientKey.Retry : ClientKey.RefreshAccount).ToString());
            return LoadAccounts(target as string);
        }, target => target == null || target is string id && Rows.Any(row => row.Id == id));
        this.host = host;
        Connect = Restarting(() => ConnectAccount(Show));
        ConnectGoogle = new(async target => {
            if (dialogs == null || EnterConnections != null && !await EnterConnections()) return;
            var id = target as string;
            string? file = null;
            if (id == null) {
                var message = string.Join(Environment.NewLine, ClientText.Get(ClientKey.GoogleClientFile), ClientText.Get(ClientKey.GoogleReadAccess), ClientText.Get(ClientKey.GoogleDowngrade));
                if (!dialogs.Confirm(new(ClientText.Get(ClientKey.ConnectGoogleDrive), message, ClientText.Get(ClientKey.ChooseFile), ClientText.Get(ClientKey.Cancel), false)) ||
                    (file = dialogs.PickFile(null)) == null) return;
            }
            await ConnectAccount(Show, new(CliSyntax.GoogleService, file, id));
        }, target => target == null || target is string id && IsGoogle(id), e => ErrorMessage = Report(e), restarts: true);
        Browse = new(target => BrowseAccount((string)target!), target => target is string id && IsGoogle(id), e => ErrorMessage = Report(e), restarts: true);
        Disconnect = Bind(target => DisconnectAccount(target as string, dialogs), target => target is string id && facts.ContainsKey(id));
        Refresh();
    }
    public AsyncRelayCommand CopyId { get; }
    /// <summary>Opens account management in the default browser.</summary>
    public AsyncRelayCommand Manage { get; }
    /// <summary>Sign in with a file or reconnect the card by ID.</summary>
    public AsyncRelayCommand ConnectGoogle { get; }
    /// <summary>Open one account at My Drive.</summary>
    public AsyncRelayCommand Browse { get; }
    /// <summary>Sign-in progress for the current request only.</summary>
    public string? Progress => SignInProgress;
    /// <summary>The message bound to the sign-in indicator.</summary>
    public string? SignInProgress { get; private set; }
    internal Func<Task<bool>>? EnterConnections { get; set; }
    internal Action? AllAccounts { get; set; }
    internal string Service(string id) => facts.GetValueOrDefault(id)?.Provider ?? "";
    private bool IsGoogle(string id) => AccountRow.Google(facts.GetValueOrDefault(id));
    private DriveFolderPicker? picker;
    internal void Leave()
    {
        if (SignInProgress != null) { SignInProgress = null; OnPropertyChanged(nameof(SignInProgress)); }
        if (picker == null) return;
        picker.Cancel(); picker = null; ScopeChanged();
    }
    private void Show(ApiResult reply) => ErrorMessage = reply.IsOk() ? null : HostOutcomeText.Display(reply);
    private async Task DisconnectAccount(string? id, IDialogService? dialogs)
    {
        if (id == null || !facts.TryGetValue(id, out var account)) return;
        var name = AccountName.Readable(account);
        if (dialogs?.Confirm(new(ClientText.Get(ClientKey.DisconnectAction), IsGoogle(id) ? ClientText.Format(ClientKey.DisconnectFromPc, name) : name,
            ClientText.Get(ClientKey.DisconnectAction), ClientText.Get(ClientKey.Cancel), true)) != true) return;
        if (IsGoogle(id)) Leave();
        var reply = await Send(HostMethods.AccountDisconnect, new AccountId(id));
        Show(reply);
        if (reply.Status is ApiResult.Ok or ApiResult.Partial) {
            if (picker?.Account == id) Leave();
            membership++; await LoadAccounts();
        }
    }
    private Task BrowseAccount(string id)
    {
        Leave(); var open = picker = new DriveFolderPicker(host, id, Leave); ScopeChanged();
        return open.Load(ClientKey.ChooseDriveFolder);
    }
    private int connects;
    /// <summary>Starts a sign-in; one started while another is pending replaces it in the host. Only the newest sign-in
    /// publishes: its account rows and its outcome (<paramref name="show"/>) are applied only while it is still current.</summary>
    internal async Task ConnectAccount(Action<ApiResult> show, ConnectAccount? google = null)
    {
        Leave(); var generation = ++connects;
        if (google != null) { ClearError(); SignInProgress = ClientText.Get(ClientKey.ConnectingGoogleDrive); OnPropertyChanged(nameof(SignInProgress)); }
        var reply = google == null ? await Send(HostMethods.AccountConnect, new Empty()) : await Send(HostMethods.AccountConnect, google);
        if (generation != connects) return;
        if (reply.IsOk() || google != null && reply.Status == ApiResult.Faults.Partial) {
            var changed = ++membership;
            await LoadAccounts(current: () => generation == connects);
            if (google != null && changed != membership) reply = new(ApiResult.Faults.Stale, Refusal: TextKey.AccountChangeStale);
        }
        // The account list can finish after a replacement sign-in.
        if (generation != connects) return;
        show(reply);
        // Leaving dismisses the chooser, not the sign-in that the host is still completing.
        if (google == null || SignInProgress == null) return;
        SignInProgress = null; OnPropertyChanged(nameof(SignInProgress));
        if (!reply.IsOk()) return;
        AllAccounts?.Invoke();
        if (ReadFailure != null) return;
        if (ApiExchange.Optional<AccountId>(reply) is { Id.Length: > 0 } account && IsGoogle(account.Id) &&
            (google.Account == null || google.Account == account.Id))
            await BrowseAccount(account.Id);
        else ErrorMessage = global::SyncShark.Core.Contracts.Text.Get(TextKey.AccountChangeStale);
    }

    // A call that throws is logged here under its own method, also when a newer sign-in has replaced it, and becomes a reply with our wording.
    private async Task<ApiResult> Send<T>(string method, T input)
    {
        try { return await host.Call(method, input); }
        catch (Exception e) when (e is not OutOfMemoryException) {
            return new(LogFiles.Unconfirmed, Reason: LogFiles.Report(method, e));
        }
    }

    public string? ReadFailure {get;private set;}
    private int reads, membership;
    public bool Reading => reads!=0;
    internal async Task LoadAccounts(string? id = null, Func<bool>? current = null)
    {
        async Task<ApiResult> Read() => await host.Call(HostMethods.For<AccountList>(),new AccountList(id));
        var before = membership;
        reads++; OnPropertyChanged(nameof(Reading));
        var read = Read();
        await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        reads--; OnPropertyChanged(nameof(Reading));
        // One freshness guard for both outcomes: a stale read, or one asked before membership changed, publishes neither its rows nor its failure.
        if (before != membership || current?.Invoke() == false) return;
        try {
            var reply = await read;
            if (!reply.IsOk()) { ReadFailure = HostOutcomeText.Display(reply); return; }
            var rows = ApiExchange.Optional<AccountInfo[]>(reply) ?? [];
            facts = (id == null ? rows : facts.Values.Where(a => a.Id != id).Concat(rows.Where(a => a.Id == id))).ToDictionary(a => a.Id);
            if (picker != null && (!IsGoogle(picker.Account) || facts[picker.Account].Verified == false)) Leave();
            Names = facts.Values.Where(a => !AccountRow.Google(a)).ToDictionary(a => a.Id, AccountName.Readable);
            var drives = facts.Values.Where(AccountRow.Google).ToArray();
            PairNames = drives.Length == 0 ? Names : Names.Concat(drives.Select(a => KeyValuePair.Create(a.Id, AccountName.Readable(a)))).ToDictionary();
            ReadFailure = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { ReadFailure = Report(e); return; }
        finally { OnPropertyChanged(nameof(ReadFailure)); }
        OnPropertyChanged(nameof(Names));
        OnPropertyChanged(nameof(PairNames));
        Refresh();
    }

    internal void Refresh()
    {
        var pairs = host.Pairs.ToLookup(p => p.Definition.ConnectionId);
        var rows = pairs.Select(g => g.Key).Union(facts.Keys, StringComparer.Ordinal)
            .Select(id => new AccountRow(id, facts.GetValueOrDefault(id), pairs[id].Count())).ToArray();
        if (Rows.SequenceEqual(rows)) return;
        Rows = rows;
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Ids));
        OnPropertyChanged(nameof(Options));
        ScopeChanged();
    }

    /// <summary>Connection rows join saved accounts to the pairs referencing each ID.</summary>
    public IReadOnlyList<AccountRow> Rows { get; private set; } = [];
    internal IEnumerable<AccountRow> FileAccounts => Rows.Where(row => !row.IsGoogle);
    public IEnumerable<string> Ids => FileAccounts.Select(row => row.Id);

    /// <summary>Labels for connected file accounts, keyed by stable connection ID.</summary>
    public IReadOnlyDictionary<string,string> Names { get; private set; } = new Dictionary<string,string>();
    /// <summary>A known account is not necessarily offered for a new pair.</summary>
    internal bool Offered(string id) => Names.ContainsKey(id) || facts.GetValueOrDefault(id)?.Pairs == true;
    /// <summary>Labels for all known accounts, including those not offered for a new pair.</summary>
    public IReadOnlyDictionary<string,string> PairNames { get; private set; } = new Dictionary<string,string>();
    /// <summary>Account selectors show labels but pass IDs to commands.</summary>
    public IEnumerable<KeyValuePair<string,string>> Options => Ids.Select(id=>new KeyValuePair<string,string>(id,AccountName.Label(Names,id)));
    /// <summary>Cards in the global scope; commands receive the displayed card's ID.</summary>
    public IEnumerable<AccountRow> VisibleRows => accountScope() is { Length: > 0 } id ? Rows.Where(row => row.Id == id)
        : picker is {} open ? Rows.Select(row => row.Id == open.Account ? row with { Picker = open } : row) : Rows;
    internal void ScopeChanged() => OnPropertyChanged(nameof(VisibleRows));
    /// <summary>Reloads the same account facts requested when Connections opens.</summary>
    public AsyncRelayCommand RefreshAccount { get; }
    /// <summary>Requests a connection and refreshes the host account list.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
