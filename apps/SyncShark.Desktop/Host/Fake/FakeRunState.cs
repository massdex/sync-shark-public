using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>A mutable run inside the fake host. It produces the same immutable contract values the real host will.</summary>
internal sealed class FakeRunState
{
    private readonly List<RunLine> _lines = [];
    private RunHistory summary;
    private long Position => _lines.Count == 0 ? 0 : _lines[^1].Sequence;

    internal FakeRunState(string runId, string pairId, RunKind kind, DateTimeOffset startedAt)
    {
        RunId = runId;
        PairId = pairId;
        Kind = kind;
        StartedAt = startedAt;
        Outcome = RunOutcome.Running;
        summary = new(kind == RunKind.AutoSync ? RunHistory.AutoSync : RunHistory.Repair, kind == RunKind.RepairRequested ? LogLine.Requested : LogLine.Automatic, startedAt, RunHistory.Running);
        Append(RunEvent.Parse(summary.Line()));
    }

    internal string RunId { get; }

    internal string PairId { get; }

    internal RunKind Kind { get; }

    internal DateTimeOffset StartedAt { get; }

    internal DateTimeOffset? EndedAt { get; private set; }

    internal RunOutcome Outcome { get; private set; }

    internal bool LinesAvailable { get; set; } = true;

    /// <summary>When set, a line read is refused with this text rather than reported as pruned.</summary>
    internal string? LinesRefusalText { get; set; }

    internal bool IsLive => Outcome == RunOutcome.Running;

    internal IEnumerable<RunLine> Lines => _lines;

    internal RunLine Append(RunEvent item, long? sequence = null, DateTimeOffset? at = null)
    {
        summary = summary.Count(item);
        var line = new RunLine(sequence ?? Position + 1, PairId, RunId, at ?? StartedAt.AddTicks(Position), item);
        line.InsertInto(_lines, row => row.Sequence.CompareTo(line.Sequence), () => line);
        return line;
    }

    internal RunLine End(RunOutcome outcome, DateTimeOffset endedAt)
    {
        Outcome = outcome;
        EndedAt = endedAt;
        summary = summary with { Outcome = outcome switch { RunOutcome.Completed => RunHistory.Completed, RunOutcome.StoppedByHostStop => RunHistory.ServiceStopped, RunOutcome.StoppedByPause => RunHistory.Paused, _ => RunHistory.Failure } };
        return Append(RunEvent.Parse(summary.Line()),at:endedAt);
    }

}
