using SyncShark.Cli.Shared;

namespace SyncShark.Cases.Tests.Convergence;

/// <summary>A pair's engine log during a case: feeds the evidence the end check reads and counts lines for the settle wait.</summary>
internal sealed class CaseLog(ExpectedPair? expected = null, bool trace = false, bool walksEveryStart = false) : ILog
{
    internal BatchEvidence? Batch = expected == null ? null : new(expected, walksEveryStart);
    internal void ResetBatch() { if (expected != null) Volatile.Write(ref Batch, new(expected, walksEveryStart)); }
    internal volatile string? SourceRead;
    private long count;
    internal long Count => Interlocked.Read(ref count);
    private string? lastFailure;
    public void Line(string text)
    {
        Volatile.Read(ref Batch)?.Observe(text);
        var sequence = Interlocked.Increment(ref count);
        if (!trace) return;
        // A looping action still leaves evidence without flooding CI or storing its history.
        var failure = text.StartsWith("Wait" + LogLine.FieldSeparator, StringComparison.Ordinal) ||
            text.StartsWith("Failed" + LogLine.FieldSeparator, StringComparison.Ordinal);
        if ((failure && Interlocked.Exchange(ref lastFailure, text) != text) || System.Numerics.BitOperations.IsPow2(sequence))
            Console.WriteLine($"event {sequence}: {text}");
    }
}
