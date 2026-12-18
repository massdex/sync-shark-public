using System.Globalization;
using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared;

/// <summary>A recorded event, with a byte count when the engine knew the file size.</summary>
public readonly record struct RunEvent(RunEventKind Kind, string What, string Path, string Detail, string Outcome)
{
    /// <summary>An executing file effect, not a completed log entry.</summary>
    [JsonIgnore] public bool IsWorking => Kind == RunEventKind.Effect && Outcome == LogLine.InProgressOutcome;
    /// <summary>File byte count, omitted when not recorded.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Size { get; init; }
    /// <summary>True when the producer explicitly recorded a folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsFolder { get; init; }

    /// <summary>Parses an event without its log timestamp and throws FormatException for malformed input.</summary>
    public static RunEvent Parse(string line) => TryParse(line, out var item) ? item : throw new FormatException(nameof(RunEvent));

    internal bool FullRepair => RepairStage && Path.Length == 0;
    internal bool RepairStage => Kind == RunEventKind.Stage && What == nameof(TextKey.StageRepair);

    internal bool SuccessfulRepairEnd {
        get {
            if (!RepairStage || Outcome != LogLine.EndedOutcome) return false;
            var facts = Detail.Split(LogLine.FactSeparator, StringSplitOptions.None);
            return facts.Contains("local=1") && Array.Exists(facts, fact => fact is "remote=1" or "remote=skipped");
        }
    }

    /// <summary>The count of items a Repair stage marked for comparison, or null when this line reports none. A method, so it stays out of the JSON wire shape.</summary>
    internal int? RepairDirtied() => RepairStage && Detail.Split(LogLine.FactSeparator, StringSplitOptions.None).FirstOrDefault(fact => fact.StartsWith(DirtiedFact, StringComparison.Ordinal)) is { } fact
        && int.TryParse(fact.AsSpan(DirtiedFact.Length), out var count) ? count : null;

    private const string DirtiedFact = "dirtied=";

    internal static bool TryParseStored(string? line, out DateTimeOffset at, out RunEvent item)
    {
        at = default; item = default;
        var tab = line?.IndexOf(LogLine.FieldSeparator) ?? -1;
        return tab >= 0 && DateTimeOffset.TryParseExact(line.AsSpan(0, tab), LogLine.TimestampFormat,
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out at) && TryParse(line![(tab + 1)..], out item);
    }

    internal static bool TryParse(string line, out RunEvent item)
    {
        item = default;
        var required = LogLine.RecordFieldCount - 1;
        var fields = line.Split(LogLine.FieldSeparator, required + 3);
        if ((fields.Length != required && fields.Length != required + 1) || !Enum.TryParse<RunEventKind>(fields[0], out var kind) ||
            !Enum.IsDefined(kind) || kind.ToString() != fields[0]) return false;
        long? size = null;
        bool folder = false;
        if (fields.Length > required) {
            if (kind != RunEventKind.Effect) return false;
            if (fields[required] == LogLine.Folder) folder = true;
            else if (long.TryParse(fields[required], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)) size = bytes;
            else return false;
        }
        for (int i = 1; i < required; i++)
            if (!LogLine.TryUnescape(fields[i], out fields[i])) return false;
        item = new(kind, fields[1], fields[2], fields[3], fields[4]) { Size = size, IsFolder = folder };
        return true;
    }
}
