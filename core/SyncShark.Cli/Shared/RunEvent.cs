using System.Globalization;
using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared;

/// <summary>A recorded event, with a byte count when the engine knew the file size.</summary>
public readonly record struct RunEvent(RunEventKind Kind, string What, string Path, string Detail, string Outcome)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Size { get; init; }
    /// <summary>True when the producer explicitly recorded a folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsFolder { get; init; }

    /// <summary>The repair writerÃ¢â‚¬â„¢s completion fact, absent from historical records.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RepairSucceeded { get; init; }

    public static RunEvent Parse(string line) => TryParse(line, out var item) ? item : throw new FormatException(nameof(RunEvent));

    internal bool FullRepair => RepairStage && Path.Length == 0;
    internal bool RepairStage => Kind == RunEventKind.Stage && What == nameof(TextKey.StageRepair);

    internal bool SuccessfulRepairEnd {
        get {
            if (!RepairStage || Outcome != LogLine.EndedOutcome) return false;
            if (RepairSucceeded is {} success) return success;
            var facts = Detail.Split("; ", StringSplitOptions.None);
            return facts.Contains("local=1") && Array.Exists(facts, fact => fact is "remote=1" or "remote=skipped");
        }
    }

    /// <summary>The count of items a Repair stage marked for comparison, or null when this line reports none. A method, so it stays out of the JSON wire shape.</summary>
    internal int? RepairDirtied() => RepairStage && Detail.Split("; ", StringSplitOptions.None).FirstOrDefault(fact => fact.StartsWith(DirtiedFact, StringComparison.Ordinal)) is { } fact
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
        if (fields.Length < required || fields.Length > required + 2 || !Enum.TryParse<RunEventKind>(fields[0], out var kind) ||
            !Enum.IsDefined(kind) || kind.ToString() != fields[0]) return false;
        for (int i = 1; i < required; i++)
            if (!LogLine.TryUnescape(fields[i], out fields[i])) return false;
        var parsed = new RunEvent(kind, fields[1], fields[2], fields[3], fields[4]);
        if (fields.Length == required) { item = parsed; return true; }
        if (parsed.RepairStage && parsed.Outcome == LogLine.EndedOutcome && fields.Length == required + 1 && bool.TryParse(fields[required], out var success)) {
            item = parsed with { RepairSucceeded = success }; return true;
        }
        if (kind != RunEventKind.Effect) return false;
        // Two folder encodings: the engine's Folder marker in the size field, or a trailing kind field after an optional size.
        if (fields.Length == required + 1 && fields[required] == LogLine.Folder) { item = parsed with { IsFolder = true }; return true; }
        if (fields.Length == required + 2) {
            if (!bool.TryParse(fields[required + 1], out var folder)) return false;
            parsed = parsed with { IsFolder = folder };
            if (fields[required].Length == 0) { item = parsed; return true; }
        }
        if (!long.TryParse(fields[required], NumberStyles.None, CultureInfo.InvariantCulture, out var size)) return false;
        item = parsed with { Size = size };
        return true;
    }
}
