using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.ViewModels.Home;

namespace Massdex.SyncShark.Desktop.ViewModels.Connections;

/// <summary>Presents pair-referenced connection IDs and explicit connect and disconnect actions.</summary>
public sealed class ConnectionsViewModel : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly HashSet<string> connected = new(StringComparer.Ordinal);
    private string? selected;
    private string output = string.Empty;
    /// <summary>Binds connection commands to the supplied released host.</summary>
    public ConnectionsViewModel(IStructuredHost host)
    {
        this.host = host; Connect = Command(async () => {
            var reply = await ConnectAccount(); Output = HostOutcomeText.Display(reply); if (reply.Status == "ok") Selected = HostOutcomeText.Data<AccountId>(reply)?.Id;
        });
        Disconnect = Command(async () => { if (Selected is not {} id) return; var reply = await host.Call("account.disconnect",new AccountId(id)); Output = HostOutcomeText.Display(reply); if (reply.Status is "ok" or "partial") { connected.Remove(id); Refresh(); if(reply.Status=="ok") Output = Text.DesktopText.Format("AccountDisconnected", id); } });
    }
    internal async Task<ApiResult> ConnectAccount()
    {
        var reply = await host.Call("account.connect",new Empty());
        if (reply.Status == "ok") { if (HostOutcomeText.Data<AccountId>(reply) is {} account) connected.Add(account.Id); Refresh(); }
        return reply;
    }

    internal void Refresh() { OnPropertyChanged(nameof(Ids)); if (Selected != null && !Ids.Contains(Selected)) Selected = null; }

    /// <summary>Lists distinct pair-referenced IDs and IDs obtained by connecting in this session.</summary>
    public IEnumerable<string> Ids => host.Pairs.Select(p => p.Definition.ConnectionId).Concat(connected).Distinct(StringComparer.Ordinal);
    /// <summary>The currently selected target for the page's commands.</summary>
    public string? Selected { get => selected; set => SetProperty(ref selected, value); }
    /// <summary>The returned command text displayed on this page.</summary>
    public string Output { get => output; private set => SetProperty(ref output, value); }
    /// <summary>Requests a connection and retains the returned ID for this session.</summary>
    public AsyncRelayCommand Connect { get; }
    /// <summary>Requests disconnection of the selected ID without removing pair definitions.</summary>
    public AsyncRelayCommand Disconnect { get; }
}
