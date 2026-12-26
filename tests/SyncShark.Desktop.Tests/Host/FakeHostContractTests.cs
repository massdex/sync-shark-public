using SyncShark.Cli.Shared;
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

        Assert.Equal(TestHost.WorkAccountId, TestHost.Pair(status, TestHost.DesignPairId).Definition.ConnectionId);
    }

    [Fact]
    public async Task Run_reads_are_typed_when_the_host_is_unreachable()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);

        var lines = await host.ReadLines(host.HistoryTarget("run-design-autosync")!, CancellationToken.None, _ => Task.FromResult(true));

        Assert.Equal("notRunning", lines.Status);
        Assert.Null(lines.Value);
    }

    [Fact]
    public async Task A_line_refusal_is_told_apart_from_pruned_lines()
    {
        var host = TestHost.CreateHost();
        host.MarkRunLinesRefused("run-design-repair", "The host refused this read.");

        var refused = await host.ReadLines(host.HistoryTarget("run-design-repair")!, CancellationToken.None, _ => Task.FromResult(true));
        host.MarkRunLinesUnavailable("run-team-repair");
        var pruned = await host.ReadLines(host.HistoryTarget("run-team-repair")!, CancellationToken.None, _ => Task.FromResult(true));

        Assert.Equal("refused", refused.Status);
        Assert.Equal("The host refused this read.", refused.Reason);
        Assert.Equal("missing", pruned.Status);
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
    public void The_scenario_parser_tells_an_absent_switch_from_an_unknown_name()
    {
        Assert.Null(FakeHostScenarios.FromCommandLine(["--tray"]));
        Assert.Equal(FakeHostScenario.Default, FakeHostScenarios.FromCommandLine(["--scenario=Unknown"]));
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

        Assert.Equal("notRunning", notRunningStatus.Reply.Status);
        Assert.NotEqual(ApiWire.Version,incompatibleStatus.Host!.Version);
        Assert.Equal("refused",refusedStatus.Host!.State);
    }

    [Fact]
    public async Task The_live_scenario_has_a_running_AutoSync_and_Repair_at_once()
    {
        var host = TestHost.CreateHost(FakeHostScenario.LiveAutoSyncAndRepair);
        var runs = await host.GetRecentRunsAsync(TestHost.DesignPairId, CancellationToken.None);

        Assert.Contains(Assert.IsType<Page<RunInfo>>(runs.Value).Items,r=>r.Log=="run-design-live-autosync" && r.Current);
        Assert.Equal("run-design-live-repair",TestHost.Pair(await TestHost.ReadStatusAsync(host),TestHost.DesignPairId).RunningFull?.Log);
        var autoLines = await host.ReadLines(host.HistoryTarget("run-design-live-autosync")!, CancellationToken.None, _ => Task.FromResult(true));
        var repairLines = await host.ReadLines(host.HistoryTarget("run-design-live-repair")!, CancellationToken.None, _ => Task.FromResult(true));
        Assert.Contains(Assert.IsType<LinePage>(autoLines.Value).Items, line => line.Event.What == "StageListing");
        Assert.Contains(Assert.IsType<LinePage>(repairLines.Value).Items, line => line.Event.What == "StageRepair");
        Assert.DoesNotContain(Assert.IsType<LinePage>(repairLines.Value).Items, line => line.Event.What == "StageListing");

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

    /// <summary>A read reply notifies no watcher; a state-changing act notifies exactly one.</summary>
    [Fact]
    public async Task A_drive_list_read_changes_nothing_but_a_state_act_notifies()
    {
        var host = TestHost.CreateHost();
        var signals = 0;
        host.Commands.Changed += () => signals++;

        var read = await host.Commands.Call(HostMethods.DriveList, new Empty());

        Assert.True(read.IsOk());
        Assert.Equal(0, signals);
        var act = await host.Commands.Call(HostMethods.PairSetPaused, new SetPaused(true, TestHost.DesignPairId));
        Assert.True(act.IsOk());
        Assert.Equal(1, signals);
    }

    /// <summary>An unknown catalog operation kind is refused, never silently treated as a read.</summary>
    [Fact]
    public void An_unknown_operation_kind_is_refused()
    {
        Assert.Throws<System.IO.InvalidDataException>(() => global::SyncShark.Core.Contracts.CliCatalogResource.ChangesState("bogus"));
    }

    /// <summary>Filtering precedes the returned-record limit and each cursor is a physical position.</summary>
    [Fact]
    public async Task Fixture_retains_markers_scopes_dates_and_seeks_sparse_positions()
    {
        var state = new FakeHostState();
        var commands = ReleasedCommandHost.Sample(state);
        var runs = new FakeRunService(state, new());
        DateTimeOffset day = DateTime.Today;
        var run = new FakeRunState("a", TestHost.DesignPairId, RunHistory.Repair, "trigger", day);
        state.Runs.Add(run.RunId, run);
        RunEvent File(string path) => new(RunEventKind.Effect, "Upload", path, "", "Remote");
        run.Append(File("Dir/old"), 10, day.AddDays(-2));
        run.Append(File("Dir/hit"), 20, day);
        run.Append(File("Other/path"), 30, day.AddDays(-1));
        for (int i = 0; i <= global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize; i++)
            run.Append(File("Dir/tomorrow"), at: day.AddDays(1));
        var last = run.End(RunHistory.Completed, day.AddMinutes(-1));
        var request = new RunLines(run.PairId, run.RunId, ShowFiles: true, Since: day, Until: day.AddDays(1), Older: new());
        var all = Assert.IsType<LinePage>((await runs.ReadPageAsync(request, default)).Value);
        Assert.Equal(new long?[] {last.RecordEnd, 20, 1}, all.Items.Select(i => i.RecordEnd));
        Assert.Equal(last.RecordEnd, all.End);
        Assert.Null(all.Older!.Before);
        var scoped = Assert.IsType<LinePage>((await runs.ReadPageAsync(request with { Scope = new("Dir", true) }, default)).Value);
        Assert.Equal(day.AddDays(-2), scoped.PreviousUtc);
        Assert.Equal(10, Assert.Single(scoped.Items).RecordStart);
        var seek = new RunLines(run.PairId, run.RunId, 10, true, 20);
        var positioned = Assert.IsType<LinePage>((await runs.ReadPageAsync(seek, default)).Value);
        Assert.Equal(20, Assert.Single(positioned.Items).RecordEnd);
        Assert.Empty(Assert.IsType<LinePage>((await runs.ReadPageAsync(seek with { ShowFiles = false }, default)).Value).Items);
    }
}
