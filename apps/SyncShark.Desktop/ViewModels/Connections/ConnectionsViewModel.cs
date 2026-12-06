using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private string? selected;
    private IReadOnlyDictionary<string,AccountInfo> facts = new Dictionary<string,AccountInfo>();
    private string output = string.Empty;
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host, Services.IExternalActions external)
    {
        Manage = Bind(target => { external.OpenDropboxFolder(Services.DropboxFolderLink.Account); return Task.CompletedTask; },
            target => target == null || target is string id && Names.ContainsKey(id));
        this.host = host; Connect = Command(async () => {
            var reply = await ConnectAccount(); Output = HostOutcomeText.Display(reply); if (reply.IsOk()) Selected = HostOutcomeText.Data<AccountId>(reply)?.Id;
        });
        Disconnect = Bind(async target => {
            if ((target as string ?? Selected) is not {} id) return;
            var reply = await host.Call("account.disconnect", new AccountId(id));
            Output = HostOutcomeText.Display(reply);
            if (reply.Status is ApiResult.Ok or ApiResult.Partial) {
                await LoadAccounts();
                if (reply.IsOk()) Output = DesktopText.Format("AccountDisconnected", id);
            }
        }, target => (target as string ?? Selected) is {} id && Names.ContainsKey(id));
        Refresh();
    }
    /// <summary>Opens account management in the default browser.</summary>
    public AsyncRelayCommand Manage { get; }
    internal async Task<ApiResult> ConnectAccount()
    {
        var reply = await host.Call("account.connect",new Empty());
        if (reply.IsOk()) await LoadAccounts();
        return reply;
    }

    internal async Task LoadAccounts()
    {
        ApiResult reply;
        try { reply = await host.Call("account.list",new Empty()); }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException) { Output = e.Message; return; }
        if (reply.IsOk()) {
            facts = (HostOutcomeText.Data<AccountInfo[]>(reply) ?? []).ToDictionary(a => a.Id);
            Names = facts.Values.ToDictionary(a => a.Id, ReadableName);
            OnPropertyChanged(nameof(Names));
        }
        else Output = HostOutcomeText.Display(reply);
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
        var idToKeep = Selected;
        Rows = rows;
        OnPropertyChanged(nameof(Rows));
        OnPropertyChanged(nameof(Ids));
        OnPropertyChanged(nameof(Options));
        Selected = idToKeep != null && Ids.Contains(idToKeep) ? idToKeep : null;
    }

    /// <summary>Connection rows join saved accounts to the pairs referencing each ID.</summary>
    public IReadOnlyList<AccountRow> Rows { get; private set; } = [];
    public IEnumerable<string> Ids => Rows.Select(row => row.Id);

    /// <summary>Display facts for one stable connection; an absent account has no confirmed status.</summary>
    public sealed record AccountRow(string Id, AccountInfo? Facts, int PairCount)
    {
        public string Title => Facts == null ? Id : ReadableName(Facts);
        public string Status => DesktopText.Get(Facts == null ? "Unavailable" : "AccountConfigured");
        public string Storage => DesktopText.Format("AccountStorageFormat", Bytes(Facts?.UsedBytes), Bytes(Facts?.TotalBytes));
        public string Plan => DesktopText.Format("AccountPlanFormat", Facts?.AccountType ?? DesktopText.Get("Unavailable"));
        public string Pairs => DesktopText.Format("AccountPairsFormat", PairCount);
        public object[] DetailFields => [new { Label = DesktopText.Get("ConnectionId"), Value = Id }];
        private static string FormatSize(ulong bytes)
        {
            ReadOnlySpan<string> units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
            decimal size = bytes; int unit = 0;
            while (size >= 1000) { size /= 1000; unit++; }
            return $"{size:0.#} {units[unit]}";
        }
        private static string Bytes(ulong? value) => value is {} bytes ? FormatSize(bytes) : DesktopText.Get("Unavailable");
    }

    /// <summary>Labels for connected accounts, keyed by stable connection ID.</summary>
    public IReadOnlyDictionary<string,string> Names { get; private set; } = new Dictionary<string,string>();
    /// <summary>Account selectors show labels but pass IDs to commands.</summary>
    public IEnumerable<KeyValuePair<string,string>> Options => Ids.Select(id=>new KeyValuePair<string,string>(id,Text.DesktopText.AccountLabel(Names,id)));
    /// <summary>The currently selected target for the page's commands.</summary>
    public string? Selected { get => selected; set => SetProperty(ref selected, value); }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a connection and refreshes the host account list.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
