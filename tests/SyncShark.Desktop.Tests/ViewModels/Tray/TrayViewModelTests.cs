using Massdex.SyncShark.Desktop.ViewModels.Notices;
using Massdex.SyncShark.Desktop.ViewModels.Tray;
using LogLine = SyncShark.Core.Contracts.LogLine;
using RunHistory = SyncShark.Cli.Shared.RunHistory;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Tray;

/// <summary>The tray view model: one state, pair rows, outcomes, live activity and reachability.</summary>
[Collection(nameof(WpfCollection))]
public sealed class TrayViewModelTests(WpfTestApp wpf)
{
    [Fact]
    public async Task Working_tooltip_uses_the_active_snapshot_even_outside_the_selected_account()
    {
        var (host, tray) = await CreateAsync();
        var status = await TestHost.ReadStatusAsync(host);
        var pair = TestHost.Pair("id", "Pair A", @"C:\Pair", "/Pair", "account") with {
            Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload, ReadPath: "Reports/Example.txt", PlannedChanges: 12, ProcessedChanges: 2) };
        tray.ApplyStatus(status with {Pairs = [pair]}, false, true, []);
        Assert.Equal("Sync Shark - Uploading Example.txt", tray.Tooltip);
        tray.ApplyStatus(status with {Pairs = [pair with {Activity=null, Phase="Acting"}]}, false, true);
        Assert.Equal(ClientText.Format(ClientKey.SyncSharkTrayFormat,ClientText.Get(ClientKey.HomeLiveUnavailable)),tray.Tooltip);
    }

    [Fact]
    public async Task A_pair_waiting_for_Dropbox_is_shown_waiting_not_working()
    {
        var (host, tray) = await CreateAsync();
        var status = await TestHost.ReadStatusAsync(host);
        var pair = TestHost.Pair("id", "Pair A", @"C:\Pair", "/Pair", "account") with { Running = true, Phase = "Acting",
            Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.WaitForDropbox) };
        tray.ApplyStatus(status with {Pairs = [pair]}, false, true);
        Assert.Equal(ClientText.Get(ClientKey.ActivityWaitTitle), Assert.Single(tray.Pairs).StateText);
    }

    [Fact]
    public async Task Status_builds_the_pair_rows_and_the_state()
    {
        var (_, viewModel) = await CreateAsync();

        Assert.Equal(4, viewModel.Pairs.Count);
        Assert.Equal(TrayState.NeedsAttention, viewModel.State);
        Assert.Equal("Sync Shark - Needs attention", viewModel.Tooltip);
        Assert.True(viewModel.CanAct);
    }

    [Fact]
    public async Task Bell_hides_only_for_known_zero_and_returns_to_activity()
    {
        var (host,tray) = await CreateAsync();
        var status = await TestHost.ReadStatusAsync(host);
        Assert.True(tray.NoticeCount > 0);
        tray.ToggleNotices.Execute(null); Assert.True(tray.ShowingNotices);
        tray.ToggleNotices.Execute(null); Assert.False(tray.ShowingNotices);
        status = status with { Pairs = status.Pairs.Select(p => p with { Notices = null }).ToArray() };
        tray.ApplyStatus(status,false,true); Assert.Null(tray.NoticeCount); Assert.True(tray.BellVisible);
        tray.ToggleNotices.Execute(null);
        status = status with { Pairs = status.Pairs.Select(p => p with { Notices = 0 }).ToArray() };
        tray.ApplyStatus(status,false,true); Assert.False(tray.BellVisible); Assert.False(tray.ShowingNotices);
    }

    [Fact]
    public async Task Retained_rows_use_the_event_day_and_filter_by_path()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q,_) => Runs.RunsViewModelTests.Page(q,
            [new(DateTimeOffset.Now,new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"copy","sample.txt","","ok"))]) };
        using var tray = new TrayViewModel(proxy,new SynchronousDispatcher(),proxy,()=>{},_ => Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host),false,true);
        tray.SetFeedOpen(true);
        Assert.NotEmpty(tray.Activity.Cast<object>());
        Assert.Equal(DateTime.Today,Assert.IsAssignableFrom<System.Windows.Data.CollectionViewGroup>(Assert.Single(tray.Activity.Groups!)).Name);
        tray.Search = "missing.txt"; Assert.Empty(tray.Activity.Cast<object>());
        tray.Search = "sample.txt"; Assert.NotEmpty(tray.Activity.Cast<object>());
        tray.Choices.FileTypes.Single(f=>f.Label=="Code/text").Selected=true;
        Assert.NotEmpty(tray.Activity.Cast<object>());
        tray.Choices.Operations.Single(f=>f.Label=="Upload").Selected=true;
        Assert.Empty(tray.Activity.Cast<object>()); Assert.True(tray.FilterActive);
        tray.ClearFilters.Execute(null); Assert.NotEmpty(tray.Activity.Cast<object>()); Assert.False(tray.FilterActive);
    }

    /// <summary>The tray retains the pair's Repair outcome independently of the Home card.</summary>
    [Fact]
    public async Task Each_pair_row_shows_its_own_repair_and_state()
    {
        var (_, viewModel) = await CreateAsync();
        var team = viewModel.Pairs.Single(pair => pair.PairId == TestHost.TeamPairId);
        Assert.Null(team.Status.LastSuccessfulFullEnd);
        Assert.Equal(ClientText.Format(ClientKey.HomeLastFullRepair, team.Status.Definition.Name,
            RunLineText.LocalTime(team.Status.LastEndedFull!.EndTime), ClientText.Get(ClientKey.RunOutcomeFailed)), team.LastRepairLine);
        Assert.Contains(ClientText.Get(ClientKey.RunOutcomeFailed), team.LastRepairLine);
        Assert.Equal(ClientText.Get(ClientKey.NoRepairYet),new TrayPairItem(team.Status with {LastEndedFull=null, HistoryReadable=true}, TrayState.Watching).LastRepairLine);
        Assert.Equal(ClientText.Get(ClientKey.Unavailable), new TrayPairItem(team.Status with { Notices = null }, TrayState.Watching).NoticeText);
        var full = team.Status with { Running = true, Phase = "DiskFull" };
        Assert.Equal(PairStateMapper.StateText(TrayState.NeedsAttention, full), new TrayPairItem(full, TrayState.NeedsAttention).StateText);
        Assert.Equal(ClientText.Get(ClientKey.WaitingForDiskSpace), new TrayPairItem(full, TrayState.NeedsAttention).StateText);
    }

    [Fact]
    public void Right_click_sync_all_names_the_chosen_account_and_repairs_only_its_pairs() => wpf.Run(_ =>
    {
        var host = TestHost.CreateHost();
        host.Commands.Call("pair.setPaused", new SetPaused(false)).GetAwaiter().GetResult(); // every pair on, in both accounts
        var renaming = new RenamingHost(host.Commands);
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), renaming);
        shell.LoadAsync().GetAwaiter().GetResult();
        var on = host.Commands.Pairs.Count(p => !p.Definition.Rules.Paused);
        var work = host.Commands.Pairs.Count(p => p.Definition.ConnectionId == TestHost.WorkAccountId);
        Assert.True(work < on);
        void Repaired(params string[] pairs)
        {
            Assert.Equal(pairs.Order(StringComparer.Ordinal).Select(pair => (Massdex.SyncShark.Desktop.Host.HostMethods.PairRepair, pair)), renaming.Repaired.OrderBy(sent => sent.Pair, StringComparer.Ordinal));
            renaming.Repaired.Clear();
        }
        MenuItem SyncAll() => TrayMenu.Build(shell.Tray).Items.OfType<MenuItem>().Single(item => item.Command == shell.Tray.SyncAllCommand);

        shell.SelectedAccountId = TestHost.WorkAccountId;
        Assert.Equal(ClientText.Format(ClientKey.PairAccountFormat, ClientText.Get(ClientKey.SyncAllNow), AccountName.Label(shell.Accounts.Names, TestHost.WorkAccountId)), SyncAll().Header);
        var sends = host.Commands.Sends;
        shell.Tray.SyncAllCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.Equal(sends + work, host.Commands.Sends); Repaired(TestHost.DesignPairId, TestHost.ArchivePairId, TestHost.TeamPairId);
        // A refreshed account name reaches the next menu with no pair or scope change.
        renaming.Name = "Renamed work";
        shell.Accounts.RefreshAccount.ExecuteAsync(TestHost.WorkAccountId).GetAwaiter().GetResult();
        Assert.Equal(ClientText.Format(ClientKey.PairAccountFormat, ClientText.Get(ClientKey.SyncAllNow), "Renamed work"), SyncAll().Header);

        shell.SelectedAccountId = string.Empty;
        Assert.Equal(ClientText.Get(ClientKey.SyncAllNow), SyncAll().Header);
        sends = host.Commands.Sends;
        shell.Tray.SyncAllCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.Equal(sends + on, host.Commands.Sends); Repaired(TestHost.DesignPairId, TestHost.ArchivePairId, TestHost.TeamPairId, TestHost.PhotosPairId);
    });

    [Fact]
    public async Task Pause_everything_records_the_outcome_in_the_menu_line()
    {
        var (host, viewModel) = await CreateAsync();

        viewModel.PauseResumeCommand.Execute(null);
        Assert.Equal(ClientText.Get(ClientKey.RunOutcomeCompleted), viewModel.LastOutcome);
        Assert.EndsWith(viewModel.LastOutcome!, viewModel.MenuStateLine);

        viewModel.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        Assert.True(viewModel.GlobalPaused);
        Assert.Equal(ClientText.Get(ClientKey.ResumeAll), viewModel.PauseResumeText);
        viewModel.PauseResumeCommand.Execute(null);
        viewModel.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        Assert.False(viewModel.GlobalPaused);
    }

    [Fact]
    public async Task Sync_now_for_one_pair_records_its_outcome()
    {
        var (_, viewModel) = await CreateAsync();
        var archive = viewModel.Pairs.Single(pair => pair.PairId == TestHost.ArchivePairId);

        viewModel.Show="AllActivity"; viewModel.Period="ThirtyDays"; viewModel.SetFeedOpen(true);
        var recent = viewModel.Activity.Cast<object>().ToArray();
        viewModel.SyncNowPair.Execute(archive);

        Assert.Contains("Repair completed", viewModel.LastOutcome!);
        Assert.NotEmpty(recent); Assert.Equal(recent,viewModel.Activity.Cast<object>().ToArray());
    }

    [Fact]
    public async Task Sync_all_records_each_pairs_outcome()
    {
        var (_, viewModel) = await CreateAsync();

        viewModel.SyncAllCommand.Execute(null);

        Assert.Contains("Repair completed", viewModel.LastOutcome!);
        Assert.Contains("Team documents", viewModel.LastOutcome!);
    }

    [Fact]
    public async Task A_mark_from_a_retained_noncurrent_run_does_not_enter_tray_activity()
    {
        var (host, viewModel) = await CreateAsync();

        viewModel.Show="AllActivity"; viewModel.Period="ThirtyDays"; viewModel.SetFeedOpen(true);
        var recent = viewModel.Activity.Cast<object>().ToArray();
        host.EmitLiveLine("run-design-autosync", "Working");

        Assert.NotEmpty(recent); Assert.Equal(recent,viewModel.Activity.Cast<object>().ToArray());
    }

    [Fact]
    public async Task An_unreachable_host_is_red_and_disables_the_actions()
    {
        var (host, viewModel) = await CreateAsync();
        host.SetReachability(HostReachability.NotRunning);

        var statusForApply = await TestHost.ReadStatusAsync(host);
        viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));

        Assert.Equal(TrayState.Unreachable, viewModel.State);
        Assert.False(viewModel.CanAct);
        Assert.False(string.IsNullOrEmpty(viewModel.DisabledReason));
        Assert.Empty(viewModel.Pairs);
    }

    [Fact]
    public async Task Tray_without_a_command_port_cannot_offer_changes()
    {
        var host = TestHost.CreateHost();
        using var tray = new TrayViewModel(null, new SynchronousDispatcher(), null, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        Assert.False(tray.CanAct);
    }

    /// <summary>A refused or failed read and a log that is gone use the Activity page's words until Retry has read the rows; the cause of a failed one is in the log.</summary>
    [Theory, InlineData(ApiResult.Unreadable), InlineData(ApiResult.Missing), InlineData(null)]
    public async Task An_unreadable_feed_says_so_until_Retry_reads_it(string? status)
    {
        using var log=new FailureLog();
        var host=TestHost.CreateHost();
        var proxy=new TestHostProxy(host) { ActivityRequestHook=(_,_)=>status == null ? throw new UnauthorizedAccessException("pipe refused") : Task.FromResult(new ApiResult(status)) };
        using var tray=new TrayViewModel(proxy,new SynchronousDispatcher(),proxy,()=>{},_ => Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions()) { Show="AllActivity",Period="ThirtyDays" };
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host),false,true);
        tray.SetFeedOpen(true); Assert.False(tray.Reading); Assert.Empty(tray.Activity);
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable),tray.FeedError);
        proxy.ActivityRequestHook=null; tray.RetryFeed.Execute(null); Assert.Null(tray.FeedError); Assert.False(tray.Reading);
        Assert.Equal([ActivityRead.Open,ActivityRead.Open],proxy.ActivityCalls.Select(q=>q.Action));
        Assert.Contains(tray.Activity.Cast<RunLineRowViewModel>(),row=>row.Line.Event.Path==FakeStrings.Get("SampleBrandGuide"));
        if(status == null) Assert.Collection(log.Lines(),line=>Assert.Contains("pipe refused",line),line=>Assert.EndsWith("\tNavigate\tRetry\t\tRequested",line));
    }

    /// <summary>The host merges and filters, so an opening and each typed letter cost one request, and an unchanged list stays shown meanwhile.</summary>
    [Fact]
    public async Task Each_opening_and_each_letter_is_one_host_request()
    {
        var host = TestHost.CreateHost(); var proxy = new TestHostProxy(host);
        using var tray = new TrayViewModel(proxy, new SynchronousDispatcher(), proxy, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions()) { Show = "AllActivity", Period = "ThirtyDays" };
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        tray.SetFeedOpen(true);
        var rows = tray.Activity.Cast<RunLineRowViewModel>().ToArray(); Assert.NotEmpty(rows); Assert.Single(proxy.ActivityCalls);
        var reply = new TaskCompletionSource<ApiResult>(); var replaced = CancellationToken.None; proxy.ActivityRequestHook = (_, ct) => { replaced = ct; return reply.Task; };
        tray.SetFeedOpen(false); tray.SetFeedOpen(true);
        Assert.Equal(2, proxy.ActivityCalls.Count); Assert.True(tray.Reading); Assert.Equal(rows, tray.Activity.Cast<RunLineRowViewModel>());
        proxy.ActivityRequestHook = null; Assert.False(replaced.IsCancellationRequested);
        tray.Search = "a"; Assert.True(replaced.IsCancellationRequested); // The host stops searching for the letter before.
        tray.Search = "ab";
        Assert.Equal(["", "", "a", "ab"], proxy.ActivityCalls.Select(q => q.Query.Search));
        Assert.Equal((0, 0), (proxy.HistoryReads, proxy.RecentRunsCalls));
        var late = tray.Activity.Cast<RunLineRowViewModel>().ToArray();
        reply.SetResult(new(ApiResult.Unreadable)); // The replaced read can no longer change the list.
        Assert.Equal(late, tray.Activity.Cast<RunLineRowViewModel>()); Assert.Null(tray.FeedError);
    }

    /// <summary>The followed log is the filtered pair's, also while another pair is the busy one.</summary>
    [Fact]
    public async Task A_filtered_pair_shows_its_own_new_files_while_another_pair_works()
    {
        var host = TestHost.CreateHost(); var status = await TestHost.ReadStatusAsync(host);
        async Task<PairInfo> Working(string id, string phase) => TestHost.Pair(status, id) with { Phase = phase,
            CurrentLog = ApiExchange.Optional<Page<RunInfo>>(await host.ListLogsAsync(new(id), default))!.Items.First().Log };
        var busy = await Working(TestHost.DesignPairId, "Acting"); var quiet = await Working(TestHost.TeamPairId, "Idle");
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), host.Commands, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(status with { Pairs = [busy, quiet] }, false, true);
        tray.SetFeedOpen(true);
        tray.SelectedPair = tray.PairOptions.Single(p => p.PairId == quiet.Definition.Id);
        var line = host.EmitLiveLine(quiet.CurrentLog!, "finished", true);
        Assert.Contains(tray.Activity.Cast<RunLineRowViewModel>(), row => row.Line.Event.What == line.Event.What);
        host.EmitLiveLine(busy.CurrentLog!, "elsewhere", true);
        Assert.DoesNotContain(tray.Activity.Cast<RunLineRowViewModel>(), row => row.Line.Event.What == "elsewhere");
    }

    /// <summary>A failure of the followed log clears with its next page, and a run's end replaces the start the host page showed.</summary>
    [Fact]
    public async Task A_recovered_log_clears_its_error_and_an_end_replaces_the_shown_start()
    {
        var fake = TestHost.CreateHost(); var status = await TestHost.ReadStatusAsync(fake); var at = DateTimeOffset.Now;
        var run = new RunHistory(RunHistory.Repair, LogLine.Automatic, at, RunHistory.Running);
        var start = new RunLine(9, TestHost.DesignPairId, "log", at, global::SyncShark.Cli.Shared.RunEvent.Parse(run.Line())) { RecordStart = 0, RecordEnd = 9 };
        var commands = new TestHostProxy(fake) { ActivityRequestHook = (q, _) => Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage([new(start, run, "Pair A")],
            q with { Action = ActivityRead.Older, Anchor = [new(TestHost.DesignPairId, "log", 0, 9)], Positions = [new(TestHost.DesignPairId, "log", 9, 0, 9, Current: true)] }, false))) };
        using var live = new global::Massdex.SyncShark.Desktop.Host.LiveHost();
        using var tray = new TrayViewModel(live, new SynchronousDispatcher(), commands, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions()) { Show = "AllActivity" };
        tray.ApplyStatus(status with { Pairs = [TestHost.Pair(status, TestHost.DesignPairId) with { CurrentLog = "log" }] }, false, true);
        tray.SetFeedOpen(true);
        Assert.Equal(("log", 9L), (live.Logs.Activity.Target!.Log, live.Logs.Activity.Position));
        live.Logs.Activity.Deliver!(new("log", [], "lost")); Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), tray.FeedError);
        var end = start with { Sequence = live.Logs.Activity.Ordinal + 1, Event = global::SyncShark.Cli.Shared.RunEvent.Parse((run with { Outcome = RunHistory.Completed }).Line()), At = at.AddSeconds(1) };
        live.Logs.Activity.Deliver!(new("log", [end])); Assert.Null(tray.FeedError);
        Assert.Equal(RunHistory.Completed, Assert.Single(tray.Activity.Cast<RunLineRowViewModel>()).Run!.Outcome);
    }

    /// <summary>A failed reading of the working files is no longer told once nothing works, nor after a good reading that shows no row.</summary>
    [Fact]
    public async Task A_failed_reading_of_the_working_files_is_cured_although_no_row_changes()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);
        var log = await TestHost.DesignAutoSyncLogAsync(host);
        var pair = TestHost.Pair(status, TestHost.DesignPairId) with { Running = true, CurrentLog = log };
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), host.Commands, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        string? Told(global::SyncShark.Core.Contracts.PairActivityKind kind)
        {
            tray.ApplyStatus(status with { Pairs = [pair with { Activity = new(kind) }] }, false, true);
            return tray.FeedError;
        }
        Told(global::SyncShark.Core.Contracts.PairActivityKind.Idle);
        tray.SetFeedOpen(true);
        Assert.Null(tray.FeedError);
        host.Commands.Present = false;
        Assert.Equal(ClientText.Get(ClientKey.ActivityUnreadable), Told(global::SyncShark.Core.Contracts.PairActivityKind.Upload));
        var rested = Told(global::SyncShark.Core.Contracts.PairActivityKind.Idle);
        host.Commands.Present = true;
        Assert.Equal((null, null), (rested, Told(global::SyncShark.Core.Contracts.PairActivityKind.Upload)));
    }

    /// <summary>Of the followed log's new lines the tray lists only those that match the search, newest first, each complete when it is announced.</summary>
    [Fact]
    public async Task The_tray_adds_only_searched_live_rows_and_each_is_complete_when_announced()
    {
        var fake = TestHost.CreateHost(); var status = await TestHost.ReadStatusAsync(fake);
        var commands = new TestHostProxy(fake) { ActivityRequestHook = (q, _) => Task.FromResult(new ApiResult(ApiResult.Ok, new ActivityPage([],
            q with { Action = ActivityRead.Older, Anchor = [new(TestHost.DesignPairId, "log", 0, 0)], Positions = [new(TestHost.DesignPairId, "log", 0, 0, 0, Current: true)] }, false))) };
        using var live = new global::Massdex.SyncShark.Desktop.Host.LiveHost();
        using var tray = new TrayViewModel(live, new SynchronousDispatcher(), commands, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions()) { Search = "keep" };
        tray.ApplyStatus(status with { Pairs = [TestHost.Pair(status, TestHost.DesignPairId) with { CurrentLog = "log" }] }, false, true);
        tray.SetFeedOpen(true);
        ((System.Collections.Specialized.INotifyCollectionChanged)tray.Activity.SourceCollection).CollectionChanged += (_, e) =>
            Assert.All(e.NewItems?.Cast<RunLineRowViewModel>() ?? [], row => { Assert.NotNull(row.OpenPairCommand); Assert.NotNull(row.CopyPathCommand); });
        RunLine Upload(long sequence, string path, int hour) => new(sequence, TestHost.DesignPairId, "log", new DateTimeOffset(DateTime.Today.AddHours(hour)),
            new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "Upload", path, "", "Remote"));
        live.Logs.Activity.Deliver!(new("log", [Upload(1, "keep1.txt", 10), Upload(2, "skip.txt", 12), Upload(3, "keep2.txt", 11)]));
        Assert.Equal(["keep2.txt", "keep1.txt"], tray.Activity.Cast<RunLineRowViewModel>().Select(row => row.Line.Event.Path));
    }

    /// <summary>The menu names a pair and its state only, and a failed save asks Try Again through the given dialogs.</summary>
    [Fact]
    public async Task The_menu_names_the_state_and_a_failed_pause_can_be_tried_again()
    {
        var host = TestHost.CreateHost(); var dialogs = new RecordingDialogService(); var failing = new FailedSaveHost(host.Commands);
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), failing, () => {}, _ => Task.CompletedTask, () => {}, dialogs, new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        Assert.All(tray.Pairs, pair => Assert.Equal(pair.Name + " - " + pair.StateText, pair.MenuLabel));
        tray.PauseResumeCommand.Execute(null);
        Assert.Single(dialogs.Confirmations); Assert.Equal(2, failing.Pauses);
        Assert.Equal(ClientText.Get(ClientKey.RunOutcomeCompleted), tray.LastOutcome);
    }

    // Refuses the first pause because the settings could not be saved.
    private sealed class FailedSaveHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public int Pauses { get; private set; }
        public override Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) =>
            input is SetPaused && ++Pauses == 1 ? Task.FromResult(new ApiResult(ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed)) : Host.Call(method, input, ct);
    }

    [Fact]
    public async Task Status_never_searches_run_history_to_infer_a_last_repair()
    {
        var host = TestHost.CreateHost(); var proxy = new TestHostProxy(host);
        var tray = new TrayViewModel(proxy, new SynchronousDispatcher(), ReleasedCommandHost.Sample(), () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        var status = await TestHost.ReadStatusAsync(host);
        tray.ApplyStatus(status, false, true);
        tray.ApplyStatus(status, false, true);
        Assert.Equal(0, proxy.RecentRunsCalls);
    }

    [Fact]
    public async Task Live_fixture_switches_runs_then_displays_the_finished_repair_from_history()
    {
        Task run = Task.CompletedTask;
        wpf.Run(app => run = CheckAsync(app));
        await run;

        static async Task CheckAsync(App app)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var steps = System.Threading.Channels.Channel.CreateBounded<TaskCompletionSource>(1);
            async Task Delay() { var step = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); await steps.Writer.WriteAsync(step, timeout.Token); await step.Task.WaitAsync(timeout.Token); }
            var host = new FakeHostClient(FakeHostScenario.LiveAutoSyncAndRepair, simulateLive: true, liveDelay: Delay);
            using var shell = new ShellViewModel(host, new WpfUiDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
            await shell.LoadAsync();
            shell.Tray.Show="AllActivity"; shell.Tray.SetFeedOpen(true);
            Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel[] Rows(string log) => shell.Tray.Activity.Cast<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Where(r=>r.Line.Log==log).ToArray();
            Assert.Single(Rows("run-design-live-autosync")); Assert.Single(Rows("run-design-live-repair"));
            (await steps.Reader.ReadAsync(timeout.Token)).SetResult();
            var next=await steps.Reader.ReadAsync(timeout.Token); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); Assert.Single(Rows("run-design-live-autosync")); next.SetResult();
            var last=await steps.Reader.ReadAsync(timeout.Token); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); Assert.Contains(Rows("run-design-live-autosync"),r=>r.Line.IsPerFile);
            var finished=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.HostChanged+=(_,_)=>app.Dispatcher.BeginInvoke(new Action(()=>{if(Rows("run-design-live-repair").Any(r=>r.Line.Event.Outcome==global::SyncShark.Core.Contracts.LogLine.EndedOutcome)) finished.TrySetResult();}));
            last.SetResult(); await finished.Task.WaitAsync(timeout.Token); Assert.Equal(global::SyncShark.Cli.Shared.RunHistory.Completed,Assert.Single(Rows("run-design-live-repair")).Run!.Outcome);
        }
    }

    [Fact]
    public async Task A_start_in_progress_is_the_black_starting_state()
    {
        var (_, viewModel) = await CreateAsync();

        viewModel.SetStarting();

        Assert.Equal(TrayState.Starting, viewModel.State);
        Assert.Contains("Starting", viewModel.Tooltip, StringComparison.Ordinal);
        Assert.False(viewModel.CanAct);
    }

    [Fact]
    public async Task The_quit_command_invokes_its_callback()
    {
        var host = TestHost.CreateHost();
        var quit = false;
        var viewModel = new TrayViewModel(host, new SynchronousDispatcher(), host.Commands,
            () => { }, _ => Task.CompletedTask, () => quit = true, new RecordingDialogService(), new RecordingExternalActions());
        var statusForApply = await TestHost.ReadStatusAsync(host);
        viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));

        viewModel.QuitCommand.Execute(null);

        Assert.True(quit);
    }

    /// <summary>Opening the window from the tray keeps the page that was shown last.</summary>
    [Fact]
    public async Task Opening_the_window_from_the_tray_keeps_its_page()
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
        var shown = false; shell.ShowWindowRequested += () => shown = true;

        await shell.Tray.OpenSyncSharkCommand.ExecuteAsync(null);

        Assert.True(shown);
        Assert.Same(shell.Runs, shell.CurrentViewModel);
    }

    /// <summary>Opening a tray notice targets the pair that owns the row.</summary>
    [Fact]
    public async Task A_tray_notice_row_opens_its_own_folder_pair()
    {
        var host = TestHost.CreateHost();
        using var shell = new ShellViewModel(host, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host.Commands);
        await shell.LoadAsync();
        var pair = shell.Tray.Pairs.Last();
        host.Commands.Items(pair.PairId).Add((new("a/1", "FailLocalInUse", "In use.", Actions: ["retry", "ignore"]), false));
        var shown = false; shell.ShowWindowRequested += () => shown = true;
        shell.Tray.SetFeedOpen(true); shell.Tray.ToggleNotices.Execute(null);
        var row = Assert.Single(Shown(shell.Tray), r => r.Target.Item.Path == "a/1");
        await row.OpenPairCommand!.ExecuteAsync(null);

        Assert.True(shown);
        Assert.Same(shell.PairsPage, shell.CurrentViewModel);
        Assert.Equal(pair.PairId, shell.PairsPage.Selected?.Definition.Id);
    }

    [Fact]
    public async Task Tray_notices_are_actionable_rows_read_from_each_pairs_first_page_only()
    {
        var host = TestHost.CreateHost();
        var reads = new List<ItemList>();
        var paged = new FirstPageHost(host.Commands, reads);
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), paged, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        var pair = tray.Pairs.Last(p => !p.Status.Definition.Rules.Paused);
        host.Commands.Items(pair.PairId).Add((new("a/1", "FailLocalInUse", "In use.", Actions: ["retry", "exclude", "ignore"]), false));
        tray.SetFeedOpen(true); tray.ToggleNotices.Execute(null);
        var row = Assert.Single(Shown(tray), r => r.Target.Item.Path == "a/1");
        Assert.Same(tray.Notices, row.Actions); Assert.True(row.Actions!.Retry.CanExecute(row.Target)); Assert.NotNull(row.OpenPairCommand);
        // Actions that open a preview or confirmation stay on the Notices page, where their outcome is shown.
        Assert.True(row.Actions.Ignore.CanExecute(row.Target)); Assert.False(row.Actions.Exclude.CanExecute(row.Target));
        Assert.All(reads, q => Assert.Null(q.After));
        Assert.Equal(tray.Pairs.Count, reads.Count);
    }

    [Fact]
    public async Task Tray_notices_search_and_pair_go_to_the_host_like_the_Notices_page()
    {
        var host = TestHost.CreateHost();
        var reads = new List<ItemList>();
        var paged = new FirstPageHost(host.Commands, reads, size: 1);
        string? opened=null;
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), paged, () => {}, id => {opened=id; return Task.CompletedTask;}, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        var pair = await LastPairWithTwoRetryNotices(tray, host);
        tray.SetFeedOpen(true); tray.ToggleNotices.Execute(null);
        // A period is not a notices filter, so it neither marks the filter nor narrows the notices.
        tray.Period = "ThirtyDays"; Assert.False(tray.FilterActive);
        reads.Clear(); tray.SelectedPair = tray.PairOptions.Single(o => o.PairId == pair.PairId);
        Assert.True(tray.FilterActive); Assert.Equal(pair.PairId, Assert.Single(reads).Pair);
        // The notice is past the pair's first page, so only the host's search finds it.
        tray.Search = "deep";
        Assert.Equal("deep", reads[^1].Search);
        var row=Assert.Single(Shown(tray)); Assert.Equal("deep/2",row.Target.Item.Path);
        await row.OpenPairCommand!.ExecuteAsync(null); Assert.Equal(pair.PairId,opened);
    }

    [Fact]
    public async Task A_changed_tray_notice_search_cancels_the_read_it_replaces()
    {
        var (host, held, tray, pair) = await HeldTrayAsync();
        tray.ToggleNotices.Execute(null);
        tray.Search = "deep";
        Assert.True(held.Reads[0].IsCancellationRequested); Assert.False(held.Reads[^1].IsCancellationRequested);
        Assert.Equal("deep/2", Assert.Single(Shown(tray)).Target.Item.Path); Assert.Null(tray.Notices!.ReadError);
    }

    [Fact]
    public async Task Clearing_the_tray_notice_filter_keeps_the_hidden_Activity_choices()
    {
        var (_, _, tray, _) = await HeldTrayAsync();
        tray.Period = "ThirtyDays"; tray.Show = "Runs";
        tray.ToggleNotices.Execute(null); tray.Search = "deep";
        tray.ClearFilters.Execute(null);
        Assert.Equal(("", "", "ThirtyDays", "Runs"), (tray.Search, tray.SelectedPair?.PairId, tray.Period, tray.Show));
        tray.ToggleNotices.Execute(null); Assert.True(tray.FilterActive);
    }

    [Fact]
    public async Task A_tray_notice_read_that_throws_shows_the_Notices_page_words()
    {
        var (_, held, tray, _) = await HeldTrayAsync();
        held.Throws = true;
        tray.ToggleNotices.Execute(null);
        Assert.Contains(ClientText.Get(ClientKey.NoticeUnreadable).TrimEnd('.'), tray.Notices!.ReadError);
    }

    /// <summary>A tray Retry updates the visible row and its actions.</summary>
    [Fact]
    public async Task A_tray_Retry_updates_the_visible_row_and_its_actions()
    {
        var (host, _, tray, pairs) = await NoticeTrayAsync();
        var row = Assert.Single(Shown(tray), r => r.Target.Item.Path == "n0/a");
        // The host's retry changes the notice but not the count, so no status change reads it again.
        var items = host.Commands.Items(pairs[0].PairId); var i = items.FindIndex(n => n.Item.Path == "n0/a");
        items[i] = (items[i].Item with { Text = "Waiting to retry.", Actions = ["ignore"] }, false);
        await row.Actions!.Retry.ExecuteAsync(row.Target);
        var shown = Assert.Single(Shown(tray), r => r.Target.Item.Path == "n0/a");
        Assert.Equal("Waiting to retry.", shown.Target.Item.Text);
        Assert.False(shown.Actions!.Retry.CanExecute(shown.Target)); Assert.True(shown.Actions.Ignore.CanExecute(shown.Target));
    }

    /// <summary>When one notice takes the place of another, the number stays; the open tray shows the new one.</summary>
    [Fact]
    public async Task An_open_tray_shows_a_notice_that_replaced_another()
    {
        var (host, _, tray, pairs) = await NoticeTrayAsync();
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        var count = tray.NoticeCount;
        var items = host.Commands.Items(pairs[0].PairId); var i = items.FindIndex(n => n.Item.Path == "n0/a");
        items[i] = (items[i].Item with { Path = "n0/b" }, false);
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        Assert.Equal(count, tray.NoticeCount);
        Assert.Contains(Shown(tray), r => r.Target.Item.Path == "n0/b"); Assert.DoesNotContain(Shown(tray), r => r.Target.Item.Path == "n0/a");
    }

    /// <summary>A tray Ignore action removes the row.</summary>
    [Fact]
    public async Task A_tray_Ignore_removes_the_row()
    {
        var (host, _, tray, _) = await NoticeTrayAsync();
        var row = Assert.Single(Shown(tray), r => r.Target.Item.Path == "n0/a");
        await row.Actions!.Ignore.ExecuteAsync(row.Target);
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true); // The host's signal.
        Assert.DoesNotContain(Shown(tray), r => r.Target.Item.Path == "n0/a");
        Assert.Contains(Shown(tray), r => r.Target.Item.Path == "n1/a");
    }

    /// <summary>A tray notices refresh keeps the shown rows while it reads.</summary>
    [Fact]
    public async Task A_tray_notices_refresh_keeps_the_shown_rows_while_it_reads()
    {
        var (_, gate, tray, _) = await NoticeTrayAsync();
        var before = Shown(tray).Select(r => r.Target.Item.Path).ToArray();
        Assert.Contains("n0/a", before);
        gate.Holds = _ => true;
        tray.SetFeedOpen(true);
        Assert.Equal(before, Shown(tray).Select(r => r.Target.Item.Path));
    }

    /// <summary>Switching account drops the old pairs' tray notices at once.</summary>
    [Fact]
    public async Task Switching_account_drops_the_old_pairs_tray_notices_at_once()
    {
        var (host, gate, tray, pairs) = await NoticeTrayAsync();
        gate.Holds = _ => true;
        var status = await TestHost.ReadStatusAsync(host);
        tray.ApplyStatus(status, false, true, [TestHost.Pair(status, pairs[1].PairId)]);
        Assert.True(tray.ShowingNotices);
        Assert.All(Shown(tray), r => Assert.Equal(pairs[1].PairId, r.Target.PairId));
        Assert.Contains(Shown(tray), r => r.Target.Item.Path == "n1/a");
    }

    /// <summary>A slow pair's notices read does not hold up the other pairs' tray notices.</summary>
    [Fact]
    public async Task A_slow_pair_does_not_hold_up_the_other_pairs_tray_notices()
    {
        var (_, _, tray, pairs) = await NoticeTrayAsync(holdFirst: true);
        Assert.Contains(Shown(tray), r => r.Target.Item.Path == "n1/a");
        Assert.DoesNotContain(Shown(tray), r => r.Target.PairId == pairs[0].PairId);
    }

    /// <summary>A tray action ending after the switch to Activity reads no notices.</summary>
    [Fact]
    public async Task A_tray_action_ending_after_the_switch_to_Activity_reads_no_notices()
    {
        var (_, gate, tray, _) = await NoticeTrayAsync();
        var row = Assert.Single(Shown(tray), r => r.Target.Item.Path == "n0/a");
        var reply = new TaskCompletionSource(); gate.Action = reply.Task;
        var ignoring = row.Actions!.Ignore.ExecuteAsync(row.Target);
        tray.ToggleNotices.Execute(null);
        var lists = gate.Lists;
        reply.SetResult(); await ignoring;
        Assert.Equal(lists, gate.Lists);
    }

    /// <summary>A new tray search drops the previous search's rows at once.</summary>
    [Fact]
    public async Task A_new_tray_search_drops_the_old_searchs_rows_at_once()
    {
        var (_, gate, tray, _) = await NoticeTrayAsync();
        gate.Holds = _ => true;
        tray.Search = "n1";
        Assert.Empty(Shown(tray));
    }

    /// <summary>An unusable host clears the tray notices and stops loading.</summary>
    [Fact]
    public async Task An_unusable_host_clears_the_tray_notices_and_stops_loading()
    {
        var (host, gate, tray, _) = await NoticeTrayAsync();
        gate.Holds = _ => true;
        tray.SetFeedOpen(true); Assert.True(tray.Notices!.Reading);
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, false);
        Assert.Empty(Shown(tray)); Assert.False(tray.Notices.Reading);
    }

    /// <summary>An unchanged tray notices refresh does not republish the list.</summary>
    [Fact]
    public async Task An_unchanged_tray_notices_refresh_does_not_republish_the_list()
    {
        var (_, _, tray, _) = await NoticeTrayAsync();
        var published = 0;
        tray.Notices!.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(NoticesViewModel.ActivityRows)) published++; };
        tray.SetFeedOpen(true);
        Assert.Equal(0, published);
    }

    /// <summary>A renamed pair relabels its unchanged tray notices under the new name.</summary>
    [Fact]
    public async Task A_renamed_pair_relabels_its_unchanged_tray_notices()
    {
        var (host, _, tray, pairs) = await NoticeTrayAsync();
        var status = await TestHost.ReadStatusAsync(host);
        var renamed = TestHost.Pair(status, pairs[0].PairId);
        renamed = renamed with { Definition = renamed.Definition with { Name = "Renamed pair" } };
        tray.ApplyStatus(status with { Pairs = [.. status.Pairs.Select(p => p.Definition.Id == renamed.Definition.Id ? renamed : p)] }, false, true);
        Assert.Equal("Renamed pair", Assert.Single(Shown(tray), r => r.Target.Item.Path == "n0/a").PairName);
    }

    // The rows the tray's notices list shows.
    private static IReadOnlyList<NoticeRow> Shown(TrayViewModel tray) => tray.Notices!.ActivityRows;

    // The first two pairs get one notice each ("n0/a", "n1/a") and the feed opens on notices; with holdFirst the first pair's read never answers.
    private static async Task<(FakeHostClient Host, GateHost Gate, TrayViewModel Tray, TrayPairItem[] Pairs)> NoticeTrayAsync(bool holdFirst = false)
    {
        var host = TestHost.CreateHost();
        var gate = new GateHost(host.Commands);
        var tray = new TrayViewModel(host, new SynchronousDispatcher(), gate, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        var pairs = tray.Pairs.Take(2).ToArray();
        for (var n = 0; n < pairs.Length; n++) host.Commands.Items(pairs[n].PairId).Add((new($"n{n}/a", "FailLocalInUse", "In use.", Actions: ["retry", "ignore"]), false));
        if (holdFirst) gate.Holds = q => q.Pair == pairs[0].PairId;
        tray.SetFeedOpen(true); tray.ToggleNotices.Execute(null);
        return (host, gate, tray, pairs);
    }

    // Holds each notices read that Holds picks until the read is cancelled, and each Retry or Ignore until Action ends; counts notices reads.
    private sealed class GateHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public Func<ItemList, bool> Holds { get; set; } = _ => false;
        public Task Action { get; set; } = Task.CompletedTask;
        public int Lists { get; private set; }
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is ItemList q) { Lists++; if (Holds(q)) await Task.Delay(Timeout.Infinite, ct); }
            if (input is ItemPath or SetIgnored) await Action;
            return await Host.Call(method, input, ct);
        }
    }

    // Applies the host's status, then gives its last pair the two retry notices both tray reads share.
    private static async Task<TrayPairItem> LastPairWithTwoRetryNotices(TrayViewModel tray, FakeHostClient host)
    {
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        var pair = tray.Pairs.Last();
        host.Commands.Items(pair.PairId).Add((new("a/1", "FailLocalInUse", "In use.", Actions: ["retry"]), false));
        host.Commands.Items(pair.PairId).Add((new("deep/2", "FailLocalInUse", "In use.", Actions: ["retry"]), false));
        return pair;
    }

    // One pair chosen with two notices, the feed open on Activity; the first notices read is held until cancelled.
    private static async Task<(FakeHostClient, HeldHost, TrayViewModel, TrayPairItem)> HeldTrayAsync()
    {
        var host = TestHost.CreateHost();
        var held = new HeldHost(host.Commands);
        var tray = new TrayViewModel(host, new SynchronousDispatcher(), held, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        var pair = await LastPairWithTwoRetryNotices(tray, host);
        tray.SelectedPair = tray.PairOptions.Single(o => o.PairId == pair.PairId);
        tray.SetFeedOpen(true);
        return (host, held, tray, pair);
    }

    private sealed class HeldHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public List<CancellationToken> Reads { get; } = [];
        public bool Throws { get; set; }
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is ItemList) {
                if (Throws) throw new System.IO.InvalidDataException("internal parser detail");
                Reads.Add(ct);
                if (Reads.Count == 1) await Task.Delay(Timeout.Infinite, ct);
            }
            return await Host.Call(method, input, ct);
        }
    }

    private sealed class RenamingHost(ReleasedCommandHost inner) : ForwardingHost(inner)
    {
        public string? Name { get; set; }
        /// <summary>The command and the pair of every Repair asked for.</summary>
        public List<(string Method, string Pair)> Repaired { get; } = [];
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is RepairPair repair) Repaired.Add((method, repair.Id));
            var reply = await Host.Call(method, input, ct);
            return Name != null && reply.Value is AccountInfo[] accounts ? reply with { Value = accounts.Select(a => a.Id == TestHost.WorkAccountId ? a with { DisplayName = Name } : a).ToArray() } : reply;
        }
    }

    // Says every notice page has a page after it, so a reader that follows Next would read again; a size keeps only that many rows.
    private sealed class FirstPageHost(ReleasedCommandHost inner, List<ItemList> reads, int size = int.MaxValue) : ForwardingHost(inner)
    {
        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is ItemList q) reads.Add(q);
            var reply = await Host.Call(method, input, ct);
            if (reply.Value is not Page<ItemInfo> page) return reply;
            return reply with { Value = page with { Items = [.. page.Items.Take(size)], Next = "more" } };
        }
    }

    // The tray's search decides which rows take its display slots, so the newest searched rows fill it; each row is complete when the list announces it.
    /// <summary>The tray fills its display limit with the newest searched rows, complete when announced.</summary>
    [Fact]
    public async Task The_tray_fills_its_display_limit_with_the_newest_searched_rows_complete_when_announced()
    {
        var host = TestHost.CreateHost(); var day = DateTime.Today;
        LogLineInfo Upload(string path, int minutes) => new(new DateTimeOffset(day.AddMinutes(minutes)), new(global::SyncShark.Cli.Shared.RunEventKind.Effect, "Upload", path, "", "ok"));
        var lines = Enumerable.Range(0, TestHost.PageSize + 2).Select(i => Upload("keep" + i + ".txt", i)).Concat([Upload("skip0.txt", 200), Upload("skip1.txt", 201)]).ToArray();
        var proxy = new TestHostProxy(host) { ActivityRequestHook = (q, _) => Runs.RunsViewModelTests.Page(q, lines) };
        using var tray = new TrayViewModel(proxy, new SynchronousDispatcher(), proxy, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        tray.ApplyStatus(await TestHost.ReadStatusAsync(host), false, true);
        var announced = new List<RunLineRowViewModel>();
        ((System.Collections.Specialized.INotifyCollectionChanged)tray.Activity).CollectionChanged += (_, e) =>
            announced.AddRange((e.NewItems?.Cast<RunLineRowViewModel>() ?? []).Where(r => r.OpenPairCommand != null && r.CopyPathCommand != null));
        tray.Search = "keep";
        tray.SetFeedOpen(true);
        var rows = tray.Activity.Cast<RunLineRowViewModel>().ToArray();
        Assert.Equal(Enumerable.Range(2, TestHost.PageSize).Select(i => "keep" + i + ".txt").Order(), rows.Select(r => r.Line.Event.Path).Order());
        Assert.All(rows, r => Assert.Contains(r, announced));
    }

    [Fact]
    public async Task A_tray_left_open_past_midnight_shows_the_new_days_live_changes()
    {
        var host = TestHost.CreateHost(); var log = await TestHost.DesignAutoSyncLogAsync(host);
        var day = host.EmitLiveLine(log, "first", true).At!.Value.LocalDateTime.Date;
        var clock = new StepClock(new DateTimeOffset(day.AddMinutes(-1)));
        using var tray = new TrayViewModel(host, new SynchronousDispatcher(), host.Commands, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions()) { Clock = clock };
        var status = await TestHost.ReadStatusAsync(host);
        tray.ApplyStatus(status with { Pairs = [TestHost.Pair(status, TestHost.DesignPairId) with { CurrentLog = log }] }, false, true);
        tray.SetFeedOpen(true);
        clock.Now = new DateTimeOffset(day.AddMinutes(1));
        var late = host.EmitLiveLine(log, "late", true);
        Assert.Contains(tray.Activity.Cast<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>(), row => row.Line.Event.What == "late" && row.Line.At == late.At);
    }

    /// <summary>Status and activity updates both turn an open tray to the new day, once.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task An_open_tray_reads_the_new_day_once_when_an_update_arrives_after_midnight(bool activityOnly)
    {
        var host = TestHost.CreateHost(); var midnight = DateTime.Today.AddDays(1);
        var proxy = new TestHostProxy(host); var reads = proxy.ActivityCalls;
        var clock = new StepClock(new DateTimeOffset(midnight.AddMinutes(-1)));
        using var tray = new TrayViewModel(proxy, new SynchronousDispatcher(), proxy, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions()) { Clock = clock };
        var status = await TestHost.ReadStatusAsync(host);
        void Update() { if (activityOnly) tray.RefreshActivity(status, false, status.Pairs); else tray.ApplyStatus(status, false, true); }
        tray.ApplyStatus(status, false, true);
        tray.SetFeedOpen(true);
        Assert.Equal(midnight.AddDays(-1), Assert.Single(reads).Query.Since);
        reads.Clear(); Update();
        Assert.Empty(reads);
        clock.Now = new DateTimeOffset(midnight.AddMinutes(1)); Update();
        Assert.Equal(midnight, Assert.Single(reads).Query.Since);
        reads.Clear(); Update();
        Assert.Empty(reads);
    }

    internal sealed class StepClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    private static async Task<(FakeHostClient Host, TrayViewModel ViewModel)> CreateAsync()
    {
        var host = TestHost.CreateHost();
        var viewModel = new TrayViewModel(host, new SynchronousDispatcher(), host.Commands,
            () => { }, _ => Task.CompletedTask, () => { }, new RecordingDialogService(), new RecordingExternalActions());
        var statusForApply = await TestHost.ReadStatusAsync(host);
        viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));
        return (host, viewModel);
    }
}
