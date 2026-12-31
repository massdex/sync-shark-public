using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Tests.Views;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using SyncShark.Core.Contracts;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>Choosing another account or Dropbox folder for a pair.</summary>
[Collection(nameof(WpfCollection))]
public sealed class PairAccountTests(WpfTestApp wpf)
{
    /// <summary>An account that does not offer pairs is not a choice for a new pair.</summary>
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
        page.Draft = IgnoreRule.Parse("FileName:local.txt"); await page.Save.ExecuteAsync();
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

    private static readonly string DriveOne = PairDef.GoogleDrive + "-" + new string('1', 24), DriveTwo = PairDef.GoogleDrive + "-" + new string('2', 24);

    // Two Google accounts beside a Dropbox account. Folders are listed by the ID of the chosen folder; a read can be held back.
    private sealed class DriveHost(bool offered = true, params PairInfo[] pairs) : ForwardingHost(new ReleasedCommandHost(pairs))
    {
        internal readonly List<object?> Sent = [];
        internal Func<ApiResult>? Answer;
        internal readonly List<FolderChildren> Reads = [];
        internal string Folder = "Same";
        internal readonly Dictionary<string,TaskCompletionSource> Held = [];
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is AccountList) return new(ApiResult.Ok, new[] { Drive(DriveOne), Drive(DriveTwo), new AccountInfo("files", "Files") });
            Sent.Add(input);
            return input switch {
                AddPair { Preview: false } add => new(ApiResult.Ok, new PairDef("made", add.Name, add.Local, add.Remote, PairDef.GoogleDrive, add.Account, new([], add.Ignores ?? []), null, null) { RemoteRootId = add.RemoteRootId }),
                AcceptRoots { Preview: false } when Answer != null => Answer(),
                AcceptRoots { Preview: false } move => new(ApiResult.Ok, Pairs.Single().Definition with { RemoteRoot = move.Remote!, ConnectionId = move.Account!, RemoteRootId = move.RemoteRootId }),
                // The host behind this one knows no Google account; a preview plans the ticks only.
                AddPair preview => await Host.Call(method, preview with { Account = "files" }, ct),
                _ => await Host.Call(method, input, ct),
            };
            AccountInfo Drive(string id) => DriveFolderPickerTests.Drive(id) with { Pairs = offered ? true : null };
        }
        public override async Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement,Task> output, CancellationToken ct)
        {
            Sent.Add(input);
            if (input is not FolderChildren { ParentId: {} id } read) return await Host.StreamAsync(method, input, output, ct);
            if (read.Side == null)
            {
                await output(FilesReadTests.Source.Frame(new FolderChild("Plans", true, Id: "A")));
                return DriveFolderPickerTests.Source.Success(id.Length == 0 ? "drive-id" : id);
            }
            Reads.Add(read);
            if (Held.TryGetValue(id, out var gate)) await gate.Task;
            return new(ApiResult.Ok, read.Path.Length == 0 ? new[] { new FolderChild(Folder, true), new FolderChild("Only in " + id, true) } : Array.Empty<FolderChild>());
        }
    }
    private static async Task<PairsViewModel> NewPair(DriveHost host, RecordingDialogService dialogs)
    {
        var page = Page(host, dialogs);
        await page.Add.ExecuteAsync();
        page.Folders.PickRoot("local", System.IO.Path.GetTempPath());
        return page;
    }

    // A new pair with the Drive account chosen and no folder yet; saving asks for one.
    private static async Task<(PairsViewModel Page, RecordingDialogService Dialogs)> NewDrivePairBeforeFolder(DriveHost host)
    {
        var dialogs = new RecordingDialogService();
        var page = await NewPair(host, dialogs);
        page.Account = DriveOne;
        Assert.Empty(page.Folders.RemoteTree);
        await page.Save.ExecuteAsync();
        Assert.Equal(ClientText.Format(ClientKey.PairFolderMissing, ClientText.Get(ClientKey.GoogleDrive)), page.ErrorMessage);
        Assert.Empty(host.Reads);
        return (page, dialogs);
    }

    // Takes the folder Plans from the picker opened for a new pair's Drive account.
    private static async Task<FolderNode> ChoosePlanFolder(PairsViewModel page)
    {
        var picker = Assert.IsType<DriveFolderPicker>(page.Folders.Picker);
        picker.Selected = Assert.Single(picker.Rows);
        await picker.Open.ExecuteAsync();
        await picker.Choose.ExecuteAsync();
        Assert.Null(page.Folders.Picker);
        return Assert.Single(page.Folders.RemoteTree);
    }

    // Ticks Same under the chosen Drive folder and saves, answering the box with accept.
    private static async Task<FolderSave> TickSameAndSave(PairsViewModel page, RecordingDialogService dialogs, bool accept)
    {
        await page.Folders.RemoteTree.Single().Nodes.Single(node => node!.Name == "Same")!.Toggle.ExecuteAsync();
        Assert.Equal(("/", "A"), (page.Editing!.RemoteRoot, page.Editing.RemoteRootId));
        FolderSave? box = null;
        dialogs.EditFolders = form =>
        {
            box = form;
            return accept;
        };
        await page.Save.ExecuteAsync();
        Assert.True(box != null, page.ErrorMessage ?? "no box");
        return box!;
    }

    /// <summary>A Google Drive account is an account for a pair only where the host says so, and never one for files.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Drive_is_offered_only_where_the_host_offers_it(bool offered)
    {
        var page = await NewPair(new DriveHost(offered), new RecordingDialogService());
        Assert.Equal("files", page.Account);
        Assert.Equal(offered ? ["files", DriveOne, DriveTwo] : new[] { "files" }, page.AccountOptions.Select(o => o.Key).Order());
        Assert.Equal("files", Assert.Single(page.Accounts.Names).Key);
        Assert.Equal("files", Assert.Single(page.Accounts.Ids));
    }

    /// <summary>A new pair with Google Drive needs a chosen folder, lists only below it and is saved with its ID, its ticks and a choice the host keeps.</summary>
    [Fact]
    public async Task A_new_Drive_pair_is_saved_with_its_chosen_folder()
    {
        var host = new DriveHost(true, TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files"));
        var (page, dialogs) = await NewDrivePairBeforeFolder(host);
        var root = await ChoosePlanFolder(page);
        Assert.Equal(["", "A"], host.Sent.OfType<FolderChildren>().Select(read => read.ParentId));
        Assert.Equal(("Plans", (bool?)true), (root.Name, root.Included));
        Assert.False(root.Toggle.CanExecute(null));
        await root.Load.ExecuteAsync();
        Assert.Equal(new FolderChildren(null, "remote", "", Paged: true, Account: DriveOne, SingleSide: true, ParentId: "A"), host.Reads.First());
        var browser = page.Folders.Browser!;
        Assert.False(browser.NewFolder.CanExecute(root));
        Assert.Equal(ClientText.Get(ClientKey.SearchListedFolders), browser.SearchLabel);
        browser.Search = "only";
        await browser.SubmitSearch.ExecuteAsync();
        Assert.Equal("Only in A", Assert.Single(browser.Roots).Name);
        browser.Search = "";
        Assert.DoesNotContain(host.Sent, input => input is ItemSearch);

        var box = await TickSameAndSave(page, dialogs, accept: true);
        Assert.Null(page.ErrorMessage);
        var sent = host.Sent.OfType<AddPair>().ToArray();
        Assert.Equal([true, false], sent.Select(a => a.Preview));
        Assert.All(sent, add => Assert.Equal(("/", "A", DriveOne, FolderStateChange.Keep), (add.Remote, add.RemoteRootId, add.Account, add.OneSide)));
        Assert.All(sent, add => Assert.Equal(("Same", FolderStateChange.DropboxOnly), (Assert.Single(add.Rows!).Path, add.Rows![0].State)));
        Assert.Equal(FolderStateOutcome.RemovePc, sent[1].Rows![0].Outcome);
        Assert.Contains("Plans", box!.Endpoints!);
        Assert.Equal("Only in Google Drive", Assert.Single(box.Rows).Selection!.Text);
        Assert.Equal("The copy of Same on this PC goes to Sync Shark's bin. The folder stays in Google Drive.", box.Rows.Single().Explanation);
        Assert.Equal("Plans", Assert.Single(page.Folders.RemoteTree).Name);
    }

    /// <summary>Typing filters the listed folders; Refresh reads the folder once and applies the filter to the new names.</summary>
    [Fact]
    public async Task Refresh_reloads_a_filtered_Drive_folder()
    {
        var host = new DriveHost();
        var page = await NewPair(host, new RecordingDialogService());
        Choose(page, DriveOne, "A");
        var browser = page.Folders.Browser!;
        await Assert.Single(browser.Roots).Load.ExecuteAsync();
        var first = Assert.Single(host.Reads);
        host.Folder = "Fresh";
        browser.Search = "fresh";
        await browser.SubmitSearch.ExecuteAsync();
        Assert.Empty(browser.Roots);
        Assert.Single(host.Reads);
        await browser.Refresh.ExecuteAsync();
        Assert.DoesNotContain(host.Sent, input => input is ItemSearch);
        Assert.Equal([first, first], host.Reads);
        Assert.Equal(host.Folder, Assert.Single(browser.Roots).Name);
    }

    /// <summary>Respect Deletes is not offered with Google Drive; the choice made for Dropbox is back with a Dropbox account.</summary>
    [Fact]
    public async Task Respect_deletes_is_offered_only_with_Dropbox()
    {
        var page = await NewPair(new DriveHost(), new RecordingDialogService());
        Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
        page.Account = DriveOne;
        Assert.Equal([FolderStateChange.Keep, FolderStateChange.Match], page.EditorChoices.OneSideOptions.Select(o => o.Value).Order());
        Assert.Equal(FolderStateChange.Keep, page.EditorChoices.OneSide.Value);
        page.Account = "files";
        Assert.Equal(FirstSyncOption.OneSide, page.EditorChoices.OneSideOptions);
        Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
    }

    private static async Task<PairsViewModel> SavedPair(DriveHost host, RecordingDialogService dialogs)
    {
        var page = Page(host, dialogs);
        await page.Accounts.LoadAccounts();
        page.SelectPair("p");
        await page.LoadExclusions();
        return page;
    }

    private static DriveHost OnePair() => new(true, TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files"));

    // Chooses a cloud folder of one of the services, as the editor does.
    private static void Choose(PairsViewModel page, string account, string folder)
    {
        page.Account = account;
        if (account == "files") page.Folders.PickRoot("remote", "/" + folder);
        else Assert.True(page.Folders.ChooseDriveFolder(account, folder, "Plans"));
    }

    private static void ChooseMatch(PairsViewModel page)
    {
        var choices = page.EditorChoices;
        choices.Differs = choices.DiffersOptions.Single(o => o.Rule == FirstRunPolicy.DropboxWins);
        choices.OneSide = choices.OneSideOptions.Single(o => o.Value == FolderStateChange.Match);
    }

    /// <summary>What was chosen for the first sync of one folder is never sent for another; the same folder again keeps it.</summary>
    [Theory]
    [InlineData(false, "discarded")]
    [InlineData(true, "discarded")]
    [InlineData(false, "directly")]
    [InlineData(true, "directly")]
    [InlineData(false, "again")]
    [InlineData(true, "again")]
    public async Task First_sync_choices_belong_to_the_folder_they_were_made_for(bool drive, string way)
    {
        var host = OnePair();
        var page = await SavedPair(host, new RecordingDialogService());
        var account = drive ? DriveOne : "files";
        Choose(page, account, "A");
        ChooseMatch(page);
        if (way == "discarded")
        {
            await page.Discard.ExecuteAsync();
            Assert.Equal(("newest", FolderStateChange.Respect), (page.EditorChoices.DiffersValue, page.EditorChoices.OneSide.Value));
        }
        Choose(page, account, way == "again" ? "A" : "B");
        await page.Save.ExecuteAsync();

        Assert.Null(page.ErrorMessage);
        var sent = host.Sent.OfType<AcceptRoots>().Last();
        var kept = drive ? FolderStateChange.Keep : FolderStateChange.Respect;
        Assert.Equal(way == "again" ? ("dropbox", FolderStateChange.Match) : ("newest", kept), (sent.Differs, sent.OneSide));
    }

    /// <summary>Discarding a missing side must not carry its deleting choice into a reset of the saved pair.</summary>
    [Theory, InlineData("local"), InlineData("remote")]
    public async Task Discard_forgets_the_choices_of_an_empty_side(string side)
    {
        var host = OnePair();
        var page = await SavedPair(host, new RecordingDialogService());
        var pair = page.Selected!.Definition;
        var path = side == "local" ? pair.LocalRoot : pair.RemoteRoot;
        await new FolderNode(page, pair, side, path, "Folder", true).Toggle.ExecuteAsync();
        Assert.Empty(side == "local" ? page.Editing!.LocalRoot : page.Editing!.RemoteRoot);
        ChooseMatch(page);
        await page.Discard.ExecuteAsync();
        Assert.Same(pair, page.Editing);
        await page.ResetRoots.ExecuteAsync();
        Assert.Equal(new AcceptRoots("p", "first-sync", "newest", FolderStateChange.Respect), Assert.Single(host.Sent.OfType<AcceptRoots>()));
    }

    /// <summary>Discarding a saved pair's first-sync choices puts the defaults back also when no folder was changed.</summary>
    [Fact]
    public async Task Discard_without_a_changed_folder_puts_the_first_sync_choices_back()
    {
        var host = OnePair();
        var page = await SavedPair(host, new RecordingDialogService());
        ChooseMatch(page);
        Assert.Equal(("dropbox", FolderStateChange.Match), (page.EditorChoices.DiffersValue, page.EditorChoices.OneSide.Value));
        await page.Discard.ExecuteAsync();
        Assert.Equal(("newest", FolderStateChange.Respect), (page.EditorChoices.DiffersValue, page.EditorChoices.OneSide.Value));
        await page.ResetRoots.ExecuteAsync();
        Assert.Equal(new AcceptRoots("p", "first-sync", "newest", FolderStateChange.Respect), Assert.Single(host.Sent.OfType<AcceptRoots>()));
    }

    /// <summary>Another account or PC folder drops the choices of a new pair; the first folder of a side does not.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_new_pair_drops_the_choices_with_the_folder(bool local)
    {
        var page = await NewPair(new DriveHost(), new RecordingDialogService());
        page.Account = DriveOne;
        ChooseMatch(page);
        Choose(page, DriveOne, "A");
        Assert.Equal(FolderStateChange.Match, page.EditorChoices.OneSide.Value);
        if (local) page.Folders.PickRoot("local", @"C:\Other");
        else page.Account = DriveTwo;
        Assert.Equal(FolderStateChange.Keep, page.EditorChoices.OneSide.Value);
    }

    /// <summary>A new first sync of the saved folders does not take the choices made for the folders the pair is being moved to.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Saved_folders_do_not_spend_the_choices_of_an_open_move(bool reset)
    {
        var host = OnePair();
        var dialogs = new RecordingDialogService();
        var page = await SavedPair(host, dialogs);
        Choose(page, DriveOne, "A");
        ChooseMatch(page);
        var move = page.Editing;
        var choices = page.EditorChoices;
        await (reset ? page.ResetRoots : page.KeepRoots).ExecuteAsync();
        var question = Assert.Single(dialogs.Confirmations);
        Assert.Equal(reset, question.Choices != null);
        Assert.NotSame(choices, question.Choices);
        var expected = reset ? new AcceptRoots("p", "first-sync", "newest", FolderStateChange.Respect) : new AcceptRoots("p", "keep");
        Assert.Equal(expected, Assert.Single(host.Sent.OfType<AcceptRoots>()));
        Assert.Same(move, page.Editing);
        Assert.Same(choices, page.EditorChoices);
        await page.Save.ExecuteAsync();
        Assert.Equal(new AcceptRoots("p", "first-sync", "dropbox", FolderStateChange.Match, DriveOne, "/", @"C:\Folder", RemoteRootId: "A"), host.Sent.OfType<AcceptRoots>().Last());
    }

    /// <summary>The host can publish the move before replying, or change the folders while the question is open.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_move_reports_its_answer_when_the_folders_refresh_first(bool accepted)
    {
        var host = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\Folder", "/A", "files")]);
        var dialogs = new RecordingDialogService { DraftAnswer = DraftChoice.Save };
        var page = Page(host, dialogs);
        page.Account = "other";
        await page.Save.ExecuteAsync();
        Assert.True(page.HasError);
        Choose(page, "files", "B");
        host.Changed += () => page.Refresh();
        if (!accepted)
            dialogs.EditChoices = _ => Assert.True(host.Call(Massdex.SyncShark.Desktop.Host.HostMethods.PairAcceptRoots,
                new AcceptRoots("p", "first-sync", Account: "files", Remote: "/C")).IsCompletedSuccessfully);

        Assert.Equal(accepted, await page.ResolveDraft());
        Assert.Equal(accepted ? "/B" : "/C", page.Selected!.Definition.RemoteRoot);
        Assert.Equal(accepted ? null : HostOutcomeText.ForPair("Pair A", new ApiResult(ApiResult.Stale)), page.ErrorMessage);
        Assert.Single(dialogs.Confirmations);
    }

    /// <summary>A newer mapping published before the move reply stays in the window.</summary>
    [Fact]
    public async Task A_late_move_answer_cannot_replace_a_newer_mapping()
    {
        var host = new ReleasedCommandHost([TestHost.Pair("p", "Pair A", @"C:\Folder", "/A", "files")]);
        var page = Page(host, new RecordingDialogService());
        Choose(page, "files", "B");
        ChooseMatch(page);
        var hold = new TaskCompletionSource();
        host.HoldReplies = hold.Task;
        var save = page.Save.ExecuteAsync();
        host.HoldReplies = null;
        Assert.Equal("/B", Assert.Single(host.Pairs).Definition.RemoteRoot);
        await host.Call(Massdex.SyncShark.Desktop.Host.HostMethods.PairAcceptRoots, new AcceptRoots("p", "first-sync", Account: "files", Remote: "/C"));
        page.Refresh();
        Assert.Equal("/C", page.Editing!.RemoteRoot);
        Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
        hold.SetResult();
        await save;
        Assert.Equal("/C", page.Editing.RemoteRoot);
        Assert.Equal("/C", page.Selected!.Definition.RemoteRoot);
    }

    /// <summary>A refusal or a cancelled download leaves the exact choice for the next attempt.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task An_unaccepted_move_keeps_its_choices(bool download)
    {
        var host = OnePair();
        var dialogs = new RecordingDialogService();
        var page = await SavedPair(host, dialogs);
        Choose(page, "files", "B");
        ChooseMatch(page);
        host.Answer = () =>
        {
            dialogs.ConfirmResult = false;
            return download ? new(ApiResult.Choice, Reason: DownloadQuestionTests.One) : new(ApiResult.Invalid);
        };
        await page.Save.ExecuteAsync();
        Assert.Equal(!download, page.HasError);
        if (download) Assert.Equal(DownloadQuestionTests.One, dialogs.Confirmations.Last().Message);
        Assert.Equal("/B", page.Editing!.RemoteRoot);
        Assert.Equal(FolderStateChange.Match, page.EditorChoices.OneSide.Value);
        host.Answer = null;
        dialogs.ConfirmResult = true;
        await page.Save.ExecuteAsync();
        var expected = new AcceptRoots("p", "first-sync", "dropbox", FolderStateChange.Match, "files", "/B", @"C:\Folder");
        Assert.Equal([expected, expected], host.Sent.OfType<AcceptRoots>());
        Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
    }

    /// <summary>Cancel in the larger folder window brings the choices back with the folder.</summary>
    [Fact]
    public async Task Cancel_in_the_larger_window_keeps_the_choices()
    {
        var page = await SavedPair(OnePair(), new RecordingDialogService());
        Choose(page, "files", "A");
        ChooseMatch(page);
        var cancel = page.Folders.UndoFocusedTicks();
        Choose(page, "files", "B");
        Assert.Equal(FolderStateChange.Respect, page.EditorChoices.OneSide.Value);
        cancel();
        Assert.Equal("/A", page.Editing!.RemoteRoot);
        Assert.Equal(FolderStateChange.Match, page.EditorChoices.OneSide.Value);
    }

    /// <summary>The box before Save tells two Google Drive folders and two accounts of one name apart; with Dropbox its words stay.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task The_box_before_Save_tells_places_of_one_name_apart(bool saved)
    {
        async Task<string> Question(string account, string folder)
        {
            var dialogs = new RecordingDialogService { ConfirmResult = false };
            var page = saved ? await SavedPair(OnePair(), dialogs) : await NewPair(new DriveHost(), dialogs);
            Choose(page, account, folder);
            await page.Save.ExecuteAsync();
            Assert.Null(page.ErrorMessage);
            return Assert.Single(dialogs.Confirmations).Message;
        }

        var first = await Question(DriveOne, "A");
        Assert.Contains("Plans (A)", first);
        Assert.Contains(DriveOne, first);
        Assert.Equal(3, new[] { first, await Question(DriveOne, "B"), await Question(DriveTwo, "A") }.Distinct().Count());
        var lines = (await Question("files", "Other")).Split(Environment.NewLine);
        Assert.Equal(saved ? [@"C:\Folder", "/Other"] : ["/Other", "Files"], lines[^2..]);
    }

    /// <summary>A known Drive account is named even when a new pair cannot choose it.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Drive_names_do_not_depend_on_the_offer(bool offered)
    {
        var page = await SavedPair(new DriveHost(offered, TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files")), new RecordingDialogService());
        Assert.Equal("Personal", page.Accounts.PairNames[DriveOne]);
        Assert.Equal(offered, page.AccountOptions.Any(option => option.Key == DriveOne));
        await page.Add.ExecuteAsync(page.Selected!.Definition with { ConnectionId = DriveOne, Provider = PairDef.GoogleDrive, RemoteRootId = "A", RemoteRoot = "/" });
        Assert.Equal(offered ? DriveOne : "files", page.Account);
    }

    /// <summary>Another account takes the ID, the name and the ticks away, and a folder chosen for the account before it counts for nothing.</summary>
    [Fact]
    public async Task Another_account_keeps_nothing_of_the_folder_before()
    {
        var page = await NewPair(new DriveHost(), new RecordingDialogService());
        page.Account = DriveOne;
        Assert.True(page.Folders.ChooseDriveFolder(DriveOne, "A", "Plans"));
        page.Account = DriveTwo;
        Assert.Equal(("", (string?)null), (page.Editing!.RemoteRoot, page.Editing.RemoteRootId));
        Assert.Empty(page.Folders.RemoteTree);
        Assert.Empty(page.Folders.Selection.Picks("remote"));
        Assert.False(page.Folders.ChooseDriveFolder(DriveOne, "A", "Plans"));
        Assert.Null(page.Editing.RemoteRootId);
        page.Account = "files";
        Assert.False(page.Folders.ChooseDriveFolder("files", "A", "Plans"));
        Assert.Equal("/", Assert.Single(page.Folders.RemoteTree).Name);
    }

    /// <summary>Another folder of the same account starts with its own ticks, name and listing, also when the listing of the one before comes late.</summary>
    [Fact]
    public async Task Another_folder_of_the_account_shares_nothing_with_the_one_before()
    {
        var host = new DriveHost();
        var page = await NewPair(host, new RecordingDialogService());
        page.Account = DriveOne;
        page.Folders.ChooseDriveFolder(DriveOne, "A", "Plans");
        var first = page.Folders.RemoteTree.Single();
        await first.Load.ExecuteAsync();
        await first.Nodes.Single(n => n!.Name == "Same")!.Toggle.ExecuteAsync();
        Assert.Null(first.Included);

        var gate = host.Held["A"] = new();
        page.Folders.NewListingSnapshot();
        var late = first.Load.ExecuteAsync();
        page.Folders.ChooseDriveFolder(DriveOne, "B", "Bills");
        var second = page.Folders.RemoteTree.Single();
        Assert.Equal(("Bills", (bool?)true), (second.Name, second.Included));
        var before = first.Nodes;
        gate.SetResult();
        await late;
        Assert.Same(before, first.Nodes);
        Assert.DoesNotContain(host.Reads, read => read.ParentId == "B");
        Assert.False(first.Nodes[0]!.Toggle.CanExecute(null));
        await second.Load.ExecuteAsync();
        Assert.Contains(second.Nodes, n => n!.Name == "Only in B");
        Assert.All(second.Nodes, n => Assert.True(n!.Included));

        page.Folders.ChooseDriveFolder(DriveOne, "B", "Bills 2");
        Assert.Equal("Bills 2", page.Folders.RemoteTree.Single().Name);
    }

    /// <summary>A saved pair moves to a Google Drive folder with its ID; discarding the move brings its own folder back.</summary>
    [Fact]
    public async Task A_saved_pair_moves_to_a_Drive_folder_by_its_ID()
    {
        var host = new DriveHost(true, TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files"));
        var page = Page(host, new RecordingDialogService());
        await page.Accounts.LoadAccounts();
        page.SelectPair("p");
        await page.LoadExclusions();
        page.Account = DriveOne;
        Assert.True(page.Folders.ChooseDriveFolder(DriveOne, "A", "Plans"));
        await page.Discard.ExecuteAsync();
        Assert.Equal(("/Folder", (string?)null, "files"), (page.Editing!.RemoteRoot, page.Editing.RemoteRootId, page.Account));

        page.Account = DriveOne;
        page.Folders.ChooseDriveFolder(DriveOne, "B", "Bills");
        await page.Save.ExecuteAsync();
        Assert.Null(page.ErrorMessage);
        var sent = Assert.Single(host.Sent.OfType<AcceptRoots>());
        Assert.Equal(("/", "B", DriveOne, FolderStateChange.Keep), (sent.Remote, sent.RemoteRootId, sent.Account, sent.OneSide));
        Assert.Equal("B", page.Editing!.RemoteRootId);
    }

    /// <summary>A pair of the host shows no folder name that was never told here.</summary>
    [Fact]
    public async Task A_saved_Drive_pair_lists_as_a_pair_and_has_no_online_only_files()
    {
        var pair = TestHost.Pair("d", "Drive", @"C:\Folder", "/", DriveOne);
        var rules = pair.Definition.Rules with { Exclusions = [new("Cloud", Kept.Remote)] };
        var host = new DriveHost(false, pair with { Definition = pair.Definition with { Provider = PairDef.GoogleDrive, RemoteRootId = "A", Rules = rules } });
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var page = Page(host, dialogs);
        await page.Accounts.LoadAccounts();
        page.SelectPair("d");
        await page.LoadExclusions();
        Assert.Equal(ClientText.Get(ClientKey.FolderDropboxOnly, ClientKey.GoogleDrive), Assert.Single(page.ExcludedPaths).Subtitle);
        Assert.Equal("Personal", page.AccountOptions.Single(o => o.Key == DriveOne).Value);
        Assert.DoesNotContain(page.AccountOptions, o => o.Key == DriveTwo);
        Assert.Equal("Personal", page.Folders.Browser!.Account);
        Assert.Equal(ClientText.Get(ClientKey.GoogleDrive), page.Folders.RemoteTree.Single().Name);
        Assert.DoesNotContain(FolderStateChange.Respect, page.EditorChoices.OneSideOptions.Select(o => o.Value));
        await page.ResetRoots.ExecuteAsync();
        var asked = dialogs.Confirmations.Last();
        Assert.Contains("Google Drive (A)", asked.Message);
        Assert.Contains($"Personal ({DriveOne})", asked.Message);
        Assert.Equal(FolderStateChange.Keep, asked.Choices!.OneSide.Value);
        var file = new FolderNode(page, page.Editing!, "remote", "/note.txt", "note.txt", false);
        Assert.False(file.Free.CanExecute(null));
        Assert.False(file.Keep.CanExecute(null));

        Assert.True(page.Folders.ChooseDriveFolder(DriveOne, "B", "Bills"));
        Assert.Equal("Bills", page.Folders.RemoteTree.Single().Name);
        await page.Discard.ExecuteAsync();
        Assert.Equal("A", page.Editing!.RemoteRootId);
        Assert.Equal(ClientText.Get(ClientKey.GoogleDrive), page.Folders.RemoteTree.Single().Name);
    }

    /// <summary>A copy of a Drive pair opens with its account and folder and asks for no name; a new pair starts with a file account.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Only_a_copy_can_start_with_a_Drive_account(bool copy)
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/", DriveOne);
        pair = pair with { Definition = pair.Definition with { Provider = PairDef.GoogleDrive, RemoteRootId = "A" } };
        var host = new DriveHost(true, pair);
        var page = Page(host, new RecordingDialogService());
        await page.Add.ExecuteAsync(copy ? pair.Definition : null);
        Assert.Equal("A", Assert.Single(host.Sent.OfType<FolderChildren>()).ParentId); // The saved pair asked when the page opened it.
        Assert.Equal(copy ? (DriveOne, "A") : ("files", null), (page.Account, page.Editing!.RemoteRootId));
    }

    /// <summary>A copy keeps the folder's ID only together with its account.</summary>
    [Fact]
    public void A_copied_pair_keeps_the_ID_only_with_its_account()
    {
        var source = TestHost.Pair("d", "Drive", @"C:\Folder", "/", DriveOne).Definition with { Provider = PairDef.GoogleDrive, RemoteRootId = "A" };
        var same = PairDraft.New(source, new Dictionary<string,string> { [DriveOne] = "One" }, []).Definition;
        Assert.Equal((DriveOne, "/", "A"), (same.ConnectionId, same.RemoteRoot, same.RemoteRootId));
        Assert.Equal(PairDef.GoogleDrive, same.Provider);
        var other = PairDraft.New(source, new Dictionary<string,string> { ["files"] = "Files" }, []).Definition;
        Assert.Equal(("files", "", (string?)null), (other.ConnectionId, other.RemoteRoot, other.RemoteRootId));
    }
    /// <summary>The same choices and previews name the pair's service without changing wire values.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void Pair_words_follow_the_service(bool drive)
    {
        var pair = PairsPageTests.ServicePair(drive).Definition;
        var choices = new SyncChoices { Service = ClientText.Service(pair) };
        string Effect(FirstRunPolicy winner, string policy)
        {
            choices.Differs = choices.DiffersOptions.Single(o => o.Rule == winner);
            choices.OneSide = choices.OneSideOptions.Single(o => o.Value == policy);
            return choices.OneSideEffect;
        }
        FolderChangeRow Preview(string state, string outcome)
        {
            var row = new FolderChangeRow("A", FolderChangeRow.Synced, FolderChangeRow.State(state), choices);
            row.ApplyPreview(new("A", state, state, false, state, outcome, null, null, FolderStateOutcome.NotKnown, [state], []));
            return row;
        }
        var remote = Preview(FolderStateChange.DropboxOnly, FolderStateOutcome.RemovePc);
        var copy = Preview(FolderStateChange.Synced, FolderStateOutcome.CopyToPc);
        const string keep = "Files only in Google Drive copy to this PC. Files only on this PC stay here and are not sent to Google Drive.";
        const string both = "Files found on only one side are copied to the other, even if they were deleted there.";
        const string tie = "The newer version wins. If the times don't tell us which is newer, Google Drive wins.";
        const string newest = "The newer version wins. If the times don't tell us which is newer, Dropbox wins.";
        var words = new (string Key, string? Shown, string Drive, string Dropbox)[] {
            ("FirstSyncDropbox", choices.DiffersOptions.Single(o => o.Rule == FirstRunPolicy.DropboxWins).Text, "Google Drive wins", "Dropbox wins"),
            ("KeepEverythingEffect", Effect(FirstRunPolicy.LocalWins, FolderStateChange.Keep), keep, both),
            ("FirstSyncNewestEffect", Effect(FirstRunPolicy.NewestWins, FolderStateChange.Keep), tie + " " + keep, newest + " " + both),
            ("MatchNeedsWinner", Effect(FirstRunPolicy.NewestWins, FolderStateChange.Match), "First choose which side wins.",
                "To use \"Match exactly\", choose \"This PC wins\" or \"Dropbox wins\". Otherwise, choose a different option for files on one side."),
            ("MatchDropboxEffect", Effect(FirstRunPolicy.DropboxWins, FolderStateChange.Match), "Files only in Google Drive copy to this PC. Files only on this PC go to Sync Shark’s bin.", "Files only in Dropbox copy to this PC. Files only on this PC go to Sync Shark’s bin."),
            ("MatchDeviceEffect", Effect(FirstRunPolicy.LocalWins, FolderStateChange.Match), "Nothing is sent to Google Drive or removed from it. Files only on this PC stay here. Files only in Google Drive stay there.", "Files only on this PC copy to Dropbox. Files only in Dropbox are removed from Dropbox."),
            ("InvalidPairFields", PairDraft.Invalid(pair, "", _ => true, "PC"), "Enter a pair name and choose an existing folder on this PC, a Google Drive folder and an account.", "Enter a pair name and choose an existing folder on this PC, a Dropbox folder and an account."),
            ("FolderDropboxOnly", remote.Selection?.Text, "Only in Google Drive", "Only in Dropbox"),
            ("Current", remote.CurrentText, "Current state: Only in Google Drive", "Current state: Only in Dropbox"),
            ("FolderRecycleDevice", remote.Explanation, "The copy of A on this PC goes to Sync Shark's bin. The folder stays in Google Drive.", "The copy of A on this PC goes to Sync Shark's bin. The folder stays in Dropbox."),
            ("FolderCopyDropbox", copy.Explanation, "Copy from Google Drive to this PC.", "Copy from Dropbox to this PC."),
            ("Nested", copy.Nested, keep + Environment.NewLine + tie, both + Environment.NewLine + newest),
            ("FolderCopyDevice", Preview(FolderStateChange.Synced, FolderStateOutcome.CopyToDropbox).Explanation, "Files on this PC are not sent to Google Drive.", "Copy from this PC to Dropbox."),
            ("FolderRemoveDropbox", Preview(FolderStateChange.PcOnly, FolderStateOutcome.RemoveDropbox).Explanation, "Nothing is removed from Google Drive.", "Sync Shark removes the copy of A from Dropbox. The folder stays on this PC. For removed copies, check Deleted files on dropbox.com.") };
        Assert.All(words, row => Assert.True(row.Shown == (drive ? row.Drive : row.Dropbox), row.Key + ": " + row.Shown));
    }

    /// <summary>Default lookups, including the phone's, resolve the service before any device or path values are inserted.</summary>
    [Fact]
    public void Default_service_words_stay_as_before()
    {
        foreach (var (key, expected) in new[] {
            (ClientKey.FirstSyncDropbox, "Dropbox wins"),
            (ClientKey.FirstSyncNewestEffect, "The newer version wins. If the times don't tell us which is newer, Dropbox wins."),
            (ClientKey.MatchDropboxEffect, "Files only in Dropbox copy to this {0}. Files only on this {0} go to Sync Shark’s bin."),
            (ClientKey.FolderDropboxOnly, "Only in Dropbox"),
            (ClientKey.FolderRecycleDevice, "The copy of {1} on this {0} goes to Sync Shark's bin. The folder stays in Dropbox."),
            (ClientKey.FolderCopyDropbox, "Copy from Dropbox to this {0}."),
            (ClientKey.UseDropboxVersion, "Use Dropbox's Version"),
            (ClientKey.ThisVersionUsed, "Restored this {0}'s version. The Dropbox version is in the {1}, unless it was online-only."),
            (ClientKey.InvalidPairFields, "Enter a pair name and choose an existing folder on this {0}, a Dropbox folder and an account."),
        })
        {
            Assert.Equal(expected, ClientText.Get(key));
            Assert.Equal(expected, ClientText.Get(key.ToString()));
        }
        Assert.Equal("Restored this phone's version. The Dropbox version is in the bin, unless it was online-only.", ClientText.Format(ClientKey.ThisVersionUsed, "phone", "bin"));
    }

    /// <summary>Removing an ignore rule explains the consequences for the pair being saved.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Removing_a_rule_names_what_will_sync(bool drive)
    {
        var def = PairsPageTests.ServicePair(drive).Definition;
        var pair = PairsPageTests.ServicePair(drive) with { Definition = def with { Id = "p", Rules = def.Rules with { Ignores = IgnoreRule.Parse("FileName:item") } } };
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var page = await SavedPair(new DriveHost(true, pair), dialogs);
        page.Draft = [];
        await page.Save.ExecuteAsync();
        Assert.EndsWith(drive ? "Files no longer ignored are read from Google Drive again. Changes on this PC are not sent to Google Drive. A file that was deleted in Google Drive meanwhile goes from this PC to Sync Shark's bin, unless you edited it."
            : "Files no longer ignored will sync again in this pair. Edits made meanwhile will sync too, and deletions will remove unchanged copies on the other side.", Assert.Single(dialogs.Confirmations).Message);
    }

    private const string TrialWarning = "For now, changes on this PC are not sent to Google Drive. When a file is deleted in Google Drive, its copy on this PC goes to Sync Shark's bin, unless you edited it.";

    /// <summary>A new pair's or a saved pair's move question adds the trial warning once after its folders for Google Drive only; Cancel sends nothing.</summary>
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    public async Task Pair_questions_show_the_trial_warning_once_for_Google_Drive_only(bool move, bool drive, bool cancel)
    {
        var host = move ? OnePair() : new DriveHost();
        var dialogs = new RecordingDialogService { ConfirmResult = !cancel };
        var page = move ? await SavedPair(host, dialogs) : await NewPair(host, dialogs);
        Choose(page, drive ? DriveOne : "files", move ? "B" : "A");
        await page.Save.ExecuteAsync();
        var lines = Assert.Single(dialogs.Confirmations).Message.Split(Environment.NewLine);
        Assert.Equal(drive ? 1 : 0, lines.Count(line => line == TrialWarning));
        if (drive) Assert.Equal(TrialWarning, lines[^1]);
        Assert.Equal(cancel ? 0 : 1, move ? host.Sent.OfType<AcceptRoots>().Count() : host.Sent.OfType<AddPair>().Count());
    }

    /// <summary>A Drive pair that keeps its roots is asked as before, without the trial warning.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_Drive_pair_keeping_its_roots_is_asked_without_the_trial_warning(bool reset)
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files");
        var saved = pair with { Definition = pair.Definition with { Provider = PairDef.GoogleDrive, ConnectionId = DriveOne, RemoteRoot = "/", RemoteRootId = "A" } };
        var host = new DriveHost(true, saved);
        var dialogs = new RecordingDialogService { ConfirmResult = false };
        var page = await SavedPair(host, dialogs);
        await (reset ? page.ResetRoots : page.KeepRoots).ExecuteAsync();
        var asked = Assert.Single(dialogs.Confirmations);
        Assert.DoesNotContain(TrialWarning, asked.Message);
    }

    /// <summary>The box for a new Drive pair shows the trial warning whole on its own line.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public async Task The_box_for_a_new_Drive_pair_shows_the_trial_warning_whole(string theme)
    {
        var host = new DriveHost(true, TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "files"));
        var (page, dialogs) = await NewDrivePairBeforeFolder(host);
        var root = await ChoosePlanFolder(page);
        await root.Load.ExecuteAsync();
        var asked = await TickSameAndSave(page, dialogs, accept: false);
        wpf.Run(theme, app => {
            var window = new FolderSaveWindow { DataContext = asked };
            var content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
            window.Content = null;
            content.DataContext = asked;
            if (content is Control control) {
                control.Background = (Brush)app.FindResource("Canvas");
                control.Foreground = (Brush)app.FindResource("Ink");
            }
            content.Width = 540;
            content.Measure(new Size(540, double.PositiveInfinity));
            var height = Math.Ceiling(content.DesiredSize.Height);
            content.Arrange(new Rect(0, 0, 540, height));
            content.UpdateLayout();
            FolderChangesRenderTests.PictureFile(content, "NewDrivePairBox", theme);
            window.Close();
            var visible = XamlSmokeTests.FindVisualChildren<TextBlock>(content).Where(text => text.Visibility == Visibility.Visible).ToArray();
            var endpoints = Assert.Single(visible, text => text.Text == asked.Endpoints);
            Assert.True(endpoints.ActualHeight + 0.5 >= endpoints.DesiredSize.Height);
            var bottom = endpoints.TranslatePoint(new Point(0, endpoints.ActualHeight), content).Y;
            Assert.InRange(bottom, 0, content.ActualHeight + 0.5);
        });
        var lines = asked.Endpoints!.Split(Environment.NewLine);
        Assert.Equal(TrialWarning, lines[^1]);
        Assert.Equal(1, lines.Count(line => line == TrialWarning));
    }
}
