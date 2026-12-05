using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Add pair against the fake host: accounts, creation, refusals and the lost reply.</summary>
public sealed class AddPairViewModelTests
{
    [Fact]
    public async Task Load_lists_only_distinct_accounts_referenced_by_pairs()
    {
        var host = ReleasedCommandHost.Sample();
        var viewModel = new AddPairViewModel(host, new RecordingDialogService());

        await viewModel.Load();

        Assert.True(viewModel.HasAccounts);
        Assert.Equal(2, viewModel.Accounts.Count);
        Assert.Contains(viewModel.AccountOptions, o => o.Key == TestHost.WorkAccountId && o.Value == "Work account");
        Assert.NotNull(viewModel.SelectedAccount);
        Assert.Equal(FirstSyncRule.NewestWins, viewModel.SelectedFirstSync.Rule);
    }



    [Fact]
    public async Task Invalid_fields_show_feedback_without_sending_or_closing()
    {
        var host = ReleasedCommandHost.Sample();
        var viewModel = new AddPairViewModel(host, new RecordingDialogService())
        {
            NameText = string.Empty,
            LocalRoot = @"C:\Sample\New",
            DropboxPath = "/New",
        };
        await viewModel.Load();
        var closed = false;
        viewModel.CloseRequested += () => closed = true;

        var sends = host.Sends;
        viewModel.CreateCommand.Execute(null);
        Assert.Equal(sends, host.Sends);

        Assert.False(viewModel.Created);
        Assert.False(closed);
        Assert.True(viewModel.HasRefusal);
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("InvalidPairFields"), viewModel.RefusalMessage);
    }


    [Fact]
    public async Task An_unavailable_host_is_reported_when_accounts_are_read()
    {
        var host = ReleasedCommandHost.Sample();
        host.Present = false;
        var viewModel = new AddPairViewModel(host, new RecordingDialogService());

        await viewModel.Load();

        Assert.True(viewModel.HasAccountsError);
        Assert.Equal(FakeHostText.HostCannotServe, viewModel.AccountsError);
        Assert.False(viewModel.HasAccounts);
    }

    [Fact]
    public void Browse_uses_the_folder_picker_answer()
    {
        var host = ReleasedCommandHost.Sample();
        var dialogs = new RecordingDialogService { FolderToPick = @"C:\Sample\Chosen" };
        var viewModel = new AddPairViewModel(host, dialogs);

        viewModel.BrowseLocalCommand.Execute(null);

        Assert.Equal(@"C:\Sample\Chosen", viewModel.LocalRoot);
    }
}
