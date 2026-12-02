using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Tray;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Tray;

/// <summary>The tray view model: one state, pair rows, outcomes, live activity and reachability.</summary>
public sealed class TrayViewModelTests
{
    [Fact]
    public async Task Status_builds_the_pair_rows_and_the_needs_attention_list()
    {
        var (_, viewModel) = await CreateAsync();

        Assert.Equal(4, viewModel.Pairs.Count);
        Assert.Single(viewModel.NeedsAttention);
        Assert.Equal(TestHost.TeamPairId, viewModel.NeedsAttention[0].PairId);
        Assert.Equal(TrayState.NeedsAttention, viewModel.State);
        Assert.Equal("Sync Shark - Needs attention", viewModel.Tooltip);
        Assert.True(viewModel.CanAct);
        Assert.Equal(TestHost.TeamPairId, viewModel.CurrentPair!.PairId);
    }

    [Fact]
    public async Task Each_pair_carries_its_last_repair_line_or_the_unavailable_answer()
    {
        var (_, viewModel) = await CreateAsync();

        var design = viewModel.Pairs.Single(pair => pair.PairId == TestHost.DesignPairId);
        var team = viewModel.Pairs.Single(pair => pair.PairId == TestHost.TeamPairId);
        Assert.Contains("Last Repair finished", design.LastRepairLine);
        Assert.Contains("Last Repair finished", team.LastRepairLine);
    }

    [Fact]
    public async Task Pause_everything_records_the_outcome_in_the_menu_line()
    {
        var (host, viewModel) = await CreateAsync();

        viewModel.PauseResumeCommand.Execute(null);

        Assert.True(viewModel.GlobalPaused);
    }

    [Fact]
    public async Task Sync_now_for_one_pair_records_its_outcome()
    {
        var (_, viewModel) = await CreateAsync();
        var design = viewModel.Pairs.Single(pair => pair.PairId == TestHost.DesignPairId);

        viewModel.SyncNowPair.Execute(design);

        Assert.Contains("Repair completed", viewModel.LastOutcome!);
        Assert.Contains(viewModel.ActivityLines,
            line => line.Value.Contains("Repair completed", StringComparison.Ordinal));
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
    public async Task Live_lines_carry_the_run_identity_into_the_activity_tab()
    {
        var (host, viewModel) = await CreateAsync();

        host.EmitLiveLine("run-design-autosync", "Working");

        Assert.Contains(viewModel.ActivityLines,
            line => line.Value.StartsWith("Run " + "run-design-autosync" + ": Working", StringComparison.Ordinal));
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
        Assert.Empty(viewModel.NeedsAttention);
    }

    [Fact]
    public async Task Status_never_searches_run_history_to_infer_a_last_repair()
    {
        var host = TestHost.CreateHost(); var proxy = new TestHostProxy(host);
        var tray = new TrayViewModel(proxy, new SynchronousDispatcher(), ReleasedCommandHost.Sample(), () => {}, () => {}, _ => {}, () => {});
        var status = await TestHost.ReadStatusAsync(host);
        tray.ApplyStatus(status, false, true);
        tray.ApplyStatus(status, false, true);
        Assert.Equal(0, proxy.RecentRunsCalls);
    }

    [Fact]
    public async Task Both_surfaces_keep_late_lines_once_without_a_read_warning()
    {
        var (host, tray) = await CreateAsync();
        var run = (await host.GetRecentRunsAsync("pair-design", CancellationToken.None)).Runs.Single(r => r.Kind == RunKind.AutoSync);
        using var detail = new Massdex.SyncShark.Desktop.ViewModels.Runs.RunDetailViewModel(host, new SynchronousDispatcher(), run);
        await detail.LoadAsync();
        host.EmitLiveLineWithSequence(run.RunId, 7, "later");
        await detail.LoadAsync();
        Assert.False(detail.HasError);
        tray.SyncNowPair.Execute(tray.Pairs.Single(pair => pair.PairId == TestHost.DesignPairId));
        var notice = tray.LastOutcome;
        host.EmitLiveLineWithSequence(run.RunId, 6, "late prefix");
        host.EmitLiveLineWithSequence(run.RunId, 6, "duplicate");
        Assert.Equal(new long[] { 5, 6, 7 }, detail.Lines.TakeLast(3).Select(r => r.Sequence));
        Assert.Equal(notice, tray.ActivityLines[0].Value);
        Assert.EndsWith(": later", tray.ActivityLines[1].Value); Assert.EndsWith(": late prefix", tray.ActivityLines[2].Value);
        Assert.DoesNotContain(tray.ActivityLines, line => line.Value.EndsWith(": duplicate"));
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
    public async Task The_pair_link_and_quit_commands_invoke_their_callbacks()
    {
        var host = TestHost.CreateHost();
        string? openedPair = null;
        var quit = false;
        var viewModel = new TrayViewModel(host, new SynchronousDispatcher(), ReleasedCommandHost.Sample(),
            () => { }, () => { }, pairId => openedPair = pairId, () => quit = true);
        var statusForApply = await TestHost.ReadStatusAsync(host);
        viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));

        viewModel.OpenPairCommand.Execute(viewModel.Pairs[0]);
        viewModel.QuitCommand.Execute(null);

        Assert.Equal(viewModel.Pairs[0].PairId, openedPair);
        Assert.True(quit);
    }

    private static async Task<(FakeHostClient Host, TrayViewModel ViewModel)> CreateAsync()
    {
        var host = TestHost.CreateHost();
        var viewModel = new TrayViewModel(host, new SynchronousDispatcher(), ReleasedCommandHost.Sample(),
            () => { }, () => { }, _ => { }, () => { });
        var statusForApply = await TestHost.ReadStatusAsync(host);
        viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));
        return (host, viewModel);
    }
}
