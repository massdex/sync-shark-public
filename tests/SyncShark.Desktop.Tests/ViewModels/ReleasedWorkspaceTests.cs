namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shell and the tray on the released host: drafts guard navigation, quitting and repairs.</summary>
public class ReleasedWorkspaceTests
{
    private readonly PairInfo pair = TestHost.Pair("p", "Documents", @"C:\sample", "/sample", "account");
    private readonly RecordingDialogService dialogs = new();

    [Fact]
    public void Failed_status_keeps_last_known_pairs_but_a_successful_empty_page_clears_them()
    {
        using var host=new Massdex.SyncShark.Desktop.Host.LiveHost(); host.ReadPairs([pair]);
        Assert.Empty(host.ReadPairs(null)); Assert.Equal(pair,Assert.Single(host.Pairs));
        host.ReadPairs([]); Assert.Empty(host.Pairs);
    }

    [Fact]
    public void Tray_quit_respects_dirty_editor_cancellation()
    {
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), new ReleasedCommandHost(new[] {pair}));
        var quits = 0; shell.QuitRequested += () => quits++; shell.PairsPage!.Draft = IgnoreRule.Parse("FileName:pending");
        shell.Tray.QuitCommand.Execute(null); Assert.Equal(0,quits); Assert.Equal(IgnoreRule.Parse("FileName:pending"),shell.PairsPage.Draft);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; shell.Tray.QuitCommand.Execute(null); Assert.Equal(1,quits);
    }

    [Fact]
    public async Task A_dirty_editor_keeps_its_target_and_guards_both_tray_repairs()
    {
        var host = TestHost.CreateHost();
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var editor = shell.PairsPage;
        var a = editor.Selected!;
        var b = shell.Tray.Pairs.First(row => row.PairId != a.Definition.Id && !row.Status.Definition.Rules.Paused);
        editor.Draft = IgnoreRule.Parse("FileName:pending.txt");
        var sends = host.Commands.Sends;
        editor.Selected = host.Commands.Pairs.Single(row => row.Definition.Id == b.PairId);
        editor.Search = b.Name;
        shell.Tray.SyncNowPair.Execute(b); shell.Tray.SyncAllCommand.Execute(null);
        Assert.Equal(sends, host.Commands.Sends); Assert.Equal(a.Definition.Id,editor.Selected?.Definition.Id); Assert.Empty(editor.Search);
        Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"), editor.Draft);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save;
        shell.Tray.SyncNowPair.Execute(b); Assert.Equal("pending.txt",Assert.Single(host.Commands.Pairs.Single(p=>p.Definition.Id==a.Definition.Id).Definition.Rules.Ignores).Value); Assert.NotNull(shell.Tray.LastOutcome);
        editor.Draft = IgnoreRule.Parse("FileName:discard.txt"); dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard;
        shell.Tray.SyncAllCommand.Execute(null); Assert.Equal("pending.txt",Assert.Single(host.Commands.Pairs.Single(p=>p.Definition.Id==a.Definition.Id).Definition.Rules.Ignores).Value);
    }

    [Fact]
    public async Task Opening_a_pair_outside_the_account_asks_once_and_opens_it_after_save()
    {
        var host = TestHost.CreateHost();
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(host, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var personal = host.Commands.Pairs.First(p => p.Definition.ConnectionId != TestHost.WorkAccountId);
        var work = host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId);
        shell.SelectedAccountId = personal.Definition.ConnectionId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(personal.Definition.Id);
        shell.PairsPage.Draft = IgnoreRule.Parse("FileName:pending.txt");

        var asked = dialogs.DraftQuestions;
        await shell.ShowItemHistory(work.Definition.Id, "", false);
        Assert.Equal(asked + 1, dialogs.DraftQuestions);
        Assert.Equal(personal.Definition.ConnectionId, shell.SelectedAccountId);
        Assert.Equal(personal.Definition.Id, shell.PairsPage.Selected?.Definition.Id);

        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save;
        await shell.ShowItemHistory(work.Definition.Id, "", false);
        Assert.Equal(asked + 2, dialogs.DraftQuestions);
        Assert.Empty(shell.SelectedAccountId);
        Assert.Equal(work.Definition.Id, shell.PairsPage.Selected?.Definition.Id);
        Assert.Contains(host.Commands.Pairs.Single(p => p.Definition.Id == personal.Definition.Id).Definition.Rules.Ignores, rule => rule.Value == "pending.txt");
    }
}
