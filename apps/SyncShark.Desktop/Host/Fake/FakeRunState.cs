using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>A mutable run inside the fake host. It produces the same immutable contract values the real host will.</summary>
internal sealed class FakeRunState
{
    private readonly List<RunLine> _lines = [];
    private long Position => _lines.Count == 0 ? 0 : _lines[^1].Sequence;

    internal FakeRunState(string runId, string pairId, RunKind kind, DateTimeOffset startedAt)
    {
        RunId = runId;
        PairId = pairId;
        Kind = kind;
        StartedAt = startedAt;
        Outcome = RunOutcome.Running;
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

    internal RunLine Append(string text, bool isPerFile = false, long? sequence = null)
    {
        var line = new RunLine(sequence ?? Position + 1, text, isPerFile);
        line.InsertInto(_lines, row => row.Sequence.CompareTo(line.Sequence), () => line);
        return line;
    }

    internal void End(RunOutcome outcome, DateTimeOffset endedAt)
    {
        Outcome = outcome;
        EndedAt = endedAt;
    }

    internal RunSummary ToSummary()
    {
        return new RunSummary(RunId, PairId, Kind, StartedAt, EndedAt, Outcome);
    }
}
