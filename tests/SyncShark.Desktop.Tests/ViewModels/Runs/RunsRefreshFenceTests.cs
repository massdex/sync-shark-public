using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>R03: a status loss fences an outstanding read, and untrusted mutations re-read status.</summary>
public sealed class RunsRefreshFenceTests
{
    [Fact]
    public async Task A_status_loss_discards_an_outstanding_recent_runs_reply()
    {
        var host = TestHost.CreateHost();
        var proxy = new TestHostProxy(host);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // An in-window row the default view would show, so only the fence can keep it out.
        var stale = new LogLineInfo(DateTimeOffset.Now, new(RunEventKind.Effect, "Upload", "docs/stale.txt", "", "Remote"));
        proxy.ActivityRequestHook = async (target, cancellationToken) =>
        {
            var line = new RunLine(1, TestHost.DesignPairId, "log", stale.At, stale.Event) { RecordStart = 0, RecordEnd = 1 };
            entered.TrySetResult();
            await gate.Task;
            Assert.True(cancellationToken.IsCancellationRequested);
            return new ApiResult(ApiResult.Ok, new ActivityPage([new(line, null, "Pair A")],
                target with { Action = ActivityRead.Older, Anchor = [new(TestHost.DesignPairId, "log", 0, 1)], Positions = [] }, false));
        };
        using var viewModel = new RunsViewModel(proxy, new SynchronousDispatcher(), proxy);
        var reachable = await TestHost.ReadStatusAsync(host);
        var firstLoad = viewModel.ApplyPairsAsync(reachable.Pairs,true,true);
        await entered.Task;
        host.SetReachability(HostReachability.NotRunning);
        var down = await TestHost.ReadStatusAsync(host);
        await viewModel.ApplyPairsAsync(down.Pairs,false,true);

        gate.SetResult();
        await firstLoad;

        Assert.Empty(viewModel.Runs);
        Assert.Null(viewModel.Detail);
        Assert.False(viewModel.CanAct);
    }

}
