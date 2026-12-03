using System.Collections.Specialized;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>R14/R05/R17: complete run detail, preserved Simple summary, in-place live append, no reset.</summary>
public sealed class RunDetailCompletenessTests
{
    [Fact]
    public async Task A_long_run_keeps_line_one_and_the_simple_summary()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var lines = new List<RunLine> { new(1, "AutoSync started") };
        for (var sequence = 2; sequence <= 250; sequence++)
        {
            lines.Add(new RunLine(sequence, "file " + sequence, true));
        }

        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, detail, _) => Task.FromResult(new RunLinesResult(
                RunLinesStatus.Available,
                detail == RunLineDetail.Simple
                    ? lines.Where(line => !line.IsPerFile).ToArray()
                    : lines.ToArray(), ChangeOutcome.Done,
                null)),
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);

        await viewModel.LoadAsync();
        Assert.Single(viewModel.Lines);
        Assert.Equal("AutoSync started", viewModel.Lines[0].Text);

        await viewModel.ShowDetailedCommand.ExecuteAsync();
        Assert.Equal(250, viewModel.Lines.Count);
        Assert.Equal(1, viewModel.Lines[0].Sequence);

        await viewModel.ShowSimpleCommand.ExecuteAsync();
        Assert.Single(viewModel.Lines);
        Assert.Equal("AutoSync started", viewModel.Lines[0].Text);
    }

    [Fact]
    public async Task A_live_line_is_inserted_without_replacing_the_rows()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var snapshot = await host.GetRunLinesAsync(summary.RunId, RunLineDetail.Simple,
            CancellationToken.None);
        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, _, _) => Task.FromResult(snapshot),
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        await viewModel.LoadAsync();
        var firstRow = viewModel.Lines[0];
        var changes = new List<NotifyCollectionChangedAction>();
        viewModel.Lines.CollectionChanged += (_, e) => changes.Add(e.Action);

        var line = host.EmitLiveLine(summary.RunId, "live after snapshot");

        Assert.Contains(viewModel.Lines, row => row.Sequence == line.Sequence);
        Assert.Same(firstRow, viewModel.Lines[0]);
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
        Assert.Contains(NotifyCollectionChangedAction.Add, changes);
    }

    [Fact]
    public async Task Entire_retained_run_is_available_including_first_and_last_lines()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var lines = new List<RunLine> { new(1, "AutoSync started") };
        var count = 2025;
        for (var sequence = 2; sequence <= count; sequence++)
        {
            lines.Add(new RunLine(sequence, "file " + sequence, true));
        }

        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, detail, _) => Task.FromResult(new RunLinesResult(
                RunLinesStatus.Available,
                detail == RunLineDetail.Simple
                    ? lines.Where(line => !line.IsPerFile).ToArray()
                    : lines.ToArray(), ChangeOutcome.Done,
                null)),
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);

        await viewModel.LoadAsync();
        await viewModel.ShowDetailedCommand.ExecuteAsync();

        Assert.Contains(viewModel.Lines, row => row.Sequence == 1);
        Assert.Equal(count, viewModel.Lines.Count);
        Assert.Equal(count, viewModel.Lines[^1].Sequence);
    }

    [Fact]
    public async Task Delayed_snapshot_preserves_live_lines_past_the_old_limit()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proxy = new TestHostProxy(host)
        {
            LinesHook = async (_, _, _) =>
            {
                await gate.Task;
                return new RunLinesResult(RunLinesStatus.Available,
                    new[] { new RunLine(1, "summary") }, ChangeOutcome.Done, null);
            },
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        var load = viewModel.LoadAsync();
        await WaitUntilAsync(() => viewModel.IsLoading);
        for (var index = 0; index < 510; index++)
        {
            host.EmitLiveLineWithSequence(summary.RunId, index + 2, "staged " + index);
        }

        gate.SetResult();
        await load;
        Assert.False(viewModel.ReadFailed);
        Assert.Equal(511, viewModel.Lines.Count);
    }

    [Fact]
    public async Task A_detailed_retry_after_a_failed_switch_keeps_the_file_lines()
    {
        var host = TestHost.CreateHost();
        var summary = await TestHost.DesignAutoSyncSummaryAsync(host);
        var simple = new[]
        {
            new RunLine(1, "summary 1"), new RunLine(4, "summary 4"),
            new RunLine(5, "summary 5"),
        };
        var detailed = new[]
        {
            new RunLine(1, "summary 1"), new RunLine(2, "file 2", true),
            new RunLine(3, "file 3", true), new RunLine(4, "summary 4"),
            new RunLine(5, "summary 5"), new RunLine(6, "file 6", true),
        };
        var detailedCalls = 0;
        var proxy = new TestHostProxy(host)
        {
            LinesHook = (_, detail, _) =>
            {
                if (detail == RunLineDetail.Simple)
                {
                    return Task.FromResult(new RunLinesResult(RunLinesStatus.Available,
                        simple, ChangeOutcome.Done, null));
                }

                if (Interlocked.Increment(ref detailedCalls) == 1)
                {
                    return Task.FromException<RunLinesResult>(
                        new System.IO.IOException("detailed read failed"));
                }

                return Task.FromResult(new RunLinesResult(RunLinesStatus.Available,
                    detailed, ChangeOutcome.Done, null));
            },
        };
        var viewModel = new RunDetailViewModel(proxy, new SynchronousDispatcher(), summary);
        await viewModel.LoadAsync();

        await viewModel.ShowDetailedCommand.ExecuteAsync();
        Assert.Equal(new long[] { 1, 4, 5 }, viewModel.Lines.Select(row => row.Sequence));
        Assert.Equal("detailed read failed", viewModel.ErrorMessage);
        Assert.True(viewModel.RetryLogCommand.CanExecute(null));
        host.EmitLiveLineWithSequence(summary.RunId, 7, "observed while failed");
        Assert.Equal(new long[] { 1, 4, 5 }, viewModel.Lines.Select(row => row.Sequence));
        proxy.LinesHook = (_, _, _) => Task.FromResult<RunLinesResult>(null!);
        await viewModel.RetryLogCommand.ExecuteAsync();
        Assert.Equal(3, viewModel.Lines.Count);
        Assert.True(viewModel.RetryLogCommand.CanExecute(null));
        proxy.LinesHook = (_, _, _) => Task.FromResult(new RunLinesResult(RunLinesStatus.Available, detailed, ChangeOutcome.Done, null));
        await viewModel.RetryLogCommand.ExecuteAsync();

        Assert.Equal(Enumerable.Range(1, 7).Select(i => (long)i), viewModel.Lines.Select(row => row.Sequence));
        Assert.Null(viewModel.ErrorMessage);
        Assert.Contains(viewModel.Lines, row => row.Text == "file 2");
        Assert.Contains(viewModel.Lines, row => row.Text == "file 3");
        Assert.Contains(viewModel.Lines, row => row.Text == "file 6");
        Assert.False(viewModel.ReadFailed);
    }

    [Fact]
    public async Task A_throwing_command_notification_never_latches_the_command()
    {
        var host = TestHost.CreateHost();
        using var vm = new RunDetailViewModel(host, new SynchronousDispatcher(), await TestHost.DesignAutoSyncSummaryAsync(host));
        var cmd = vm.ShowDetailedCommand;
        EventHandler failure = (_, _) => throw new InvalidOperationException("notification failed");
        cmd.CanExecuteChanged += failure;
        await cmd.ExecuteAsync();
        Assert.False(cmd.IsExecuting);
        Assert.Equal("notification failed", vm.ErrorMessage);
        Assert.False(vm.RetryLogCommand.CanExecute(null));
        cmd.CanExecuteChanged -= failure;
        await cmd.ExecuteAsync();
        Assert.True(vm.IsDetailed);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var index = 0; index < 100; index++)
        {
            if (condition())
            {
                return;
            }

            await Task.Yield();
        }

        throw new TimeoutException("The expected asynchronous step did not start.");
    }

}
