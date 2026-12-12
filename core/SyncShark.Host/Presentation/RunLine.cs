using SyncShark.Cli.Shared;

namespace SyncShark.Host.Presentation;

/// <summary>One readable line of a run, with the host's sequence number for ordering and deduplication.</summary>
public sealed record RunLine(long Sequence, string? Pair, string? Log, DateTimeOffset? At, RunEvent Event)
{
    public RunLine(long Sequence, string Text, bool IsPerFile = false)
        : this(Sequence, null, null, null, new(IsPerFile ? RunEventKind.Effect : RunEventKind.Stage, Text, "", "", "")) { }

    /// <summary>Stable physical identity when supplied by a positioned log read; not a displayed line number.</summary>
    public long? RecordEnd { get; init; }

    /// <summary>Stable physical start byte when supplied by a positioned log read; absent otherwise.</summary>
    public long? RecordStart { get; init; }

    public bool IsPerFile => Event.Kind == RunEventKind.Effect;
    public string Text => string.Join(" ", new[]{Event.What, Event.Path, Event.Detail, Event.Outcome}.Where(value => !string.IsNullOrEmpty(value)));

    /// <summary>The activity list order: newest first, then pair, log and sequence. Stable across rescans, including simultaneous events in different logs.</summary>
    public static int Order(RunLine a,RunLine b){var n=Nullable.Compare(b.At,a.At);if(n==0)n=string.CompareOrdinal(a.Pair,b.Pair);if(n==0)n=string.CompareOrdinal(a.Log,b.Log);return n!=0?n:b.Sequence.CompareTo(a.Sequence);}

    /// <summary>Insert an unseen sequence at its ordered position in the existing collection.</summary>
    public bool InsertInto<T>(IList<T> rows, Func<T, int> compare, Func<T> row)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2, order = compare(rows[middle]);
            if (order == 0) return false;
            if (order < 0) low = middle + 1; else high = middle;
        }
        rows.Insert(low, row());
        return true;
    }
}
