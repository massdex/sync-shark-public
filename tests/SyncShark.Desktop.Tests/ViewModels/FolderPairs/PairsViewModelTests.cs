using TextKey = SyncShark.Core.Contracts.TextKey;
using FirstRunPolicy = SyncShark.Core.Contracts.FirstRunPolicy;
using Massdex.SyncShark.Desktop.Host.Contracts;
using IgnoreRule = SyncShark.Core.Contracts.IgnoreRule;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>The one pair editor against fake hosts: adding, editing, folder choices and saves.</summary>
public sealed class PairsViewModelTests
{
    private static PairsViewModel Page(Massdex.SyncShark.Desktop.Host.IStructuredHost host,RecordingDialogService dialogs) { var external=new RecordingExternalActions(); return new(host,dialogs,external,new(host,external)); }

    private static (global::SyncShark.Core.Contracts.PairDef, SelectionHost, PairsViewModel) SelectionPage()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account").Definition;
        var host = new SelectionHost(pair, "ok", "ok");
        return (pair, host, Page(host, new RecordingDialogService()));
    }

    [Fact]
    public async Task Add_opens_a_new_pair_card_in_the_list_with_the_defaults()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var count = host.Pairs.Count;
        await page.Add.ExecuteAsync();
        var row = Assert.Single(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
        Assert.Same(row, page.SelectedRow); Assert.Same(row.Facts, page.Selected);
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("NewPair"), page.NameDraft);
        Assert.Equal(page.Accounts.Ids.First(), page.Account); Assert.True(page.AccountEditable);
        Assert.Contains(page.Accounts.Options, o => o.Key == TestHost.WorkAccountId && o.Value == "Work account");
        Assert.NotEmpty(page.LocalTree); Assert.Equal("/",Assert.Single(page.RemoteTree).Name); Assert.Empty(page.Draft);
        Assert.Equal(FirstRunPolicy.NewestWins, page.EditorChoices.Differs.Rule); Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
        Assert.Equal(count, host.Pairs.Count);
    }

    [Fact]
    public async Task Account_change_clears_the_Dropbox_folder_and_Save_moves_with_the_chosen_folder_and_choices()
    {
        var host = ReleasedCommandHost.Sample(); var sent = new RecordingHost(host); var dialogs = new RecordingDialogService(); var page = Page(sent,dialogs);
        var pending = host.Pairs.First().Definition; Assert.False(pending.Rules.FirstSynced);
        page.SelectPair(pending.Id); Assert.True(page.AccountEditable); Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("Account"), page.AccountTip);
        Assert.NotEmpty(page.LocalTree); Assert.NotEmpty(page.RemoteTree);
        var other = page.Accounts.Ids.First(id => id != pending.ConnectionId); var sends = host.Sends;
        page.Account = other;
        Assert.Equal(other, page.Account); Assert.Equal("/",Assert.Single(page.RemoteTree).Name); Assert.Equal(sends, host.Sends);
        Assert.Equal((pending.ConnectionId, pending.RemoteRoot), host.Pairs.Select(p => p.Definition).Where(d => d.Id == pending.Id).Select(d => (d.ConnectionId, d.RemoteRoot)).Single());
        await page.Save.ExecuteAsync();
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Format("PairFolderMissing", Massdex.SyncShark.Desktop.Text.DesktopText.Get("Dropbox")), page.ErrorMessage); Assert.Equal(sends, host.Sends);
        string folder;
        { var root = page.RemoteTree.Single(); await root.Load.ExecuteAsync(); var child = root.Nodes.First(n=>n is {IsFile:false})!; folder = child.Address; await child.Toggle.ExecuteAsync(); }
        Assert.Equal(folder, page.Chosen!.RemoteRoot);
        var choices = page.EditorChoices; choices.Differs = choices.DiffersOptions.Last(); choices.OneSide = choices.OneSideOptions.First(o => o != choices.OneSide);
        await page.Save.ExecuteAsync();
        var expected = new AcceptRoots(pending.Id, "first-sync", choices.DiffersValue, choices.OneSide.Value, other, folder,pending.LocalRoot,ExpectedRoots:pending.Roots);
        var rows = pending.Rules.Exclusions.Select(e => new FolderStateChange(e.Path, FolderStateChange.PcOnly)).ToArray();
        Assert.NotEmpty(rows);
        Assert.Collection(sent.Sent.OfType<AcceptRoots>(),
            preview => { Assert.Equal(expected with { Preview=true }, preview with { Rows=null }); Assert.Equal(rows,preview.Rows); },
            apply => { Assert.Equal(expected,apply with { Rows=null }); Assert.Equal(rows.Select(r => r with { Outcome=FolderStateOutcome.None }),apply.Rows); });
        var moved = host.Pairs.Single(p => p.Definition.Id == pending.Id).Definition;
        Assert.Equal((other, folder), (moved.ConnectionId, moved.RemoteRoot)); Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.NotSame(choices, page.EditorChoices);
        Assert.Equal(other, page.Account); Assert.True(await page.ResolveDraft());
    }

    [Fact]
    public async Task Returning_to_the_saved_account_and_folder_is_no_move_and_a_later_edit_saves_as_an_edit()
    {
        var docs = "/" + FakeStrings.Get("SampleDocumentsFolder");
        var host = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder",docs,"account"), TestHost.Pair("o","Other",@"C:\Other","/other","second")]);
        var dialogs = new RecordingDialogService(); var page = Page(host,dialogs); page.SelectPair("p");
        page.Account = "second"; Assert.False(page.EditsAllowed);
        page.Account = "account";
        { var root = page.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.Single(f => f!.Address == docs)!.Toggle.ExecuteAsync(); }
        Assert.True(page.EditsAllowed); Assert.True(await page.ResolveDraft()); // nothing is staged
        page.Draft = "FileName:local.txt"; await page.Save.ExecuteAsync();
        Assert.Empty(dialogs.Confirmations); // an ordinary save: no move was confirmed or sent
        Assert.Equal(["FileName:local.txt"], host.Pairs.Single(p => p.Definition.Id == "p").Definition.Rules.Ignores.Select(IgnoreRule.Format));
    }

    [Fact]
    public async Task Other_unsaved_edits_hold_the_account_and_a_staged_move_holds_other_edits()
    {
        var pair = TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        var host = new ReleasedCommandHost([pair, TestHost.Pair("o","Other",@"C:\Other","/other","second")]); var page = Page(host,new RecordingDialogService()); page.SelectPair("p");
        await page.SetIncluded(pair.Definition,"local","Docs",false);
        Assert.False(page.AccountEditable); Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("SaveOrDiscardFirst"), page.AccountTip);
        page.Account = "second"; Assert.Equal("account", page.Account); Assert.False(page.Tick(pair.Definition,"Docs","local")); // the folder edit is kept
        await page.Discard.ExecuteAsync(); Assert.True(page.AccountEditable); Assert.True(page.EditsAllowed);
        page.Account = "second"; Assert.False(page.EditsAllowed); Assert.True(page.AccountEditable);
        await page.Discard.ExecuteAsync(); await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name"; Assert.False(page.AccountEditable);
        var raised = new List<string?>(); page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        await page.CancelRename.ExecuteAsync(); // Escape
        Assert.Contains(nameof(page.AccountEditable), raised); Assert.Contains(nameof(page.AccountTip), raised); Assert.True(page.AccountEditable);
    }

    [Fact]
    public async Task The_Dropbox_tree_is_listed_again_when_the_same_pair_moves_elsewhere()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService());
        var pending = host.Pairs.First().Definition; page.SelectPair(pending.Id); Assert.Equal("/", Assert.Single(page.RemoteTree).Name);
        var other = page.Accounts.Ids.First(id => id != pending.ConnectionId);
        await host.Call("pair.acceptRoots", new AcceptRoots(pending.Id, "first-sync", Account: other, Remote: "/Elsewhere")); page.Refresh(); // e.g. the CLI
        Assert.Equal("/Elsewhere", page.Chosen!.RemoteRoot); Assert.Equal(other, page.Account);
    }

    [Fact]
    public async Task Card_switch_pauses_another_pair_without_resolving_the_open_draft()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("one","One",@"C:\one","/one","account"), TestHost.Pair("two","Two",@"C:\two","/two","account")]);
        var page = Page(host,new RecordingDialogService());
        page.SelectPair("one"); page.Draft = "FileName:pending.txt";
        await page.TogglePause.ExecuteAsync(page.Pairs.Single(r => r.Facts.Definition.Id == "two").Facts);
        Assert.True(host.Pairs.Single(p => p.Definition.Id == "two").Definition.Rules.Paused);
        Assert.Equal("one", page.Selected!.Definition.Id); Assert.Equal("FileName:pending.txt", page.Draft);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Changing_account_after_first_sync_starts_a_new_first_sync(bool restarted)
    {
        var done = TestHost.Pair("done","Done",@"C:\done","/done","account");
        var rules = done.Definition.Rules;
        done = done with { Definition = done.Definition with { Rules = rules with { FirstSynced = true, FirstSyncs = restarted ? rules.FirstSyncs : [] } } };
        var host = new ReleasedCommandHost([done, TestHost.Pair("other","Other",@"C:\other","/other","second")]);
        var sent = new RecordingHost(host); var page = Page(sent,new RecordingDialogService());
        page.SelectPair("done"); Assert.True(page.AccountEditable);
        page.Account = "second";
        await page.RemoteTree.Single().Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        var move = Assert.Single(sent.Sent.OfType<AcceptRoots>());
        Assert.Equal(("done", "first-sync", "second", "/", done.Definition.LocalRoot), (move.Id, move.Choice, move.Account, move.Remote, move.Local));
        Assert.Equal("second", host.Pairs.Single(p => p.Definition.Id == "done").Definition.ConnectionId);
    }

    [Fact]
    public async Task Card_switch_pauses_and_resumes_through_the_shared_pause_state()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("one","One",@"C:\one","/one","account")]); var page = Page(host,new RecordingDialogService());
        var row = page.Pairs.Single(); var id = row.Facts.Definition.Id;
        Assert.True(row.IsSyncing); Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("PairSyncingTip"), row.SwitchTip);
        await page.TogglePause.ExecuteAsync(row.Facts); page.Refresh();
        var paused = host.Pairs.Single(p => p.Definition.Id == id);
        Assert.True(paused.Definition.Rules.Paused); Assert.Null(paused.Definition.Rules.ResumeAt);
        var status = new StatusRead(new("ok"), new HostInfo("sample", ApiWire.Version, [], "ready", null, 0), host.Pairs.ToArray());
        Assert.Equal(TrayState.Paused, Massdex.SyncShark.Desktop.Services.TrayStateMapper.Map(status, false, [paused]));
        Assert.False(row.IsSyncing); Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("PairPausedTip"), row.SwitchTip);
        await page.TogglePause.ExecuteAsync(row.Facts); page.Refresh();
        Assert.False(host.Pairs.Single(p => p.Definition.Id == id).Definition.Rules.Paused); Assert.True(row.IsSyncing);
    }

    [Fact]
    public async Task Save_names_the_missing_folder_then_creates_the_pair_from_both_choices()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); var account = Assert.Single(page.Accounts.Ids); Assert.NotEqual(account,page.Account); page.Account=account;
        var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Format("PairFolderMissing", Massdex.SyncShark.Desktop.Text.DesktopText.Get("PairThisComputer")), page.ErrorMessage);
        await page.BrowseLocal.ExecuteAsync(); Assert.Equal(System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),page.Chosen!.LocalRoot);
        await page.Save.ExecuteAsync();
        Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Format("PairFolderMissing", Massdex.SyncShark.Desktop.Text.DesktopText.Get("Dropbox")), page.ErrorMessage);
        Assert.Equal(sends, host.Sends); Assert.Empty(host.Pairs);
        { var root = page.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.First(n=>n is {IsFile:false})!.Toggle.ExecuteAsync(); }
        Assert.Single(page.RemoteTree); page.NameDraft = "Sample";
        await page.Save.ExecuteAsync();
        var created = Assert.Single(host.Pairs).Definition;
        Assert.Equal(("Sample", System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), account), (created.Name, created.LocalRoot, created.ConnectionId)); Assert.StartsWith("/", created.RemoteRoot);
        Assert.Equal(created.Id, page.Selected!.Definition.Id); Assert.True(page.AccountEditable); // its first sync is still pending
        Assert.Equal(created.Id, Assert.Single(page.Pairs).Facts.Definition.Id);
    }

    [Fact]
    public async Task A_new_pair_is_created_with_its_staged_ignore_rules_and_spends_its_choices()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        await page.RemoteTree.Single().Toggle.ExecuteAsync();
        page.Draft = "FileName:local.txt;FileName:J\u030C"; page.RuleInput = "FolderName:cache"; var choices = page.EditorChoices; var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(sends + 1, host.Sends); // the rules travel with pair.add, not as later updates
        var created = Assert.Single(host.Pairs).Definition;
        Assert.Equal(["FileName:j\u030C","FileName:local.txt","FolderName:cache"], created.Rules.Ignores.Select(IgnoreRule.Format));
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.NotSame(choices, page.EditorChoices);
        Assert.Equal(page.Draft.Split(';').Order(), created.Rules.Ignores.Select(IgnoreRule.Format).Order()); Assert.Empty(page.RuleInput);
        Assert.True(await page.ResolveDraft());
    }

    [Fact]
    public async Task Every_Save_entry_point_shares_one_create_and_Discard_waits_for_it()
    {
        var host = new ReleasedCommandHost([]); var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory, DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Save }; var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        await page.RemoteTree.Single().Toggle.ExecuteAsync();
        var hold = new TaskCompletionSource(); host.HoldReplies = hold.Task;
        var navigation = page.ResolveDraft(); var toolbar = page.Save.ExecuteAsync(); await page.Discard.ExecuteAsync();
        Assert.False(await page.ResolveDraft()); Assert.NotNull(page.Selected); Assert.False(page.Editable); // the editor's inputs are read-only until the host answers
        hold.SetResult(); host.HoldReplies = null; Assert.True(await navigation); await toolbar; Assert.True(page.Editable);
        Assert.Equal(page.Selected!.Definition.Id, Assert.Single(host.Pairs).Definition.Id);
    }

    [Fact]
    public async Task Renaming_a_new_pair_keeps_its_trees_and_keeps_it_visible_under_a_filter()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        var local = page.LocalTree; page.Search = page.NameDraft;
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Elsewhere"; await page.Rename.ExecuteAsync();
        Assert.Same(local, page.LocalTree); Assert.Equal("Elsewhere", page.Selected!.Definition.Name);
        page.Refresh(); Assert.Contains(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
    }

    [Fact]
    public async Task Add_picks_a_connected_account_and_offers_only_connected_ones()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Accounts.LoadAccounts(); var gone = host.Pairs.First().Definition.ConnectionId;
        await host.Call("account.disconnect", new AccountId(gone)); await page.Accounts.LoadAccounts();
        await page.Add.ExecuteAsync();
        Assert.NotEqual(gone, page.Account); Assert.Contains(page.Account!, page.Accounts.Names.Keys); Assert.DoesNotContain(page.AccountOptions, o => o.Key == gone);
    }

    /// <summary>Checks an unsaved Dropbox tree lists files below a ticked folder.</summary>
    [Fact]
    public async Task An_unsaved_Dropbox_tree_lists_files_below_a_ticked_folder()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.BrowseLocal.ExecuteAsync();
        { var root = page.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.First(n=>n is {IsFile:false})!.Toggle.ExecuteAsync(); }
        var remote = Assert.Single(page.RemoteTree); await remote.Load.ExecuteAsync();
        var chosen=remote.Nodes.First(n=>n!.Included==true)!; await chosen.Load.ExecuteAsync(); Assert.Contains(chosen.Nodes, n => n?.IsFile == true);
    }

    [Fact]
    public async Task Discard_removes_the_unsaved_pair_and_sends_nothing()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var count = host.Pairs.Count;
        await page.Add.ExecuteAsync(); var sends = host.Sends; Assert.Equal(count + 1, page.Pairs.Count);
        await page.Discard.ExecuteAsync();
        Assert.Null(page.Selected); Assert.Equal(count, page.Pairs.Count); Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id.Length == 0); Assert.Equal(sends, host.Sends);
    }

    [Fact]
    public async Task Leaving_an_unsaved_pair_asks_and_cancel_keeps_it()
    {
        var host = ReleasedCommandHost.Sample(); var dialogs = new RecordingDialogService(); var page = Page(host,dialogs);
        await page.Add.ExecuteAsync(); var unsaved = page.Selected;
        page.SelectPair(host.Pairs.First().Definition.Id); Assert.Same(unsaved, page.Selected);
        dialogs.DraftAnswer = Massdex.SyncShark.Desktop.Services.DraftChoice.Discard; page.SelectPair(host.Pairs.First().Definition.Id);
        Assert.Equal(host.Pairs.First().Definition.Id, page.Selected!.Definition.Id); Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id.Length == 0);
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task Header_rename_saves_at_once_from_a_collapsed_or_expanded_card(bool expanded)
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService());
        var target = host.Pairs.Last(); page.SelectPair(expanded ? target.Definition.Id : host.Pairs.First().Definition.Id);
        var open = page.Selected!.Definition.Id;
        await page.BeginRename.ExecuteAsync(target); Assert.True(page.Renaming); Assert.Equal(open, page.Selected!.Definition.Id); // a collapsed card stays collapsed
        Assert.True(page.Pairs.Single(r => r.Facts.Definition.Id == target.Definition.Id).IsRenaming); Assert.Equal(target.Definition.Name, page.NameDraft);
        page.NameDraft = "Renamed in place"; await page.Rename.ExecuteAsync();
        Assert.False(page.Renaming); Assert.Equal("Renamed in place", host.Pairs.Single(p => p.Definition.Id == target.Definition.Id).Definition.Name);
        Assert.Equal("Renamed in place", page.Pairs.Single(r => r.Facts.Definition.Id == target.Definition.Id).Facts.Definition.Name); Assert.Equal(open, page.Selected!.Definition.Id);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Header_rename_escape_cancels_and_an_empty_name_reverts(bool escape)
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); var target = host.Pairs.First(); var name = target.Definition.Name;
        await page.BeginRename.ExecuteAsync(target); var sends = host.Sends;
        page.NameDraft = escape ? "Not kept" : "  ";
        await (escape ? page.CancelRename : page.Rename).ExecuteAsync();
        Assert.False(page.Renaming); Assert.Equal(name, page.NameDraft); Assert.Equal(sends, host.Sends); Assert.Equal(name, host.Pairs.First().Definition.Name);
        Assert.True(await page.ResolveDraft());
    }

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

    [Fact]
    public async Task A_refused_reset_keeps_the_chosen_first_sync_choices_until_one_is_accepted()
    {
        var host = ReleasedCommandHost.Sample(); var sent = new RecordingHost(host); var dialogs = new RecordingDialogService(); var page = Page(sent,dialogs);
        var id = host.Pairs.First().Definition.Id; page.SelectPair(id);
        var choices = page.EditorChoices; choices.Differs = choices.DiffersOptions.Last(); choices.OneSide = choices.OneSideOptions.First(o => o != choices.OneSide);
        var reset = new AcceptRoots(id, "first-sync", choices.DiffersValue, choices.OneSide.Value);
        host.StartupRefusal = "The host is unavailable."; await page.ResetRoots.ExecuteAsync(page.Selected); host.StartupRefusal = null;
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.Same(choices, page.EditorChoices);
        await page.ResetRoots.ExecuteAsync(page.Selected);
        Assert.Same(choices, dialogs.Confirmations.Last().Choices); Assert.NotSame(choices, page.EditorChoices);
        await page.KeepRoots.ExecuteAsync(page.Selected); Assert.Null(dialogs.Confirmations.Last().Choices);
        Assert.Equal([reset, reset, new AcceptRoots(id, "keep")], sent.Sent.OfType<AcceptRoots>());
    }

    [Fact]
    public void A_refused_storage_choice_shows_on_its_own_row_and_keeps_the_saved_value()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService()); page.SelectPair(host.Pairs.First().Definition.Id);
        Assert.False(page.NewFilesOnlineOnly.Value); var error = page.ErrorMessage; host.StartupRefusal = "The host is unavailable.";
        page.NewFilesOnlineOnly.Value = true;
        Assert.False(page.NewFilesOnlineOnly.Value); Assert.Contains(host.StartupRefusal, page.NewFilesOnlineOnly.ErrorMessage); Assert.Equal(error, page.ErrorMessage);
        host.StartupRefusal = null; page.NewFilesOnlineOnly.Value = true;
        Assert.True(page.NewFilesOnlineOnly.Value); Assert.False(page.NewFilesOnlineOnly.HasError);
    }

    [Theory, InlineData(ApiResult.Ok), InlineData(ApiResult.Refused), InlineData(ApiResult.Unknown)]
    public async Task Save_during_a_focus_loss_rename_uses_its_reply_and_sends_the_name_once(string reply)
    {
        var pair = TestHost.Pair("a","Alpha",@"C:\Alpha","/Alpha","account"); var host = new ReleasedCommandHost([pair]); var sent = new RecordingHost(host);
        var hold = new TaskCompletionSource(); Task? focusLoss = null;
        // The rename's reply arrives while Save's folder confirmation is open.
        var dialogs = new RecordingDialogService { EditFolders = _ => { hold.SetResult(); focusLoss!.GetAwaiter().GetResult(); return true; } };
        var page = Page(sent,dialogs); page.SelectPair("a"); await page.SetIncluded(pair.Definition,"local","Docs",false);
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name";
        sent.Hold = hold.Task; if (reply != ApiResult.Ok) sent.Reply = new ApiResult(reply);
        focusLoss = page.Rename.ExecuteAsync(); var save = page.Save.ExecuteAsync();
        await save; await focusLoss;
        Assert.Single(sent.Sent.OfType<PairUpdate>()); Assert.Contains(sent.Sent, input => input is SetExclusion { Preview: false });
        Assert.Equal(reply == ApiResult.Ok ? "Typed name" : "Alpha", host.Pairs.Single().Definition.Name); Assert.Equal("Typed name", page.NameDraft);
    }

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

    [Fact]
    public async Task A_filtered_out_card_keeps_its_unsaved_name()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("a","Alpha",@"C:\Alpha","/Alpha","account"), TestHost.Pair("b","Beta",@"C:\Beta","/Beta","account")]);
        var page = Page(host,new RecordingDialogService()); page.SelectPair("a"); var beta = host.Pairs.Single(p => p.Definition.Id == "b");
        await page.BeginRename.ExecuteAsync(beta); page.NameDraft = "Typed name";
        host.StartupRefusal = "The host is unavailable."; await page.Rename.ExecuteAsync(); host.StartupRefusal = null;
        page.Search = "Alpha"; Assert.DoesNotContain(page.Pairs, r => r.Facts.Definition.Id == "b"); Assert.False(page.Renaming);
        page.Search = "";
        await page.BeginRename.ExecuteAsync(beta); Assert.Equal("Typed name", page.NameDraft);
    }

    [Fact]
    public async Task A_new_pair_keeps_its_typed_header_name_until_Save_creates_it()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids); var sends = host.Sends;
        await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name"; await page.Rename.ExecuteAsync();
        Assert.False(page.Renaming); Assert.Equal("Typed name", page.SelectedRow!.Facts.Definition.Name); Assert.Equal(sends, host.Sends); Assert.Empty(host.Pairs);
        await page.BrowseLocal.ExecuteAsync(); await page.RemoteTree.Single().Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        Assert.Equal("Typed name", Assert.Single(host.Pairs).Definition.Name);
    }

    [Fact]
    public async Task An_unsaved_pair_lists_both_trees_and_marks_pair_actions_unavailable()
    {
        var host = new ReleasedCommandHost([]); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account=Assert.Single(page.Accounts.Ids);
        Assert.False(page.SelectedRow!.IsSaved); Assert.Equal(Massdex.SyncShark.Desktop.Text.DesktopText.Get("SavePairFirst"), page.SelectedRow.SaveFirst);
        string folder;
        { var root = page.RemoteTree.Single(); await root.Load.ExecuteAsync(); var child = root.Nodes.First(n=>n is {IsFile:false})!; folder = child.Name; await child.Toggle.ExecuteAsync(); }
        var remote = Assert.Single(page.RemoteTree); await remote.Load.ExecuteAsync();
        Assert.False(remote.HasError); Assert.Null(remote.Included); Assert.NotEmpty(remote.Nodes); Assert.True(remote.Nodes.Single(n=>n!.Name==folder)!.Included);
        await page.BrowseLocal.ExecuteAsync(); var local = page.LocalTree.Single(n=>n.Name==System.IO.Path.GetPathRoot(AppContext.BaseDirectory));
        await local.Load.ExecuteAsync(); Assert.NotEmpty(local.Nodes); Assert.Null(local.Included); Assert.False(local.HasError); Assert.Empty(host.Pairs);
        await page.Save.ExecuteAsync();
        Assert.True(page.SelectedRow!.IsSaved); Assert.Null(page.SelectedRow.SaveFirst); Assert.NotEmpty(page.LocalTree);
    }

    [Fact]
    public async Task Invalid_fields_show_feedback_without_sending()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService { FolderToPick = AppContext.BaseDirectory });
        await page.Add.ExecuteAsync(); await page.BrowseLocal.ExecuteAsync();
        await page.RemoteTree.Single().Toggle.ExecuteAsync();
        page.NameDraft = " "; var sends = host.Sends;
        await page.Save.ExecuteAsync();
        Assert.Equal(sends, host.Sends); Assert.Equal("Enter a name, existing absolute PC folder, Dropbox path and connection ID.", page.ErrorMessage);
        Assert.Equal(0, page.Selected!.Definition.Id.Length);
    }

    [Fact]
    public async Task An_unavailable_host_is_reported_when_a_pair_is_added()
    {
        var host = ReleasedCommandHost.Sample();
        host.Present = false;
        var page = Page(host,new RecordingDialogService());
        await page.Add.ExecuteAsync();
        Assert.Equal(FakeHostText.HostCannotServe, page.ErrorMessage);
    }

    [Fact]
    public async Task Account_read_failure_is_shown_when_adding_and_connecting()
    {
        var page = Page(new AccountFailureHost(),new RecordingDialogService());
        await page.Add.ExecuteAsync();
        Assert.Equal(AccountFailureHost.Failure, page.ErrorMessage);
        await page.ConnectAccount.ExecuteAsync();
        Assert.Equal(AccountFailureHost.Failure, page.ErrorMessage);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Including_child_stages_only_its_path_and_confirm_sends_one_batch(bool confirm)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("Parent")]}};
        var host=new SelectionHost(pair,"ok","ok"); var external=new RecordingExternalActions();
        var vm=new PairsViewModel(host,new RecordingDialogService {ConfirmResult=confirm},external,new(host,external));
        await vm.SetIncluded(pair,"local","Parent/A",true);
        await vm.SetIncluded(pair,"remote","Parent/A",true);
        Assert.Empty(host.Reads); Assert.Empty(host.Batches); await vm.Save.ExecuteAsync();
        Assert.True(host.Batches[0].Preview); Assert.Equal(confirm?2:1,host.Batches.Count);
        var row=Assert.Single(host.Batches.Last().Rows); Assert.Equal("Parent/A",row.Path); Assert.Equal("synced",row.State);
        Assert.Equal("newest",row.Differs); Assert.Equal(FolderStateChange.Respect,row.OneSide); Assert.Equal(!confirm,host.Batches.Last().Preview);
    }

    [Theory, InlineData(ApiResult.Refused), InlineData(ApiResult.Failed)]
    public async Task Pc_only_save_failure_shows_the_requirement_and_host_reason_and_keeps_the_draft(string status)
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        const string reason="Could not read Photos/example.txt on this PC. Access denied.";
        var host=new SelectionHost(pair,"ok","ok") {SaveReply=new(status,Reason:reason)}; var external=new RecordingExternalActions();
        var editor=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external));
        await editor.SetIncluded(pair,"local","Photos",false); await editor.Save.ExecuteAsync();
        Assert.Contains("all its files must be available on this PC",editor.ErrorMessage); Assert.Contains(reason,editor.ErrorMessage);
        Assert.Empty(editor.Selected!.Definition.Rules.Exclusions); Assert.False(editor.Tick(pair,"Photos","local"));
        Assert.Collection(host.Batches,b=>Assert.True(b.Preview),b=>{Assert.False(b.Preview);Assert.Equal(FolderStateChange.PcOnly,Assert.Single(b.Rows).State);});
    }

    /// <summary>Checks that Save sends both snapshots and Discard sends no request.</summary>
    [Fact]
    public async Task Save_sends_opened_and_requested_lists_together_and_discard_sends_nothing()
    {
        var (pair, host, vm) = SelectionPage();
        vm.Draft="FileName:keep"; await vm.Discard.ExecuteAsync(); Assert.Empty(host.Updates);
        vm.Draft="FileName:keep"; await vm.Save.ExecuteAsync();
        vm.Draft=""; await vm.Save.ExecuteAsync();
        Assert.Collection(host.Updates,
            add=>{ Assert.Empty(add.OriginalIgnores!); Assert.Equal("keep",Assert.Single(add.Ignores!).Value); },
            remove=>{ Assert.Equal("keep",Assert.Single(remove.OriginalIgnores!).Value); Assert.Empty(remove.Ignores!); });
        Assert.All(host.Updates,u=>{ Assert.Null(u.IgnoreRuleDelta); Assert.Equal(pair.Id,u.Id); });
    }

    /// <summary>Checks direct and staged input against a concurrent edit and the returned draft.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Typed_rules_are_prepared_once_and_the_reply_becomes_the_next_draft(bool stage)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService()); page.RuleInput="FileName:J\u030C";
        if(stage) { await page.AddRule.ExecuteAsync(); Assert.Equal("FileName:J\u030C",page.Draft); }
        await host.Call("pair.update",new PairUpdate("p",Ignores:[new(IgnoreRule.KindName.FolderName,"cache")]));
        var sends=host.Sends;
        await page.Save.ExecuteAsync(); Assert.Equal("FileName:j\u030C;FolderName:cache",page.Draft); Assert.Empty(page.RuleInput);
        await page.Save.ExecuteAsync(); Assert.Equal(sends+1,host.Sends);
        await page.IgnoreRows.First().PrimaryCommand.ExecuteAsync(); await page.Save.ExecuteAsync();
        Assert.Equal("cache",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
    }

    /// <summary>Rejects invalid drafts and create requests without committing a valid prefix.</summary>
    [Fact]
    public async Task Invalid_edits_stay_editable_and_cannot_partially_save_or_create()
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService {DraftAnswer=Massdex.SyncShark.Desktop.Services.DraftChoice.Save});
        page.Draft="FileName:a"; await page.Save.ExecuteAsync();
        page.Draft="FileName:b"; page.RuleInput="not a rule"; var sends=host.Sends;
        Assert.False(await page.ResolveDraft()); Assert.Equal(sends,host.Sends); Assert.Equal("not a rule",page.RuleInput);
        page.RuleInput="FileName:bad/path";
        Assert.False(await page.ResolveDraft()); Assert.Equal("FileName:bad/path",page.RuleInput);
        Assert.Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),page.ErrorMessage);
        Assert.Equal("a",Assert.Single(host.Pairs.Single().Definition.Rules.Ignores).Value);
        var bad=new IgnoreRule(IgnoreRule.KindName.FileName,"bad/path");
        var invalid=new PairUpdate("p",[bad],OriginalIgnores:[]);
        var update=await host.Call("pair.update",invalid);
        Assert.Equal(ApiResult.Refused,update.Status); Assert.Equal(TextKey.InvalidIgnoreValue,update.Refusal);
        foreach(var mixed in new[]{invalid with {Ignores=null},invalid with {OriginalIgnores=[null!]},invalid with {Name="Other"},invalid with {IgnoreRuleDelta=new(bad,true)}})
            Assert.Equal(ApiResult.Invalid,(await host.Call("pair.update",mixed)).Status);
        foreach(var preview in new[]{true,false}) {
            var reply=await host.Call("pair.add",new AddPair("Other",@"C:\Other","/Other","account",Ignores:[bad],Preview:preview));
            Assert.Equal(ApiResult.Refused,reply.Status); Assert.Equal(TextKey.InvalidIgnoreValue,reply.Refusal); Assert.Single(host.Pairs);
        }
        page.RuleInput="FileName:c"; Assert.True(await page.ResolveDraft()); Assert.Equal("FileName:b;FileName:c",page.Draft);
    }

    /// <summary>Keeps the original draft baseline when the reply is lost or an edit supersedes it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Lost_or_superseded_reply_cannot_advance_only_the_baseline(bool lost)
    {
        var host=new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account")]);
        var page=Page(host,new RecordingDialogService {DraftAnswer=Massdex.SyncShark.Desktop.Services.DraftChoice.Save});
        page.Draft="FileName:a;FileName:b"; await page.Save.ExecuteAsync();
        await host.Call("pair.update",new PairUpdate("p",IgnoreRuleDelta:new(new(IgnoreRule.KindName.FileName,"c"),true)));
        page.Draft="FileName:d"; page.RuleInput="FileName:e";
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.HoldReplies=held.Task; host.LoseNextReply=lost; var sends=host.Sends;
        var pending=page.ResolveDraft();
        if(!lost) page.RuleInput="FileName:f";
        held.SetResult(); Assert.False(await pending); Assert.Equal(sends+1,host.Sends);
        Assert.Equal("FileName:d",page.Draft); Assert.Equal(lost?"FileName:e":"FileName:f",page.RuleInput);
        Assert.Equal(["c","d","e"],host.Pairs.Single().Definition.Rules.Ignores.Select(x=>x.Value));
        Assert.True(await page.ResolveDraft()); Assert.Contains("FileName:c",page.Draft);
    }

    [Fact]
    public async Task Expanded_branch_keeps_children_and_retries_its_own_read()
    {
        var (pair, host, vm) = SelectionPage();
        var root=new FolderNode(vm,pair,"remote",pair.RemoteRoot,"Folder",true); var pending=new TaskCompletionSource<ApiResult>(); host.ChildReply=()=>pending.Task;
        root.Expanded=true; Assert.Null(Assert.Single(root.Nodes)); Assert.True(root.Load.IsExecuting);
        pending.SetResult(new ApiResult(ApiResult.Partial)); await Task.Yield();
        Assert.True(root.Expanded); Assert.True(root.HasError); Assert.Equal(pair.Id,vm.Selected!.Definition.Id);
        pending=new(); var retry=root.Load.ExecuteAsync(); Assert.True(root.Load.IsExecuting); pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("x.txt",false)})); await retry;
        var file=Assert.Single(root.Nodes); Assert.Equal("x.txt",file!.FileName); Assert.False(root.HasError);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new("x.txt",false),new("bad/name",false)})); vm.NewListingSnapshot(); await root.Load.ExecuteAsync();
        Assert.False(root.HasError); Assert.Same(file,Assert.Single(root.Nodes)); Assert.Equal(Enumerable.Repeat(new FolderChildren(pair.Id,"remote","",Paged:true,SingleSide:true),3),host.Reads); Assert.Empty(host.Batches);
    }

    [Fact]
    public async Task Duplicate_stored_paths_stage_one_rejoin_and_leave_ignore_rules_independent()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account").Definition;
        pair=pair with {Rules=pair.Rules with {Exclusions=[new("dir"),new("DIR")]}};
        var host=new SelectionHost(pair,"ok","ok");
        var vm=Page(host,new RecordingDialogService());
        await vm.LoadExclusions(); await Assert.Single(vm.ExcludedPaths).PrimaryCommand.ExecuteAsync(); Assert.Empty(host.Batches);
        await vm.Discard.ExecuteAsync(); await vm.Save.ExecuteAsync(); Assert.Empty(host.Batches);
        vm.RuleInput="FileName:test"; await vm.AddRule.ExecuteAsync(); await Assert.Single(vm.IgnoreRows).PrimaryCommand.ExecuteAsync(); Assert.Empty(vm.IgnoreRows); Assert.Empty(host.Updates);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pair_tree_groups_by_kind_and_sorts_numbers_like_Explorer(bool local)
    {
        var (pair, host, vm) = SelectionPage();
        var root=new FolderNode(vm,pair,local?"local":"remote",local?pair.LocalRoot:pair.RemoteRoot,"Folder",true); var pending=new TaskCompletionSource<ApiResult>();host.ChildReply=()=>pending.Task;
        var loading=root.Load.ExecuteAsync(); Assert.True(root.Loading);
        pending.SetResult(new(ApiResult.Ok,new FolderChild[]{new("File 10",false),new("Set 10",true),new("File 2",false),new("Set 2",true)}));
        await loading;Assert.False(root.Loading);
        Assert.Equal(new[]{"Set 2","Set 10","File 2","File 10"},root.Nodes.Select(n=>n!.Name));
    }

    [Fact]
    public void Dropbox_picker_searches_folder_descendants_and_restores_the_root_when_cleared()
    {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account");
        var host=new ReleasedCommandHost([pair]); var external=new RecordingExternalActions();
        using var shell=new Massdex.SyncShark.Desktop.ViewModels.ShellViewModel(TestHost.CreateHost(),new SynchronousDispatcher(),new RecordingDialogService(),external,host);
        var browser=shell.PairsPage.Browser!; var root=browser.Roots.Single();browser.Search="Documents";
        Assert.Equal("Documents",Assert.Single(browser.Roots).RelativePath);
        browser.Search="missing";Assert.Empty(browser.Roots);Assert.NotNull(browser.Empty);
        browser.Search="";Assert.Same(root,browser.Roots.Single());Assert.True(root.Expanded);
    }

    /// <summary>A PC query reuses the already listed rows without any host reads.</summary>
    [Fact]
    public async Task Pc_filter_only_matches_listed_folders() {
        var host=new RecordingHost(ReleasedCommandHost.Sample()); var page=Page(host,new RecordingDialogService()); await page.Add.ExecuteAsync();
        var browser=page.PcBrowser!; var root=browser.Roots.First(); await root.OpenChildren(); var folder=root.Nodes.OfType<FolderNode>().First(n=>!n.IsFile);
        var before=host.Sent.Count; browser.Search=folder.Name; Assert.Contains(folder,browser.Roots);
        await browser.ClearFilters.ExecuteAsync(); Assert.Contains(root,browser.Roots); Assert.Equal(before,host.Sent.Count);
    }

    /// <summary>Checks search results toggle the inline ticks and create children at the account address.</summary>
    [Fact]
    public async Task Search_results_toggle_the_inline_ticks_and_create_children_at_the_account_address() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/Documents","account");
        var host=new RecordingHost(new ReleasedCommandHost([pair])); var page=Page(host,new RecordingDialogService()); page.SelectPair("p");
        var browser=page.Browser!; browser.Search="Documents"; var match=Assert.Single(browser.Roots);
        Assert.True(match.Included); await browser.NewFolder.ExecuteAsync(match);
        Assert.Equal(new CreateFolder("account","/Documents","New folder"),Assert.Single(host.Sent.OfType<CreateFolder>()));
        await match.Toggle.ExecuteAsync(); browser.Search=""; var root=Assert.Single(browser.Roots); await root.Load.ExecuteAsync();
        Assert.False(root.Nodes.Single(n=>n!.Name==match.Name)!.Included);
    }

    /// <summary>Checks creating a folder relists its expanded parent and shows the new child.</summary>
    [Fact]
    public async Task Creating_a_folder_relists_its_expanded_parent_and_displays_the_new_child() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account").Definition;
        var host=new SelectionHost(pair,ApiResult.Ok,ApiResult.Ok); var page=Page(host,new RecordingDialogService()); page.SelectPair(pair.Id);
        var root=page.RemoteTree.Single(); root.Expanded=true;
        var reads=host.Reads.Count(r=>r.Side=="remote" && r.Path==""); Assert.True(reads>0);
        host.ChildReply=()=>Task.FromResult(new ApiResult(ApiResult.Ok,new FolderChild[]{new(host.Created??"Other",true)}));
        await page.Browser!.NewFolder.ExecuteAsync(root);
        Assert.Equal(reads+1,host.Reads.Count(r=>r.Side=="remote" && r.Path==""));
        var child=Assert.Single(root.Nodes)!; Assert.Equal("New folder",child.Name); Assert.NotNull(child.Edit);
        await child.Edit!.Cancel.ExecuteAsync(); Assert.Null(child.Edit); Assert.Equal("New folder",host.Created);
    }

    /// <summary>Checks focused Cancel restores a saved pair's existing staged ticks.</summary>
    [Fact]
    public async Task Focused_Cancel_restores_a_saved_pairs_preexisting_staged_ticks() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Folder","/","account");
        var page=Page(new ReleasedCommandHost([pair]),new RecordingDialogService()); page.SelectPair("p");
        var root=page.RemoteTree.Single(); await root.Load.ExecuteAsync();
        var first=root.Nodes.First()!; var second=root.Nodes.Last()!;
        await first.Toggle.ExecuteAsync(); Assert.False(first.Included); Assert.True(second.Included);
        var cancel=page.UndoFocusedTicks(); await first.Toggle.ExecuteAsync(); await second.Toggle.ExecuteAsync();
        Assert.True(first.Included); Assert.False(second.Included);
        cancel(); Assert.False(first.Included); Assert.True(second.Included);
    }

    /// <summary>Checks Cancel restores the selection error shown before the window opened.</summary>
    [Fact]
    public async Task Cancel_restores_the_selection_error_shown_before_the_window_opened() {
        var page=Page(ReleasedCommandHost.Sample(),new RecordingDialogService()); await page.Add.ExecuteAsync();
        var before=page.ErrorMessage; var cancel=page.UndoFocusedTicks();
        foreach(var path in new[]{@"C:\Folder",@"D:\Folder"}) await page.ExplorerToggle("local",path,false,false,()=>false);
        Assert.NotEqual(before,page.ErrorMessage); cancel(); Assert.Equal(before,page.ErrorMessage);
    }

    // Forwards to the fake host and records every request; for a pair update, Reply replaces the host's answer and Hold delays it.
    private sealed class RecordingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public List<object?> Sent { get; } = [];
        public Task? Hold { get; set; }
        public ApiResult? Reply { get; set; }
        public override Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) => Host.StreamAsync(method,input,output,ct);
        public override async Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            Sent.Add(input); if (input is not PairUpdate) return await Host.Call(method,input,ct);
            var reply = Reply ?? await Host.Call(method,input,ct);
            if (Hold != null) await Hold;
            return reply;
        }
    }

    private sealed class AccountFailureHost : global::Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        internal const string Failure = "The account list could not be read.";
        public string? UnavailableReason => null;
        public event Action? Changed { add {} remove {} }
        public IReadOnlyCollection<PairInfo> Pairs => [];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) => Task.FromResult(input switch {
            AccountList => new ApiResult(ApiResult.Failed,Reason:Failure),
            Empty when method=="account.connect" => new ApiResult(ApiResult.Ok,new AccountId("connected")),
            _ => throw new InvalidOperationException(method)
        });
    }

    internal sealed class SelectionHost(global::SyncShark.Core.Contracts.PairDef pair,string local,string remote) : Massdex.SyncShark.Desktop.Host.IStructuredHost
    {
        /// <summary>Splits a synthetic listing between a progress page and its terminal rows.</summary>
        public async Task<ApiResult> StreamAsync<T>(string method,T input,Func<System.Text.Json.JsonElement,Task> output,CancellationToken ct) {
            var reply=await Call(method,input,ct);
            if(reply.Value is not FolderChild[] {Length:>1} rows) return reply;
            await output(System.Text.Json.JsonSerializer.SerializeToElement(rows[..^1],ApiWire.Json));
            return reply with {Value=rows[^1..]};
        }
        public ApiResult? SaveReply { get; init; }
        public string? Created;
        public int CreateCount {get;private set;}
        public Func<Task<ApiResult>>? ChildReply;
        public List<PairUpdate> Updates {get;}=[];
        public List<FolderChildren> Reads {get;}=[];
        public List<SetExclusion> Batches {get;}=[];
        public string? UnavailableReason=>null;
        public event Action? Changed {add {} remove {}}
        public IReadOnlyCollection<PairInfo> Pairs {get;}=[new(pair,false,null,null,null)];
        public Task<ApiResult> Call<T>(string method,T input,CancellationToken ct=default) {
            if(input is CreateLocalFolder pc) { CreateCount++; Created=pc.Name; return Task.FromResult(new ApiResult(ApiResult.Ok,new CreatedLocalFolder(1,0,0,0))); }
            if(input is CreateFolder create) { CreateCount++; Created=create.ChildName; return Task.FromResult(new ApiResult(ApiResult.Ok)); }
            if(input is ItemStat stat) return Task.FromResult(new ApiResult(ApiResult.Ok,new ItemMetadata(stat.Path!,"id:fixture",null,true,null,null,null)));
            if(input is SetExclusion batch) { Batches.Add(batch); if(!batch.Preview && SaveReply!=null) return Task.FromResult(SaveReply); return Task.FromResult(new ApiResult(ApiResult.Ok,new FolderStates(batch.Rows.Select(r=>new FolderStateOutcome(r.Path,"both","both",false,r.State!,"syncAgain",3,512,"lastKnown",["synced","both","pc","dropbox"],[])).ToArray(),pair.Rules))); }
            if(method=="pair.update" && input is PairUpdate update) { Updates.Add(update); return Task.FromResult(new ApiResult(ApiResult.Ok,pair with {Rules=pair.Rules with {Ignores=update.Ignores ?? pair.Rules.Ignores}})); }
            if(method=="folder.children" && input is FolderChildren read) {
                Reads.Add(read); if(ChildReply!=null) return ChildReply(); FolderChild[] entries=read.Side=="local" ? [new("C",false)] : [new("A",true),new("B",true),new("c",false)];
                return Task.FromResult(new ApiResult(read.Side=="local"?local:remote,entries));
            }
            throw new InvalidOperationException(method);
        }
    }
}
