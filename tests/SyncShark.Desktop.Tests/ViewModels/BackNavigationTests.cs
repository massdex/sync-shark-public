using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

public sealed class BackNavigationTests
{
    [Fact]
    public async Task Cancel_keeps_the_page_and_history_until_the_draft_is_discarded()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync(); var home = shell.SelectedNavigation;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.Selected = shell.PairsPage.Pairs.First(); shell.PairsPage.Draft = "*.tmp";
        await shell.Back.ExecuteAsync(); Assert.Same(shell.PairsPage, shell.CurrentViewModel);
        dialogs.DraftAnswer = DraftChoice.Discard;
        await shell.Back.ExecuteAsync(); Assert.Same(shell.Runs, shell.CurrentViewModel);
        await shell.Back.ExecuteAsync(); Assert.Same(home, shell.SelectedNavigation);
        Assert.False(shell.Back.CanExecute(null));
    }
}
