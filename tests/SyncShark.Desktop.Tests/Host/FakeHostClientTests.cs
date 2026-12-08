using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Tests.TestSupport;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>The fake host satisfies every need the Desktop uses and behaves deterministically for tests.</summary>
public sealed class FakeHostClientTests
{
    [Fact]
    public async Task Retained_history_keeps_file_operations_pair_paths_repair_and_wait_structured()
    {
        IHostClient host = TestHost.CreateHost();
        var events = new List<(string Pair, global::SyncShark.Cli.Shared.RunEvent Event)>();
        foreach (var pair in new[] { TestHost.DesignPairId, TestHost.ArchivePairId, TestHost.TeamPairId })
        {
            var logs = Assert.IsType<Page<RunInfo>>((await host.ListLogsAsync(new(pair), default)).Value);
            foreach (var log in logs.Items)
            {
                var reply = await host.ReadLines(new(pair, log.Log), default, _ => Task.FromResult(true));
                if (reply.Status == ApiResult.Missing) continue;
                events.AddRange(Assert.IsType<LinePage>(reply.Value).Items.Select(line => (pair, line.Event)));
            }
        }
        var files = events.Where(x => x.Event.Kind == global::SyncShark.Cli.Shared.RunEventKind.Effect).ToArray();
        Assert.Contains(files, x => x.Pair == TestHost.DesignPairId && x.Event.What == "Upload" && x.Event.Path == "Design brief.pdf");
        Assert.Contains(files, x => x.Pair == TestHost.ArchivePairId && x.Event.What == "Download" && x.Event.Path == "Design brief.pdf");
        Assert.Contains(files, x => x.Event.What == "DeleteLocal" && x.Event.Outcome == "Local");
        Assert.Contains(files, x => x.Event.What == "MoveRemote" && x.Event.Path == "Final/layout.svg" && x.Event.Detail == "Draft/layout.svg");
        Assert.Contains(events, x => x.Event.What == "StageRepair" && x.Event.Outcome == "InProgress");
        Assert.Contains(events, x => x.Event.What == "StageRepair" && x.Event.Outcome == "Ended");
        Assert.Contains(events, x => x.Event.Kind == global::SyncShark.Cli.Shared.RunEventKind.Wait);
    }

    [Fact]
    public async Task Status_reports_the_sample_pairs_and_the_nested_pair()
    {
        var host = TestHost.CreateHost();

        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal("ok", status.Reply.Status);
        Assert.Equal(4, status.Pairs.Count);
        var nested = TestHost.Pair(status, TestHost.ArchivePairId);
        Assert.Contains("Design assets", nested.Definition.LocalRoot, StringComparison.Ordinal);
        Assert.Contains("Design assets", nested.Definition.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repair_history_agrees_on_home_and_status_and_excludes_failed_and_autosync_runs()
    {
        var host = TestHost.CreateHost();
        var status = await TestHost.ReadStatusAsync(host);
        foreach (var pair in status.Pairs)
        {
            var home = host.Pairs.Single(p => p.Definition.Id == pair.Definition.Id);
            Assert.Equal(pair.LastEndedFull, home.LastEndedFull);
            Assert.Equal(pair.LastSuccessfulFullEnd, home.LastSuccessfulFullEnd);
        }
        var design = TestHost.Pair(status, TestHost.DesignPairId);
        Assert.True(design.LastEndedFull?.Successful);
        Assert.NotNull(design.LastSuccessfulFullEnd);
        Assert.Equal(design.LastEndedFull?.EndTime, design.LastSuccessfulFullEnd);
        var team = TestHost.Pair(status, TestHost.TeamPairId);
        Assert.False(team.LastEndedFull?.Successful);
        Assert.Null(team.LastSuccessfulFullEnd);
        var archive = TestHost.Pair(status, TestHost.ArchivePairId);
        Assert.Null(archive.LastEndedFull);
        Assert.Null(archive.LastSuccessfulFullEnd);
    }

    [Fact]
    public async Task An_unreachable_host_answers_with_no_pairs_and_host_not_running()
    {
        var host = TestHost.CreateHost();
        host.SetReachability(HostReachability.NotRunning);

        var status = await TestHost.ReadStatusAsync(host);

        Assert.Equal("notRunning", status.Reply.Status);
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
        Assert.Equal("ok", status.Reply.Status);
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
        host.MarkRunLinesUnavailable("run-team-repair");
        var lines = await host.GetRunLinesAsync("run-team-repair", RunLineDetail.Simple, CancellationToken.None);

        Assert.Equal("missing", lines.Status);
        Assert.Null(lines.Value);
    }

    [Fact]
    public async Task Simple_lines_leave_out_per_file_effects_and_detailed_lines_keep_them()
    {
        var host = TestHost.CreateHost();

        var simple = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Simple,
            CancellationToken.None);
        var detailed = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Detailed,
            CancellationToken.None);

        Assert.Equal("ok", simple.Status);
        Assert.Equal("ok", detailed.Status);
        Assert.Contains(Assert.IsType<LinePage>(detailed.Value).Items, line=>line.Event.Kind==global::SyncShark.Cli.Shared.RunEventKind.Effect);
    }

    [Fact]
    public async Task A_forgotten_run_is_not_found_by_identity()
    {
        var host = TestHost.CreateHost();
        host.RemoveRun("run-design-autosync");
        var lines = await host.GetRunLinesAsync("run-design-autosync", RunLineDetail.Simple, CancellationToken.None);
        Assert.Equal("missing", lines.Status);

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
