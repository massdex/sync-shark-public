using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Connections;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class AccountRowsTests
{
    [Theory]
    [InlineData("Work", "Work")]
    [InlineData(null, "account-a")]
    [InlineData(" ", "account-a")]
    [InlineData("label@example.invalid", "account-a")]
    public void Row_uses_saved_name_or_id(string? name, string expected)
    {
        var row = new ConnectionsViewModel.AccountRow("account-a", new("account-a", name), 0);
        Assert.Equal(expected, row.Title);
    }

    /// <summary>A refused refresh keeps the last account rows until a retry succeeds.</summary>
    [Fact]
    public async Task Refused_refresh_keeps_the_last_account_rows_until_a_successful_retry()
    {
        var pair = TestHost.Pair("a", "Pair A", @"C:\sample", "/sample", "first");
        var host = new ReleasedCommandHost([pair]);
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        await accounts.LoadAccounts();
        var rows = accounts.Rows;
        var original = Assert.Single(rows);
        Assert.Equal(1, original.PairCount);

        Assert.True((await host.Call(HostMethods.PairRemove, new RemovePair(pair.Definition.Id))).IsOk());
        host.StartupRefusal = "Account list unavailable";
        await accounts.LoadAccounts();
        Assert.Equal(host.StartupRefusal, accounts.ReadFailure);
        Assert.Same(rows, accounts.Rows);

        host.StartupRefusal = null;
        await accounts.RefreshAccount.ExecuteAsync();
        Assert.Null(accounts.ReadFailure);
        Assert.Equal(original with { PairCount = 0 }, Assert.Single(accounts.Rows));
    }

    [Fact]
    public async Task Disconnect_targets_row_id_not_detail_selection_and_preserves_pair_count()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("a", "Pair A", @"C:\sample", "/sample", "first"),
            TestHost.Pair("b", "Pair B", @"C:\other", "/other", "second")]);
        var external = new RecordingExternalActions();
        var vm = new ConnectionsViewModel(host, external);
        await vm.LoadAccounts();
        await vm.CopyId.ExecuteAsync("second");
        Assert.Equal("second", Assert.Single(external.CopiedTexts));
        Assert.False(vm.Disconnect.CanExecute(null));
        await vm.Disconnect.ExecuteAsync("second");
        Assert.Contains("first", vm.Names.Keys);
        var row = Assert.Single(vm.Rows, x => x.Id == "second");
        Assert.Equal(1, row.PairCount);
        Assert.Null(row.Facts);
        Assert.Equal(DesktopText.Get("Unavailable"), row.Status);
    }
}
