using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels.Runs;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels.Runs;

/// <summary>Rule 2: run state moves Queued -> Running -> Terminal and a terminal state is final.</summary>
public sealed class RunStateRulesTests
{
    [Fact]
    public void A_terminal_observation_cannot_be_replaced_by_an_older_running_one()
    {
        var started = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        var terminal = new RunSummary("run", "pair", RunKind.RepairRequested, started,
            started.AddMinutes(1), RunOutcome.Completed);
        var running = terminal with { EndedAt = null, Outcome = RunOutcome.Running };

        Assert.False(RunStateRules.IsForward(terminal, running));
        Assert.True(RunStateRules.IsForward(running, terminal));
    }
}
