using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class AccountRowsTests
{
    /// <summary>The footer and the Connections menu resolve the draft first, then open only the returned account.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Google_connect_opens_the_card_under_all_accounts(bool footer)
    {
        var host = new DriveFolderPickerTests.Source(); var dialogs = new RecordingDialogService { FileToPick = @"C:\Sample\client.json" };
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host);
        await shell.LoadAsync(); shell.SelectedAccountId = "files";
        var accounts = shell.Accounts;
        if (footer) {
            shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
            await shell.PairsPage.Add.ExecuteAsync(); var draft = shell.PairsPage.Selected;
            await shell.PairsPage.Accounts.ConnectGoogle.ExecuteAsync();
            Assert.Equal(1, dialogs.DraftQuestions); Assert.Same(draft, shell.PairsPage.Selected); Assert.Same(shell.PairsPage, shell.CurrentViewModel);
            Assert.Empty(dialogs.Confirmations); Assert.Empty(host.Connects); Assert.Equal("files", shell.SelectedAccountId);
            dialogs.DraftAnswer = DraftChoice.Discard;
        } else shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == accounts);
        await (footer ? shell.PairsPage.Accounts : accounts).ConnectGoogle.ExecuteAsync();
        Assert.Same(accounts, shell.CurrentViewModel); Assert.Empty(shell.SelectedAccountId);
        Assert.Equal(["", "files"], shell.AccountOptions.Select(option => option.Key));
        var question = Assert.Single(dialogs.Confirmations);
        Assert.Contains(ClientText.Get(ClientKey.GoogleReadAccess), question.Message);
        Assert.DoesNotContain("Nothing will sync.", question.Message);
        Assert.Contains(ClientText.Get(ClientKey.GoogleDowngrade), question.Message);
        Assert.Equal(new ConnectAccount(global::SyncShark.Cli.Shared.CliSyntax.GoogleService, dialogs.FileToPick), Assert.Single(host.Connects));
        var card = Assert.Single(accounts.VisibleRows, row => row.Picker != null);
        Assert.Equal("one", card.Id); Assert.Equal("Google Drive", card.Provider); Assert.Equal("cloud", card.Icon);
        Assert.False(accounts.Manage.CanExecute(card.Id)); Assert.Equal("one", Assert.Single(host.Reads).Request.Account);
        dialogs.FileToPick = null; await accounts.ConnectGoogle.ExecuteAsync("two");
        Assert.Equal(new ConnectAccount(global::SyncShark.Cli.Shared.CliSyntax.GoogleService, Account: "two"), host.Connects.Last());
        Assert.Equal("two", Assert.Single(accounts.VisibleRows, row => row.Picker != null).Id);
        shell.SelectedAccountId = "files"; shell.SelectedAccountId = ""; Assert.All(accounts.VisibleRows, row => Assert.Null(row.Picker));
        await accounts.Browse.ExecuteAsync("two"); await accounts.Disconnect.ExecuteAsync("two");
        Assert.Equal(ClientText.Format(ClientKey.DisconnectFromPc, "Personal"), dialogs.Confirmations.Last().Message);
        Assert.DoesNotContain(accounts.Rows, row => row.Id == "two"); Assert.Contains("files", accounts.Ids);
    }

    /// <summary>The tray can be the first use of the main window. Either cancellation ends the request.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Google_shows_the_window_before_consent_and_stops_on_cancel(bool consent)
    {
        var source = new DriveFolderPickerTests.Source();
        var dialogs = new RecordingDialogService { ConfirmResult = consent, FileToPick = consent ? null : @"C:\Sample\client.json" };
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), source);
        await shell.LoadAsync();
        var shownBeforeConsent = false;
        shell.ShowWindowRequested += () => shownBeforeConsent = dialogs.Confirmations.Count == 0;
        await shell.Accounts.ConnectGoogle.ExecuteAsync();
        Assert.True(shownBeforeConsent); Assert.Single(dialogs.Confirmations);
        Assert.Same(shell.Accounts, shell.CurrentViewModel); Assert.Empty(source.Connects); Assert.Null(shell.Accounts.Progress);
    }

    /// <summary>Leaving the page or hiding the window dismisses the picker, not the browser's answer.</summary>
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true), InlineData(true, true)]
    public async Task Google_keeps_the_answer_without_reopening_the_card(bool hide, bool refused)
    {
        var gate = new TaskCompletionSource<ApiResult>();
        var source = new DriveFolderPickerTests.Source { SignIn = gate.Task, Accounts = [new("files")] };
        var dialogs = new RecordingDialogService { FileToPick = @"C:\Sample\client.json" };
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), source);
        await shell.LoadAsync(); var home = shell.SelectedNavigation; shell.SelectedAccountId = "files";
        var accounts = shell.Accounts; var pending = accounts.ConnectGoogle.ExecuteAsync();
        Assert.NotNull(accounts.Progress); Assert.Same(accounts, shell.CurrentViewModel);
        if (hide) await shell.HideWindow.ExecuteAsync((Action)(() => shell.WindowShown(false)));
        else shell.SelectedNavigation = home;
        Assert.Null(accounts.Progress);
        if (!refused) source.Accounts = [.. source.Accounts, DriveFolderPickerTests.Drive("new")];
        gate.SetResult(refused ? new(ApiResult.Refused, Reason: "denied") : new(ApiResult.Ok, new AccountId("new")));
        await pending;
        Assert.Equal(source.Accounts.Select(a => a.Id), accounts.Rows.Select(row => row.Id));
        Assert.Equal(refused ? "denied" : null, accounts.ErrorMessage);
        Assert.Same(hide ? accounts : home!.ViewModel, shell.CurrentViewModel);
        Assert.Equal("files", shell.SelectedAccountId); Assert.Empty(source.Reads);
    }

    /// <summary>A successful reply for another connected account cannot complete a reconnect.</summary>
    [Fact]
    public async Task Reconnect_requires_the_same_account()
    {
        var source = new DriveFolderPickerTests.Source { SignIn = Task.FromResult(new ApiResult(ApiResult.Ok, new AccountId("two"))) };
        var accounts = new ConnectionsViewModel(source, new RecordingExternalActions(), dialogs: new RecordingDialogService());
        await accounts.LoadAccounts(); await accounts.ConnectGoogle.ExecuteAsync("one");
        Assert.Equal("one", Assert.Single(source.Connects).Account); Assert.Empty(source.Reads);
        Assert.Equal("The account change did not finish. Refresh Connections.", accounts.ErrorMessage);
    }

    /// <summary>The log retains the cause of both failed calls, not just their status.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Google_sign_in_and_listing_log_the_failure(bool browse)
    {
        var failure = Task.FromException<ApiResult>(new FormatException(FailureLog.Raw));
        var source = new DriveFolderPickerTests.Source { SignIn = failure, Terminal = failure };
        var accounts = new ConnectionsViewModel(source, new RecordingExternalActions(), dialogs: new RecordingDialogService());
        await accounts.LoadAccounts();
        var command = browse ? accounts.Browse : accounts.ConnectGoogle;
        var line = Assert.Single(await FailureLog.Of(() => command.ExecuteAsync("one")));
        Assert.Equal(browse ? nameof(DriveFolderPicker) : HostMethods.AccountConnect, line.Operation);
        Assert.Contains(FailureLog.Raw, line.Text);
    }

    /// <summary>A partial publication and an older sign-in success cannot open a card.</summary>
    [Fact]
    public async Task Google_only_publishes_the_latest_complete_sign_in()
    {
        var gate = new TaskCompletionSource<ApiResult>(); var source = new DriveFolderPickerTests.Source { SignIn = gate.Task };
        var vm = new ConnectionsViewModel(source, new RecordingExternalActions(), dialogs: new RecordingDialogService { FileToPick = @"C:\Sample\client.json" });
        var first = vm.ConnectGoogle.ExecuteAsync(); Assert.Equal(ClientText.Get(ClientKey.ConnectingGoogleDrive), vm.Progress);
        source.SignIn = Task.FromResult(new ApiResult(ApiResult.Partial, new AccountId("two"), "partial"));
        await vm.ConnectGoogle.ExecuteAsync(); Assert.Null(vm.Progress); Assert.NotEmpty(vm.Rows);
        gate.SetResult(new(ApiResult.Ok, new AccountId("one"))); await first;
        Assert.Equal("partial", vm.ErrorMessage); Assert.Empty(source.Reads); Assert.All(vm.VisibleRows, row => Assert.Null(row.Picker));
    }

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
