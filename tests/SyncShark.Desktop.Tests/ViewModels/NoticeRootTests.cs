using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
using RootIds = SyncShark.Core.Contracts.RootIds;
using TextKey = SyncShark.Core.Contracts.TextKey;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>Keep roots and Reset roots on a root-change notice, on Notices and on Home, in the real shell.</summary>
public sealed class NoticeRootTests
{
    /// <summary>A cancel or a second click changes nothing; a failure shows on the notice's own page, named for its pair.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Cancel_and_busy_change_nothing_and_a_failure_names_its_pair(bool onHome)
    {
        using var rig = await Rig.Open(onHome); var notices = rig.Notices; var changed = rig.Changed;
        foreach (var action in new[] { notices.KeepRoots, notices.ResetRoots }) {
            Assert.True(action.CanExecute(changed)); Assert.False(action.CanExecute(changed with { Hidden = true }));
            Assert.False(action.CanExecute(changed with { Item = changed.Item with { Path = "file.txt" } }));
            Assert.False(action.CanExecute(changed with { Item = changed.Item with { Count = 1 } }));
        }
        Assert.False(rig.Shell.Tray.Notices!.KeepRoots.CanExecute(changed)); Assert.False(rig.Shell.Tray.Notices.ResetRoots.CanExecute(changed));

        (string, string)? older = (Rig.PairB, "Older result"); var reads = rig.Reads;
        notices.ErrorMessage = "Older error"; notices.Done = older; rig.Shell.PairsPage.ErrorMessage = "Pairs error";
        rig.Dialogs.ConfirmResult = false;
        await notices.KeepRoots.ExecuteAsync(changed); await notices.ResetRoots.ExecuteAsync(changed);
        Assert.Equal(2, rig.Dialogs.Confirmations.Count); Assert.All(rig.Dialogs.Confirmations, asked => Assert.Contains(@"C:\A", asked.Message));
        Assert.Empty(rig.Sent); Assert.Equal("Older error", notices.ErrorMessage); Assert.Equal(older, notices.Done);

        rig.Dialogs.ConfirmResult = true;
        var held = new TaskCompletionSource<ApiResult>(); rig.Answer = _ => held.Task;
        var first = notices.KeepRoots.ExecuteAsync(changed);
        Assert.False(notices.KeepRoots.CanExecute(changed)); await notices.KeepRoots.ExecuteAsync(changed);
        Assert.Equal(3, rig.Dialogs.Confirmations.Count); Assert.Equal(Rig.Keep, Assert.Single(rig.Sent));
        held.SetResult(new(ApiResult.Refused, Reason: "Folder missing")); await first;
        Assert.Equal("Pair A: Folder missing", notices.ErrorMessage);

        rig.Answer = _ => throw new System.IO.IOException("Connection lost");
        await notices.KeepRoots.ExecuteAsync(changed);
        Assert.Equal("Pair A: Connection lost", notices.ErrorMessage);
        await notices.Load;
        Assert.Equal(older, notices.Done); Assert.Equal("Pairs error", rig.Shell.PairsPage.ErrorMessage); Assert.Equal(reads, rig.Reads);
    }

    /// <summary>Reset sends both first-sync choices as the user left them in the dialog.</summary>
    [Fact]
    public async Task Reset_sends_the_choices_made_in_the_dialog()
    {
        using var rig = await Rig.Open(onHome: false);
        rig.Dialogs.EditChoices = choices => {
            choices.Differs = choices.DiffersOptions.Single(option => FirstSyncChoice.DiffersValue(option.Rule) == "dropbox");
            choices.OneSide = choices.OneSideOptions.Single(option => option.Value == "match");
        };
        await rig.Notices.ResetRoots.ExecuteAsync(rig.Changed);
        Assert.Equal(Rig.Reset("dropbox", "match"), Assert.Single(rig.Sent));
    }

    /// <summary>When the host answers that online-only files must be downloaded first, that is asked too; Cancel sends nothing more and shows no failure.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Reset_asks_before_it_downloads_online_only_files(bool yes)
    {
        using var rig = await Rig.Open(onHome: false);
        rig.Answer = request => {
            if (request.Download) return Task.FromResult(new ApiResult(ApiResult.Ok));
            rig.Dialogs.ConfirmResult = yes;
            return Task.FromResult(new ApiResult(ApiResult.Choice, Reason: "Pair A: 1 file, 5 B"));
        };
        await rig.Notices.ResetRoots.ExecuteAsync(rig.Changed);
        Assert.Equal(yes ? new[] { false, true } : new[] { false }, rig.Sent.Select(request => request.Download));
        Assert.Equal("Pair A: 1 file, 5 B", rig.Dialogs.Confirmations[^1].Message); Assert.False(rig.Notices.HasError);
    }

    /// <summary>A folder that comes back while the question is open wins over a Yes to Reset, which only leaves one line in the log; a No leaves none. A Yes to Keep, or while the pair is still stopped, counts.</summary>
    [Theory, InlineData(false, true), InlineData(true, true), InlineData(false, false), InlineData(true, false)]
    public async Task A_yes_to_reset_does_nothing_once_the_pair_has_recovered(bool onPairs, bool yes)
    {
        using var rig = await Rig.Open(onHome: false); var pair = rig.Host.Pairs.Single(p => p.Definition.Id == Rig.PairA);
        Task Reset() => onPairs ? rig.Shell.PairsPage.ResetRoots.ExecuteAsync(pair) : rig.Notices.ResetRoots.ExecuteAsync(rig.Changed);
        await Reset();
        Assert.Single(rig.Sent);
        rig.Dialogs.EditChoices = _ => rig.Accepted(); rig.Dialogs.ConfirmResult = yes;
        using (var log = new FailureLog()) {
            await Reset();
            string[][] refused = yes ? [[HostMethods.PairAcceptRoots, Rig.PairA, ApiResult.Stale]] : [];
            Assert.Equal(refused, log.Lines().Select(line => line.Split('\t')).Where(fields => fields[2] == HostMethods.PairAcceptRoots).Select(fields => new[] { fields[2], fields[4], fields[5] }));
        }
        Assert.Equal(2, rig.Dialogs.Confirmations.Count); Assert.Single(rig.Sent);
        rig.Dialogs.ConfirmResult = true;
        await rig.Shell.PairsPage.KeepRoots.ExecuteAsync(pair);
        Assert.Equal("keep", rig.Sent[1].Choice);
    }

    /// <summary>A folder that came back before the click on its notice wins over a Yes to Reset as well. The editor starts the healthy pair afresh, as asked.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_reset_from_a_notice_looks_again_also_when_the_pair_recovered_before_it(bool onPairs)
    {
        using var rig = await Rig.Open(onHome: false);
        rig.Accepted();
        if (onPairs) await rig.Shell.PairsPage.ResetRoots.ExecuteAsync(rig.Host.Pairs.Single(p => p.Definition.Id == Rig.PairA));
        else await rig.Notices.ResetRoots.ExecuteAsync(rig.Changed);
        Assert.Single(rig.Dialogs.Confirmations); Assert.Equal(onPairs ? 1 : 0, rig.Sent.Count); Assert.False(rig.Notices.HasError);
    }

    /// <summary>One pair's late answer leaves the progress and the failed end of a batch on another pair as they are.</summary>
    [Theory, InlineData("ok", null), InlineData("refused", "Pair A: Folder missing"), InlineData("thrown", "Pair A: Connection lost")]
    public async Task A_late_answer_leaves_another_pairs_batch_result_alone(string answer, string? error)
    {
        using var rig = await Rig.Open(onHome: false); var notices = rig.Notices;
        var held = new TaskCompletionSource<ApiResult>(); rig.Answer = _ => held.Task;
        var keep = notices.KeepRoots.ExecuteAsync(rig.Changed);
        Assert.Equal(Rig.Keep, Assert.Single(rig.Sent));
        notices.SelectedPairId = Rig.PairB; await notices.Load;
        var batchHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Host.BeforeItems = (query, _) => query.Group == null ? Task.CompletedTask : batchHeld.Task;
        Assert.True(notices.Retry.CanExecute(notices.Choices));
        var batch = notices.Retry.ExecuteAsync(notices.Choices); var progress = notices.ActionText;
        Assert.True(notices.IsApplying); Assert.NotNull(progress);

        if (answer == "thrown") held.SetException(Assert.Throws<System.IO.IOException>(new Action(() => throw new System.IO.IOException("Connection lost"))));
        else held.SetResult(new(answer, Reason: "Folder missing"));
        await keep;
        Assert.True(notices.IsApplying); Assert.Equal(progress, notices.ActionText); Assert.Equal(error, notices.ErrorMessage);

        rig.Commands.LoseNextReply = true; batchHeld.SetResult(); await batch; await notices.Load;
        Assert.False(notices.IsApplying); Assert.Contains(ClientText.Get(ClientKey.NoticeBatchUnknown), notices.ActionText);
        Assert.Equal(error, notices.ErrorMessage);
    }

    /// <summary>An accepted answer that arrives after the user moved to another pair does not clear what is shown there.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_late_accepted_answer_leaves_a_newer_error(bool onHome)
    {
        using var rig = await Rig.Open(onHome); var notices = rig.Notices;
        var held = new TaskCompletionSource<ApiResult>(); rig.Answer = _ => held.Task;
        var reset = notices.ResetRoots.ExecuteAsync(rig.Changed);
        Assert.Equal(Rig.Reset("newest", "respect"), Assert.Single(rig.Sent));
        if (rig.Shell.CurrentViewModel is HomeViewModel home) home.SelectedPairId = Rig.PairB; else notices.SelectedPairId = Rig.PairB;
        await notices.Load; notices.ErrorMessage = "Newer error"; notices.Done = (Rig.PairB, "Newer result");
        held.SetResult(new(ApiResult.Ok)); await reset;
        Assert.Equal("Newer error", notices.ErrorMessage); Assert.Equal<(string, string)?>((Rig.PairB, "Newer result"), notices.Done);
    }

    /// <summary>The notice's first-sync choices are its own: the same pair's half-edited choices on the Pairs page neither fill them nor take their edits.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_cancelled_reset_leaves_the_open_pairs_half_edited_choices(bool onHome)
    {
        using var rig = await Rig.Open(onHome); var pairs = rig.Shell.PairsPage; pairs.SelectPair(Rig.PairA);
        Assert.Equal(Rig.PairA, pairs.Selected!.Definition.Id);
        var editor = pairs.EditorChoices; editor.Differs = editor.DiffersOptions.Last(); var (differs, oneSide) = (editor.Differs, editor.OneSide);
        rig.Dialogs.ConfirmResult = false;
        await rig.Notices.ResetRoots.ExecuteAsync(rig.Changed);
        var asked = rig.Dialogs.Confirmations.Single().Choices!;
        Assert.Equal((new SyncChoices().DiffersValue, new SyncChoices().OneSide.Value), (asked.DiffersValue, asked.OneSide.Value));
        // What the user picks in the dialog lands in the object it was given.
        asked.OneSide = asked.OneSideOptions.First(option => option != asked.OneSide);
        Assert.Same(editor, pairs.EditorChoices); Assert.Equal((differs, oneSide), (editor.Differs, editor.OneSide)); Assert.Empty(rig.Sent);
    }

    /// <summary>One accepted action reads the visible list once, whether the host's change signal arrives before or after the answer.</summary>
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public async Task An_accepted_action_reads_the_list_once_in_either_order(bool onHome, bool signalFirst)
    {
        using var rig = await Rig.Open(onHome); var notices = rig.Notices;
        var held = new TaskCompletionSource<ApiResult>(); rig.Answer = _ => held.Task;
        var before = rig.Reads; var keep = notices.KeepRoots.ExecuteAsync(rig.Changed);
        Assert.Equal(Rig.Keep, Assert.Single(rig.Sent));
        async Task Answer() { held.SetResult(new(ApiResult.Ok)); await keep; await notices.Load; }
        if (!signalFirst) await Answer();
        rig.Accepted(); rig.Host.Signal(); await notices.Load;
        if (signalFirst) await Answer();
        var click = rig.Reads - before;
        Assert.DoesNotContain(notices.Roots, row => row.Target.PairId == Rig.PairA);

        before = rig.Reads; notices.Refresh(); await notices.Load;
        Assert.NotEqual(0, click); Assert.Equal(rig.Reads - before, click);
    }

    /// <summary>One accepted Retry or Ignore of a file reads the list once too; only Ignore changes the pair's number of notices.</summary>
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public async Task An_accepted_file_action_reads_the_list_once_in_either_order(bool retry, bool signalFirst)
    {
        using var rig = await Rig.Open(onHome: false); var notices = rig.Notices;
        var file = notices.Roots.Single(row => row.Target.PairId == Rig.PairB).Target;
        var held = new TaskCompletionSource(); rig.Commands.HoldReplies = held.Task;
        var before = rig.Reads; var action = (retry ? notices.Retry : notices.Ignore).ExecuteAsync(file);
        rig.Commands.HoldReplies = null;
        async Task Answer() { held.SetResult(); await action; await notices.Load; }
        if (!signalFirst) await Answer();
        if (!retry) rig.Ignored();
        rig.Host.Signal(); await notices.Load;
        if (signalFirst) await Answer();
        var click = rig.Reads - before;
        Assert.Equal(retry, notices.Roots.Any(row => row.Target.PairId == Rig.PairB));

        before = rig.Reads; notices.Refresh(); await notices.Load;
        Assert.NotEqual(0, click); Assert.Equal(rig.Reads - before, click);
    }

    /// <summary>An accepted file action clears the error its click found, not one that came while it was under way.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task An_accepted_file_action_leaves_a_newer_error(bool newer)
    {
        using var rig = await Rig.Open(onHome: false); var notices = rig.Notices;
        notices.ErrorMessage = "Older error";
        var held = new TaskCompletionSource(); rig.Commands.HoldReplies = held.Task;
        var ignoring = notices.Ignore.ExecuteAsync(notices.Roots.Single(row => row.Target.PairId == Rig.PairB).Target);
        rig.Commands.HoldReplies = null;
        if (newer) notices.ErrorMessage = "Newer error";
        held.SetResult(); await ignoring;
        Assert.Equal(newer ? "Newer error" : null, notices.ErrorMessage);
    }

    /// <summary>A failure that arrives late for one pair is added to the newer error of another; each names its pair, also when Sync Shark is not running.</summary>
    [Fact]
    public async Task A_late_failure_is_added_to_a_newer_error()
    {
        using var rig = await Rig.Open(onHome: false); var notices = rig.Notices;
        notices.ErrorMessage = "Older error";
        var held = new TaskCompletionSource<ApiResult>(); rig.Answer = _ => held.Task;
        var keep = notices.KeepRoots.ExecuteAsync(rig.Changed);
        rig.Commands.Present = false;
        await notices.Ignore.ExecuteAsync(notices.Roots.Single(row => row.Target.PairId == Rig.PairB).Target);
        var newer = "Pair B: " + ClientText.Get(ClientKey.ConnectionNotRunningTitle);
        Assert.Equal(newer, notices.ErrorMessage);
        rig.Commands.Present = true;
        held.SetResult(new(ApiResult.Refused, Reason: "Folder missing")); await keep;
        Assert.Equal(ClientText.Format(ClientKey.HomeDetailPair, newer, "Pair A: Folder missing"), notices.ErrorMessage);
    }

    /// <summary>The notice that stopped a pair is in the page's number and in its filter, and leaves the actions on the file notices offered.</summary>
    [Fact]
    public async Task The_pair_notice_counts_and_can_be_filtered()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account"); var host = new ReleasedCommandHost([pair]);
        host.Items("p").Add((new(null, nameof(TextKey.FailRootChanged), "Folder changed"), false));
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        Assert.Equal(ClientText.Format(ClientKey.NoticeItemCount, 1), vm.ItemCountLabel); Assert.False(vm.Retry.CanExecute(vm.Choices));
        host.Items("p").Add(TestHost.Notice("In use", "one.txt", null)); vm.Refresh(); await vm.Load;
        Assert.Equal(ClientText.Format(ClientKey.NoticeItemCount, 2), vm.ItemCountLabel); Assert.True(vm.Retry.CanExecute(vm.Choices));
        Assert.Equal(ClientText.Format(ClientKey.NoticeRetryAll, 1), vm.SetActions.Single(a => a.Run == vm.Retry).Label);
        Assert.Equal(2, vm.Choices.Reasons.Count); vm.Choices.Reasons.Single(r => r.Label.StartsWith("Folder changed", StringComparison.Ordinal)).Selected = true; await vm.Load;
        Assert.Null(Assert.Single(vm.ActivityRows).Target.Item.Path);
    }

    /// <summary>A pair's own notice that shares its reason with a file notice counts in the page's number, not in the set actions' number.</summary>
    [Fact]
    public async Task The_set_actions_leave_out_only_the_pair_notice()
    {
        var pair = TestHost.Pair("p", "Pair A", @"C:\A", "/A", "account"); pair = pair with { Definition = pair.Definition with { LastError = "In use" } };
        var host = new ReleasedCommandHost([pair]);
        host.Items("p").Add((new(null, "In use", "In use"), false)); host.Items("p").Add(TestHost.Notice("In use", "one.txt", null));
        var vm = new NoticesViewModel(host, new RecordingDialogService(), new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        Assert.Equal(ClientText.Format(ClientKey.NoticeItemCount, 2), vm.ItemCountLabel); Assert.True(vm.Retry.CanExecute(vm.Choices));
        Assert.Equal(ClientText.Format(ClientKey.NoticeRetryAll, 1), vm.SetActions.Single(a => a.Run == vm.Retry).Label);
    }

    /// <summary>One notice reason on each pair, the first pair paused: the number on Retry, the button's state and a Save on all of them each read every pair once.</summary>
    [Fact]
    public async Task The_set_actions_read_each_pair_once_however_many_have_notices()
    {
        PairInfo[] pairs = [TestHost.Pair("a", "Pair A", @"C:\A", "/A", "account"), TestHost.Pair("b", "Pair B", @"C:\B", "/B", "account"), TestHost.Pair("c", "Pair C", @"C:\C", "/C", "account")];
        pairs[0] = pairs[0] with { Definition = pairs[0].Definition with { Rules = pairs[0].Definition.Rules with { Paused = true } } };
        var inner = new ReleasedCommandHost(pairs);
        foreach (var pair in pairs) inner.Items(pair.Definition.Id).Add((new("one.txt", "In use", "In use", Actions: [NoticeOffer.Retry, NoticeOffer.Exclude]), false));
        var host = new CountedPairsHost(inner);
        var vm = new NoticesViewModel(host, new RecordingDialogService { ConfirmResult = false }, new RecordingExternalActions()); vm.Refresh(); await vm.Load;
        Assert.Equal(pairs.Length, vm.Choices.Scope.Length);
        var retry = vm.SetActions.Single(a => a.Run == vm.Retry);
        host.Read = 0; Assert.Equal(ClientText.Format(ClientKey.NoticeRetryAll, 2), retry.Label); Assert.Equal(pairs.Length, host.Read);
        host.Read = 0; Assert.False(retry.Waits); Assert.Equal(pairs.Length, host.Read);
        host.Read = 0; await vm.Exclude.ExecuteAsync(vm.Choices); Assert.Equal(pairs.Length, host.Read);
    }

    // Counts every pair that is handed out.
    private sealed class CountedPairsHost(ReleasedCommandHost inner) : ForwardingHost(inner), IStructuredHost
    {
        internal int Read;
        IReadOnlyCollection<PairInfo> IStructuredHost.Pairs => new Counted(this, base.Pairs);
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => Host.Call(method, input, ct);
        private sealed class Counted(CountedPairsHost owner, IReadOnlyCollection<PairInfo> pairs) : IReadOnlyCollection<PairInfo>
        {
            public int Count => pairs.Count;
            public IEnumerator<PairInfo> GetEnumerator() { foreach (var pair in pairs) { owner.Read++; yield return pair; } }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }

    /// <summary>The title row offers the set actions in the order it has always shown them.</summary>
    [Fact]
    public void The_title_row_keeps_its_order()
    {
        var vm = new NoticesViewModel(new ReleasedCommandHost([]), new RecordingDialogService(), new RecordingExternalActions());
        Assert.Equal([vm.Retry, vm.Ignore, vm.Restore, vm.Exclude, vm.KeepDropboxOnly, vm.Rename, vm.Swap, vm.KeepNotSynced], vm.SetActions.Select(a => a.Run));
    }

    // The shell on Notices or Home with two pairs: B, first and open in the pair editor, with one file notice, and A, whose folder changed.
    private sealed class Rig : IDisposable
    {
        internal const string PairA = "a", PairB = "b";
        internal static readonly RootIds Roots = new(1, "2", "id:a", "3");
        internal static readonly AcceptRoots Keep = new(PairA, "keep", ExpectedRoots: Roots);
        internal static AcceptRoots Reset(string differs, string oneSide) => new(PairA, "first-sync", differs, oneSide, ExpectedRoots: Roots);
        private readonly PairInfo a, b;
        private int reads;
        internal readonly ReleasedCommandHost Commands;
        internal readonly StatusPairsHost Host;
        internal readonly RecordingDialogService Dialogs = new();
        internal readonly List<AcceptRoots> Sent = [];
        internal readonly ShellViewModel Shell;
        internal NoticesViewModel Notices { get; private set; } = null!;
        internal NoticeTarget Changed { get; private set; } = null!;
        internal Func<AcceptRoots, Task<ApiResult>> Answer = _ => Task.FromResult(new ApiResult(ApiResult.Ok));
        // Every page and summary a notice list reads, not the batches an action sends.
        internal int Reads => reads;

        private Rig()
        {
            a = TestHost.Pair(PairA, "Pair A", @"C:\A", "/A", "account"); a = a with { Definition = a.Definition with { Roots = Roots, LastError = nameof(TextKey.FailRootChanged) }, Notices = 1 };
            b = TestHost.Pair(PairB, "Pair B", @"C:\B", "/B", "account") with { Notices = 1 };
            Commands = new([b, a]);
            Commands.Items(PairA).Add((new(null, nameof(TextKey.FailRootChanged), "Folder changed"), false)); Commands.Items(PairB).Add(TestHost.Notice("Busy", "one.txt", null));
            Host = new(Commands); Host.Set(b, a);
            Host.Sent = input => { if (input is ItemList { Group: null }) Interlocked.Increment(ref reads); };
            Host.Roots = request => { Sent.Add(request); return Answer(request); };
            var reader = new TestHostProxy(TestHost.CreateHost()) {
                StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.Ok), HomeRefreshTests.Peer, Host.Pairs.ToArray())),
                ListLogsHook = (_, _) => Task.FromResult(new ApiResult(ApiResult.Ok, new Page<RunInfo>([], null))) };
            Shell = new(reader, new SynchronousDispatcher(), Dialogs, new RecordingExternalActions(), Host);
        }

        internal static async Task<Rig> Open(bool onHome)
        {
            var rig = new Rig(); var shell = rig.Shell;
            await shell.RefreshAsync(); shell.WindowShown(true);
            shell.PairsPage.SelectPair(PairB); Assert.Equal(PairB, shell.PairsPage.Selected!.Definition.Id);
            if (!onHome) shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel is NoticesViewModel);
            if (shell.CurrentViewModel is HomeViewModel home) { home.SelectedPairId = PairA; rig.Notices = home.Notices; }
            else rig.Notices = Assert.IsType<NoticesViewModel>(shell.CurrentViewModel);
            await rig.Notices.Load;
            rig.Changed = rig.Notices.Roots.Single(row => row.Target.PairId == PairA).Target;
            return rig;
        }

        // The host's state once it has accepted A's roots: the pair error and its notice are gone.
        internal void Accepted() { Commands.Items(PairA).Clear(); Host.Set(b, a with { Definition = a.Definition with { LastError = null }, Notices = 0 }); }

        // The host's state once it has ignored B's file notice.
        internal void Ignored() => Host.Set(b with { Notices = 0 }, a);

        public void Dispose() => Shell.Dispose();
    }
}
