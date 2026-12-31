using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>The shell: first read, navigation, reachability, start and the startup banner.</summary>
public sealed class ShellViewModelTests
{
    private static Task<(ShellViewModel Shell, DeviceHost Host, RecordingDialogService Dialogs)> WithDevices(params DeviceInfo[] more) => WithDevices(TestHost.CreateHost(), more);
    internal static async Task<(ShellViewModel Shell, DeviceHost Host, RecordingDialogService Dialogs)> WithDevices(IHostClient reader, params DeviceInfo[] more)
    {
        var host = new DeviceHost();
        host.Devices.AddRange(more);
        var dialogs = new RecordingDialogService();
        var shell = new ShellViewModel(reader, new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host);
        await shell.LoadAsync();
        shell.WindowShown(true);
        shell.Runs.Devices.IsOpen = true;
        return (shell, host, dialogs);
    }
    // The page Notices of this device is open.
    private static async Task<(ShellViewModel Shell, DeviceHost Host, Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel Notices)> OnNotices()
    {
        var (shell, host, _) = await WithDevices();
        shell.SelectedNavigation = Page(shell, ClientKey.Notices);
        return (shell, host, (Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel)shell.CurrentViewModel!);
    }
    // The laptop is picked on Home, and nothing has come from it.
    private static async Task<(ShellViewModel Shell, DeviceHost Host, Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel Home)> LaptopHome(HomeLogs logs)
    {
        var (shell, host, _) = await WithDevices(logs.Reader);
        var home = HomeOf(shell);
        shell.Runs.Devices.Selected = Laptop;
        return (shell, host, home);
    }
    // The laptop is picked, and the report of its pair with these notices has come.
    private static async Task<(ShellViewModel Shell, DeviceHost Host)> LaptopReported(params DeviceNotice[] notices)
    {
        var (shell, host, _) = await WithDevices();
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(notices));
        return (shell, host);
    }
    private static (string, string) Laptop => (DeviceHost.Account, DeviceHost.LaptopId);
    private static NavigationItem Page(ShellViewModel shell, ClientKey title) => shell.Navigation.Single(n => n.Title == ClientText.Get(title));

    /// <summary>Whatever the method, nothing but the chosen device's own activity gets past the pages' host, and a command that began here keeps its way.</summary>
    [Fact]
    public async Task Nothing_is_changed_or_read_here_while_another_device_is_picked()
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        IStructuredHost pages = shell.Runs.Host;
        var begun = pages.BindCommand().BindNoticeAction();
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        host.Calls.Clear();
        var methods = typeof(HostMethods).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(string)).Select(f => (string)f.GetValue(null)!).ToArray();
        Assert.Contains(HostMethods.PairRemove, methods);
        var bound = pages.BindCommand().BindNoticeAction();
        var activity = HostMethods.For<ActivityRequest>();
        var mine = host.Reads[^1];
        foreach (var method in methods.Append(activity).Append(HostMethods.For<ItemList>()))
            foreach (var input in new object[] { new Empty(), new RemovePair(DeviceHost.PairId), new ItemPath(TestHost.DesignPairId, "a.txt"), new ItemList(TestHost.DesignPairId, ItemList.Notices),
                new ItemList(DeviceHost.PairId, ItemList.Ignored), mine with { Device = null }, mine with { Account = "other" }, mine with { Device = new string('0', 32) } }) {
                Assert.Equal(ApiResult.Unavailable, (await pages.Call(method, input)).Status);
                Assert.Equal(ApiResult.Unavailable, (await pages.StreamAsync(method, input, _ => Task.CompletedTask, default)).Status);
                Assert.Equal(ApiResult.Unavailable, (await bound(method, input, default)).Status);
            }
        Assert.Equal(ApiResult.Unavailable, (await pages.Call(HostMethods.PairRemove, mine)).Status);
        Assert.Empty(host.Calls);
        Assert.True((await pages.StreamAsync(activity, mine, _ => Task.CompletedTask, default)).IsOk());
        await begun(HostMethods.ItemRetry, new ItemPath(TestHost.DesignPairId, "a.txt"), default);
        Assert.Equal([activity, HostMethods.ItemRetry], host.Calls);
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        host.Calls.Clear();
        await pages.Call(HostMethods.ItemRetry, new ItemPath(TestHost.DesignPairId, "a.txt"));
        Assert.Equal([HostMethods.ItemRetry], host.Calls);
    }

    /// <summary>The report gives the pages their pairs and first notices; another list of the same length replaces the one before.</summary>
    [Fact]
    public async Task The_report_of_the_picked_device_fills_the_pages()
    {
        var (shell, host, notices) = await OnNotices();
        using var _1 = shell;
        IStructuredHost pages = shell.Runs.Host;
        await notices.Load;
        shell.Runs.Devices.Selected = Laptop;
        await notices.Load;
        Assert.Empty(pages.Pairs);
        Assert.Empty(notices.ActivityRows);
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new(null, nameof(TextKey.FailNameForbidden)), new("Folder/One.txt", "ReasonOfANewerApp")));
        await notices.Load;
        var pair = Assert.Single(pages.Pairs);
        Assert.Equal(("Laptop pair", "Papers", "/", 2L), (pair.Definition.Name, pair.Definition.LocalRoot, pair.Definition.RemoteRoot, pair.Notices!.Value));
        Assert.Equal([null, "Folder/One.txt"], notices.ActivityRows.Select(r => r.Target.Item.Path));
        Assert.Equal("Notices", notices.ActivityRows[1].Target.Item.Text);
        notices.Search = "one";
        await notices.Load;
        Assert.Equal("Folder/One.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        notices.Search = "Caf\u0065\u0301.txt";
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Caf\u00E9.txt", "ReasonOfANewerApp")));
        await notices.Load;
        Assert.Equal("Caf\u00E9.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        notices.Search = "CAF\u00C9.TXT";
        await notices.Load;
        Assert.Equal("Caf\u00E9.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        notices.Search = "Caf\u00E9.txt";
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Caf\u0065\u0301.txt", "ReasonOfANewerApp")));
        await notices.Load;
        Assert.Equal("Caf\u0065\u0301.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        notices.Search = string.Empty;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new(null, nameof(TextKey.FailNameForbidden)), new("Folder/Two.txt", "ReasonOfANewerApp")));
        await notices.Load;
        Assert.Equal([null, "Folder/Two.txt"], notices.ActivityRows.Select(r => r.Target.Item.Path));
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        await notices.Load;
        Assert.DoesNotContain(notices.ActivityRows, r => r.Target.Item.Path == "Folder/Two.txt");
        Assert.All(pages.Pairs, p => Assert.Equal(DeviceHost.Account, p.Definition.ConnectionId));
    }

    // The logs that Home reads: one of the laptop with a finished upload and a Repair that has not ended, and those of this device.
    private sealed class HomeLogs
    {
        internal readonly TestHostProxy Reader = new(TestHost.CreateHost());
        internal readonly List<RunList> Lists = [];
        internal readonly List<RunLines> Reads = [];
        internal string Status = ApiResult.Ok;
        internal TaskCompletionSource<ApiResult>? Held;
        internal readonly List<string> Files = ["Report.txt"];

        internal HomeLogs()
        {
            Reader.ListLogsHook = (q, ct) => {
                if (q.Device == null) return Reader.Inner.ListLogsAsync(q, ct);
                Lists.Add(q);
                return Held?.Task ?? Task.FromResult(Logs);
            };
            Reader.ReadPageHook = async (q, ct) => {
                if (q.Device == null) return await Reader.Inner.ReadLines(q, ct, _ => Task.FromResult(true));
                Reads.Add(q);
                var log = new Massdex.SyncShark.Desktop.Host.Fake.FakeRunState("laptop-log", q.Pair, RunHistory.Repair, LogLine.Requested, DateTimeOffset.Now);
                foreach (var file in Files) log.Append(Massdex.SyncShark.Desktop.Host.Fake.FakeHostSamples.Effect(Op.Upload, file, Side.Remote));
                return TestHost.Lines(log.Lines);
            };
        }
        internal ApiResult Logs => new(Status, new Page<RunInfo>([new("laptop-log", default, false)], null), Refusal: Status == ApiResult.Ok ? null : TextKey.DeviceHistoryIncomplete);
    }
    private static Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel HomeOf(ShellViewModel shell)
    {
        var home = (Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel)Page(shell, ClientKey.HomePage).ViewModel;
        home.PreviewCapacity = 10;
        return home;
    }
    private static string[] Files(Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel home) => home.Recent.Cast<RunLineRowViewModel>().Select(r => r.FileName!).ToArray();

    /// <summary>Home of another device: its state, counts, rows and notices, read under its own keys, with nothing to act on; a run without its end is left out.</summary>
    [Fact]
    public async Task Home_shows_the_picked_device_and_offers_no_action()
    {
        var logs = new HomeLogs();
        var (shell, host, _) = await WithDevices(logs.Reader);
        using var _1 = shell;
        var home = HomeOf(shell);
        home.Show = ActivityFilter.AllActivity;
        shell.Runs.Devices.Selected = Laptop;
        Assert.Empty(home.Recent);
        Assert.Equal((string.Empty, string.Empty), (home.PairState, home.EmptyText)); // Nothing is known before the first answer.
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Folder/One.txt", nameof(TextKey.FailNameForbidden))));
        Assert.Equal((DeviceHost.PairId, "Notices", ClientText.OpenNotices(1)), (home.SelectedPairId, home.PairState, home.NoticeCountText));
        Assert.Equal(["Report.txt"], Files(home));
        Assert.Equal([1, 0, 0, 0], home.Counts.Select(c => c.Count!.Value));
        Assert.Null(home.PartialStatus);
        Assert.NotEmpty(logs.Lists);
        Assert.All(logs.Lists, q => Assert.Equal(Laptop, (q.Account, q.Device)));
        Assert.All(logs.Reads, q => Assert.Equal(Laptop, (q.Account, q.Device)));
        var row = (RunLineRowViewModel)home.Recent[0];
        Assert.Equal((null, null, true), (row.OpenPairCommand, row.OpenPathCommand, row.CopyPathCommand != null));
        var notice = Assert.Single(home.Notices.ActivityRows);
        Assert.Equal((null, null), (notice.OpenPairCommand, notice.Actions));
        Assert.False(home.CanPause || home.TogglePause.CanExecute(null));
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        Assert.DoesNotContain("Report.txt", Files(home));
        Assert.DoesNotContain(home.Notices.ActivityRows, r => r.Target.Item.Path == "Folder/One.txt");
    }

    /// <summary>The state of reported pairs: attention first, else paused, for all pairs only when all are; else that no notices are open.</summary>
    [Fact]
    public async Task Reported_pairs_say_attention_then_paused_then_no_open_notices()
    {
        var logs = new HomeLogs();
        var (shell, host, home) = await LaptopHome(logs);
        using var _1 = shell;
        DevicePair Pair(string id, bool paused, bool attention) => new(id, id, "/", paused, attention, 0, []);
        foreach (var (first, second, words, state) in new[] {
            (Pair("a", true, true), Pair("b", false, false), "Needs attention", TrayState.NeedsAttention), (Pair("a", true, false), Pair("b", true, false), "Paused", TrayState.Paused),
            (Pair("a", true, false), Pair("b", false, false), "No current notices.", TrayState.Off), (Pair("a", false, false), Pair("b", false, false), "No current notices.", TrayState.Off) }) {
            await host.Arrive(DeviceHost.Laptop, null, first, second);
            Assert.Equal((string.Empty, words, state), (home.SelectedPairId, home.PairState, home.State));
        }
        await host.Arrive(DeviceHost.Laptop, null, Pair("a", false, true)); // An error without a notice, and nothing else changed.
        Assert.Equal("Needs attention", home.PairState);
        home.SelectedPairId = "a";
        Assert.Equal(("Waiting for disk space", TrayState.NeedsAttention), (home.PairState, home.State));
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        var row = Assert.Single(shell.PairsPage.Pairs);
        Assert.Equal((nameof(PairPhase.DiskFull), "Waiting for disk space"), (row.Facts.Phase, OtherDevices.Word(row.Facts)));
        await host.Arrive(DeviceHost.Laptop, null, Pair("a", false, false));
        row = Assert.Single(shell.PairsPage.Pairs);
        Assert.Equal((null, "No current notices."), (row.Facts.Phase, OtherDevices.Word(row.Facts)));
    }

    /// <summary>A device without a report is not one without pairs, changes or notices.</summary>
    [Fact]
    public async Task A_missing_report_is_not_an_empty_one()
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        var home = HomeOf(shell);
        var notices = (Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel)Page(shell, ClientKey.Notices).ViewModel;
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop, null, null);
        Assert.Equal(("No report yet", "No report yet", "No report yet", null), (home.PairState, home.EmptyText, home.Notices.EmptyText, home.NoticeCountText));
        Assert.All(home.Counts, c => Assert.Null(c.Count));
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        Assert.Equal("No report yet", shell.PairsPage.EmptyText);
        shell.SelectedNavigation = Page(shell, ClientKey.Notices);
        Assert.Equal(("No report yet", "No report yet"), (notices.EmptyText, notices.HeaderStatus));
        await host.Arrive(DeviceHost.Laptop);
        Assert.Equal((ClientText.Get(ClientKey.EmptyNotices), ClientText.Get(ClientKey.EmptyPairs)), (notices.EmptyText, shell.PairsPage.EmptyText));
        shell.SelectedNavigation = Page(shell, ClientKey.HomePage);
        Assert.Equal(ClientText.Get(ClientKey.EmptyPairs), home.PairState);
        Assert.All(home.Counts, c => Assert.Equal(0, c.Count));
    }

    /// <summary>A list that is not whole gives its rows and marks Home partial; this device's own changes read nothing again, an arrival does.</summary>
    [Fact]
    public async Task A_partial_list_shows_its_rows_and_only_an_arrival_reads_again()
    {
        var logs = new HomeLogs { Status = ApiResult.Partial };
        var (shell, host, home) = await LaptopHome(logs);
        using var _1 = shell;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        Assert.Equal(["Report.txt"], Files(home));
        Assert.Equal((1L, ClientText.Get(ClientKey.HomePartial)), (home.Counts[0].Count!.Value, home.PartialStatus));
        logs.Files.Clear();
        home.Show = ActivityFilter.Runs;
        Assert.Equal((0, string.Empty), (home.Recent.Count, home.EmptyText)); // Never "no match" while something is missing.
        home.Show = ActivityFilter.FileChanges;
        int read = logs.Lists.Count;
        await shell.RefreshAsync();
        shell.SelectedNavigation = Page(shell, ClientKey.ConnectionsPage);
        shell.SelectedNavigation = Page(shell, ClientKey.HomePage);
        Assert.Equal(read, logs.Lists.Count);
        logs.Files.Add("Later.txt");
        logs.Status = ApiResult.Ok;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        Assert.Equal((read + 1, null), (logs.Lists.Count, home.PartialStatus));
        Assert.Equal(["Later.txt"], Files(home));
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        logs.Files.Add("Hidden.txt");
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        Assert.Equal(read + 1, logs.Lists.Count);
        shell.SelectedNavigation = Page(shell, ClientKey.HomePage);
        Assert.Contains("Hidden.txt", Files(home));
    }

    /// <summary>A pick asks once from the earliest day of Activity and Home; an earlier day later is brought without asking.</summary>
    [Fact]
    public async Task Home_brings_its_own_period_without_asking_again()
    {
        var (shell, host, _) = await WithDevices(new HomeLogs().Reader);
        using var _1 = shell;
        var home = HomeOf(shell);
        home.Period = ActivityFilter.SevenDays;
        shell.Runs.Devices.Selected = Laptop;
        var follow = Assert.Single(host.Follows);
        Assert.Equal((DateTime.Today.AddDays(-6), true), (follow.Since, follow.Ask));
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        Assert.Single(host.Follows);
        home.Period = ActivityFilter.ThirtyDays;
        Assert.Equal((2, DateTime.Today.AddDays(-29), false), (host.Follows.Count, host.Follows[^1].Since, host.Follows[^1].Ask));
    }

    /// <summary>A local list failure survives a device message and Retry asks only for the local rows.</summary>
    [Fact]
    public async Task Home_retries_its_own_unreadable_history()
    {
        var logs = new HomeLogs { Status = ApiResult.Unavailable };
        var (shell, host, home) = await LaptopHome(logs);
        using var window = shell;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        await host.Tell(null, DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryOffline }, null, null, DeviceHost.Reported());
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), home.ErrorMessage);
        Assert.Empty(home.EmptyText);
        Assert.Null(home.PartialStatus);
        logs.Status = ApiResult.Ok;
        await home.RetryHistory.ExecuteAsync();
        Assert.Null(home.ErrorMessage);
        Assert.Equal(["Report.txt"], Files(home));
        Assert.Single(host.Follows);
        Assert.NotNull(shell.Runs.Devices.Message);
    }

    /// <summary>The newest time alone cannot identify the history used by a held count.</summary>
    [Fact]
    public async Task Home_reads_one_replacement_for_older_pieces_with_the_same_latest_time()
    {
        var logs = new HomeLogs();
        var (shell, host, home) = await LaptopHome(logs);
        using var window = shell;
        var latest = DateTimeOffset.UtcNow;
        var held = logs.Held = new();
        var report = DeviceHost.Reported();
        var first = host.Arrive(DeviceHost.Laptop, latest, report);
        Assert.True(first.IsCompletedSuccessfully);
        Assert.True(home.Reading);
        var before = logs.Lists.Count;
        await host.Arrive(DeviceHost.Laptop, latest, report);
        await host.Arrive(DeviceHost.Laptop, latest, report);
        Assert.Equal(before, logs.Lists.Count);
        var replaced = new TaskCompletionSource();
        home.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(home.Reading) && !home.Reading && logs.Lists.Count > before) replaced.TrySetResult();
        };
        logs.Held = null;
        held.SetResult(logs.Logs);
        await replaced.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(before + 1, logs.Lists.Count);
    }

    /// <summary>What a look costs the window: nothing is read or counted again for what is there already or for a wait; only a changed history requires new counts on Home.</summary>
    [Fact]
    public async Task Only_what_is_new_is_read_and_counted_again()
    {
        var logs = new HomeLogs();
        var (shell, host, home) = await LaptopHome(logs);
        using var _1 = shell;
        var latest = DateTimeOffset.Now;
        var report = DeviceHost.Reported(new DeviceNotice("One.txt", nameof(TextKey.FailSkipped)));
        var partly = DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryIncomplete };
        List<string> costs = [];
        async Task Costs(string what, Func<Task> tell)
        {
            var (counts, reads) = (logs.Lists.Count, host.Reads.Count);
            await tell();
            costs.Add($"{what}: {logs.Lists.Count - counts} counts, {host.Reads.Count - reads} reads");
        }
        await host.Arrive(DeviceHost.Laptop, latest, report);
        await Costs("an unchanged look", async () => {
            await shell.Runs.Devices.Refresh.ExecuteAsync();
            await host.Tell(true, null, latest, null, report);
            await host.Tell(null, null, latest, null, report);
        });
        await Costs("ten waits", async () => {
            await shell.Runs.Devices.Refresh.ExecuteAsync();
            for (int wait = 1; wait <= 10; wait++) {
                await host.Tell(true, null, latest, DateTimeOffset.UtcNow.AddMinutes(wait), report);
                await host.Tell(true, null, latest, null, report);
            }
            await host.Tell(null, null, latest, null, report);
        });
        await Costs("a pause behind the rows", async () => {
            await host.Tell(null, null, latest, DateTimeOffset.UtcNow.AddMinutes(1), report);
            await host.Tell(null, null, latest, null, report);
        });
        await Costs("a new report", async () => {
            await host.Tell(true, null, latest, null, DeviceHost.Reported());
            await host.Tell(null, null, latest, null, DeviceHost.Reported());
        });
        await Costs("a new line", () => host.Arrive(DeviceHost.Laptop, latest.AddSeconds(1), DeviceHost.Reported()));
        logs.Status = ApiResult.Partial;
        await Costs("earlier history", () => host.Arrive(partly, latest.AddSeconds(1), DeviceHost.Reported()));
        Assert.NotNull(shell.Runs.Devices.Message);
        await Costs("a part that was missing", async () => {
            await shell.Runs.Devices.Refresh.ExecuteAsync();
            await host.Tell(true, partly, latest.AddSeconds(1), null, DeviceHost.Reported());
            logs.Status = ApiResult.Ok;
            await host.Tell(null, null, latest.AddSeconds(1), null, DeviceHost.Reported());
            Assert.Null(home.PartialStatus);
        });
        Assert.Equal(["an unchanged look: 0 counts, 0 reads", "ten waits: 0 counts, 0 reads", "a pause behind the rows: 0 counts, 0 reads", "a new report: 0 counts, 0 reads",
            "a new line: 1 counts, 0 reads", "earlier history: 1 counts, 0 reads", "a part that was missing: 1 counts, 0 reads"], costs);
    }

    /// <summary>A list, a replacement report with the same pairs or an offline retry can complete the period without a new piece.</summary>
    [Theory, InlineData(false, false), InlineData(true, false), InlineData(false, true)]
    public async Task Missing_history_clears_once_without_a_new_piece(bool changedReport, bool retry)
    {
        var logs = new HomeLogs { Status = ApiResult.Partial };
        var (shell, host, home) = await LaptopHome(logs);
        using var window = shell;
        var report = DeviceHost.Reported();
        var missing = DeviceHost.Laptop with { Problem = retry ? TextKey.DeviceHistoryOffline : TextKey.DeviceHistoryIncomplete };
        await host.Tell(!retry, missing, null, null, report);
        if (retry) {
            host.End(new(ApiResult.Partial, Refusal: missing.Problem));
            home.Period = ActivityFilter.SevenDays;
            await shell.Runs.Devices.Refresh.ExecuteAsync();
        }
        Assert.NotEmpty(logs.Lists);
        var before = logs.Lists.Count;
        if (changedReport) host.ReportedAt = DateTimeOffset.Now;
        logs.Status = ApiResult.Ok;
        await host.Tell(changedReport, null, null, null, report);
        await host.Tell(false, null, null, null, report);
        Assert.Equal(before + 1, logs.Lists.Count);
        Assert.Null(home.PartialStatus);
    }

    /// <summary>The clock of Home counts the wait down on every page that shows the device, and stops with the wait.</summary>
    [Fact]
    public async Task The_wait_for_Dropbox_counts_down_on_every_page()
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        var home = HomeOf(shell);
        var devices = shell.Runs.Devices;
        var busy = ClientText.Format(ClientKey.DeviceWait, DeviceHost.Laptop.Name);
        devices.Selected = Laptop;
        foreach (var page in new[] { ClientKey.HomePage, ClientKey.Pairs, ClientKey.Notices, ClientKey.ActivityTab }) {
            shell.SelectedNavigation = Page(shell, page);
            var due = DateTimeOffset.UtcNow.AddMinutes(5);
            await host.Tell(true, retryAt: due);
            Assert.True(home.CountdownEnabled);
            home.UpdateActivity(due.AddSeconds(-2));
            Assert.Equal(busy + " Retrying in 2 s.", devices.WaitReason);
            home.UpdateActivity(due.AddSeconds(-1));
            Assert.Equal(busy + " Retrying in 1 s.", devices.WaitReason);
            Assert.StartsWith(devices.WaitReason!, devices.Tip);
            home.UpdateActivity(due); // The next message says how it goes on.
            Assert.Equal((busy, false), (devices.WaitReason, home.CountdownEnabled));
            await host.Tell(true, retryAt: due.AddMinutes(1)); // Dropbox asked for more.
            Assert.True(home.CountdownEnabled);
            await host.Tell(true);
            Assert.Null(devices.WaitReason);
            home.UpdateActivity();
            Assert.False(home.CountdownEnabled);
        }
        await host.Tell(true, retryAt: DateTimeOffset.UtcNow.AddMinutes(5));
        shell.WindowShown(false);
        home.UpdateActivity();
        Assert.Equal((null, false), (devices.WaitReason, home.CountdownEnabled));
    }

    /// <summary>One arrival is one refresh of Home: one list of logs for each pair and one read of its first notices, also when pairs came or changed their names. The same report is not taken over again.</summary>
    [Fact]
    public async Task An_arrival_reads_Home_once()
    {
        var logs = new HomeLogs();
        var (shell, host, home) = await LaptopHome(logs);
        using var _1 = shell;
        IStructuredHost pages = shell.Runs.Host;
        int previews = 0;
        home.Notices.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(home.Notices.Reading) && home.Notices.Reading) previews++;
        };
        foreach (var (name, same) in new[] { ("First", false), ("Renamed", false), ("Renamed", true) }) {
            logs.Lists.Clear();
            previews = 0;
            var before = pages.Pairs;
            await host.Arrive(DeviceHost.Laptop with { Pairs = new Dictionary<string, string> { [DeviceHost.PairId] = name, ["other"] = "Other" } }, null,
                DeviceHost.Reported(new DeviceNotice("One.txt", nameof(TextKey.FailSkipped))), new DevicePair("other", "Other", "/", false, false, 0, []));
            Assert.Equal([DeviceHost.PairId, "other"], logs.Lists.Select(q => q.Pair));
            Assert.Equal(1, previews);
            Assert.Equal(same, ReferenceEquals(before, pages.Pairs));
            Assert.Same(pages.Pairs, pages.Pairs);
        }
    }

    /// <summary>A reported reason has its short words with the other device's own word, in the list, its detail and the filter; one without short words has the general one.</summary>
    [Fact]
    public async Task Reported_reasons_never_speak_of_this_device()
    {
        var (shell, host, notices) = await OnNotices();
        using var _1 = shell;
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported([.. Enum.GetNames<TextKey>().Append("ReasonOfANewerApp").Select(code => new DeviceNotice("One.txt", code))]));
        await notices.Load;
        string Words(string code) => notices.ActivityRows.Single(r => r.Target.Item.Code == code).Target.Item.Text!;
        Assert.Equal(["Unreadable on this notebook", "Invalid name", "Notices", "Notices", "Notices"],
            new[] { nameof(TextKey.FailLocalUnreadable), nameof(TextKey.FailNameForbidden), nameof(TextKey.FailNameForbiddenRenamed), nameof(TextKey.RootLocalIdentityChanged), "ReasonOfANewerApp" }.Select(Words));
        var words = notices.ActivityRows.Select(r => r.Target.Item.Text!).Concat(notices.Choices.Reasons.Select(r => r.Label)).ToArray();
        Assert.Contains("Unreadable on this notebook (1)", words);
        Assert.Contains("Notices (1)", words);
        Assert.All(words, w => Assert.False(w.Contains('{') || w.Split(' ').Contains(Massdex.SyncShark.Desktop.Text.DesktopText.Device), w));
    }

    /// <summary>A report is one preview: a full one offers no next page, and its last row says how many notices there are.</summary>
    [Fact]
    public async Task A_full_preview_has_no_next_page()
    {
        var (shell, host, notices) = await OnNotices();
        using var _1 = shell;
        shell.Runs.Devices.Selected = Laptop;
        int full = notices.PageLength;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported([.. Enumerable.Range(0, full).Select(i => new DeviceNotice($"{i}.txt", nameof(TextKey.FailSkipped)))]),
            new DevicePair("beyond", "Beyond", "/", false, true, 3, []));
        await notices.Load;
        Assert.Equal((full + 1, $"First {full} of {full + 3}"), (notices.ActivityRows.Count, notices.ActivityRows[^1].Title));
        Assert.False(notices.MorePages || notices.NextPage.CanExecute(null));
    }

    /// <summary>A switch while Home is hidden ends its pair choice too, and reads nothing for it.</summary>
    [Fact]
    public async Task A_switch_on_Files_ends_the_pair_choice_of_Home()
    {
        var logs = new HomeLogs();
        var (shell, _, _) = await WithDevices(logs.Reader);
        using var _1 = shell;
        shell.SelectedAccountId = DeviceHost.Account;
        var home = HomeOf(shell);
        Assert.True(shell.Runs.Host.Pairs.Count > 1);
        home.SelectedPairId = TestHost.DesignPairId;
        shell.SelectedNavigation = Page(shell, ClientKey.FilesTab);
        int read = logs.Reader.RecentRunsCalls;
        shell.Runs.Devices.Selected = Laptop;
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        Assert.Equal(read, logs.Reader.RecentRunsCalls);
        shell.SelectedNavigation = Page(shell, ClientKey.HomePage);
        Assert.Equal(string.Empty, home.SelectedPairId);
    }

    /// <summary>A read of the device before never reaches the page of the next one.</summary>
    [Fact]
    public async Task A_switch_while_Home_reads_drops_the_old_answer()
    {
        var logs = new HomeLogs { Held = new() };
        var (shell, host, home) = await LaptopHome(logs);
        using var _1 = shell;
        var arrival = host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        Assert.True(arrival.IsCompletedSuccessfully); // A page read never holds the next message.
        Assert.NotEmpty(logs.Lists);
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        logs.Held.SetResult(logs.Logs);
        await arrival;
        Assert.DoesNotContain("Report.txt", Files(home));
        Assert.Empty(logs.Reads);
    }

    /// <summary>A pair of the same ID there and here: neither page keeps the other's card, edit or rows, and the reported one cannot be opened.</summary>
    [Fact]
    public async Task A_reported_pair_with_the_ID_of_one_here_opens_nothing()
    {
        var (shell, host, dialogs) = await WithDevices();
        using var _1 = shell;
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        var page = shell.PairsPage;
        page.Selected = page.Pairs.Single(p => p.Facts.Definition.Id == TestHost.DesignPairId).Facts;
        var card = page.SelectedRow;
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop with { Pairs = new Dictionary<string, string> { [TestHost.DesignPairId] = "Theirs" } }, null, new DevicePair(TestHost.DesignPairId, "Papers", "/", true, false, 0, []));
        var row = Assert.Single(page.Pairs);
        Assert.NotSame(card, row);
        Assert.Equal((null, "Theirs", "Papers"), (page.Selected, row.Facts.Definition.Name, row.Facts.Definition.LocalRoot));
        host.Calls.Clear();
        page.SelectedRow = row;
        page.SelectPair(TestHost.DesignPairId);
        await page.Add.ExecuteAsync(null);
        page.Search = "their";
        Assert.Equal((null, null, "their", 1), (page.Selected, page.SelectedRow, page.Search, page.Pairs.Count));
        page.Search = "nothing";
        Assert.Empty(page.Pairs);
        page.ClearFilters.Execute(null);
        Assert.Equal((1, null), (page.Pairs.Count, page.Selected));
        Assert.Empty(page.Folders.LocalTree.Concat(page.Folders.RemoteTree));
        Assert.DoesNotContain(host.Calls, c => c.StartsWith("pair.") || c.StartsWith("item."));
        Assert.Equal(0, dialogs.DraftQuestions);
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        Assert.DoesNotContain(page.Pairs, p => p.Facts.Definition.Name == "Theirs");
        page.Selected = page.Pairs.Single(p => p.Facts.Definition.Id == TestHost.DesignPairId).Facts;
        Assert.Equal(TestHost.DesignPairId, page.Selected?.Definition.Id);
    }

    /// <summary>Notices of another device: the first ones and, as the last row, of how many, whatever the filter shows; nothing of this device.</summary>
    [Fact]
    public async Task Notices_of_another_device_end_with_how_many_there_are()
    {
        var (shell, host, notices) = await OnNotices();
        using var _1 = shell;
        await notices.Load;
        Assert.True(notices.HasIgnored);
        notices.ShowReadError("local");
        var header = notices.HeaderStatus;
        notices.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(notices.HeaderStatus)) header = notices.HeaderStatus; };
        shell.Runs.Devices.Selected = Laptop;
        Assert.Equal(string.Empty, header); // Neither the count nor the error of this device.
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Folder/One.txt", nameof(TextKey.FailNameForbidden)), new("Two.txt", "Other")) with { Total = 12 },
            new DevicePair("beyond", "Beyond", "/", false, true, 3, []));
        await notices.Load;
        string[] Titles() => notices.ActivityRows.Select(r => r.Title).ToArray();
        Assert.Equal(["One.txt", "Two.txt", "First 2 of 15"], Titles());
        Assert.Equal(("info", "First 2 of 15", false), (notices.ActivityRows[^1].IconName, notices.HeaderStatus, notices.HasIgnored));
        Assert.All(notices.ActivityRows, r => Assert.Equal((null, null, null), (r.OpenPairCommand, r.Actions, r.PathLink)));
        notices.Detail = notices.ActivityRows[^1];
        Assert.Null(notices.Detail);
        notices.Search = "two";
        await notices.Load;
        Assert.Equal(["Two.txt", "First 2 of 15"], Titles());
        notices.SelectedPairId = "beyond";
        await notices.Load;
        Assert.Equal(["First 0 of 3"], Titles());
        Assert.Null(notices.SavesError);
        Assert.False(notices.MorePages || notices.SetActions.Any(a => a.Run.CanExecute(notices.Choices)));
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Folder/One.txt", "Other")));
        await notices.Load;
        Assert.DoesNotContain(notices.ActivityRows, r => r.Note != null);
    }

    /// <summary>An unsaved edit is asked about before a pick, also within the account; Cancel changes nothing.</summary>
    [Fact]
    public async Task A_cancelled_edit_keeps_the_device_and_a_discarded_one_lets_it_change()
    {
        var (shell, host, dialogs) = await WithDevices();
        using var _1 = shell;
        shell.SelectedAccountId = DeviceHost.Account;
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        shell.PairsPage.Selected = shell.PairsPage.Pairs.First().Facts;
        shell.PairsPage.Draft = IgnoreRule.Parse("FileName:pending.txt");
        shell.PairsPage.ErrorMessage = "old";
        var picker = 0;
        shell.Runs.Devices.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DeviceChoice.Selected)) picker++; };
        shell.Runs.Devices.Selected = Laptop;
        Assert.Equal((1, 1, false), (dialogs.DraftQuestions, picker, shell.Runs.Devices.Away));
        Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"), shell.PairsPage.Draft);
        Assert.Equal("old", shell.PairsPage.ErrorMessage);
        Assert.Empty(host.Follows);
        dialogs.DraftAnswer = DraftChoice.Discard;
        string? named = null;
        shell.Runs.Devices.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DeviceChoice.Selected)) named ??= $"{shell.PairsPage.Selected}{shell.PairsPage.ErrorMessage}{shell.PairsPage.Pairs.Count}"; };
        shell.Runs.Devices.Selected = Laptop;
        Assert.True(shell.Runs.Devices.Away);
        Assert.Equal("0", named); // Everything of this device was gone before the new name.
    }

    /// <summary>A tray question still opens while a page that shows another device is in front.</summary>
    [Fact]
    public async Task A_tray_question_opens_over_another_devices_page()
    {
        var (shell, host, dialogs) = await WithDevices();
        using var _1 = shell;
        int pauses = 0;
        host.Answer = (method, input) => input is SetPaused && ++pauses == 1 ? new(ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed) : null;
        shell.Runs.Devices.Selected = Laptop;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported());
        await shell.Tray.PauseResumeCommand.ExecuteAsync(null);
        Assert.True(shell.Runs.Devices.Away);
        Assert.Single(dialogs.Confirmations);
        Assert.Equal(2, pauses);
    }

    /// <summary>Two devices of one name, picked right after each other: only the last one's answers count, also late and lost ones.</summary>
    [Fact]
    public async Task The_last_of_two_devices_of_one_name_wins()
    {
        var twin = new DeviceInfo(DeviceHost.Account, "f00d0000000000000000000000000003", "Laptop", new Dictionary<string, string> { ["twin-pair"] = "Twin pair" });
        var (shell, host, _) = await WithDevices(twin);
        using var _1 = shell;
        var devices = shell.Runs.Devices;
        Assert.Equal(2, devices.Options.Count(o => o.Value.StartsWith("Laptop (")));
        devices.Selected = Laptop;
        var first = host.Output!;
        devices.Selected = (twin.Account, twin.Id);
        await first(System.Text.Json.JsonSerializer.SerializeToElement(new DeviceActivity(DeviceHost.Laptop, DateTimeOffset.Now, [DeviceHost.Reported()]), ApiWire.Json));
        Assert.Equal(twin.Id, devices.Chosen!.Id);
        Assert.Empty(shell.Runs.Host.Pairs);
        await host.Arrive(twin, null, new DevicePair("twin-pair", "D:", "/", true, false, 0, []));
        Assert.Equal(("twin-pair", true), (Assert.Single(shell.Runs.Host.Pairs).Definition.Id, shell.Runs.Host.Pairs.Single().Definition.Rules.Paused));
        Assert.Equal(["Laptop", "f00d0000"], new[] { devices.Chosen.Name, devices.Tip!.Split('(', ')')[1] });
        Assert.Equal([DeviceHost.LaptopId, twin.Id], host.Follows.Select(f => f.Device));
    }

    /// <summary>One follow for the four pages that show a device: only a pick or Refresh asks, and a page without it asks once without following.</summary>
    [Fact]
    public async Task One_follow_serves_the_pages_that_show_the_device()
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        shell.Runs.Devices.Selected = Laptop; // On Home.
        Assert.Equal((true, false), (Assert.Single(host.Follows).Ask, host.Follows[0].Once));
        await host.Arrive(DeviceHost.Laptop);
        foreach (var page in new[] { ClientKey.Pairs, ClientKey.Notices, ClientKey.ActivityTab, ClientKey.HomePage }) shell.SelectedNavigation = Page(shell, page);
        Assert.Single(host.Follows);
        shell.SelectedNavigation = Page(shell, ClientKey.FilesTab);
        Assert.True(host.Following.IsCancellationRequested); // The host finishes the request.
        Assert.Single(host.Follows);
        shell.SelectedNavigation = Page(shell, ClientKey.HomePage);
        Assert.Equal((2, false, false), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
        shell.SelectedNavigation = Page(shell, ClientKey.FilesTab);
        Assert.True(host.Following.IsCancellationRequested && shell.Runs.Devices.Away);
        await shell.Runs.Devices.Refresh.ExecuteAsync();
        Assert.Equal((3, true, true), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
        await host.Arrive(DeviceHost.Laptop);
        Assert.False(host.Following.IsCancellationRequested); // The request can still be on its way to Dropbox.
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        Assert.Equal(3, host.Follows.Count);
        host.End(new(ApiResult.Ok));
        Assert.Equal((4, false, false), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
        shell.WindowShown(false);
        Assert.True(host.Following.IsCancellationRequested);
        shell.WindowShown(true);
        Assert.Equal((5, false), (host.Follows.Count, host.Follows[^1].Ask));
        shell.Runs.Devices.Selected = (string.Empty, string.Empty);
        shell.SelectedNavigation = Page(shell, ClientKey.ConnectionsPage);
        shell.Runs.Devices.Selected = Laptop;
        Assert.Equal((6, true, true), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
        await host.Arrive(DeviceHost.Laptop);
        host.End(new(ApiResult.Ok));
        Assert.Null(shell.Runs.Devices.Message);
        await shell.Runs.Devices.Refresh.ExecuteAsync();
        await host.Arrive(DeviceHost.Laptop);
        host.End(new(ApiResult.Unavailable, Refusal: TextKey.RequestFailed));
        Assert.Equal(7, host.Follows.Count);
        shell.SelectedNavigation = Page(shell, ClientKey.ActivityTab);
        Assert.Equal((8, true, false), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once)); // What was not asked is asked now.
        shell.SelectedNavigation = Page(shell, ClientKey.FilesTab);
        await shell.Runs.Devices.Refresh.ExecuteAsync();
        shell.SelectedNavigation = Page(shell, ClientKey.Notices);
        host.End(new(ApiResult.Partial, Refusal: TextKey.RequestFailed));
        Assert.Equal((9, false), (host.Follows.Count, shell.Runs.Devices.Loading)); // A failed request is never repeated by itself.
        Assert.NotNull(shell.Runs.Devices.Message);
        await shell.Runs.Retry.ExecuteAsync();
        Assert.Equal((10, true, false), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
        shell.Dispose();
        Assert.Equal((10, true), (host.Follows.Count, host.Following.IsCancellationRequested));
    }

    /// <summary>A look that was begun on a page without the device tells its wait to the page opened meanwhile; refused, it stays an error with Retry and does not begin again by itself.</summary>
    [Theory, InlineData(TextKey.OutcomeBusy), InlineData(TextKey.DeviceHistoryOffline), InlineData(TextKey.DeviceHistoryIncomplete)]
    public async Task A_look_that_fails_after_its_page_was_opened_stays_an_error(TextKey problem)
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        var devices = shell.Runs.Devices;
        shell.SelectedNavigation = Page(shell, ClientKey.FilesTab);
        devices.Selected = Laptop;
        Assert.True(Assert.Single(host.Follows).Once);
        shell.SelectedNavigation = Page(shell, ClientKey.Pairs);
        await host.Tell(true, retryAt: DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.StartsWith(ClientText.Format(ClientKey.DeviceWait, DeviceHost.Laptop.Name), devices.WaitReason);
        await host.Tell(null, DeviceHost.Laptop with { Problem = problem }, null, null, DeviceHost.Reported());
        host.End(new(ApiResult.Partial, Refusal: problem));
        Assert.Equal((1, false, null), (host.Follows.Count, devices.Loading, devices.WaitReason));
        Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(problem), devices.Message);
        await shell.Runs.Retry.ExecuteAsync();
        Assert.Equal((2, true, false), (host.Follows.Count, host.Follows[^1].Ask, host.Follows[^1].Once));
    }

    /// <summary>The links of Home keep the device; a pair opened from the tray is one of this device.</summary>
    [Fact]
    public async Task Home_links_keep_the_device_and_the_tray_returns_here()
    {
        var (shell, _) = await LaptopReported();
        using var _1 = shell;
        var home = (Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel)shell.CurrentViewModel!;
        Assert.Equal(DeviceHost.PairId, home.SelectedPairId);
        home.RunsPage.Execute(null);
        Assert.Equal((true, DeviceHost.PairId), (shell.Runs.Devices.Away, shell.Runs.SelectedPair?.PairId));
        await shell.Tray.Notices!.OpenPair!(TestHost.DesignPairId);
        Assert.False(shell.Runs.Devices.Away);
        Assert.Equal(TestHost.DesignPairId, shell.PairsPage.Selected?.Definition.Id);
        Assert.Contains(shell.Runs.PairOptions, p => p.PairId == TestHost.DesignPairId);
    }

    /// <summary>A disconnected account takes its devices with it, also from a list that was still on its way.</summary>
    [Fact]
    public async Task A_disconnected_account_takes_its_devices_along()
    {
        var (shell, host) = await LaptopReported();
        using var _1 = shell;
        var late = new TaskCompletionSource<ApiResult>();
        host.PendingList = late.Task;
        var listing = shell.Runs.Devices.ListAgain.ExecuteAsync();
        host.Disconnected = DeviceHost.Account;
        await shell.Accounts.LoadAccounts();
        Assert.False(shell.Accounts.Names.ContainsKey(DeviceHost.Account));
        Assert.False(shell.Runs.Devices.Away);
        Assert.True(host.Following.IsCancellationRequested);
        late.SetResult(new(ApiResult.Ok, new[] { DeviceHost.Laptop }));
        await listing;
        Assert.Single(shell.Runs.Devices.Options);
        Assert.DoesNotContain(shell.Runs.Host.Pairs, p => p.Definition.Id == DeviceHost.PairId);
    }

    /// <summary>A follow ended by its missing account makes the window read only that account again; the device leaves at once, the pages hold nothing of it and the other account stays.</summary>
    [Fact]
    public async Task A_follow_that_ends_with_the_account_missing_returns_to_this_device_and_clears_its_pages()
    {
        var (shell, host, _) = await WithDevices();
        using var _1 = shell;
        shell.SelectedNavigation = Page(shell, ClientKey.Notices);
        var notices = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel>(shell.CurrentViewModel);
        await notices.Load;
        shell.Runs.Devices.Selected = Laptop;
        await notices.Load;
        await host.Arrive(DeviceHost.Laptop, null, DeviceHost.Reported(new DeviceNotice("Laptop/One.txt", nameof(TextKey.FailNameForbidden))));
        await notices.Load;
        Assert.True(shell.Runs.Devices.Away);
        Assert.Contains(notices.ActivityRows, r => r.Target.Item.Path == "Laptop/One.txt");
        host.Disconnected = DeviceHost.Account;
        var other = shell.Accounts.Names.Keys.Single(id => id != DeviceHost.Account);
        var otherName = shell.Accounts.Names[other];
        var held = new TaskCompletionSource();
        host.HeldAccountAnswer = held.Task;
        host.AccountAsks.Clear();
        host.End(new(ApiResult.Absent, Refusal: TextKey.AccountMissing));
        await notices.Load;
        Assert.False(shell.Runs.Devices.Away);
        Assert.Equal([DeviceHost.Account], host.AccountAsks);
        Assert.False(shell.Accounts.Names.ContainsKey(DeviceHost.Account));
        Assert.Equal(otherName, shell.Accounts.Names.GetValueOrDefault(other));
        Assert.True(host.Following.IsCancellationRequested);
        Assert.DoesNotContain(shell.Runs.Host.Pairs, p => p.Definition.Id == DeviceHost.PairId);
        Assert.DoesNotContain(notices.ActivityRows, r => r.Target.Item.Path == "Laptop/One.txt");
        held.SetResult();
    }

    /// <summary>A follow that ends offline keeps the chosen device and what it reported; the account read is not asked for.</summary>
    [Fact]
    public async Task A_follow_that_ends_offline_keeps_the_chosen_device_and_its_report()
    {
        var (shell, host) = await LaptopReported(new DeviceNotice("Laptop/One.txt", nameof(TextKey.FailNameForbidden)));
        using var _1 = shell;
        host.Disconnected = DeviceHost.Account;
        host.End(new(ApiResult.Unavailable, Refusal: TextKey.DeviceHistoryOffline));
        Assert.True(shell.Runs.Devices.Away);
        Assert.Equal(DeviceHost.LaptopId, shell.Runs.Devices.Chosen!.Id);
        Assert.Contains(shell.Runs.Host.Pairs, p => p.Definition.Id == DeviceHost.PairId);
        Assert.True(shell.Accounts.Names.ContainsKey(DeviceHost.Account));
        Assert.False(shell.Runs.Devices.Loading);
        Assert.NotNull(shell.Runs.Devices.Message);
    }

    /// <summary>Only transitions at the shell seam are recorded, including denied transitions.</summary>
    [Fact]
    public async Task Navigation_records_each_different_target_request_once()
    {
        var root = System.IO.Directory.CreateTempSubdirectory();
        try {
            var host = TestHost.CreateHost();
            using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
            await shell.LoadAsync();
            using var log = global::SyncShark.Cli.Shared.LogFiles.OpenApp(root.FullName);
            var home = shell.SelectedNavigation!;
            var activity = shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
            shell.SelectedNavigation = home;
            activity.IsEnabled=false; shell.SelectedNavigation=activity;
            Assert.Same(home.ViewModel,shell.CurrentViewModel);
            activity.IsEnabled=true; shell.SelectedNavigation=activity;
            shell.SelectedNavigation=activity; await shell.RefreshAsync();
            var directory=global::SyncShark.Core.Contracts.ResourceNames.LogDirectory(root.FullName);
            log.Dispose();
            var lines=System.IO.File.ReadAllLines(Assert.Single(System.IO.Directory.GetFiles(directory)));
            Assert.Equal(2,lines.Length);
            Assert.All(lines,line=>Assert.EndsWith("\tNavigate\t"+shell.Runs.GetType().Name+"\t\tRequested",line));
        } finally { root.Delete(true); }
    }

    /// <summary>An account chosen in the header, or All Accounts there or in Files, leaves one line without a name. The same account, a choice that the
    /// draft question refuses, and an account that is gone leave none.</summary>
    [Fact]
    public async Task An_account_chosen_leaves_one_line_when_the_choice_took_effect()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService { ConfirmResult = true };
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),dialogs,new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync(); await shell.Accounts.LoadAccounts();
        var files = shell.Navigation.Select(n=>n.ViewModel).OfType<Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel>().Single();
        async Task<string[]> Lines(Func<Task> act)
        {
            using var log = new FailureLog(); await act();
            return log.Lines().Select(l=>l.Split('\t')).Where(f=>f[2]==global::SyncShark.Cli.Shared.LogFiles.Navigate).Select(f=>f[3]+" "+f[4]).ToArray();
        }
        Task Choose(string id) { shell.SelectedAccountId = id; return Task.CompletedTask; }
        Assert.Equal(["Account "],await Lines(()=>Choose(TestHost.WorkAccountId))); Assert.Equal(TestHost.WorkAccountId,shell.SelectedAccountId);
        Assert.Empty(await Lines(()=>Choose(TestHost.WorkAccountId)));
        shell.PairsPage.SelectPair(host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId).Definition.Id);
        shell.PairsPage.Draft = IgnoreRule.Parse("FileName:pending.txt");
        Assert.Empty(await Lines(()=>Choose(""))); Assert.Equal(TestHost.WorkAccountId,shell.SelectedAccountId); Assert.Equal(1,dialogs.DraftQuestions);
        await shell.PairsPage.Discard.ExecuteAsync();
        Assert.Equal(["Account "],await Lines(()=>files.Go.ExecuteAsync(files.AccountsRoot))); Assert.Empty(shell.SelectedAccountId);
        shell.SelectedAccountId = TestHost.WorkAccountId;
        Assert.Empty(await Lines(()=>shell.Accounts.Disconnect.ExecuteAsync(TestHost.WorkAccountId))); Assert.Empty(shell.SelectedAccountId);
    }

    /// <summary>Notifications received during a status read must coalesce without losing the final idle state.</summary>
    [Fact]
    public async Task Status_burst_during_a_read_needs_only_one_followup_to_show_idle() {
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Compare)};
        var commands=new StatusPairsHost(new([a])); commands.Set(a);
        var client=TestHost.CreateHost(); var proxy=new TestHostProxy(client); var status=await client.GetStatusAsync(default);
        using var shell=new ShellViewModel(proxy,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),commands);
        await shell.LoadAsync(); shell.WindowShown(true);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int reads=0,active=0,peak=0,light=0;
        commands.Sent=o=>{if(o is PairId) Interlocked.Increment(ref light);};
        proxy.StatusHook=async _=>{var rows=commands.Pairs.ToArray(); var n=++reads; peak=Math.Max(peak,++active); if(n==1) await release.Task; active--; return status with {Pairs=rows};};
        var first=shell.RefreshAsync(); foreach(var kind in new[]{global::SyncShark.Core.Contracts.PairActivityKind.Apply,global::SyncShark.Core.Contracts.PairActivityKind.Idle}) {
            commands.Set(a with {Activity=new(kind)}); commands.Signal();
        }
        Assert.Equal(1,reads); release.SetResult(); await first; Assert.Equal(2,reads); Assert.Equal(1,peak); Assert.Equal(0,light);
        var home=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        Assert.Equal(global::SyncShark.Core.Contracts.PairActivityKind.Idle,home.Selected!.Activity?.Kind); Assert.NotNull(home.Card);
    }

    /// <summary>The Moves link on Home filters Activity by moves for the pair shown there until the user picks another filter.</summary>
    [Theory, InlineData(""), InlineData(TestHost.TeamPairId)]
    public async Task Home_moves_link_sets_the_operation_filter_until_an_independent_filter_change(string pair)
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands);
        await shell.LoadAsync();
        var home = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        home.Period = "SevenDays"; home.SelectedPairId = pair;
        await home.OpenCount.ExecuteAsync(home.Counts.Single(count => count.Label == ClientText.Get(ClientKey.HomeMoves)).Category);
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(pair, shell.Runs.SelectedPair!.PairId);
        Assert.Equal("SevenDays", shell.Runs.Period);
        Assert.Equal(3, shell.Runs.OperationCategory);
        shell.Runs.Search = "notes";
        Assert.Null(shell.Runs.OperationCategory);
    }

    private sealed class FailingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public bool Fail { get; set; }
        public override Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement,Task> output, CancellationToken ct) =>
            Host.StreamAsync(method, input, output, ct);
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) => Fail ? throw new System.IO.IOException("pipe closed") : Host.Call(method, input, ct);
    }

    [Fact]
    public async Task Explorer_history_in_another_account_asks_once_and_reads_only_the_requested_pair()
    {
        var host = TestHost.CreateHost(); var reader = new TestHostProxy(host);
        var dialogs = new RecordingDialogService { DraftAnswer = DraftChoice.Save };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),dialogs,new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var personal = host.Commands.Pairs.First(p => p.Definition.ConnectionId != TestHost.WorkAccountId).Definition.Id;
        var work = host.Commands.Pairs.First(p => p.Definition.ConnectionId == TestHost.WorkAccountId).Definition.Id;
        shell.SelectedAccountId = TestHost.WorkAccountId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs); // Activity on all of Work's pairs
        reader.ActivityCalls.Clear();
        await shell.ShowItemHistory(personal, "notes.txt", false);
        Assert.Empty(shell.SelectedAccountId);
        Assert.Equal(personal, shell.Runs.SelectedPair!.PairId);
        Assert.Equal(personal, Assert.Single(reader.ActivityCalls).Pair); // no unfiltered read first

        shell.SelectedAccountId = TestHost.WorkAccountId;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(work);
        shell.PairsPage.Draft = IgnoreRule.Parse("FileName:pending.txt");
        var asked = dialogs.DraftQuestions; var hold = new TaskCompletionSource(); host.Commands.HoldReplies = hold.Task; reader.ActivityCalls.Clear();
        var opening = shell.ShowItemHistory(personal, "notes.txt", false);
        Assert.Equal(TestHost.WorkAccountId, shell.SelectedAccountId); Assert.Same(shell.PairsPage, shell.CurrentViewModel); Assert.Empty(reader.ActivityCalls); // nothing moves while Save is held
        hold.SetResult(); host.Commands.HoldReplies = null; await opening;
        Assert.Equal(asked + 1, dialogs.DraftQuestions);
        Assert.Empty(shell.SelectedAccountId); Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(personal, Assert.Single(reader.ActivityCalls).Pair);
    }

    [Fact]
    public async Task A_failed_save_while_opening_a_pair_from_an_activity_row_is_shown()
    {
        var host = TestHost.CreateHost(); var released = new FailingHost(host.Commands);
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService { DraftAnswer = DraftChoice.Save },new RecordingExternalActions(),released);
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        var row = shell.Runs.Runs.First(r => r.OpenPairCommand != null);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.PairsPage);
        shell.PairsPage.SelectPair(host.Commands.Pairs.First(p => p.Definition.Id != row.Line.Pair).Definition.Id);
        shell.PairsPage.Draft = IgnoreRule.Parse("FileName:pending.txt");
        released.Fail = true;
        await row.OpenPairCommand!.ExecuteAsync();
        Assert.Same(shell.PairsPage, shell.CurrentViewModel);
        Assert.Equal("pipe closed", shell.PairsPage.ErrorMessage);
        Assert.Equal(IgnoreRule.Parse("FileName:pending.txt"), shell.PairsPage.Draft);
    }

    /// <summary>An unchanged status refresh must not reopen Activity.</summary>
    [Fact]
    public async Task Activity_opens_at_start_not_on_navigation_or_unchanged_status()
    {
        var host = TestHost.CreateHost(); var reader = new TestHostProxy(host);
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var homeReads = reader.ActivityCalls.Count;
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        var activityReads = reader.ActivityCalls.Count;
        Assert.Equal(1,homeReads);
        Assert.Equal(homeReads,activityReads);
        await shell.RefreshAsync(); Assert.Equal(activityReads, reader.ActivityCalls.Count);
    }

    /// <summary>Only a targeted Home link should restart an unchanged, settled Activity query.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Activity_return_reuses_populated_and_exhausted_history(bool empty)
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        var lists = 0;
        reader.ListLogsHook = (q,ct) => { lists++; return reader.Inner.ListLogsAsync(q,ct); };
        await shell.LoadAsync();
        var home = shell.SelectedNavigation;
        var activity = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = activity;
        if (empty) {
            shell.Runs.SelectPair(TestHost.DesignPairId);
            shell.Runs.Search = "no-matching-history-item";
            Assert.Null(shell.Runs.ReadError);
        }
        Assert.False(shell.Runs.Reading);
        Assert.Equal(empty, shell.Runs.Runs.Count == 0);
        Assert.Equal(0, lists);
        Assert.Equal(0, reader.HistoryReads);
        var requests = reader.ActivityCalls.Count;
        Assert.True(requests > 0);
        var rows = shell.Runs.Runs.ToArray();
        shell.SelectedNavigation = home;
        lists = 0;
        var pages = reader.HistoryReads;
        shell.SelectedNavigation = activity;
        Assert.Equal((0, 0), (lists, reader.HistoryReads - pages));
        Assert.Equal(requests, reader.ActivityCalls.Count);
        Assert.Equal(rows, shell.Runs.Runs);
        Assert.False(shell.Runs.Reading);
    }

    /// <summary>One request replaces the old Activity scope without changing the account or Files folder.</summary>
    [Theory, InlineData(""), InlineData(TestHost.WorkAccountId)]
    public async Task Activity_by_name_opens_with_the_complete_selection(string account)
    {
        var reader = new TestHostProxy(TestHost.CreateHost());
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        await shell.LoadAsync();
        shell.SelectedAccountId = account;
        await shell.ShowItemHistory(TestHost.DesignPairId, "old.txt", false);
        var runs = shell.Runs;
        runs.Choices.Operations.First().Selected = true;
        runs.Choices.FileTypes.First().Selected = true;
        runs.OperationCategory = global::SyncShark.Cli.Shared.RunHistory.Move;
        var entry = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
        shell.SelectedNavigation = entry;
        var files = (Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel)entry.ViewModel;
        files.Visit(new(TestHost.WorkAccountId, "Parent"));
        var place = files.Current;
        files.Selection([new(new("Sample.txt", false), place.Path)]);
        reader.ActivityCalls.Clear();
        await files.RowActions.Single(a => a.Label == "Search Activity by Name").Command.ExecuteAsync();
        Assert.Same(runs, shell.CurrentViewModel);
        Assert.Equal(account, shell.SelectedAccountId);
        Assert.Equal(place, files.Current);
        var request = Assert.Single(reader.ActivityCalls);
        Assert.Equal(ActivityRead.Open, request.Action);
        Assert.Equal(account, request.Account ?? "");
        Assert.Null(request.Pair);
        Assert.Null(request.Device);
        var query = request.Query;
        Assert.Equal(("Sample.txt", ActivityFilter.AllActivity), (query.Search, query.Show));
        Assert.Equal(ActivityFilter.Bounds(DateTime.Today, runs.RetentionDays), (query.Since, query.Until));
        Assert.Null(query.Path);
        Assert.Null(query.Category);
        Assert.Empty(query.Operations);
        Assert.Empty(query.Types);
        Assert.Equal(ActivityFilter.ThirtyDays, runs.Period);
    }

    /// <summary>Reopening the same search reuses the page, but not its old detail panel.</summary>
    [Fact]
    public async Task Activity_by_name_closes_detail_even_when_the_selection_is_unchanged()
    {
        var reader = new TestHostProxy(TestHost.CreateHost());
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), reader);
        await shell.LoadAsync();
        var entry = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel);
        shell.SelectedNavigation = entry;
        var files = (Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel)entry.ViewModel;
        files.Visit(new(TestHost.WorkAccountId, "Folder"));
        files.Selection([new(new(FakeStrings.Get("SampleBrandGuide"), false), "Folder")]);
        var action = files.RowActions.Single(a => a.Label == ClientText.Get(ClientKey.FilesSearchActivity));
        await action.Command.ExecuteAsync();
        shell.Runs.Detail = shell.Runs.Runs.First();
        shell.SelectedNavigation = entry;
        Assert.NotNull(shell.Runs.Detail);
        reader.ActivityCalls.Clear();
        await action.Command.ExecuteAsync();
        Assert.Null(shell.Runs.Detail);
        Assert.Empty(reader.ActivityCalls);
    }

    /// <summary>View all is an explicit query even when the selected pair already matches Activity.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Activity_return_from_Home_view_all_refreshes_the_target(bool all)
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        var lists = new List<string>();
        reader.ListLogsHook = (q,ct) => { lists.Add(q.Pair); return host.ListLogsAsync(q,ct); };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        var home = shell.SelectedNavigation!;
        var page = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(home.ViewModel);
        page.SelectedPairId = all ? PairOption.All.PairId : TestHost.DesignPairId;
        await page.RunsPage.ExecuteAsync();
        shell.Runs.Search = "no-matching-history-item";
        shell.SelectedNavigation = home;
        reader.ActivityCalls.Clear();
        lists.Clear();
        await page.RunsPage.ExecuteAsync();
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        Assert.Equal(page.SelectedPairId, shell.Runs.SelectedPair!.PairId);
        Assert.Empty(shell.Runs.Search);
        Assert.NotEmpty(shell.Runs.Runs);
        Assert.Empty(lists);
        Assert.Equal(all ? null : TestHost.DesignPairId, Assert.Single(reader.ActivityCalls).Pair);
    }

    /// <summary>A hidden rotation warms both logs before navigation, without a growth or click read.</summary>
    [Fact]
    public async Task Activity_return_merges_a_log_rotated_while_hidden()
    {
        var host = TestHost.CreateHost();
        var reader = new TestHostProxy(host);
        var status = await host.GetStatusAsync(default);
        var pair = TestHost.Pair(status,TestHost.DesignPairId) with { CurrentLog = "first" };
        reader.StatusHook = _ => Task.FromResult(status with { Pairs = [pair] });
        reader.WatchHook = (_, ct) => new TaskCompletionSource<ApiResult>().Task.WaitAsync(ct);
        var logs = new List<string> { "first" };
        var reads = new List<string>();
        reader.ActivityRequestHook = (q, _) => {
            var log = q.Growth?.Log ?? pair.CurrentLog!;
            reads.Add(log);
            var ids = logs.AsEnumerable().Reverse().ToArray();
            var rows = ids.Select(id => new HistoryRow(new(1, pair.Definition.Id, id, DateTimeOffset.Now,
                new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "Upload", id, "", "Remote")) { RecordStart = 0, RecordEnd = 1 }, null, pair.Definition.Name));
            var next = q with { Action = ActivityRead.Older, Growth = null,
                Anchor = ids.Select(id => new HistoryKey(pair.Definition.Id, id, 0, 1)).ToArray(),
                Positions = ids.Select(id => new HistoryPosition(pair.Definition.Id, id, 1, 0, 1, Current: id == log)).ToArray() };
            return Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage(rows.ToArray(), next, false)));
        };
        using var shell = new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync();
        shell.WindowShown(true);
        var home = shell.SelectedNavigation;
        var activity = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        shell.SelectedNavigation = activity;
        Assert.Equal("first",Assert.Single(shell.Runs.Runs).Line.Log);
        shell.SelectedNavigation = home;
        logs.Add("second");
        pair = pair with { CurrentLog = "second" };
        await shell.RefreshAsync();
        shell.SelectedNavigation = activity;
        Assert.Equal([ActivityRead.Open,ActivityRead.Open],reader.ActivityCalls.Select(q=>q.Action));
        Assert.Equal(["first","second"],reads);
        Assert.Equal(["first","second"],shell.Runs.Runs.Select(row => row.Line.Log).Order());
        Assert.False(shell.Runs.Snapshot);
    }

    /// <summary>Home history is read only while Home is visible.</summary>
    [Fact]
    public async Task Tray_start_reads_no_Home_history_and_leaving_Home_cancels_a_pending_count()
    {
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host);
        using var shell=new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),reader);
        await shell.LoadAsync(); var entry=shell.SelectedNavigation!;
        var home=Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(entry.ViewModel);
        var page=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new List<CancellationToken>();
        var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(home.Progress) && home.Progress.Length==0) finished.TrySetResult(); };
        reader.ReadPageHook=(_,ct)=>{started.Add(ct);return page.Task.WaitAsync(ct);};
        home.PreviewCapacity=1; Assert.Empty(started); Assert.Equal(0,reader.HistoryReads); shell.WindowShown(true);
        var leaving=Assert.Single(started); var solo=new List<bool>(); reader.ActivityRequestHook=(q,ct)=>{solo.Add(leaving.IsCancellationRequested);return host.Call(HostMethods.For<ActivityRequest>(),q,ct);};
        shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Runs);
        Assert.True(leaving.IsCancellationRequested);
        Assert.Empty(solo);
        reader.ActivityRequestHook=null;
        await shell.RefreshAsync(); shell.SelectedNavigation=entry;
        Assert.False(started[^1].IsCancellationRequested);
        page.SetResult(new(ApiResult.Ok,new LinePage([new(DateTimeOffset.Now,new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload","entry","","Remote"))],1,null)));
        await finished.Task; Assert.True(home.Counts[0].Count>0);
    }

    [Fact]
    public async Task The_first_status_read_fills_both_screens_and_leaves_connecting()
    {
        var (_, shell) = Create();

        await shell.LoadAsync();

        Assert.False(shell.IsConnecting);
        Assert.False(shell.ShowConnectionPanel);
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>(shell.CurrentViewModel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.Equal(6, shell.Navigation.Count);
        Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Files.FilesViewModel>(shell.Navigation[3].ViewModel);
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task The_sidebar_switches_between_the_two_screens()
    {
        var (_, shell) = Create();
        await shell.LoadAsync();

        shell.SelectedNavigation = shell.Navigation.Single(entry => entry.ViewModel == shell.Runs);

        Assert.IsType<RunsViewModel>(shell.CurrentViewModel);
        Assert.Same(shell.Runs, shell.SelectedNavigation!.ViewModel);
    }

    [Fact]
    public async Task A_confirmed_absent_host_shows_the_start_panel_and_clears_pairs()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Sync Shark Isn't Running", shell.ConnectionTitle);
        Assert.True(shell.ShowStartButton);
        Assert.Empty(shell.Runs.PairOptions);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Starting_the_host_returns_the_screens()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.NotRunning);
        await shell.LoadAsync();

        await shell.StartHostCommand.ExecuteAsync();

        Assert.False(shell.ShowConnectionPanel);
        Assert.Equal(4, shell.PairsPage.Pairs.Count());
        Assert.True(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task A_startup_refusal_is_a_banner_and_the_tray_is_red()
    {
        var (host, shell) = Create();
        host.SetReachability(HostReachability.Ok,
            "The host refused startup: the state file is damaged.", true);

        await shell.LoadAsync();

        Assert.True(shell.HasBanner);
        Assert.Equal("The host refused startup: the state file is damaged.", shell.BannerText);
        Assert.Equal(TrayState.Refused, shell.Tray.State);
    }

    [Fact]
    public async Task An_incompatible_host_shows_the_plain_message_and_no_actions()
    {
        var (host, shell) = Create();
        host.SetCompatibility(HostCompatibility.Incompatible, "Version mismatch.");

        await shell.LoadAsync();

        Assert.True(shell.ShowConnectionPanel);
        Assert.Equal("Incompatible Versions", shell.ConnectionTitle);
        Assert.Equal("Version mismatch.", shell.ConnectionDetail);
        Assert.False(shell.IsInteractionEnabled);
    }

    [Fact]
    public async Task Confirmed_absence_sends_nothing_before_the_explicit_start()
    {
        var host = new FakeHostClient(FakeHostScenario.HostNotRunning);
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync(); Assert.Equal(0, host.Commands.Sends); Assert.True(shell.ShowStartButton);
        await shell.StartHostCommand.ExecuteAsync(); Assert.True(host.Commands.Present); Assert.True(shell.IsInteractionEnabled);
        Assert.Equal(2, host.Commands.Sends); // One account read and one warm Activity Open, only after the host is usable.
    }

    /// <summary>Accounts are read once at cold open and once each time the host becomes usable again, never on a plain reread.</summary>
    [Fact]
    public async Task Accounts_are_read_once_when_the_host_becomes_usable()
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        await shell.LoadAsync();
        Assert.Equal(1, accounts.Reads);
        await shell.RefreshAsync();
        Assert.Equal(1, accounts.Reads);
        proxy.StatusHook = _ => Task.FromResult<StatusRead>(new(new("ok"), new("fixture", ApiWire.Version, [], "starting", null, 0), []));
        await shell.RefreshAsync();
        Assert.False(shell.IsInteractionEnabled);
        proxy.StatusHook = null;
        await shell.RefreshAsync();
        Assert.True(shell.IsInteractionEnabled);
        Assert.Equal(2, accounts.Reads);
    }

    /// <summary>A held account read never holds the status loop: a later status still applies at once.</summary>
    [Fact]
    public async Task A_held_account_read_does_not_hold_a_later_status()
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        await shell.LoadAsync();
        var ready = await proxy.Inner.GetStatusAsync(CancellationToken.None);
        StatusRead starting = new(new("ok"), new("fixture", ApiWire.Version, [], "starting", null, 0), []);
        proxy.StatusHook = _ => Task.FromResult(starting);
        await shell.RefreshAsync();
        var hold = accounts.HoldNext();
        proxy.StatusHook = _ => Task.FromResult(ready);
        var usable = shell.RefreshAsync();
        proxy.StatusHook = _ => Task.FromResult(starting);
        var later = shell.RefreshAsync();
        Assert.True(later.IsCompleted);
        Assert.False(shell.IsInteractionEnabled);
        hold.SetResult(); await usable; await later;
    }

    /// <summary>Connections opens while Dropbox still answers, and the next page opens on the first click.</summary>
    [Fact]
    public async Task A_held_account_read_does_not_hold_navigation()
    {
        using var shell = CreateAccountShell(out _, out var accounts);
        await shell.LoadAsync();
        var hold = accounts.HoldNext();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Accounts);
        Assert.Same(shell.Accounts, shell.CurrentViewModel);
        Assert.True(shell.Accounts.Reading);
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        Assert.Same(shell.Runs, shell.CurrentViewModel);
        hold.SetResult();
    }

    /// <summary>Activity, Notices and the tray list take their page length from the settings the app has loaded.</summary>
    [Fact]
    public async Task Pages_are_as_long_as_the_loaded_settings_say()
    {
        var host = TestHost.CreateHost();
        var commands = new ReleasedCommandHost([TestHost.Pair("a","Pair A",@"C:\A","/A","account"), TestHost.Pair("b","Pair B",@"C:\B","/B","account")]);
        commands.Items("a").Add(TestHost.Notice("Busy","one.txt",null)); commands.Items("b").Add(TestHost.Notice("Busy","two.txt",null));
        var settings = global::SyncShark.Core.Contracts.SettingsParser.Load() with { StoragePageSize = 1, LogRetentionDays = 3 };
        using var runs = new Massdex.SyncShark.Desktop.ViewModels.Runs.RunsViewModel(new SynchronousDispatcher(),host, new RecordingExternalActions(), settings: settings) { Show = "AllActivity", Period = "ThirtyDays" };
        await runs.ApplyPairsAsync(host.Pairs,true,requestedPair: TestHost.DesignPairId);
        Assert.Single(runs.Runs); Assert.Equal(3,runs.RetentionDays);
        var notices = new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel(commands,new RecordingDialogService(), new RecordingExternalActions(), settings: settings);
        notices.Refresh(); await notices.Load;
        Assert.Single(notices.ActivityRows); Assert.True(notices.MorePages);
        // The notices that Home and the tray show, too.
        using var shell = new ShellViewModel(host,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),commands,settings: settings);
        foreach (var preview in new[] { shell.Navigation.Select(n => n.ViewModel).OfType<Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel>().Single().Notices, shell.Tray.Notices! })
            Assert.Equal(1,preview.PageLength);
        using var tray = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(host,new SynchronousDispatcher(),host,() => {},_ => Task.CompletedTask,() => {}, new RecordingDialogService(), new RecordingExternalActions(), settings: settings) { Show = "AllActivity", Period = "ThirtyDays" };
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host),false,true); tray.SetFeedOpen(true);
        Assert.Single(tray.Activity.Cast<object>());
    }

    /// <summary>A replacement row with the same count needs one page read, not a replay of the lost click.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task A_usable_snapshot_reconciles_Notices_once_with_or_without_a_painted_drop(bool lostReply)
    {
        using var shell = CreateAccountShell(out var proxy, out var accounts);
        var host = (FakeHostClient)proxy.Inner;
        var id = host.Commands.Pairs.First().Definition.Id;
        var rows = host.Commands.Items(id);
        rows.Clear();
        rows.Add(TestHost.Notice("Busy", "old.txt", null));
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel is Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel);
        var notices = Assert.IsType<Massdex.SyncShark.Desktop.ViewModels.Notices.NoticesViewModel>(shell.CurrentViewModel);
        notices.SelectedPairId=id; await notices.Load;
        Assert.Equal("old.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        var before = accounts.NoticePages;
        if (!lostReply) {
            proxy.StatusHook = _ => Task.FromResult(StatusRead.Installing);
            await shell.RefreshAsync();
        }
        var discovery = new TaskCompletionSource<StatusRead>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.StatusHook = _ => discovery.Task;
        var recovery = shell.RefreshAsync();
        if (lostReply) {
            await notices.Ignore.ExecuteAsync(notices.Choices);
            Assert.Equal(1, accounts.Sends);
            host.Commands.Present = true;
        }
        Assert.Equal(before, accounts.NoticePages);
        rows[0] = TestHost.Notice("Busy", "replacement.txt", null);
        discovery.SetResult(await host.GetStatusAsync(default));
        await recovery;
        await notices.Load;
        Assert.Equal("replacement.txt", Assert.Single(notices.ActivityRows).Target.Item.Path);
        await shell.RefreshAsync();
        await notices.Load;
        Assert.Equal(before + 1, accounts.NoticePages);
        Assert.Equal(lostReply ? 1 : 0, accounts.Sends);
    }

    private static ShellViewModel CreateAccountShell(out TestHostProxy proxy, out AccountReads accounts)
    {
        var host = TestHost.CreateHost();
        proxy = new TestHostProxy(host);
        accounts = new AccountReads(host.Commands);
        return new ShellViewModel(proxy, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), accounts);
    }

    // Counts account reads; a held read takes its reply at once and returns it only when its gate opens.
    private sealed class AccountReads(ReleasedCommandHost inner) : IStructuredHost
    {
        private readonly Queue<TaskCompletionSource> holds = new();
        public int Reads { get; private set; }
        internal int NoticePages { get; private set; }
        internal int Sends { get; private set; }
        /// <summary>Drop the original host before discovery returns; count attempts independently of reads.</summary>
        public Func<string, object, CancellationToken, Task<ApiResult>> BindNoticeAction() =>
            (_, _, _) => { Sends++; inner.Present = false; return Task.FromResult(new ApiResult(ApiResult.Unknown)); };
        public string? UnavailableReason => inner.UnavailableReason;
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public IReadOnlyCollection<PairInfo> Pairs => inner.Pairs;
        public TaskCompletionSource HoldNext() { var gate = new TaskCompletionSource(); holds.Enqueue(gate); return gate; }
        public Task<ApiResult> StreamAsync<T>(string method, T input, Func<System.Text.Json.JsonElement, Task> output, CancellationToken ct) => inner.StreamAsync(method, input, output, ct);
        public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is ItemList { GroupBy: null, After: null }) NoticePages++;
            var reply = await inner.Call(method, input, ct);
            if (input is AccountList) { Reads++; if (holds.TryDequeue(out var gate)) await gate.Task; }
            return reply;
        }
    }

    private static (FakeHostClient Host, ShellViewModel Shell) Create()
    {
        var host = TestHost.CreateHost();
        var shell = new ShellViewModel(host, new SynchronousDispatcher(),
            new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        return (host, shell);
    }
}
