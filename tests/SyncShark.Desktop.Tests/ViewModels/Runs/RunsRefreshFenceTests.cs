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
        proxy.ReadPageHook = async (target, cancellationToken) =>
        {
            if (target.Pair != TestHost.DesignPairId)
            {
                return new ApiResult(ApiResult.Ok,new LinePage([],0,null));
            }

            entered.TrySetResult();
            await gate.Task;
            return new ApiResult(ApiResult.Ok,new LinePage([stale],1,null));
        };
        var viewModel = new RunsViewModel(proxy, new SynchronousDispatcher(), Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost.Sample());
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
