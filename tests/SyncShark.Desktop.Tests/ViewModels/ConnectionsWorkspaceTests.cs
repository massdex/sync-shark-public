namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Connections on the released host.</summary>
public class ConnectionsWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");

    /// <summary>Manage is a link, not a host command.</summary>
    [Fact]
    public async Task Manage_opens_the_Dropbox_account_page_without_sending_a_host_command()
    {
        var host = new ReleasedCommandHost([pair]); var external = new RecordingExternalActions();
        var accounts = new ConnectionsViewModel(host, external); await accounts.LoadAccounts();
        var sends = host.Sends; await accounts.Manage.ExecuteAsync(pair.Definition.ConnectionId);
        Assert.Equal("https://www.dropbox.com/account", Assert.Single(external.OpenedLinks));
        Assert.Equal(sends, host.Sends);
    }
}
