using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host.Fake;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>Typed outcomes, pause independence and selectable scenarios introduced by the round-1 review.</summary>
public sealed class FakeHostContractTests
{
    [Fact]
    public async Task Pair_status_carries_the_account_id()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal(TestHost.WorkAccountId, TestHost.Pair(status, TestHost.DesignPairId).AccountId);
    }

    [Fact]
    public async Task Run_reads_are_typed_when_the_host_is_unreachable()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);

        var lines = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Simple,
            CancellationToken.None);

        Assert.Equal(RunLinesStatus.Refused, lines.Status);
        Assert.Equal(ChangeOutcome.HostNotRunning, lines.Outcome);
    }

    [Fact]
    public async Task A_line_refusal_is_told_apart_from_pruned_lines()
    {
        var host = TestHost.CreateHost();
        host.MarkRunLinesRefused("run-design-repair", "The host refused this read.");

        var refused = await host.GetRunLinesAsync("run-design-repair", RunLineDetail.Simple,
            CancellationToken.None);
        var pruned = await host.GetRunLinesAsync("run-team-repair", RunLineDetail.Simple,
            CancellationToken.None);

        Assert.Equal(RunLinesStatus.Refused, refused.Status);
        Assert.Equal("The host refused this read.", refused.RefusalText);
        Assert.Equal(RunLinesStatus.Unavailable, pruned.Status);
    }

    [Theory]
    [InlineData("--scenario=HostNotRunning", FakeHostScenario.HostNotRunning)]
    [InlineData("--scenario", FakeHostScenario.HostNoAnswer)]
    public void The_scenario_parser_reads_both_argument_forms(string argument, FakeHostScenario expected)
    {
        var arguments = argument == "--scenario"
            ? new[] { "--scenario", "HostNoAnswer" }
            : new[] { argument };

        Assert.Equal(expected, FakeHostScenarios.FromCommandLine(arguments));
    }

    [Fact]
    public async Task Each_selected_scenario_reaches_its_status()
    {
        var notRunning = TestHost.CreateHost(FakeHostScenario.HostNotRunning);
        var incompatible = TestHost.CreateHost(FakeHostScenario.Incompatible);
        var refused = TestHost.CreateHost(FakeHostScenario.StartupRefused);

        var notRunningStatus = await TestHost.ReadStatusAsync(notRunning);
        var incompatibleStatus = await TestHost.ReadStatusAsync(incompatible);
        var refusedStatus = await TestHost.ReadStatusAsync(refused);

        Assert.Equal(HostReachability.NotRunning, notRunningStatus.Reachability);
        Assert.Equal(HostCompatibility.Incompatible, incompatibleStatus.Compatibility);
        Assert.True(refusedStatus.StartupRefused);
    }

    [Fact]
    public async Task The_live_scenario_has_a_running_AutoSync_and_Repair_at_once()
    {
        var host = TestHost.CreateHost(FakeHostScenario.LiveAutoSyncAndRepair);
        var runs = await host.GetRecentRunsAsync(TestHost.DesignPairId, CancellationToken.None);

        Assert.Contains(runs.Runs, run => run.RunId == "run-design-live-autosync" &&
                                          run.Kind == RunKind.AutoSync &&
                                          run.Outcome == RunOutcome.Running);
        Assert.Contains(runs.Runs, run => run.RunId == "run-design-live-repair" &&
                                          run.Kind == RunKind.RepairRequested &&
                                          run.Outcome == RunOutcome.Running);

        var autoLines = await host.GetRunLinesAsync("run-design-live-autosync",
            RunLineDetail.Simple, CancellationToken.None);
        var repairLines = await host.GetRunLinesAsync("run-design-live-repair",
            RunLineDetail.Simple, CancellationToken.None);
        Assert.Contains(autoLines.Lines, line => line.Text == "AutoSync started");
        Assert.Contains(repairLines.Lines, line => line.Text == "Repair started (asked for)");
        Assert.DoesNotContain(repairLines.Lines, line => line.Text == "AutoSync started");

        LiveLinesEventArgs? received = null;
        host.LiveLinesReceived += (_, args) => received = args;
        host.EmitLiveLine("run-design-live-autosync", "live AutoSync line");

        Assert.NotNull(received);
        Assert.Equal("run-design-live-autosync", received.RunId);
        Assert.Contains(received.Lines, line => line.Text == "live AutoSync line");
    }

    [Fact]
    public async Task An_uncertain_start_is_distinct_from_a_confirmed_failure()
    {
        var host = TestHost.CreateHost();
        host.SetStartResult(new HostStartResult(HostStartStatus.Uncertain,
            "The start may have taken effect."));

        var result = await host.StartHostAsync(CancellationToken.None);

        Assert.Equal(HostStartStatus.Uncertain, result.Status);
        Assert.NotEqual(HostStartStatus.Failed, result.Status);
    }
}
