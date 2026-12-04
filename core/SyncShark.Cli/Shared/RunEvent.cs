namespace SyncShark.Cli.Shared;

/// <summary>The five escaped event fields after the stored UTC timestamp.</summary>
public readonly record struct RunEvent(RunEventKind Kind, string What, string Path, string Detail, string Outcome)
{
    public static RunEvent Parse(string line) => TryParse(line, out var item) ? item : throw new FormatException(nameof(RunEvent));

    internal bool FullRepair => RepairStage && Path.Length == 0;
    internal bool RepairStage => Kind == RunEventKind.Stage && What == nameof(TextKey.StageRepair);

    internal bool SuccessfulRepairEnd {
        get {
            if (!RepairStage || Outcome != LogLine.EndedOutcome) return false;
            var facts = Detail.Split("; ", StringSplitOptions.None);
            return facts.Contains("local=1") && facts.Contains("remote=1");
        }
    }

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
        var fields = line.Split(LogLine.FieldSeparator);
        if (fields.Length != LogLine.RecordFieldCount - 1 || !Enum.TryParse<RunEventKind>(fields[0], out var kind) ||
            !Enum.IsDefined(kind) || kind.ToString() != fields[0]) return false;
        for (int i = 1; i < fields.Length; i++)
            if (!LogLine.TryUnescape(fields[i], out fields[i])) return false;
        item = new(kind, fields[1], fields[2], fields[3], fields[4]);
        return true;
    }
}
