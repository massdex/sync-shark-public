using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly Func<string> accountScope;
    private IReadOnlyDictionary<string,AccountInfo> facts = new Dictionary<string,AccountInfo>();
    private string output = string.Empty;
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host, Services.IExternalActions external, Func<string>? accountScope = null)
    {
        this.accountScope = accountScope ?? (() => string.Empty);
        CopyId = Command<string>(external.CopyText);
        Manage = Bind(target => { external.OpenDropboxFolder(Services.DropboxFolderLink.Account); return Task.CompletedTask; },
            target => target is string id && Names.ContainsKey(id));
        RefreshAccount = Bind(target => LoadAccounts((string)target!), target => target is string id && Ids.Contains(id));
        this.host = host; Connect = Command(async () => {
            var reply = await ConnectAccount(); Output = HostOutcomeText.Display(reply);
        });
        Disconnect = Bind(async target => {
            if (target is not string id) return;
            var reply = await host.Call("account.disconnect", new AccountId(id));
            Output = HostOutcomeText.Display(reply);
            if (reply.Status is ApiResult.Ok or ApiResult.Partial) {
                await LoadAccounts();
                if (reply.IsOk()) Output = DesktopText.Format("AccountDisconnected", id);
            }
        }, target => target is string id && Names.ContainsKey(id));
        Refresh();
    }
    public AsyncRelayCommand CopyId { get; }
    /// <summary>Opens account management in the default browser.</summary>
    public AsyncRelayCommand Manage { get; }
    internal async Task<ApiResult> ConnectAccount()
    {
        var reply = await host.Call("account.connect",new Empty());
        if (reply.IsOk()) await LoadAccounts();
        return reply;
    }

    internal string? ReadFailure {get;private set;}
    private int reads;
    public bool Reading => reads!=0;
    internal async Task LoadAccounts(string? id = null)
    {
        ReadFailure=null; reads++; OnPropertyChanged(nameof(Reading));
        ApiResult reply;
        try { reply = await host.Call(HostMethods.For<AccountList>(),new AccountList(id)); }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException) { Output = ReadFailure = e.Message; OnPropertyChanged(nameof(ReadFailure)); return; }
        finally { reads--; OnPropertyChanged(nameof(Reading)); }
        if (reply.IsOk()) {
            var rows = HostOutcomeText.Data<AccountInfo[]>(reply) ?? [];
            facts = (id == null ? rows : facts.Values.Where(a => a.Id != id).Concat(rows.Where(a => a.Id == id))).ToDictionary(a => a.Id);
            Names = facts.Values.ToDictionary(a => a.Id, ReadableName);
            OnPropertyChanged(nameof(Names));
        }
        else Output = ReadFailure = HostOutcomeText.Display(reply);
        OnPropertyChanged(nameof(ReadFailure));
        Refresh();
    }

    internal static string ReadableName(AccountInfo account) =>
        string.IsNullOrWhiteSpace(account.DisplayName) || System.Net.Mail.MailAddress.TryCreate(account.DisplayName, out _) ? account.Id : account.DisplayName;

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
        public string Title => Facts == null ? Id : ReadableName(Facts);
        public string Provider => Facts?.Provider switch { global::SyncShark.Dropbox.DropboxProtocol.ProviderId => DesktopText.Get("Dropbox"), {} other => other, null => DesktopText.Get("Unavailable") };
        public string Icon => Facts?.Provider == global::SyncShark.Dropbox.DropboxProtocol.ProviderId ? global::SyncShark.Dropbox.DropboxProtocol.ProviderId : "cloud";
        public string Space => FormatSpace("FilesSpaceFormat");
        public string Status => DesktopText.Get(Facts == null ? "Unavailable" : "AccountConfigured");
        public string Storage => FormatSpace("AccountStorageFormat");
        private string FormatSpace(string format) => Facts?.UsedBytes == null && Facts?.TotalBytes == null ? DesktopText.Get("Unavailable") : DesktopText.Format(format, Bytes(Facts?.UsedBytes), Bytes(Facts?.TotalBytes));
        public string Plan => Facts?.AccountType ?? DesktopText.Get("Unavailable");
        public string Pairs => DesktopText.Format("AccountPairsFormat", PairCount);
        private static string Bytes(ulong? value) => value is {} bytes ? DesktopText.FormatSize(bytes) : DesktopText.Get("Unavailable");
    }

    /// <summary>Labels for connected accounts, keyed by stable connection ID.</summary>
    public IReadOnlyDictionary<string,string> Names { get; private set; } = new Dictionary<string,string>();
    /// <summary>Account selectors show labels but pass IDs to commands.</summary>
    public IEnumerable<KeyValuePair<string,string>> Options => Ids.Select(id=>new KeyValuePair<string,string>(id,Text.DesktopText.AccountLabel(Names,id)));
    /// <summary>Cards in the global scope; commands receive the displayed card's ID.</summary>
    public IEnumerable<AccountRow> VisibleRows => accountScope() is { Length: > 0 } id ? Rows.Where(row => row.Id == id) : Rows;
    internal void ScopeChanged() => OnPropertyChanged(nameof(VisibleRows));
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Reloads the same account facts requested when Connections opens.</summary>
    public AsyncRelayCommand RefreshAccount { get; }
    /// <summary>Requests a connection and refreshes the host account list.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
