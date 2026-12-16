namespace SyncShark.Core.Contracts;

/// <summary>Writes timestamped stages through the existing pair run log; overflow is explicit.</summary>
public sealed class ObservationTrace(string pairId, ILog log, int limit)
{
    // The trace vocabulary: stage, source and kind words written by the core producers.
    internal const string Observed = "Observed", Recorded = "Recorded", Incomplete = "Incomplete", DecisionStart = "DecisionStart", DecisionEnd = "DecisionEnd";
    internal const string Walk = "walk", Decision = "decision";
    internal const string RangeStart = "RangeStart", RangeEnd = "RangeEnd", MoveMatch = "MoveMatch", NoMoveMatch = "NoMoveMatch", Compare = "Compare", Absent = "Absent";
    private const string StageKind = "Stage", TraceLimit = "TraceLimit", Truncated = "Truncated";
    private int remaining = limit;
    internal int SampleLimit
    {
        get
        {
            var left = Volatile.Read(ref remaining);
            return left < 0 ? 1 : left + 1;
        }
    }
    /// <summary>Whether this trace still accepts lines; false once its allowance is spent.</summary>
    public bool Enabled => Volatile.Read(ref remaining) >= 0;
    /// <summary>Writes one trace line, or the single truncation notice when the allowance is spent.</summary>
    public void Line(string stage, string path, string source, string kind)
    {
        if (Volatile.Read(ref remaining) < 0) return;
        var left = Interlocked.Decrement(ref remaining);
        if (left >= 0) log.Line(LogLine.Of(StageKind, stage, path, pairId + " " + source, kind));
        else if (left == -1) log.Line(LogLine.Of(StageKind, TraceLimit, "", pairId, Truncated));
    }
}
