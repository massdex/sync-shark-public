using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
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
        }, target => target == null || target is string id && Ids.Contains(id));
        this.host = host; Connect = Restarting(() => ConnectAccount(reply => ErrorMessage = reply.IsOk() ? null : HostOutcomeText.Display(reply)));
        Disconnect = Bind(async target => {
            if (target is not string id || dialogs?.Confirm(new(ClientText.Get(ClientKey.DisconnectAction), AccountName.Label(Names, id),
                ClientText.Get(ClientKey.DisconnectAction), ClientText.Get(ClientKey.Cancel), true)) != true) return;
            var reply = await Send(HostMethods.AccountDisconnect, new AccountId(id));
            ErrorMessage = reply.IsOk() ? null : HostOutcomeText.Display(reply);
            if (reply.Status is ApiResult.Ok or ApiResult.Partial) { disconnects++; await LoadAccounts(); }
        }, target => target is string id && Names.ContainsKey(id));
        Refresh();
    }
    public AsyncRelayCommand CopyId { get; }
    /// <summary>Opens account management in the default browser.</summary>
    public AsyncRelayCommand Manage { get; }
    private int connects;
    /// <summary>Starts a sign-in; one started while another is pending replaces it in the host. Only the newest sign-in
    /// publishes: its account rows and its outcome (<paramref name="show"/>) are applied only while it is still current.</summary>
    internal async Task ConnectAccount(Action<ApiResult> show)
    {
        var generation = ++connects;
        var reply = await Send(HostMethods.AccountConnect, new Empty());
        if (reply.IsOk()) await LoadAccounts(current: () => generation == connects);
        // The one freshness check covers every outcome: only a current sign-in shows its reply.
        if (generation == connects) show(reply);
    }

    // A call that throws is logged here under its own method, also when a newer sign-in has replaced it, and becomes a reply with our wording.
    private async Task<ApiResult> Send<T>(string method, T input)
    {
        try { return await host.Call(method, input); }
        catch (Exception e) when (e is not OutOfMemoryException) { return new(global::SyncShark.Cli.Shared.LogFiles.Unconfirmed, Reason: global::SyncShark.Cli.Shared.LogFiles.Report(method, e)); }
    }

    public string? ReadFailure {get;private set;}
    private int reads, disconnects;
    public bool Reading => reads!=0;
    internal async Task LoadAccounts(string? id = null, Func<bool>? current = null)
    {
        async Task<ApiResult> Read() => await host.Call(HostMethods.For<AccountList>(),new AccountList(id));
        var before = disconnects;
        reads++; OnPropertyChanged(nameof(Reading));
        var read = Read();
        await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        reads--; OnPropertyChanged(nameof(Reading));
        // One freshness guard for both outcomes: a stale read, or one asked before an account was disconnected, publishes neither its rows nor its failure.
        if (before != disconnects || current?.Invoke() == false) return;
        try {
            var reply = await read;
            if (!reply.IsOk()) { ReadFailure = HostOutcomeText.Display(reply); return; }
            var rows = ApiExchange.Optional<AccountInfo[]>(reply) ?? [];
            facts = (id == null ? rows : facts.Values.Where(a => a.Id != id).Concat(rows.Where(a => a.Id == id))).ToDictionary(a => a.Id);
            Names = facts.Values.ToDictionary(a => a.Id, AccountName.Readable);
            ReadFailure = null;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { ReadFailure = Report(e); return; }
        finally { OnPropertyChanged(nameof(ReadFailure)); }
        OnPropertyChanged(nameof(Names));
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
    public IEnumerable<string> Ids => Rows.Select(row => row.Id);

    /// <summary>Labels for connected accounts, keyed by stable connection ID.</summary>
    public IReadOnlyDictionary<string,string> Names { get; private set; } = new Dictionary<string,string>();
    /// <summary>Account selectors show labels but pass IDs to commands.</summary>
    public IEnumerable<KeyValuePair<string,string>> Options => Ids.Select(id=>new KeyValuePair<string,string>(id,AccountName.Label(Names,id)));
    /// <summary>Cards in the global scope; commands receive the displayed card's ID.</summary>
    public IEnumerable<AccountRow> VisibleRows => accountScope() is { Length: > 0 } id ? Rows.Where(row => row.Id == id) : Rows;
    internal void ScopeChanged() => OnPropertyChanged(nameof(VisibleRows));
    /// <summary>Reloads the same account facts requested when Connections opens.</summary>
    public AsyncRelayCommand RefreshAccount { get; }
    /// <summary>Requests a connection and refreshes the host account list.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
