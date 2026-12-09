using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class BackNavigationTests
{
    [Fact]
    public async Task Sidebar_navigation_keeps_the_page_until_the_draft_is_discarded()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync(); var home = shell.SelectedNavigation;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.Selected = shell.PairsPage.Pairs.First().Facts; shell.PairsPage.Draft = "*.tmp";
        shell.SelectedNavigation = home; Assert.Same(shell.PairsPage, shell.CurrentViewModel);
        dialogs.DraftAnswer = DraftChoice.Discard;
        shell.SelectedNavigation = home; Assert.Same(home, shell.SelectedNavigation); Assert.Same(home!.ViewModel, shell.CurrentViewModel);
    }

    [Fact]
    public async Task Account_switch_keeps_the_scope_until_the_draft_is_discarded()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.Selected = shell.PairsPage.Pairs.First().Facts; shell.PairsPage.Draft = "*.tmp";
        var other = host.Commands.Pairs.First().Definition.ConnectionId;
        shell.SelectedAccountId = other;
        Assert.Empty(shell.SelectedAccountId); Assert.Equal("*.tmp", shell.PairsPage.Draft);
        dialogs.DraftAnswer = DraftChoice.Discard;
        shell.SelectedAccountId = other;
        Assert.Equal(other, shell.SelectedAccountId); Assert.NotEqual("*.tmp", shell.PairsPage.Draft);
    }

    [Fact]
    public async Task Account_scope_filters_activity_without_changing_the_connection_action_target()
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var pairs = host.Commands.Pairs;
        var id = pairs.First().Definition.ConnectionId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);

        shell.SelectedAccountId = id;
        Assert.Equal(pairs.Where(p => p.Definition.ConnectionId == id).Select(p => p.Definition.Id), shell.Runs.PairOptions.Where(p => p.PairId.Length != 0).Select(p => p.PairId));
        Assert.Equal(id, Assert.Single(shell.Accounts.VisibleRows).Id);
        shell.SelectedAccountId = shell.AccountOptions.First().Key;
        Assert.Equal(shell.Accounts.Rows, shell.Accounts.VisibleRows);
        Assert.Single(shell.Runs.PairOptions, p => p.PairId.Length == 0);
        Assert.Equal(pairs.Count, shell.Runs.PairOptions.Count(p => p.PairId.Length != 0));
    }
}
