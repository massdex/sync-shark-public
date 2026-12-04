using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>R05: snapshot and live lines merge without loss or duplicates, and unavailable closes the table.</summary>
public sealed class RunDetailSnapshotTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("Read declined by host")]
    public async Task Pages_are_visible_before_completion_and_survive_a_later_error(string? reason)
    {
        var host=TestHost.CreateHost();
        var next=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var page=(LinePage)TestHost.Lines([new RunLine(1,"first")]).Value!;
        var proxy=new TestHostProxy(host) { PagesHook=async more=> {
            Assert.True(await more(page with {Next=page.Position}));
            Assert.True(await more(page with {Position=2,Next=2}));
            return await next.Task;
        } };
        using var detail=new RunDetailViewModel(proxy,new SynchronousDispatcher(),await TestHost.DesignAutoSyncSummaryAsync(host));
        var loading=detail.LoadAsync();
        Assert.False(loading.IsCompleted);
        Assert.False(detail.IsLoading);
        Assert.Equal(new long[]{1,2},detail.Lines.Select(row=>row.Sequence));
        var first=detail.Lines[0];
        next.SetResult(new(ApiResult.Unavailable,Reason:reason));
        await loading;
        Assert.Equal(2,detail.Lines.Count);
        Assert.Same(first,detail.Lines[0]);
        Assert.True(detail.ReadFailed);
        Assert.False(detail.LinesClosed);
        Assert.Equal(reason??ApiResult.Unavailable,detail.ErrorMessage);

        proxy.PagesHook=_=>Task.FromResult(new ApiResult(ApiResult.Unreadable,Reason:reason));
        await detail.RetryLogCommand.ExecuteAsync();
        Assert.Equal(2,detail.Lines.Count);
        Assert.Same(first,detail.Lines[0]);
        Assert.True(detail.RetryLogCommand.CanExecute(null));
        Assert.Equal(reason??ApiResult.Unreadable,detail.ErrorMessage);
    }

    [Fact]
    public async Task Run_header_uses_only_a_recorded_start()
    {
        var host=TestHost.CreateHost();
        var pair=(await TestHost.ReadStatusAsync(host)).Pairs.First();
        var at=DateTimeOffset.UnixEpoch;
        foreach(var start in new DateTimeOffset?[]{at,null}) {
            var summary=RunRowViewModel.Recent([],pair with {RunningFull=new("log",0,StartTime:start),LastEndedFull=null}).Single();
            using var detail=new RunDetailViewModel(host,new SynchronousDispatcher(),summary);
            Assert.Equal(RunRowViewModel.LocalTime(start),summary.StartText);
            Assert.Contains(summary.StartText,detail.HeaderText);
        }
        Assert.Equal(RunRowViewModel.LocalTime(at),RunRowViewModel.Recent([new("log",at.UtcDateTime,true)],null).Single().StartText);
    }

    [Fact]
    public async Task Paused_detail_does_not_append_a_matching_live_event() {
        var host=TestHost.CreateHost(); var summary=await TestHost.DesignAutoSyncSummaryAsync(host);
        using var detail=new RunDetailViewModel(host,new SynchronousDispatcher(),summary);
        await detail.LoadAsync(); detail.SetFollowing(false); var count=detail.Lines.Count;
        host.EmitLiveLine(summary.RunId,"same log while paused"); Assert.Equal(count,detail.Lines.Count);
    }

    [Fact]
    public async Task A_live_line_received_during_a_delayed_snapshot_survives_the_merge()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var snapshot = await host.GetRunLinesAsync(summary.RunId, RunLineDetail.Simple,
            CancellationToken.None);
        var proxy = new TestHostProxy(host);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.LinesHook = async (_, _, _) =>
        {
            await gate.Task;
            return snapshot;
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);

        var load = viewModel.LoadAsync();
        host.EmitLiveLineWithSequence(summary.RunId, 1, "conflicting live text");
        var line = host.EmitLiveLine(summary.RunId, "line while loading");
        Assert.Empty(viewModel.Lines);
        gate.SetResult();
        await load;

        Assert.Contains(viewModel.Lines, row => row.Sequence == line.Sequence);
        Assert.Contains(viewModel.Lines, line => line.Text == "AutoSync started");
    }

    [Fact]
    public async Task Switching_views_keeps_both_views_lines()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var proxy = new TestHostProxy(host);
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        await viewModel.LoadAsync();
        Assert.DoesNotContain(viewModel.Lines, line => line.Text == "uploaded Design brief.pdf");

        await viewModel.ShowDetailedCommand.ExecuteAsync();
        Assert.Contains(viewModel.Lines, line => line.Text == "uploaded Design brief.pdf" &&
                                                line.ScopeText == "File");

        var reply = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        proxy.PagesHook = _ => reply.Task;
        var switching = viewModel.ShowSimpleCommand.ExecuteAsync();
        Assert.DoesNotContain(viewModel.Lines, line => line.IsPerFile);
        reply.SetResult(new(ApiResult.Unreadable));
        await switching;
        Assert.True(viewModel.RetryLogCommand.CanExecute(null));
        Assert.Contains(viewModel.Lines, line => line.Text == "AutoSync started");
        proxy.PagesHook = null;
        Assert.DoesNotContain(viewModel.Lines, line => line.Text == "uploaded Design brief.pdf");

        await viewModel.ShowDetailedCommand.ExecuteAsync();
        Assert.Contains(viewModel.Lines, line => line.Text == "uploaded Design brief.pdf" &&
                                                line.ScopeText == "File");
    }

    [Fact]
    public async Task A_live_line_for_another_run_is_ignored()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var viewModel = new RunDetailViewModel(host, new SynchronousDispatcher(), summary);
        await viewModel.LoadAsync();

        host.EmitLiveLine("run-design-repair", "belongs to another run");

        Assert.DoesNotContain(viewModel.Lines, line => line.Text == "belongs to another run");
    }

    [Fact]
    public async Task An_unavailable_answer_clears_rows_and_blocks_later_live_lines()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var viewModel = new RunDetailViewModel(host, new SynchronousDispatcher(), summary);
        await viewModel.LoadAsync();

        host.MarkRunLinesUnavailable(summary.RunId);
        await viewModel.LoadAsync();
        host.EmitLiveLine(summary.RunId, "after unavailable");

        Assert.Empty(viewModel.Lines);
        Assert.False(viewModel.ReadFailed);
        Assert.False(viewModel.RetryLogCommand.CanExecute(null));
        Assert.Equal("This run's details are no longer available", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task A_line_refusal_keeps_its_host_reason()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        host.MarkRunLinesRefused(summary.RunId, "The host refused this read.");
        var viewModel = new RunDetailViewModel(host, new SynchronousDispatcher(), summary);

        await viewModel.LoadAsync();

        Assert.True(viewModel.ReadFailed);
        Assert.True(viewModel.RetryLogCommand.CanExecute(null));
        Assert.Equal("The host refused this read.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task A_terminal_update_reads_final_rows_and_does_not_reopen()
    {
        var host = TestHost.CreateHost();
        var terminal = await TestHost.DesignAutoSyncSummaryAsync(host);
        var running = terminal with { Outcome = RunOutcome.Running, EndedAt = null };
        using var detail = new RunDetailViewModel(host, new SynchronousDispatcher(), running);
        detail.UpdateSummary(terminal);
        await Task.Yield();
        Assert.NotEmpty(detail.Lines);
        detail.UpdateSummary(running);
        Assert.False(detail.IsRunning);
    }

}
