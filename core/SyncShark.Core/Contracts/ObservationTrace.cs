namespace SyncShark.Core.Contracts;

/// <summary>Writes timestamped stages through the existing pair run log; overflow is explicit.</summary>
public sealed class ObservationTrace(string pairId, ILog log, int limit)
{
    private int remaining = limit;
    internal int SampleLimit => Math.Max(0, Volatile.Read(ref remaining)) + 1;
    public bool Enabled => Volatile.Read(ref remaining) >= 0;
    public void Line(string stage, string path, string source, string kind)
    {
        if (Volatile.Read(ref remaining) < 0) return;
        var left = Interlocked.Decrement(ref remaining);
        if (left >= 0) log.Line(LogLine.Of("Observation", stage, path, pairId + " " + source, kind));
        else if (left == -1) log.Line(LogLine.Of("Observation", "TraceLimit", "", pairId, "Truncated"));
    }
}
