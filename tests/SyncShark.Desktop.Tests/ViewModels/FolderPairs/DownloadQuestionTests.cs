using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using TextKey = SyncShark.Core.Contracts.TextKey;
using static Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs.PairsViewModelTests;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;

/// <summary>What the window asks when a change to a pair first needs online-only files on this PC.</summary>
public sealed class DownloadQuestionTests
{
    internal static readonly string One = ClientText.DownloadQuestion([("Pair A", 1, 5)]);
    internal static readonly string Several = ClientText.DownloadQuestion([("Pair A", 1204, 3_400_000_000), ("Pair B", 2, 7_000)]);

    // Answers a change that was sent without the user's agreement with the question, as the host does.
    private sealed class AskingHost(ReleasedCommandHost inner, Action asked) : ForwardingHost(inner), IStructuredHost
    {
        // The pairs as they are at this moment, when they change during a test.
        internal Func<IReadOnlyCollection<PairInfo>>? Now { get; init; }
        IReadOnlyCollection<PairInfo> IStructuredHost.Pairs => Now?.Invoke() ?? base.Pairs;
        internal List<bool> Agreed { get; } = [];
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if ((input switch { AddPair { Preview: false } add => add.Download, AcceptRoots { Preview: false } roots => roots.Download, _ => (bool?)null }) is not { } download)
                return Host.Call(method, input, ct);
            Agreed.Add(download);
            if (download) return Host.Call(method, input, ct);
            asked();
            return Task.FromResult(new ApiResult(ApiResult.Choice, Reason: One));
        }
    }

    private static void Asked(RecordingDialogService dialogs, AskingHost host, bool yes)
    {
        Assert.Equal(2, dialogs.Confirmations.Count);
        Assert.Equal(new ConfirmRequest("Download Online-Only Files?", One, "Download", "Cancel", false), dialogs.Confirmations[^1]);
        Assert.Equal(yes ? new[] { false, true } : new[] { false }, host.Agreed);
    }

    /// <summary>Each pair has its number of files and their size; one file is one file.</summary>
    [Fact]
    public void The_question_names_each_pair_its_files_and_their_size()
    {
        const string first = "This change needs online-only files to be downloaded first:", last = "Downloaded files stay on this PC and are no longer online-only.";
        Assert.Equal([first, "Pair A: 1 file, 5 B", last], One.Split(Environment.NewLine));
        Assert.Equal([first, $"Pair A: {1204:N0} files, {3.4:0.#} GB", "Pair B: 2 files, 7 KB", last], Several.Split(Environment.NewLine));
    }

    /// <summary>A new first sync goes on after Download. Cancel sends nothing more, shows no failure and keeps the chosen first-sync choices.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_new_first_sync_asks_before_it_downloads(bool yes)
    {
        var dialogs = new RecordingDialogService();
        var host = new AskingHost(new([TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account")]), () => dialogs.ConfirmResult = yes);
        var page = Page(host, dialogs); page.SelectPair("p"); var choices = page.EditorChoices;
        await page.ResetRoots.ExecuteAsync(page.Selected);
        Asked(dialogs, host, yes); Assert.False(page.HasError); Assert.Equal(!yes, ReferenceEquals(choices, page.EditorChoices));
    }

    /// <summary>Download does nothing once the stopped pair has recovered while that question was open, on the pair's page and on its notice; the log says so. While the pair is still stopped, and for Keep, it counts.</summary>
    [Theory, InlineData(true, true, true), InlineData(false, true, true), InlineData(true, true, false), InlineData(false, true, false), InlineData(true, false, true), InlineData(false, false, true)]
    public async Task Download_does_nothing_once_the_pair_has_recovered(bool onPairs, bool reset, bool recovers)
    {
        var recovered = TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account");
        var stopped = recovered with { Definition = recovered.Definition with { LastError = nameof(TextKey.FailRootChanged) } };
        var dialogs = new RecordingDialogService(); var inner = new ReleasedCommandHost([stopped]);
        inner.Items("p").Add((new(null, nameof(TextKey.FailRootChanged), "Folder changed"), false));
        var host = new AskingHost(inner, () => { }) { Now = () => [recovers && dialogs.Confirmations.Count == 2 ? recovered : stopped] };
        using var log = new FailureLog();
        if (onPairs)
        {
            var page = Page(host, dialogs); page.SelectPair("p");
            await (reset ? page.ResetRoots : page.KeepRoots).ExecuteAsync(page.Selected); Assert.False(page.HasError);
        }
        else
        {
            var notices = new NoticesViewModel(host, dialogs, new RecordingExternalActions()); notices.Refresh(); await notices.Load;
            await (reset ? notices.ResetRoots : notices.KeepRoots).ExecuteAsync(Assert.Single(notices.Roots).Target); Assert.False(notices.HasError);
        }
        Asked(dialogs, host, yes: !(reset && recovers));
        Assert.Equal(reset && recovers, log.Lines().Select(line => line.Split('\t')).Any(fields => fields[2] == HostMethods.PairAcceptRoots && fields[4] == "p" && fields[5] == ApiResult.Stale));
    }

    /// <summary>A new pair is added after Download; after Cancel its draft stays open and no pair is added.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task A_new_pair_asks_before_it_downloads(bool yes)
    {
        var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory };
        var host = new AskingHost(new([]), () => dialogs.ConfirmResult = yes); var page = Page(host, dialogs);
        await page.Add.ExecuteAsync(); await page.ConnectAccount.ExecuteAsync(); page.Account = Assert.Single(page.Accounts.Ids); await page.BrowseLocal.ExecuteAsync();
        await page.Folders.RemoteTree.Single().Toggle.ExecuteAsync(); var draft = page.Selected;
        await page.Save.ExecuteAsync();
        Asked(dialogs, host, yes); Assert.False(page.HasError); Assert.Equal(yes ? 1 : 0, host.Pairs.Count);
        if (!yes) Assert.Same(draft, page.Selected);
    }

    /// <summary>A saved pair moves to another PC folder after Download; after Cancel it stays where it is and the chosen folder stays in the editor.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Another_folder_asks_before_it_downloads(bool yes)
    {
        var dialogs = new RecordingDialogService { FolderToPick = AppContext.BaseDirectory };
        var host = new AskingHost(new([TestHost.Pair("p", "Pair A", @"C:\Folder", "/Folder", "account")]), () => dialogs.ConfirmResult = yes);
        var page = Page(host, dialogs); page.SelectPair("p"); await page.BrowseLocal.ExecuteAsync(); var chosen = page.Editing!.LocalRoot;
        await page.Save.ExecuteAsync();
        Asked(dialogs, host, yes); Assert.False(page.HasError);
        Assert.Equal(yes ? chosen : @"C:\Folder", Assert.Single(host.Pairs).Definition.LocalRoot); Assert.Equal(chosen, page.Editing!.LocalRoot);
    }
}
