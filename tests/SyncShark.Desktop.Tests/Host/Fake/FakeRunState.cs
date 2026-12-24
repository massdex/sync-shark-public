using LogLine = SyncShark.Core.Contracts.LogLine;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>
/// A mutable run inside the fake host. Its kind, trigger and outcome are the run history record the real host writes,
/// and it produces the same immutable contract values the real host will.
/// </summary>
internal sealed class FakeRunState
{
    private readonly List<RunLine> _lines = [];
    private RunHistory summary;
    internal long Position => _lines.Count == 0 ? 0 : _lines[^1].Sequence;

    /// <summary>Starts a running run and writes its opening history line.</summary>
    /// <param name="kind">A <see cref="RunHistory"/> kind.</param>
    /// <param name="trigger">Who started the run, as <see cref="LogLine"/> names it.</param>
    internal FakeRunState(string runId, string pairId, string kind, string trigger, DateTimeOffset startedAt)
    {
        RunId = runId;
        PairId = pairId;
        summary = new(kind, trigger, startedAt, RunHistory.Running);
        Append(RunEvent.Parse(summary.Line()));
    }

    internal global::SyncShark.Core.Contracts.PairActivitySlot Activity { get; } = new();
    internal string RunId { get; }

    internal string PairId { get; }

    internal bool IsAutoSync => summary.Kind == RunHistory.AutoSync;

    internal DateTimeOffset StartedAt => summary.Start;

    internal DateTimeOffset? EndedAt { get; private set; }

    internal string Outcome => summary.Outcome;

    internal bool Completed => summary.Outcome == RunHistory.Completed;

    /// <summary>When set, a line read is refused with this text rather than reported as pruned.</summary>
    internal string? LinesRefusalText { get; set; }

    /// <summary>Whether the host proved that this log gets no more lines.</summary>
    internal bool Retired { get; set; }

    internal bool IsLive => summary.Outcome == RunHistory.Running;

    internal IReadOnlyList<RunLine> Lines => _lines;

    internal RunLine Append(RunEvent item, long? sequence = null, DateTimeOffset? at = null)
    {
        summary = summary.Count(item);
        var line = new RunLine(sequence ?? Position + 1, PairId, RunId, at ?? StartedAt.AddTicks(Position), item) { RecordEnd=sequence??Position+1,RecordStart=Position };
        line.InsertInto(_lines, row => row, (a, b) => a.Sequence.CompareTo(b.Sequence), line);
        return line;
    }

    /// <summary>Ends the run with its outcome and writes the closing history line.</summary>
    /// <param name="outcome">A <see cref="RunHistory"/> outcome.</param>
    internal RunLine End(string outcome, DateTimeOffset endedAt)
    {
        EndedAt = endedAt;
        summary = summary with { Outcome = outcome };
        return Append(RunEvent.Parse(summary.Line()),at:endedAt);
    }
}
