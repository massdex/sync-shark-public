using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Renaming a pair card, and a typed name that is not saved yet.</summary>
public sealed class PairRenameTests
{
    /// <summary>Checks this case: renaming a new pair keeps its trees and keeps it visible under a filter.</summary>
    [Fact]
    public async Task Renaming_a_new_pair_keeps_its_trees_and_keeps_it_visible_under_a_filter()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        var local = page.Folders.LocalTree; page.Search = page.NameDraft;
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Elsewhere"; await page.Rename.ExecuteAsync();
        Assert.Same(local, page.Folders.LocalTree); Assert.Equal("Elsewhere", page.Selected!.Definition.Name);
        page.Refresh(); Assert.Contains(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
    }

    /// <summary>Checks this case: header rename saves at once from a collapsed or expanded card.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Header_rename_saves_at_once_from_a_collapsed_or_expanded_card(bool expanded)
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService());
        var target = host.Pairs.Last(); page.SelectPair(expanded ? target.Definition.Id : host.Pairs.First().Definition.Id);
        var open = page.Selected!.Definition.Id;
        await page.BeginRename.ExecuteAsync(target); Assert.Contains(page.Pairs,row=>row.IsRenaming); Assert.Equal(open, page.Selected!.Definition.Id); // a collapsed card stays collapsed
        Assert.True(page.Pairs.Single(r => r.Facts.Definition.Id == target.Definition.Id).IsRenaming); Assert.Equal(target.Definition.Name, page.NameDraft);
        page.NameDraft = "Renamed in place"; await page.Rename.ExecuteAsync();
        Assert.DoesNotContain(page.Pairs,row=>row.IsRenaming); Assert.Equal("Renamed in place", host.Pairs.Single(p => p.Definition.Id == target.Definition.Id).Definition.Name);
        Assert.Equal("Renamed in place", page.Pairs.Single(r => r.Facts.Definition.Id == target.Definition.Id).Facts.Definition.Name); Assert.Equal(open, page.Selected!.Definition.Id);
    }

    /// <summary>Checks this case: header rename escape cancels and an empty name reverts.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Header_rename_escape_cancels_and_an_empty_name_reverts(bool escape)
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var target = host.Pairs.First(); var name = target.Definition.Name;
        await page.BeginRename.ExecuteAsync(target); var sends = host.Sends;
        page.NameDraft = escape ? "Not kept" : "  ";
        await (escape ? page.CancelRename : page.Rename).ExecuteAsync();
        Assert.DoesNotContain(page.Pairs,row=>row.IsRenaming); Assert.Equal(name, page.NameDraft); Assert.Equal(sends, host.Sends); Assert.Equal(name, host.Pairs.First().Definition.Name);
        Assert.True(await page.ResolveDraft());
    }

    /// <summary>Checks this case: renaming another card keeps the open cards unsaved name for its own Save.</summary>
    [Fact]
    public async Task Renaming_another_card_keeps_the_open_cards_unsaved_name_for_its_own_Save()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save });
        var open = host.Pairs.First().Definition; var other = host.Pairs.Last().Definition; page.SelectPair(open.Id);
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Open card name";
        host.StartupRefusal = "The host is unavailable."; await page.Rename.ExecuteAsync(); host.StartupRefusal = null; // not renamed, so still typed
        await page.BeginRename.ExecuteAsync(host.Pairs.Last()); Assert.Equal(other.Name, page.NameDraft);
        page.NameDraft = "Other card name"; await page.Rename.ExecuteAsync();
        Assert.Equal("Other card name", host.Pairs.Single(p => p.Definition.Id == other.Id).Definition.Name);
        Assert.True(await page.ResolveDraft()); // the open card still has its typed name, and Save renames that card
        Assert.Equal("Open card name", host.Pairs.Single(p => p.Definition.Id == open.Id).Definition.Name);
    }

    /// <summary>Checks this case: save during a focus loss rename uses its reply and sends the name once.</summary>
    [Theory, InlineData(ApiResult.Ok), InlineData(ApiResult.Refused), InlineData(ApiResult.Unknown)]
    public async Task Save_during_a_focus_loss_rename_uses_its_reply_and_sends_the_name_once(string reply)
    {
        var pair = TestHost.Pair("a","Alpha",@"C:\Alpha","/Alpha","account"); var host = new ReleasedCommandHost([pair]); var sent = new RecordingHost(host);
        var hold = new TaskCompletionSource(); Task? focusLoss = null;
        // The rename's reply arrives while Save's folder confirmation is open.
        var dialogs = new RecordingDialogService { EditFolders = _ => { hold.SetResult(); focusLoss!.GetAwaiter().GetResult(); return true; } };
        var page = Page(sent,dialogs); page.SelectPair("a"); await Click(page,"local","Docs");
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name";
        sent.Hold = hold.Task; if (reply != ApiResult.Ok) sent.Reply = new ApiResult(reply);
        focusLoss = page.Rename.ExecuteAsync(); var save = page.Save.ExecuteAsync();
        await save; await focusLoss;
        Assert.Single(sent.Sent.OfType<PairUpdate>()); Assert.Contains(sent.Sent, input => input is SetExclusion { Preview: false });
        Assert.Equal(reply == ApiResult.Ok ? "Typed name" : "Alpha", host.Pairs.Single().Definition.Name); Assert.Equal("Typed name", page.NameDraft);
    }

    /// <summary>Checks this case: an account scope keeps a hidden cards unsaved name.</summary>
    [Fact]
    public async Task An_account_scope_keeps_a_hidden_cards_unsaved_name()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("a","Alpha",@"C:\Alpha","/Alpha","account"), TestHost.Pair("b","Beta",@"C:\Beta","/Beta","second")]);
        using var shell = new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host);
        var page = shell.PairsPage; page.SelectPair("a"); var beta = host.Pairs.Single(p => p.Definition.Id == "b");
        await page.BeginRename.ExecuteAsync(beta); page.NameDraft = "Typed name";
        host.StartupRefusal = "The host is unavailable."; await page.Rename.ExecuteAsync(); host.StartupRefusal = null;
        shell.SelectedAccountId = "account"; Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id == "b");
        shell.SelectedAccountId = ""; Assert.Contains(page.Pairs, r => r.Facts.Definition.Id == "b");
        await page.BeginRename.ExecuteAsync(beta); Assert.Equal("Typed name", page.NameDraft);
    }

    /// <summary>Checks this case: a filtered out card keeps its unsaved name.</summary>
    [Fact]
    public async Task A_filtered_out_card_keeps_its_unsaved_name()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("a","Alpha",@"C:\Alpha","/Alpha","account"), TestHost.Pair("b","Beta",@"C:\Beta","/Beta","account")]);
        var page = Page(host,new RecordingDialogService()); page.SelectPair("a"); var beta = host.Pairs.Single(p => p.Definition.Id == "b");
        await page.BeginRename.ExecuteAsync(beta); page.NameDraft = "Typed name";
        host.StartupRefusal = "The host is unavailable."; await page.Rename.ExecuteAsync(); host.StartupRefusal = null;
        page.Search = "Alpha"; Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id == "b"); Assert.DoesNotContain(page.Pairs,row=>row.IsRenaming);
        page.Search = "";
        await page.BeginRename.ExecuteAsync(beta); Assert.Equal("Typed name", page.NameDraft);
    }

    /// <summary>Checks this case: a new pair keeps its typed header name until Save creates it.</summary>
    [Fact]
    public async Task A_new_pair_keeps_its_typed_header_name_until_Save_creates_it()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); var sends = host.Sends;
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name"; await page.Rename.ExecuteAsync();
        Assert.DoesNotContain(page.Pairs,row=>row.IsRenaming); Assert.Equal("Typed name", page.SelectedRow!.Facts.Definition.Name); Assert.Equal(sends, host.Sends); Assert.Empty(host.Pairs);
        await page.BrowseLocal.ExecuteAsync(); await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        Assert.Equal("Typed name", Assert.Single(host.Pairs).Definition.Name);
    }
}
