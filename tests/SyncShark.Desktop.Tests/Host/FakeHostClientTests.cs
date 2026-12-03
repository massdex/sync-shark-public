using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>The fake host satisfies every need the Desktop uses and behaves deterministically for tests.</summary>
public sealed class FakeHostClientTests
{
    [Fact]
    public async Task Status_reports_the_sample_pairs_and_the_nested_pair()
    {
        var host = TestHost.CreateHost();

        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal(HostReachability.Ok, status.Reachability);
        Assert.Equal(4, status.Pairs.Count);
        var nested = TestHost.Pair(status, TestHost.ArchivePairId);
        Assert.Contains("Design assets", nested.LocalRoot, StringComparison.Ordinal);
        Assert.Contains("Design assets", nested.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_host_answers_with_no_pairs_and_host_not_running()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);

        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal(HostReachability.NotRunning, status.Reachability);
        Assert.Empty(status.Pairs);
    }

    [Fact]
    public async Task Starting_an_absent_host_becomes_ready_and_the_status_returns()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);

        var started = await host.StartHostAsync(CancellationToken.None);
        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal(HostStartStatus.Ready, started.Status);
        Assert.Equal(HostReachability.Ok, status.Reachability);
        Assert.Equal(4, status.Pairs.Count);
    }

    [Fact]
    public async Task A_scripted_start_refusal_is_returned_once()
    {
        var host = TestHost.CreateHost();
        host.SetStartResult(new HostStartResult(HostStartStatus.NotTrusted,
            "This Sync Shark copy can't be verified."));

        var first = await host.StartHostAsync(CancellationToken.None);
        var second = await host.StartHostAsync(CancellationToken.None);

        Assert.Equal(HostStartStatus.NotTrusted, first.Status);
        Assert.Equal(HostStartStatus.Ready, second.Status);
    }

    [Fact]
    public async Task Run_lines_are_unavailable_when_the_host_no_longer_keeps_them()
    {
        var host = TestHost.CreateHost();
        var runs = await host.GetRecentRunsAsync(TestHost.TeamPairId, CancellationToken.None);
        var repair = runs.Runs.Single(run => run.RunId == "run-team-repair");

        var lines = await host.GetRunLinesAsync(repair.RunId, RunLineDetail.Simple, CancellationToken.None);

        Assert.Equal(RunLinesStatus.Unavailable, lines.Status);
        Assert.Empty(lines.Lines);
    }

    [Fact]
    public async Task Simple_lines_leave_out_per_file_effects_and_detailed_lines_keep_them()
    {
        var host = TestHost.CreateHost();

        var simple = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Simple,
            CancellationToken.None);
        var detailed = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Detailed,
            CancellationToken.None);

        Assert.Equal(RunLinesStatus.Available, simple.Status);
        Assert.DoesNotContain(simple.Lines, line => line.IsPerFile);
        Assert.Contains(detailed.Lines, line => line.IsPerFile);
    }

    [Fact]
    public async Task A_forgotten_run_is_not_found_by_identity()
    {
        var host = TestHost.CreateHost();
        host.RemoveRun("run-design-autosync");
        var lines = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Simple, CancellationToken.None);
        Assert.Equal(RunLinesStatus.Unavailable, lines.Status);

    }

    [Fact]
    public void Live_lines_identify_the_run()
    {
        var host = TestHost.CreateHost();
        LiveLinesEventArgs? captured = null;
        host.LiveLinesReceived += (_, eventArgs) => captured = eventArgs;

        host.EmitLiveLine("run-design-autosync", "Working");

        Assert.NotNull(captured);
        Assert.Equal("run-design-autosync", captured!.RunId);
        Assert.Equal("Working", captured.Lines[0].Text);
    }
}
