namespace SyncShark.Core.Contracts;

/// <summary>Writes timestamped stages through the existing pair run log; overflow is explicit.</summary>
public sealed class ObservationTrace(string pairId, ILog log, int limit)
{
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
        if (left >= 0) log.Line(LogLine.Of("Stage", stage, path, pairId + " " + source, kind));
        else if (left == -1) log.Line(LogLine.Of("Stage", "TraceLimit", "", pairId, "Truncated"));
    }
}
