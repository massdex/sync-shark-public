using System.Text.Json.Serialization;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One readable line of a run, with the host's sequence number for ordering and deduplication.</summary>
[method: JsonConstructor]
public sealed record RunLine(long Sequence, string? Pair, string? Log, DateTimeOffset? At, RunEvent Event)
{
    /// <summary>A projected file has no physical log position.</summary>
    [JsonIgnore] public bool IsWorking => RecordStart == null && RecordEnd == null && Event.IsWorking;
    /// <summary>Stable identity across recorded and executing rows.</summary>
    [JsonIgnore] public (bool,string?,string?,long) DisplayKey => (IsWorking,Pair,Log,Sequence);
    /// <summary>Measured progress for a visible transfer only.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? BytesDone { get; init; }
    /// <summary>Measured portion of the file; absent for unknown or empty bodies.</summary>
    [JsonIgnore] public double? Fraction => IsWorking && Event.Size is > 0 and {} total && BytesDone is >= 0 and {} done && done <= total ? (double)done / total : null;
    /// <summary>Project an executing file without writing a log record.</summary>
    public static RunLine Working(string pair,string log,PairActivitySlot.WorkingFile file) =>
        new(file.Sequence,pair,log,null,RunEvent.Parse(LogLine.Of(nameof(RunEventKind.Effect),file.Operation.ToString(),
            file.Path,file.Previous ?? "",LogLine.InProgressOutcome)) with { Size=file.Total });

    /// <summary>Build a display line without a physical log position.</summary>
    public RunLine(long Sequence, string Text, bool IsPerFile = false)
        : this(Sequence, null, null, null, new(IsPerFile ? RunEventKind.Effect : RunEventKind.Stage, Text, "", "", "")) { }

    /// <summary>Stable physical identity when supplied by a positioned log read; not a displayed line number.</summary>
    public long? RecordEnd { get; init; }

    /// <summary>Stable physical start byte when supplied by a positioned log read; absent otherwise.</summary>
    public long? RecordStart { get; init; }

    /// <summary>Whether this event is an individual file effect.</summary>
    [JsonIgnore]
    public bool IsPerFile => Event.Kind == RunEventKind.Effect;
    /// <summary>Searchable words from the stored event.</summary>
    [JsonIgnore]
    public string Text => SearchText(out _);
    internal string SearchText(out int pathStart) {
        const string space=" ";
        pathStart=Event.Path.Length==0 || Event.What.Length==0 ? 0 : Event.What.Length+space.Length;
        return string.Join(space, new[]{Event.What, Event.Path, Event.Detail, Event.Outcome}.Where(value => !string.IsNullOrEmpty(value)));
    }

    /// <summary>The activity list order: newest first, then pair, log and sequence. Stable across rescans, including simultaneous events in different logs.</summary>
    public static int Order(RunLine a, RunLine b)
    {
        var order = Nullable.Compare(b.At, a.At);
        if (order == 0) order = string.CompareOrdinal(a.Pair, b.Pair);
        if (order == 0) order = string.CompareOrdinal(a.Log, b.Log);
        return order != 0 ? order : b.Sequence.CompareTo(a.Sequence);
    }

    /// <summary>
    /// Insert <paramref name="row"/>, showing this line, at its <paramref name="order"/> position among the lines <paramref name="lineOf"/> reads from
    /// the existing rows; false when a row in the same position is already there. Callers pass non-capturing delegates, so an insert allocates nothing.
    /// </summary>
    public bool InsertInto<T>(IList<T> rows, Func<T, RunLine> lineOf, Comparison<RunLine> order, T row)
    {
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2, compared = order(lineOf(rows[middle]), this);
            if (compared == 0) return false;
            if (compared < 0) low = middle + 1; else high = middle;
        }
        rows.Insert(low, row);
        return true;
    }
}
