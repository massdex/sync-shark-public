using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>The Runs screen: recent runs, both line views, the unavailable answer, Sync Now and reachability.</summary>
public sealed class RunsViewModelTests
{
    [Fact]
    public async Task Status_populates_the_pair_filter_runs_and_the_selected_runs_lines()
    {
        var viewModel = await CreateAsync();

        Assert.Equal(4, viewModel.PairOptions.Count);
        Assert.Equal(TestHost.DesignPairId, viewModel.SelectedPair!.PairId);
        Assert.Equal(2, viewModel.Runs.Count);
        Assert.NotNull(viewModel.SelectedRun);
        Assert.NotNull(viewModel.Detail);
        Assert.NotEmpty(viewModel.Detail!.Lines);
        Assert.True(viewModel.CanAct);
    }

    [Fact]
    public async Task Detailed_view_adds_per_file_lines_and_simple_leaves_them_out()
    {
        var viewModel = await CreateAsync();

        await viewModel.Detail!.ShowDetailedCommand.ExecuteAsync();
        Assert.Contains(viewModel.Detail.Lines, line => line.Text == "uploaded Design brief.pdf");

        await viewModel.Detail.ShowSimpleCommand.ExecuteAsync();
        Assert.DoesNotContain(viewModel.Detail.Lines, line => line.Text == "uploaded Design brief.pdf");
    }

    [Fact]
    public async Task A_run_whose_lines_are_gone_keeps_its_row_and_shows_the_honest_paragraph()
    {
        var viewModel = await CreateAsync();
        viewModel.SelectPair(TestHost.TeamPairId);
        var repair = viewModel.Runs.Single(run => run.RunId == "run-team-repair");

        viewModel.SelectedRun = repair;
        await viewModel.Detail!.LoadAsync();

        Assert.Contains(repair, viewModel.Runs);
        Assert.False(viewModel.Detail.ReadFailed);
        Assert.Equal("This run's details are no longer available", viewModel.Detail.ErrorMessage);
    }

    [Fact]
    public async Task Sync_now_shows_the_host_reason_for_a_pair_waiting_on_a_notice()
    {
        var viewModel = await CreateAsync();
        viewModel.SelectPair(TestHost.TeamPairId);

        viewModel.SyncNowCommand.Execute(null);

        Assert.Equal(ReleasedCommandHost.Sample().Pairs.Single(p => p.Id == TestHost.TeamPairId).Problem, viewModel.ActionMessage);
        viewModel.SelectPair(TestHost.DesignPairId);
        Assert.False(viewModel.HasActionMessage);
    }

    [Fact]
    public async Task Live_lines_for_the_selected_run_append_once()
    {
        var host = TestHost.CreateHost();
        var viewModel = await CreateAsync(host);
        viewModel.SyncNowCommand.Execute(null);
        var run = viewModel.SelectedRun!;

        host.EmitLiveLine(run.RunId, "A live line");

        Assert.Single(viewModel.Detail!.Lines, line => line.Text == "A live line");
    }

    [Fact]
    public async Task A_typed_recent_refusal_is_visible_after_a_pair_success()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);
        var proxy = new TestHostProxy(host);
        var viewModel = new RunsViewModel(proxy, new SynchronousDispatcher(), ReleasedCommandHost.Sample());
        await viewModel.ApplyStatusAsync(status, false, true);
        viewModel.SyncNowCommand.Execute(null);
        proxy.RecentRunsHook = (_, _) => Task.FromResult(new RecentRunsResult(
            ChangeOutcome.Refused, Array.Empty<RunSummary>(), "recent refused"));

        await viewModel.ApplyStatusAsync(status, false, true);

        Assert.Contains("recent refused", viewModel.ActionMessage);
        Assert.Empty(viewModel.Runs);
    }

    [Fact]
    public async Task A_current_read_error_is_visible_after_a_pair_success()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);
        var proxy = new TestHostProxy(host);
        var viewModel = new RunsViewModel(proxy, new SynchronousDispatcher(), ReleasedCommandHost.Sample());
        await viewModel.ApplyStatusAsync(status, false, true);
        viewModel.SyncNowCommand.Execute(null);
        Assert.Equal(FakeHostText.RepairCompleted, viewModel.ActionMessage);
        proxy.RecentRunsHook = (_, _) => Task.FromException<RecentRunsResult>(
            new InvalidOperationException("recent read failed"));

        await viewModel.ApplyStatusAsync(status, false, true);

        Assert.Contains("recent read failed", viewModel.ActionMessage);
        Assert.Empty(viewModel.Runs);
    }

    [Fact]
    public async Task A_current_recent_read_failure_is_shown_as_an_error()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);
        var proxy = new TestHostProxy(host)
        {
            RecentRunsHook = (_, _) => Task.FromException<RecentRunsResult>(
                new InvalidOperationException("recent read failed")),
        };
        var viewModel = new RunsViewModel(proxy, new SynchronousDispatcher(), ReleasedCommandHost.Sample());

        await viewModel.ApplyStatusAsync(status, false, true);

        Assert.Contains("recent read failed", viewModel.ActionMessage);
    }


    private static async Task<RunsViewModel> CreateAsync(FakeHostClient? host = null)
    {
        host ??= TestHost.CreateHost();
        var viewModel = new RunsViewModel(host, new SynchronousDispatcher(), ReleasedCommandHost.Sample());
        var statusForApply = await TestHost.ReadStatusAsync(host); viewModel.ApplyStatus(statusForApply, false, TestHost.Usable(statusForApply));
        return viewModel;
    }
}
