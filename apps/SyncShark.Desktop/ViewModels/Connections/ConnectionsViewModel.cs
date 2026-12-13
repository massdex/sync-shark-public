using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly Func<string> accountScope;
    private IReadOnlyDictionary<string,AccountInfo> facts = new Dictionary<string,AccountInfo>();
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host, Services.IExternalActions external, Func<string>? accountScope = null)
    {
        this.accountScope = accountScope ?? (() => string.Empty);
        CopyId = Command<string>(external.CopyText);
        Manage = Bind(target => { external.OpenLink(Services.DropboxFolderLink.Account); return Task.CompletedTask; },
            target => target is string id && Names.ContainsKey(id));
        RefreshAccount = Bind(target => LoadAccounts(target as string), target => target == null || target is string id && Ids.Contains(id));
        this.host = host; Connect = Restarting(() => ConnectAccount(reply => ErrorMessage = reply.IsOk() ? null : HostOutcomeText.Display(reply)));
        Disconnect = Bind(async target => {
            if (target is not string id) return;
            var reply = await host.Call(HostMethods.AccountDisconnect, new AccountId(id));
            ErrorMessage = reply.IsOk() ? null : HostOutcomeText.Display(reply);
            if (reply.Status is ApiResult.Ok or ApiResult.Partial) await LoadAccounts();
        }, target => target is string id && Names.ContainsKey(id));
        Refresh();
    }
    public AsyncRelayCommand CopyId { get; }
    /// <summary>Opens account management in the default browser.</summary>
    public AsyncRelayCommand Manage { get; }
    private readonly FreshnessGate connects = new(new WpfUiDispatcher());
    /// <summary>Starts a sign-in; one started while another is pending replaces it in the host. Only the newest sign-in
    /// publishes: its account rows and its outcome (<paramref name="show"/>) are applied only while it is still current.</summary>
    internal async Task ConnectAccount(Action<ApiResult> show)
    {
        async Task<ApiResult> Connect() => await host.Call(HostMethods.AccountConnect,new Empty());
        var generation = connects.Advance();
        var connect = Connect();
        await ((Task)connect).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        if (connect.IsCompletedSuccessfully && connect.Result.IsOk()) await LoadAccounts(current: () => connects.IsCurrent(generation));
        // The one freshness check covers both outcomes: only a current sign-in shows its reply or rethrows its failure.
        connects.Apply(generation, connect, done => show(done.GetAwaiter().GetResult()));
    }

    public string? ReadFailure {get;private set;}
    private int reads;
    private readonly FreshnessGate fullReads = new(new Services.WpfUiDispatcher());
    public bool Reading => reads!=0;
    // A full read replaces every fact, so it drops every older reply, a disconnect's included; a scoped read replaces one
    // account's fact, so it drops nothing and is dropped only by a full read started after it.
    internal async Task LoadAccounts(string? id = null, Func<bool>? current = null)
    {
        var generation = id == null ? fullReads.Advance() : fullReads.Generation;
        async Task<ApiResult> Read() => await host.Call(HostMethods.For<AccountList>(),new AccountList(id));
        reads++; OnPropertyChanged(nameof(Reading));
        var read = Read();
        await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        reads--; OnPropertyChanged(nameof(Reading));
        // One freshness guard for both outcomes: a stale read (an older sign-in's, or one a later full read replaced)
        // publishes neither its rows nor its failure.
        if (current?.Invoke() == false || !fullReads.IsCurrent(generation)) return;
        try {
            var reply = await read;
            if (!reply.IsOk()) { ReadFailure = HostOutcomeText.Display(reply); return; }
            var rows = HostOutcomeText.Data<AccountInfo[]>(reply) ?? [];
            facts = (id == null ? rows : facts.Values.Where(a => a.Id != id).Concat(rows.Where(a => a.Id == id))).ToDictionary(a => a.Id);
            Names = facts.Values.ToDictionary(a => a.Id, AccountName.Readable);
            ReadFailure = null;
        }
        catch (Exception e) { ReadFailure = e.Message; return; }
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

    /// <summary>Display facts for one stable connection; an absent account has no confirmed status.</summary>
    public sealed record AccountRow(string Id, AccountInfo? Facts, int PairCount)
    {
        public string Title => Facts == null ? Id : AccountName.Readable(Facts);
        public string Provider => Facts?.Provider switch { global::SyncShark.Dropbox.DropboxProtocol.ProviderId => ClientText.Get(ClientKey.Dropbox), {} other => other, null => ClientText.Get(ClientKey.Unavailable) };
        public string Icon => Facts?.Provider == global::SyncShark.Dropbox.DropboxProtocol.ProviderId ? global::SyncShark.Dropbox.DropboxProtocol.ProviderId : "cloud";
        public string Space => FormatSpace("FilesSpaceFormat");
        public string Status => ClientText.Get(Facts == null ? ClientKey.Unavailable : ClientKey.AccountConfigured);
        public string Storage => FormatSpace("AccountStorageFormat");
        private string FormatSpace(string format) => Facts?.UsedBytes == null && Facts?.TotalBytes == null ? ClientText.Get(ClientKey.Unavailable) : DesktopText.Format(format, Bytes(Facts?.UsedBytes), Bytes(Facts?.TotalBytes));
        public string Plan => Facts?.AccountType ?? ClientText.Get(ClientKey.Unavailable);
        public string Pairs => DesktopText.Format("AccountPairsFormat", PairCount);
        private static string Bytes(ulong? value) => value is {} bytes ? ClientText.FormatSize(bytes) : ClientText.Get(ClientKey.Unavailable);
    }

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
