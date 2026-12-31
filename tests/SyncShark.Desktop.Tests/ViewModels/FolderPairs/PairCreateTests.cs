using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>A new pair from Add to its first Save or Discard.</summary>
public sealed class PairCreateTests
{
    /// <summary>Checks this case: add opens a new pair card in the list with the defaults.</summary>
    [Fact]
    public async Task Add_opens_a_new_pair_card_in_the_list_with_the_defaults()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var count = host.Pairs.Count;
        await page.Add.ExecuteAsync();
        var row = Assert.Single(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
        Assert.Same(row, page.SelectedRow); Assert.Same(row.Facts, page.Selected);
        Assert.Equal(ClientText.Get(ClientKey.NewPair), page.NameDraft);
        Assert.Equal(page.Accounts.Ids.First(), page.Account); Assert.True(page.AccountEditable);
        Assert.Contains(page.Accounts.Options, o => o.Key == TestHost.WorkAccountId && o.Value == "Work account");
        Assert.NotEmpty(page.Folders.LocalTree); Assert.Equal("/",Assert.Single(page.Folders.RemoteTree).Name);
        Assert.Empty(page.Draft);
        var preset = ClientText.Get(ClientKey.WindowsRuleValues);
        await page.AddPreset.ExecuteAsync(preset);
        await page.AddPreset.ExecuteAsync(preset);
        Assert.Equal(IgnoreRule.Parse("FileName:desktop.ini;FileName:thumbs.db"), page.Draft);
        Assert.Equal(FirstRunPolicy.NewestWins, page.EditorChoices.Differs.Rule); Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
        Assert.Equal(count, host.Pairs.Count);
    }

    /// <summary>A new pair takes the next free number, also past a pair of another account.</summary>
    [Theory, InlineData("New pair 2", "new pair"), InlineData("New pair 3", "New pair", "New pair 2"), InlineData("New pair 2", "New pair", "New pair 3"), InlineData("New pair", "New pair 2")]
    public async Task A_new_pair_gets_the_next_free_name(string expected, params string[] taken)
    {
        var host = new ReleasedCommandHost([]); var external = new RecordingExternalActions();
        PairInfo[] pairs = [.. taken.Select((name, i) => TestHost.Pair(i.ToString(System.Globalization.CultureInfo.InvariantCulture), name, @"C:\Folder", "/Folder", "account"))];
        var page = new PairsViewModel(host, new RecordingDialogService(), external, new(host, external), () => pairs);
        await page.Add.ExecuteAsync(); Assert.Equal(expected, page.NameDraft);
    }

    /// <summary>Checks this case: save names the missing folder then creates the pair from both choices.</summary>
    [Fact]
    public async Task Save_names_the_missing_folder_then_creates_the_pair_from_both_choices()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); var account = Assert.Single(page.Accounts.Ids); Assert.NotEqual(account,page.Account); page.Account=account;
        var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(ClientText.Format(ClientKey.PairFolderMissing, ClientText.Format(ClientKey.ThisDevice, DesktopText.Device)), page.ErrorMessage);
        await page.BrowseLocal.ExecuteAsync(); Assert.Equal(System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),page.Editing!.LocalRoot);
        await page.Save.ExecuteAsync();
        Assert.Equal(ClientText.Format(ClientKey.PairFolderMissing, ClientText.Get(ClientKey.Dropbox)), page.ErrorMessage);
        Assert.Equal(sends, host.Sends); Assert.Empty(host.Pairs);
        { var root = page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.First(n=>n is {IsFile:false})!.Toggle.ExecuteAsync(); }
        Assert.Single(page.Folders.RemoteTree); page.NameDraft = "Sample";
        await page.Save.ExecuteAsync();
        var created = Assert.Single(host.Pairs).Definition;
        Assert.Equal(("Sample", System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), account), (created.Name, created.LocalRoot, created.ConnectionId)); Assert.StartsWith("/", created.RemoteRoot);
        Assert.Empty(created.Rules.Ignores);
        Assert.Equal(IgnoreRule.Defaults, created.Rules.GlobalIgnores);
        Assert.Equal(created.Id, page.Selected!.Definition.Id); Assert.True(page.AccountEditable); // its first sync is still pending
        Assert.Equal(created.Id, Assert.Single(page.Pairs).Facts.Definition.Id);
    }

    /// <summary>Checks this case: a new pair is created with its staged ignore rules and spends its choices.</summary>
    [Fact]
    public async Task A_new_pair_is_created_with_its_staged_ignore_rules_and_spends_its_choices()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync();
        page.Draft = IgnoreRule.Parse("FileName:local.txt;FileName:J\u030C"); Views.IgnoreEditorTests.Type(page, new(IgnoreRule.KindName.FolderName, "cache")); var choices = page.EditorChoices; var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(sends + 1, host.Sends); // the rules travel with pair.add, not as later updates
        var created = Assert.Single(host.Pairs).Definition;
        Assert.Equal(["FileName:j\u030C","FileName:local.txt","FolderName:cache"], created.Rules.Ignores.Select(IgnoreRule.Format));
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.NotSame(choices, page.EditorChoices);
        Assert.Equal(page.Draft.Select(IgnoreRule.Format).Order(), created.Rules.Ignores.Select(IgnoreRule.Format).Order()); Assert.Empty(page.RuleInput);
        Assert.True(await page.ResolveDraft());
    }

    /// <summary>Checks this case: every Save entry point shares one create and Discard waits for it.</summary>
    [Fact]
    public async Task Every_Save_entry_point_shares_one_create_and_Discard_waits_for_it()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory, DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync();
        var hold = new TaskCompletionSource(); host.HoldReplies = hold.Task;
        var navigation = page.ResolveDraft(); var toolbar = page.Save.ExecuteAsync(); await page.Discard.ExecuteAsync();
        Assert.False(await page.ResolveDraft()); Assert.NotNull(page.Selected); Assert.False(page.Editable); // the editor's inputs are read-only until the host answers
        hold.SetResult(); host.HoldReplies = null; Assert.True(await navigation); await toolbar; Assert.True(page.Editable);
        Assert.Equal(page.Selected!.Definition.Id, Assert.Single(host.Pairs).Definition.Id);
    }

    /// <summary>Checks this case: add picks a connected account and offers only connected ones.</summary>
    [Fact]
    public async Task Add_picks_a_connected_account_and_offers_only_connected_ones()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Accounts.LoadAccounts(); var gone = host.Pairs.First().Definition.ConnectionId;
        await host.Call("account.disconnect", new AccountId(gone)); await page.Accounts.LoadAccounts();
        await page.Add.ExecuteAsync();
        Assert.NotEqual(gone, page.Account); Assert.Contains(page.Account!, page.Accounts.Names.Keys); Assert.DoesNotContain(page.AccountOptions, o => o.Key == gone);
    }

    /// <summary>Checks this case: discard removes the unsaved pair and sends nothing.</summary>
    [Fact]
    public async Task Discard_removes_the_unsaved_pair_and_sends_nothing()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var count = host.Pairs.Count;
        await page.Add.ExecuteAsync(); var sends = host.Sends; Assert.Equal(count + 1, page.Pairs.Count);
        await page.Discard.ExecuteAsync();
        Assert.Null(page.Selected); Assert.Equal(count, page.Pairs.Count); Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id.Length == 0); Assert.Equal(sends, host.Sends);
    }

    /// <summary>Checks this case: leaving an unsaved pair asks and cancel keeps it.</summary>
    [Fact]
    public async Task Leaving_an_unsaved_pair_asks_and_cancel_keeps_it()
    {
        var host = ReleasedCommandHost.Sample(); var dialogs = new RecordingDialogService(); var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); var unsaved = page.Selected;
        page.SelectPair(host.Pairs.First().Definition.Id); Assert.Same(unsaved, page.Selected);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; page.SelectPair(host.Pairs.First().Definition.Id);
        Assert.Equal(host.Pairs.First().Definition.Id, page.Selected!.Definition.Id); Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
    }

    /// <summary>Checks this case: an unsaved pair lists both trees and marks pair actions unavailable.</summary>
    [Fact]
    public async Task An_unsaved_pair_lists_both_trees_and_marks_pair_actions_unavailable()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids);
        Assert.False(page.SelectedRow!.IsSaved); Assert.Equal(ClientText.Get(ClientKey.SavePairFirst), page.SelectedRow.SaveFirst);
        string folder;
        { var root = page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync(); var child = root.Nodes.First(n=>n is {IsFile:false})!; folder = child.Name; await child.Toggle.ExecuteAsync(); }
        var remote = Assert.Single(page.Folders.RemoteTree); await remote.Load.ExecuteAsync();
        Assert.False(remote.HasError); Assert.Null(remote.Included); Assert.NotEmpty(remote.Nodes); Assert.True(remote.Nodes.Single(n=>n!.Name==folder)!.Included);
        await page.BrowseLocal.ExecuteAsync(); var local = page.Folders.LocalTree.Single(n=>n.Name==System.IO.Path.GetPathRoot(AppContext.BaseDirectory));
        await local.Load.ExecuteAsync(); Assert.NotEmpty(local.Nodes); Assert.Null(local.Included); Assert.False(local.HasError); Assert.Empty(host.Pairs);
        await page.Save.ExecuteAsync();
        Assert.True(page.SelectedRow!.IsSaved); Assert.Null(page.SelectedRow.SaveFirst); Assert.NotEmpty(page.Folders.LocalTree);
    }

    /// <summary>Checks this case: invalid fields show feedback without sending.</summary>
    [Fact]
    public async Task Invalid_fields_show_feedback_without_sending()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.BrowseLocal.ExecuteAsync();
        await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync();
        page.NameDraft = " "; var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(sends, host.Sends); Assert.Equal("Enter a pair name and choose an existing folder on this PC, a Dropbox folder and an account.", page.ErrorMessage);
        Assert.Equal(0, page.Selected!.Definition.Id.Length);
    }

    /// <summary>Checks this case: an unavailable host is reported when a pair is added.</summary>
    [Fact]
    public async Task An_unavailable_host_is_reported_when_a_pair_is_added()
    {
        var host = ReleasedCommandHost.Sample();
        host.Present = false;
        var page = Page(host,new RecordingDialogService());
        await page.Add.ExecuteAsync();
        Assert.Equal(FakeHostText.HostCannotServe, page.ErrorMessage);
    }
}
