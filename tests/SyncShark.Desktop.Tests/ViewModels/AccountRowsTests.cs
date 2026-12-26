using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class AccountRowsTests
{
    /// <summary>A missing name and an email address are no name to show, so the row shows the ID.</summary>
    [Theory]
    [InlineData("Work", "Work")]
    [InlineData(null, "account-a")]
    [InlineData(" ", "account-a")]
    [InlineData("label@example.invalid", "account-a")]
    public void Row_uses_saved_name_or_the_id(string? name, string expected)
    {
        var row = new AccountRow("account-a", new("account-a", name), 0);
        Assert.Equal(expected, row.Title);
        Assert.Equal("account-a", new AccountRow("account-a", null, 1).Title);
    }

    /// <summary>Two accounts without a readable name can be told apart where one is picked and where one is named; a named one shows its name alone.</summary>
    [Fact]
    public async Task Choices_between_accounts_without_a_name_show_their_ids()
    {
        var source = new FilesReadTests.Source { Accounts = [new("a", "Work"), new("b"), new("c", "c@example.invalid")] };
        var accounts = new ConnectionsViewModel(source, new RecordingExternalActions());
        await accounts.LoadAccounts();
        string[] expected = ["Work", "b", "c"];
        Assert.Equal(expected, accounts.Options.Select(o => o.Value));
        Assert.Equal(expected, accounts.Ids.Select(id => AccountName.Label(accounts.Names, id)));
        Assert.Equal(expected, PairDraft.AccountOptions(accounts.Ids, accounts.Names, "b").Select(o => o.Value));
        var files = new Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel(source, accounts, new RecordingExternalActions(), () => { }, () => { });
        files.SetVisible(true);
        Assert.Equal(expected.Order(), files.Rows.Select(row => row.Name).Order());
        files.SetVisible(false);
    }

    /// <summary>Memory that runs out while the accounts are read is not shown as an account problem.</summary>
    [Fact]
    public async Task Exhausted_memory_is_not_an_account_failure()
    {
        var accounts = new ConnectionsViewModel(new Exhausted(new([])), new RecordingExternalActions());
        await Assert.ThrowsAsync<OutOfMemoryException>(() => accounts.LoadAccounts());
        Assert.Null(accounts.ReadFailure);
        await Assert.ThrowsAsync<OutOfMemoryException>(() => accounts.ConnectAccount(_ => Assert.Fail("Shown as an answer")));
    }

    private sealed class Exhausted(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => Task.FromException<ApiResult>(new OutOfMemoryException());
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

    /// <summary>Refresh Account, and Retry after a failed read, leave one line without the account; a read by the app leaves none.</summary>
    [Fact]
    public async Task A_press_that_reads_the_accounts_leaves_one_line()
    {
        var accounts = new ConnectionsViewModel(ReleasedCommandHost.Sample(), new RecordingExternalActions());
        await FailureLog.Presses(() => accounts.LoadAccounts());
        await FailureLog.Presses(() => accounts.RefreshAccount.ExecuteAsync(TestHost.WorkAccountId), nameof(ClientKey.RefreshAccount));
        await FailureLog.Presses(() => accounts.RefreshAccount.ExecuteAsync(), nameof(ClientKey.Retry));
    }

    [Fact]
    public async Task Disconnect_targets_row_id_not_detail_selection_and_preserves_pair_count()
    {
        const string id = "acct-personal";
        var host = ReleasedCommandHost.Sample();
        var external = new RecordingExternalActions();
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var vm = new ConnectionsViewModel(host, external, dialogs: dialogs);
        await vm.LoadAccounts();
        await vm.CopyId.ExecuteAsync(id);
        Assert.Equal(id, Assert.Single(external.CopiedTexts));
        Assert.False(vm.Disconnect.CanExecute(null));
        var sends = host.Sends;
        await vm.Disconnect.ExecuteAsync(id);
        Assert.Equal(sends, host.Sends);
        Assert.Contains(id, vm.Names.Keys);
        // The question shows the name the user knows, not the ID.
        Assert.Equal(new ConfirmRequest("Disconnect", "Personal account", "Disconnect", "Cancel", true), Assert.Single(dialogs.Confirmations));
        dialogs.ConfirmResult = true;
        await vm.Disconnect.ExecuteAsync(id);
        Assert.Equal([TestHost.WorkAccountId], vm.Names.Keys);
        var row = Assert.Single(vm.Rows, x => x.Id == id);
        Assert.Equal(1, row.PairCount);
        Assert.Null(row.Facts);
        Assert.Equal(ClientText.Get(ClientKey.Unavailable), row.Status);
    }

    /// <summary>A full read asked before a disconnect and answered after it does not bring the account back.</summary>
    [Fact]
    public async Task A_read_from_before_a_disconnect_does_not_restore_the_account()
    {
        var host = new HeldRead(new([]));
        var vm = new ConnectionsViewModel(host, new RecordingExternalActions(), dialogs: new RecordingDialogService());
        await vm.Connect.ExecuteAsync();
        var id = Assert.Single(vm.Ids);
        host.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = vm.RefreshAccount.ExecuteAsync();
        await vm.Disconnect.ExecuteAsync(id);
        Assert.Empty(vm.Ids);
        host.Release();
        await older;
        Assert.Empty(vm.Ids);
        Assert.Null(vm.ReadFailure);
        Assert.False(vm.Reading);
    }

    // Holds the next account list after taking its reply, as a slow Dropbox answer would.
    private sealed class HeldRead(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        private TaskCompletionSource? held;
        internal TaskCompletionSource? Hold { get; set; }
        internal void Release() => held!.SetResult();
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            var reply = await Host.Call(method, input, ct);
            if (input is AccountList && Hold is { } gate) { (held, Hold) = (gate, null); await gate.Task; }
            return reply;
        }
    }
}
