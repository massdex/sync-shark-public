using System.IO;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The Files actions that change Dropbox or this PC: what each one sends, what it asks first and what it says when it cannot run.</summary>
public sealed class FilesActionTests
{
    private readonly FilesReadTests.Source source = new();
    private readonly Answers dialogs = new();
    private readonly List<IFileSelection> sent = [];
    private readonly FilesViewModel files;

    /// <summary>Opens one account folder whose host accepts every action.</summary>
    public FilesActionTests()
    {
        var external = new RecordingExternalActions();
        files = new(source, new ConnectionsViewModel(source, external), external, () => { }, () => { }, dialogs);
        files.Scope("account");
        Answer(ApiResult.Ok);
        source.Reply = input => new(ApiResult.Ok, input switch
        {
            ItemStat stat => new ItemMetadata(stat.Path!, "id:" + stat.Path, null, true, null, null, null),
            ItemRevisions => new RevisionList(false, [new("rev1", 0, 12)], true),
            _ => throw new InvalidOperationException(input.GetType().Name),
        });
    }

    private void Answer(string status) => Answer(_ => status);

    private void Answer(Func<string, string> status) => source.Action = async (request, output) =>
    {
        sent.Add(request);
        for (var i = 0; i < request.Count; i++)
            await output(JsonSerializer.SerializeToElement(new ItemOutcome(request.PathAt(i), status(request.PathAt(i))), ApiWire.Json));
        return new(Enumerable.Range(0, request.Count).All(i => status(request.PathAt(i)) == ApiResult.Ok) ? ApiResult.Ok : ApiResult.Partial);
    };

    private static FilesRow Row(string name, bool folder = false, string parent = "", bool deleted = false, bool preview = false) =>
        new(new(name, folder, Id: "id:" + name, Rev: folder ? null : "rev:" + name, Deleted: deleted ? true : null, Preview: preview), parent);

    private Task Run(ClientKey label) => files.RowActions.Single(a => a.Label == ClientText.Get(label)).Command.ExecuteAsync();

    /// <summary>Deleted items have unknown former kind; the same rows offer both history actions.</summary>
    [Fact]
    public async Task Activity_by_name_follows_version_history_and_logs_only_the_press()
    {
        string? search = null;
        files.SearchActivity = name => search = name;
        var file = Row("Sample.txt", parent: "Parent");
        async Task CheckSelection(bool offered, params FilesRow[] rows)
        {
            files.Selection(rows);
            var labels = files.RowActions.Select(a => a.Label).ToList();
            var versions = labels.IndexOf(ClientText.Get(ClientKey.FilesVersions));
            Assert.Equal(offered, versions >= 0);
            Assert.Equal(offered ? versions + 1 : -1, labels.IndexOf("Search Activity by Name"));
            if (!offered) return;
            await FailureLog.Presses(() => Run(ClientKey.FilesSearchActivity), nameof(ClientKey.FilesSearchActivity));
            Assert.Equal(rows.Single().Name, search);
        }
        await CheckSelection(true, file);
        await CheckSelection(true, Row("Gone", deleted: true));
        await CheckSelection(false, Row("Folder", folder: true));
        await CheckSelection(false, file, Row("Other.txt"));
        files.Scope("");
        await CheckSelection(false, Row("Account"));
    }

    /// <summary>A folder read, a preview, an action and an account read that fail in .NET show our words and leave the cause in the log.</summary>
    [Fact]
    public async Task A_failure_shows_our_words_and_logs_the_cause()
    {
        static async Task Fails(string operation, Func<Task> action) =>
            Assert.Equal((operation, nameof(FormatException) + ": " + FailureLog.Raw), Assert.Single(await FailureLog.Of(action)));

        source.Listing = Enumerable.Range(0, 1).Select(_ => { FailureLog.Fail(); return Array.Empty<FolderChild>(); });
        await Fails(nameof(FilesViewModel), () => { files.SetVisible(true); return Task.CompletedTask; });
        Assert.Equal(ClientText.Format(ClientKey.FilesFailure, FailureLog.Shown), files.ErrorMessage);
        files.SetVisible(false);

        files.Selection([Row("A.pdf", preview: true)]);
        source.Preview = (_, _) => { FailureLog.Fail(); return null!; };
        await Fails(nameof(FileMedia), () => Run(ClientKey.FilesPreview));
        Assert.Equal(FailureLog.Shown, files.Media.ErrorMessage);
        source.Preview = (_, _) => Task.FromResult(new ApiResult(ApiResult.Ok, new PreviewResult("unknown")));
        Assert.Equal((nameof(FileMedia), nameof(InvalidDataException) + ": " + FailureLog.Shown), Assert.Single(await FailureLog.Of(() => Run(ClientKey.FilesPreview))));
        Assert.Equal(FailureLog.Shown, files.Media.ErrorMessage);

        source.Action = (_, _) => { FailureLog.Fail(); return null!; };
        await Fails(HostMethods.For<ItemLink>(), () => Run(ClientKey.FilesLink));
        Assert.Equal(ClientText.Format(ClientKey.FilesProblem, "A.pdf", FailureLog.Shown), Assert.Single(files.Actions).Problems);

        var accounts = new ConnectionsViewModel(new BrokenHost(), new RecordingExternalActions());
        await Fails(nameof(ConnectionsViewModel), () => accounts.LoadAccounts());
        Assert.Equal(FailureLog.Shown, accounts.ReadFailure);
    }

    private sealed class BrokenHost() : ForwardingHost(TestHost.CreateHost().Commands)
    {
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            FailureLog.Fail();
            return null!;
        }
    }

    /// <summary>A retried delete or restore asks again, for the failed items only and with the account they are in, not the one shown now; No sends nothing and keeps the retry.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Retry_asks_again_for_exactly_the_failed_items(bool restore)
    {
        Answer(path => path == "Done" ? ApiResult.Ok : ApiResult.Failed);
        files.Selection([Row("A", folder: true, deleted: restore), Row("Done", deleted: restore), Row("B", deleted: restore)]);
        await (restore ? Run(ClientKey.FilesRestore) : files.DeleteFiles.ExecuteAsync());
        var job = Assert.Single(files.Actions);
        files.Scope("other");
        var title = ClientText.Get(restore ? ClientKey.FilesRestore : ClientKey.FilesDelete);
        ConfirmRequest Question(int items) => new(title, ClientText.Format(restore ? ClientKey.FilesRestoreQuestion : ClientKey.FilesDeleteQuestion, items, "account"),
            title, ClientText.Get(ClientKey.Cancel), true);
        dialogs.Agree = false;
        await job.Retry.ExecuteAsync();
        Assert.Equal([Question(3), Question(2)], dialogs.Asked);
        Assert.Single(sent);
        dialogs.Agree = true;
        await job.Retry.ExecuteAsync();
        Assert.Equal([Question(3), Question(2), Question(2)], dialogs.Asked);
        Assert.Equal(3, sent.Count);
        if (restore) Assert.Equal([("account", new VersionItem("A")), ("account", new VersionItem("B"))], sent.Skip(1).Cast<ItemRestore>().Select(r => (r.Account, Assert.Single(r.Items))));
        else Assert.Equal([("account", new LiveItem("A", "id:A")), ("account", new LiveItem("B", "id:B", "rev:B"))], sent.Skip(1).Cast<ItemDelete>().Select(r => (r.Account, Assert.Single(r.Items))));
    }

    /// <summary>A retried move changes nothing the user did not already choose, so it asks nothing.</summary>
    [Fact]
    public async Task Retry_of_a_move_asks_nothing()
    {
        Answer(ApiResult.Failed);
        files.Selection([Row("A", parent: "From")]);
        await Run(ClientKey.FilesMove);
        files.Visit(new("account", "To"));
        await files.PasteHere.ExecuteAsync();
        await Assert.Single(files.Actions).Retry.ExecuteAsync();
        Assert.Empty(dialogs.Asked);
        Assert.Equal(2, sent.Count);
    }

    /// <summary>Move and copy bind the item and the opened folder by ID.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Move_and_copy_send_the_items_and_the_opened_folder(bool copy)
    {
        files.Selection([Row("A", parent: "From")]);
        await Run(copy ? ClientKey.Copy : ClientKey.FilesMove);
        files.Visit(new("account", "To"));
        await files.PasteHere.ExecuteAsync();
        var move = Assert.IsType<ItemMove>(Assert.Single(sent));
        Assert.Equal(copy, move.Copy);
        Assert.Equal(new MoveEntry(new("From/A", "id:A", "rev:A"), new("To", "id:To"), "A"), Assert.Single(move.Moves));
        Assert.Null(files.PendingCaption);
    }

    /// <summary>Items already in the folder stay there, and that sentence outlives the move of the others.</summary>
    [Fact]
    public async Task A_partly_needless_move_says_how_many_items_were_already_there()
    {
        files.SetVisible(true);
        files.Selection([Row("Here", parent: "To"), Row("A", parent: "From")]);
        await Run(ClientKey.FilesMove);
        files.Visit(new("account", "To"));
        await files.PasteHere.ExecuteAsync();
        Assert.Equal("From/A", Assert.Single(Assert.IsType<ItemMove>(Assert.Single(sent)).Moves).From.Path);
        Assert.Equal(ClientText.Format(ClientKey.FilesNoMove, 1), files.ErrorMessage);
        files.SetVisible(false);
    }

    /// <summary>A folder cannot go into itself: the page says so and keeps the choice for another folder.</summary>
    [Theory, InlineData("Folder"), InlineData("Folder/Child")]
    public async Task A_move_into_itself_is_refused_with_a_message(string target)
    {
        files.Selection([Row("Folder", folder: true)]);
        await Run(ClientKey.FilesMove);
        files.Visit(new("account", target));
        await files.PasteHere.ExecuteAsync();
        Assert.Empty(sent);
        Assert.True(files.HasError);
        Assert.NotNull(files.PendingCaption);
    }

    /// <summary>A usable new name is sent; a refused one says why; Cancel and the same name do nothing.</summary>
    [Theory]
    [InlineData("New.txt", true, false)]
    [InlineData("a/b", false, true)]
    [InlineData("..", false, true)]
    [InlineData("Old.txt", false, false)]
    [InlineData("", false, false)]
    public async Task Rename_sends_a_usable_name_and_explains_a_refused_one(string typed, bool sends, bool explains)
    {
        dialogs.Name = typed;
        files.Selection([Row("Old.txt", parent: "Parent")]);
        await files.RenameFile.ExecuteAsync();
        Assert.Equal(explains, files.HasError);
        if (typed.Contains('/')) Assert.Equal(ClientText.Get(ClientKey.RenameSlash), files.ErrorMessage);
        if (!sends) { Assert.Empty(sent); return; }
        var entry = Assert.Single(Assert.IsType<ItemMove>(Assert.Single(sent)).Moves);
        Assert.Equal(new MoveEntry(new("Parent/Old.txt", "id:Old.txt", "rev:Old.txt"), new("Parent", "id:Parent"), typed), entry);
    }

    /// <summary>Picked, picked-folder and dropped uploads go into the folder they were aimed at.</summary>
    [Fact]
    public async Task Uploads_name_each_source_under_the_opened_folder()
    {
        files.Visit(new("account", "Parent"));
        dialogs.Files = [@"C:\Pictures\a.jpg", @"C:\Pictures\b.jpg"];
        dialogs.Folder = @"C:\Pictures\Trip";
        await files.UploadPicker.ExecuteAsync();
        await files.UploadFolder.ExecuteAsync();
        await files.UploadPaths([@"C:\Drop\c.txt"], new("account", "Parent/Child"));
        Assert.Equal(["Parent/a.jpg", "Parent/b.jpg", "Parent/Trip", "Parent/Child/c.txt"],
            sent.Cast<ItemUpload>().SelectMany(u => u.Items).Select(i => i.To));
    }

    /// <summary>The totals of an action begin with the word on its button.</summary>
    [Fact]
    public async Task Totals_name_the_action_as_its_button_does()
    {
        dialogs.Files = [@"C:\a.jpg"]; dialogs.Folder = @"C:\Trip"; dialogs.Name = "New.txt";
        await files.UploadPicker.ExecuteAsync();
        await files.UploadFolder.ExecuteAsync();
        ClientKey[] menu = [ClientKey.FilesLink, ClientKey.FilesDownload, ClientKey.Rename, ClientKey.FilesDelete, ClientKey.FilesRestore];
        foreach (var label in menu)
        {
            files.Selection([Row("A", parent: "From", deleted: label == ClientKey.FilesRestore)]);
            await Run(label);
        }
        foreach (var label in new[] { ClientKey.FilesMove, ClientKey.Copy })
        {
            files.Visit(new("account", "From"));
            files.Selection([Row("A", parent: "From")]);
            await Run(label);
            files.Visit(new("account", "To"));
            await files.PasteHere.ExecuteAsync();
        }
        Assert.Equal(new[] { ClientKey.FilesUpload, ClientKey.FilesUploadFolder }.Concat(menu).Append(ClientKey.FilesMove).Append(ClientKey.Copy)
            .Select(label => ClientText.Format(ClientKey.FilesActionTotals, ClientText.Get(label), 1, 0, 0, 0)), files.Actions.Select(a => a.Title));
    }

    /// <summary>A download names its target folder; without one nothing is sent.</summary>
    [Fact]
    public async Task Download_needs_a_target_folder()
    {
        files.Selection([Row("A", parent: "Parent")]);
        await Run(ClientKey.FilesDownload);
        Assert.Empty(sent);
        dialogs.Folder = @"C:\Target";
        await Run(ClientKey.FilesDownload);
        var download = Assert.IsType<ItemDownload>(Assert.Single(sent));
        Assert.Equal((@"C:\Target", new VersionItem("Parent/A")), (download.Target, Assert.Single(download.Items)));
    }

    /// <summary>A listed version is downloaded or restored by its own revision, and a restore asks first.</summary>
    [Fact]
    public async Task Versions_download_and_restore_their_own_revision()
    {
        files.Selection([Row("A", parent: "Parent")]);
        await Run(ClientKey.FilesVersions);
        var version = Assert.Single(files.Versions.Rows);
        Assert.True(files.Versions.More);
        dialogs.Folder = @"C:\Target";
        await version.Download.ExecuteAsync();
        dialogs.Agree = false;
        await version.Restore.ExecuteAsync();
        Assert.Single(sent);
        dialogs.Agree = true;
        await version.Restore.ExecuteAsync();
        Assert.Equal("rev1", ((ItemDownload)sent[0]).Items[0].Rev);
        Assert.Equal("rev1", ((ItemRestore)sent[1]).Items[0].Rev);
        files.Selection([]);
        Assert.Empty(files.Versions.Rows);
    }

    /// <summary>Delete is offered only when each chosen file has the version that was shown; a folder has none.</summary>
    [Fact]
    public async Task Delete_is_offered_only_for_files_with_their_version()
    {
        var bare = new FilesRow(new("Bare", false, Id: "id:Bare"), "");
        void Offers(bool delete, params FilesRow[] rows)
        {
            files.Selection(rows);
            Assert.Equal(delete, files.DeleteFiles.CanExecute(null));
            Assert.Equal(delete, files.RowActions.Any(a => a.Label == ClientText.Get(ClientKey.FilesDelete)));
            Assert.Contains(files.RowActions, a => a.Label == ClientText.Get(ClientKey.FilesMove));
        }
        Offers(true, Row("A"), Row("Folder", folder: true));
        Offers(false, bare);
        Offers(false, Row("A"), bare);
        await files.DeleteFiles.ExecuteAsync();
        Assert.Empty(sent);
    }

    /// <summary>An action beside an open change feed lists nothing again, so rows, selection and scroll position stay.</summary>
    [Theory, InlineData(ClientKey.FilesLink), InlineData(ClientKey.FilesDelete)]
    public async Task An_action_leaves_the_listing_to_the_open_change_feed(ClientKey action)
    {
        source.Children = [new("A", false, Id: "id:A", Rev: "1"), new("B", false, Id: "id:B", Rev: "2")];
        files.SetVisible(true);
        var rows = files.Rows;
        files.Selection([rows[0]]);
        await Run(action);
        Assert.Single(sent);
        Assert.Same(rows, files.Rows);
        Assert.Single(files.Selected);
        Assert.Single(source.Reads, r => r.Input is FolderChildren);
        files.SetVisible(false);
    }

    /// <summary>Search results have no change feed, so a change searches again and a copied link does not.</summary>
    [Fact]
    public async Task An_action_on_search_results_searches_again_only_after_a_change()
    {
        files.SetVisible(true);
        files.Search = "a";
        await files.SubmitSearch.ExecuteAsync();
        files.Selection([Row("A")]);
        await Run(ClientKey.FilesLink);
        Assert.Single(source.Reads, r => r.Input is ItemSearch);
        await files.DeleteFiles.ExecuteAsync();
        Assert.Equal(2, source.Reads.Count(r => r.Input is ItemSearch));
        files.SetVisible(false);
    }

    /// <summary>Neither a search that is still loading nor a finished one that is hidden keeps an item that an action took away.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_search_does_not_keep_an_item_that_is_gone(bool hidden)
    {
        var rest = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        FolderChild[] found = [new("A", false, Id: "id:A")];
        source.Search = async output =>
        {
            await output(FilesReadTests.Source.Frame(found));
            return hidden || found.Length == 0 ? new(ApiResult.Ok, new FolderCursor(null)) : await rest.Task;
        };
        files.SetVisible(true);
        files.Search = "a";
        await files.SubmitSearch.ExecuteAsync();
        files.Selection([Assert.Single(files.Rows)]);
        if (hidden) files.SetVisible(false);
        found = [];
        files.Selection([Row("A")]);
        await files.DeleteFiles.ExecuteAsync();
        Assert.Single(sent);
        files.SetVisible(true);
        Assert.Empty(files.Rows);
        files.SetVisible(false);
    }

    /// <summary>A hidden folder goes on from its place in the changes, so an action that ends meanwhile lists nothing again.</summary>
    [Fact]
    public async Task An_action_that_ends_while_its_folder_is_hidden_lists_nothing_again()
    {
        source.Children = [new("A", false, Id: "id:A")];
        files.SetVisible(true);
        files.SetVisible(false);
        files.Selection([Row("A")]);
        await files.DeleteFiles.ExecuteAsync();
        files.SetVisible(true);
        Assert.Single(source.Reads, r => r.Input is FolderChildren);
        files.SetVisible(false);
    }

    /// <summary>The host's row decides whether a file has a preview, whatever its name says.</summary>
    [Theory, InlineData("A.pdf", false), InlineData("A.unknown", true)]
    public void Preview_is_offered_for_a_row_the_host_marked(string name, bool marked)
    {
        files.Selection([Row(name, preview: marked)]);
        Assert.Equal(marked, files.Preview.CanExecute(null));
    }

    /// <summary>A previewed PDF is held in a temporary file, not in memory, and the file goes when the preview closes.</summary>
    [Fact]
    public async Task A_pdf_preview_uses_a_temporary_file_that_closing_removes()
    {
        source.Preview = async (_, output) =>
        {
            foreach (var chunk in new byte[][] { [1, 2], [3] }) await output(JsonSerializer.SerializeToElement(new PreviewChunk(chunk), ApiWire.Json));
            return new(ApiResult.Ok, new PreviewResult("pdf"));
        };
        files.Selection([Row("A.pdf", preview: true)]);
        await files.Preview.ExecuteAsync();
        var file = Assert.IsType<FileStream>(files.Media.Pdf);
        Assert.Equal(3, file.Length);
        Assert.True(File.Exists(file.Name));
        files.Selection([]);
        Assert.Null(files.Media.Pdf);
        Assert.False(File.Exists(file.Name));
    }

    private sealed class Answers : IDialogService
    {
        internal bool Agree { get; set; } = true;
        internal string? Name { get; set; }
        internal string? Folder { get; set; }
        internal string[] Files { get; set; } = [];
        internal List<ConfirmRequest> Asked { get; } = [];
        public bool Confirm(ConfirmRequest request) { Asked.Add(request); return Agree; }
        public string? FileName(string current) => Name;
        public string? PickFolder(string? initialPath, string? title = null) => Folder;
        public string[] PickFiles() => Files;
        public string? PickFile(string? initialPath) => throw new NotSupportedException();
        public bool ConfirmFolders(FolderSave form) => throw new NotSupportedException();
        public bool ConfirmRename(RenameForm form) => throw new NotSupportedException();
        public DraftChoice ResolveDraft() => throw new NotSupportedException();
        public bool? Choose(ConfirmRequest request) => throw new NotSupportedException();
    }
}
