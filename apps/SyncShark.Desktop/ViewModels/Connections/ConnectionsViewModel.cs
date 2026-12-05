using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private string[] connected = [];
    private string? selected;
    private string output = string.Empty;
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host, Services.IExternalActions external)
    {
        Manage = Command(() => external.OpenDropboxFolder(Services.DropboxFolderLink.Account));
        this.host = host; Connect = Command(async () => {
            var reply = await ConnectAccount(); Output = HostOutcomeText.Display(reply); if (reply.IsOk()) Selected = HostOutcomeText.Data<AccountId>(reply)?.Id;
        });
        Disconnect = Command(async () => { if (Selected is not {} id) return; var reply = await host.Call("account.disconnect",new AccountId(id)); Output = HostOutcomeText.Display(reply); if (reply.Status is ApiResult.Ok or ApiResult.Partial) { await LoadAccounts(); if(reply.IsOk()) Output = Text.DesktopText.Format("AccountDisconnected", id); } });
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
            connected = HostOutcomeText.Data<string[]>(reply) ?? [];
            Names = reply.AccountNames;
            OnPropertyChanged(nameof(Names));
        }
        else Output = HostOutcomeText.Display(reply);
        Refresh();
    }

    internal void Refresh() { OnPropertyChanged(nameof(Ids)); OnPropertyChanged(nameof(Options)); OnPropertyChanged(nameof(PairChoices)); if (Selected != null && !Ids.Contains(Selected)) Selected = null; }

    /// <summary>Lists distinct pair-referenced IDs and connected IDs from the host.</summary>
    public IEnumerable<string> Ids => host.Pairs.Select(p => p.Definition.ConnectionId).Concat(connected).Distinct(StringComparer.Ordinal);
    /// <summary>Display names keyed by stable connection ID; older hosts can omit them.</summary>
    public IReadOnlyDictionary<string,string>? Names { get; private set; }
    /// <summary>Account selectors show labels but pass IDs to commands.</summary>
    public IEnumerable<KeyValuePair<string,string>> Options => Ids.Select(id=>new KeyValuePair<string,string>(id,Text.DesktopText.AccountLabel(Names,id)));
    /// <summary>Home still targets a pair, including when several pairs share an account.</summary>
    public IEnumerable<KeyValuePair<PairInfo,string>> PairChoices => host.Pairs.Select(p=>new KeyValuePair<PairInfo,string>(p,
        Text.DesktopText.Format("PairAccountFormat",p.Definition.Name,Text.DesktopText.AccountLabel(Names,p.Definition.ConnectionId))));
    /// <summary>The currently selected target for the page's commands.</summary>
    public string? Selected { get => selected; set => SetProperty(ref selected, value); }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a connection and refreshes the host account list.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
