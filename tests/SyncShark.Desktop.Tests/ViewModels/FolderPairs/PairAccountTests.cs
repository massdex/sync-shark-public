using SyncShark.Core.Contracts;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Choosing another account or Dropbox folder for a pair.</summary>
public sealed class PairAccountTests
{
    /// <summary>Drive is never a pair default or an option.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Drive_is_not_a_pair_account(bool mixed)
    {
        var host = new DriveFolderPickerTests.Source();
        if (!mixed) host.Accounts = [DriveFolderPickerTests.Drive("one")];
        var page = Page(host, new RecordingDialogService()); await page.Add.ExecuteAsync();
        Assert.Equal(mixed ? "files" : "", page.Account);
        if (mixed) Assert.Equal("files", Assert.Single(page.AccountOptions).Key); else Assert.Empty(page.AccountOptions);
        Assert.Empty(host.Reads);
    }

    /// <summary>Checks this case: account change clears the Dropbox folder and Save moves with the chosen folder and choices.</summary>
    [Fact]
    public async Task Account_change_clears_the_Dropbox_folder_and_Save_moves_with_the_chosen_folder_and_choices()
    {
        var host = ReleasedCommandHost.Sample(); var sent = new RecordingHost(host); var dialogs = new RecordingDialogService(); var page = Page(sent,dialogs);
        var pending = host.Pairs.First().Definition; Assert.False(pending.Rules.FirstSynced);
        page.SelectPair(pending.Id); Assert.True(page.AccountEditable); Assert.Equal(ClientText.Get(ClientKey.Account), page.AccountTip);
        Assert.NotEmpty(page.Folders.LocalTree); Assert.NotEmpty(page.Folders.RemoteTree);
        await page.LoadExclusions(); // Without a window thread, the pair's rules arrive on another thread and could put its old Dropbox folder back during the change below.
        var other = page.Accounts.Ids.First(id => id != pending.ConnectionId); var sends = host.Sends;
        page.Account = other;
        Assert.Equal(other, page.Account); Assert.Equal("/",Assert.Single(page.Folders.RemoteTree).Name); Assert.Equal(sends, host.Sends);
        Assert.Equal((pending.ConnectionId, pending.RemoteRoot), host.Pairs.Select(p => p.Definition).Where(d => d.Id == pending.Id).Select(d => (d.ConnectionId, d.RemoteRoot)).Single());
        await page.Save.ExecuteAsync();
        Assert.Equal(ClientText.Format(ClientKey.PairFolderMissing, ClientText.Get(ClientKey.Dropbox)), page.ErrorMessage); Assert.Equal(sends, host.Sends);
        string folder;
        { var root = page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync(); var child = root.Nodes.First(n=>n is {IsFile:false})!; folder = child.Address; await child.Toggle.ExecuteAsync(); }
        Assert.Equal(folder, page.Editing!.RemoteRoot);
        var choices = page.EditorChoices; choices.Differs = choices.DiffersOptions.Single(o => o.Rule == FirstRunPolicy.DropboxWins); choices.OneSide = choices.OneSideOptions.Single(o => o.Value == FolderStateChange.Match);
        FolderSave? box = null; dialogs.EditFolders = form => { box = form; return true; };
        await page.Save.ExecuteAsync();
        var expected = new AcceptRoots(pending.Id, "first-sync", choices.DiffersValue, choices.OneSide.Value, other, folder,pending.LocalRoot,ExpectedRoots:pending.Roots);
        var rows = pending.Rules.Exclusions.OrderBy(e => e.Path, StringComparer.Ordinal).Select(e => new FolderStateChange(e.Path, FolderStateChange.PcOnly)).ToArray();
        Assert.NotEmpty(rows);
        Assert.Collection(sent.Sent.OfType<AcceptRoots>(),
            preview => { Assert.Equal(expected with { Preview=true }, preview with { Rows=null }); Assert.Equal(rows,preview.Rows); },
            apply => { Assert.Equal(expected,apply with { Rows=null }); Assert.Equal(rows.Select(r => r with { Outcome=FolderStateOutcome.RemoveDropbox }),apply.Rows); });
        var moved = host.Pairs.Single(p => p.Definition.Id == pending.Id).Definition;
        Assert.Equal((other, folder), (moved.ConnectionId, moved.RemoteRoot)); Assert.Equal(new FirstSyncRange("", FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly), Assert.Single(moved.Rules.FirstSyncs)); Assert.Same(choices, box!.Choices); Assert.Empty(dialogs.Confirmations); Assert.NotSame(choices, page.EditorChoices);
        Assert.Equal(other, page.Account); Assert.True(await page.ResolveDraft());
    }

    /// <summary>Checks this case: returning to the saved account and folder is no move and a later edit saves as an edit.</summary>
    [Fact]
    public async Task Returning_to_the_saved_account_and_folder_is_no_move_and_a_later_edit_saves_as_an_edit()
    {
        var docs = "/" + FakeStrings.Get("SampleDocumentsFolder");
        var host = new ReleasedCommandHost([TestHost.Pair("p","Pair A",@"C:\Folder",docs,"account"), TestHost.Pair("o","Other",@"C:\Other","/other","second")]);
        var dialogs = new RecordingDialogService(); var page = Page(host,dialogs); page.SelectPair("p");
        page.Account = "second"; Assert.False(page.EditsAllowed);
        page.Account = "account";
        { var root = page.Folders.RemoteTree.Single(); await root.Load.ExecuteAsync(); await root.Nodes.Single(f => f!.Address == docs)!.Toggle.ExecuteAsync(); }
        Assert.True(page.EditsAllowed); Assert.True(await page.ResolveDraft()); // nothing is staged
        page.Draft = "FileName:local.txt"; await page.Save.ExecuteAsync();
        Assert.Empty(dialogs.Confirmations); // an ordinary save: no move was confirmed or sent
        Assert.Equal(["FileName:local.txt"], host.Pairs.Single(p => p.Definition.Id == "p").Definition.Rules.Ignores.Select(IgnoreRule.Format));
    }

    /// <summary>Checks this case: other unsaved edits hold the account and a staged move holds other edits.</summary>
    [Fact]
    public async Task Other_unsaved_edits_hold_the_account_and_a_staged_move_holds_other_edits()
    {
        var pair = TestHost.Pair("p","Pair A",@"C:\Folder","/Folder","account");
        var host = new ReleasedCommandHost([pair, TestHost.Pair("o","Other",@"C:\Other","/other","second")]); var page = Page(host,new RecordingDialogService()); page.SelectPair("p");
        await Click(page,"local","Docs");
        Assert.False(page.AccountEditable); Assert.Equal(ClientText.Get(ClientKey.SaveOrDiscardFirst), page.AccountTip);
        page.Account = "second"; Assert.Equal("account", page.Account); Assert.False(page.Tick(pair.Definition,"Docs","local")); // the folder edit is kept
        await page.Discard.ExecuteAsync(); Assert.True(page.AccountEditable); Assert.True(page.EditsAllowed);
        page.Account = "second"; Assert.False(page.EditsAllowed); Assert.True(page.AccountEditable);
        await page.Discard.ExecuteAsync(); await page.BeginRename.ExecuteAsync(page.Selected); page.NameDraft = "Typed name"; Assert.False(page.AccountEditable);
        var raised = new List<string?>(); page.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        await page.CancelRename.ExecuteAsync(); // Escape
        Assert.Contains(nameof(page.AccountEditable), raised); Assert.Contains(nameof(page.AccountTip), raised); Assert.True(page.AccountEditable);
    }

    /// <summary>Checks this case: the Dropbox tree is listed again when the same pair moves elsewhere.</summary>
    [Fact]
    public async Task The_Dropbox_tree_is_listed_again_when_the_same_pair_moves_elsewhere()
    {
        var host = ReleasedCommandHost.Sample(); var page = Page(host,new RecordingDialogService());
        var pending = host.Pairs.First().Definition; page.SelectPair(pending.Id); Assert.Equal("/", Assert.Single(page.Folders.RemoteTree).Name);
        await page.LoadExclusions(); // Without a window thread, the pair's rules arrive on another thread and would change the ticks while Refresh reads them.
        var other = page.Accounts.Ids.First(id => id != pending.ConnectionId);
        await host.Call("pair.acceptRoots", new AcceptRoots(pending.Id, "first-sync", Account: other, Remote: "/Elsewhere")); page.Refresh(); // e.g. the CLI
        Assert.Equal("/Elsewhere", page.Editing!.RemoteRoot); Assert.Equal(other, page.Account);
    }

    /// <summary>Checks this case: changing account after first sync starts a new first sync.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Changing_account_after_first_sync_starts_a_new_first_sync(bool restarted)
    {
        var done = TestHost.Pair("done","Done",@"C:\done","/done","account");
        var rules = done.Definition.Rules;
        done = done with { Definition = done.Definition with { Rules = rules with { FirstSynced = true, FirstSyncs = restarted ? rules.FirstSyncs : [], Removals = [new("Old", Side.Local, "id:old")] } } };
        var host = new ReleasedCommandHost([done, TestHost.Pair("other","Other",@"C:\other","/other","second")]);
        var sent = new RecordingHost(host); var page = Page(sent,new RecordingDialogService());
        page.SelectPair("done"); Assert.True(page.AccountEditable);
        await page.LoadExclusions(); // The waiting removal counts as a rule, which arrives on another thread here too.
        page.Account = "second";
        await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync();
        await page.Save.ExecuteAsync();
        var move = Assert.Single(sent.Sent.OfType<AcceptRoots>());
        Assert.Equal(("done", "first-sync", "second", "/", done.Definition.LocalRoot), (move.Id, move.Choice, move.Account, move.Remote, move.Local));
        var moved = host.Pairs.Single(p => p.Definition.Id == "done").Definition;
        Assert.Equal("second", moved.ConnectionId); Assert.False(moved.Rules.FirstSynced); Assert.Empty(moved.Rules.Removals);
        Assert.Equal(new FirstSyncRange("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), Assert.Single(moved.Rules.FirstSyncs));
    }

    /// <summary>Checks this case: account read failure is shown when adding and connecting.</summary>
    [Fact]
    public async Task Account_read_failure_is_shown_when_adding_and_connecting()
    {
        var page = Page(new AccountFailureHost(),new RecordingDialogService());
        await page.Add.ExecuteAsync();
        Assert.Equal(AccountFailureHost.Failure, page.ErrorMessage);
        await page.ConnectAccount.ExecuteAsync();
        Assert.Equal(AccountFailureHost.Failure, page.ErrorMessage);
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
}
