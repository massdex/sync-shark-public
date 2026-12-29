using System.Text.Json;
using System.Text.Json.Serialization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>A device's record in the device history: its name, its words for itself and its bin, and the pairs whose history is there.
/// The format number, the ID and the name keep their place in every later format. The folder's name says which device it is, not <paramref name="Id"/>.</summary>
internal sealed record DeviceRecord(int Format, string Id, string Name, string Device, string Bin, IReadOnlyList<DeviceRecord.Pair> Pairs)
{
    internal sealed record Pair(string Id, string Name);
    private sealed record Header(int Format, string Id, string Name);
    private sealed record Reported(IReadOnlyList<DevicePair>? Report = null);
    // Any change to the line format of the logs raises it too.
    private const int CurrentFormat = 1;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    /// <summary>The pairs that sync with the account now, with their state and first open notices; null when the device has not reported them or they are damaged.</summary>
    // The JSON reader passes over a property without a public setter, so a damaged report does not spoil the record.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DevicePair>? Report { get; internal init; }

    /// <summary>Whether a later version of the app wrote it; then only the format, the ID and the name are read.</summary>
    internal bool IsNewer => Format > CurrentFormat;

    /// <summary>This device's record for one account. <paramref name="syncing"/> are the pairs that sync with the account now, <paramref name="kept"/> the pairs
    /// with local logs for it or pieces there. A pair that has left keeps the name last sent, or shows its ID: a name it got under another account does not cross over.</summary>
    internal static DeviceRecord Of(string id, string name, IReadOnlyDictionary<string, string> syncing, IEnumerable<string> kept, DeviceRecord? sent)
    {
        var names = sent?.Pairs.ToDictionary(pair => pair.Id, pair => pair.Name);
        return new(CurrentFormat, id, name, DeviceWords.Device, DeviceWords.Bin, [.. syncing.Keys.Union(kept).Order(StringComparer.Ordinal).Select(pair =>
            new Pair(pair, syncing.GetValueOrDefault(pair) ?? names?.GetValueOrDefault(pair) ?? pair))]);
    }

    /// <summary>This record with a report, and its bytes. Notices come off the end of the report until the file is no longer than the largest message to the app;
    /// the totals stay true. When even the pairs alone do not fit, there is no report.</summary>
    internal (DeviceRecord Record, byte[] Bytes) Reporting(IReadOnlyList<DevicePair> report)
    {
        var made = this with { Report = report };
        var bytes = made.Write();
        var over = bytes.Length - PipeFrame.MaximumPayload;
        if (over <= 0) return (made, bytes);
        made = this with { Report = Trimmed(report, over, Json) };
        return (made, made.Write());
    }

    /// <summary>The report without as many notices from its end as take the bytes that are over, as <paramref name="json"/> writes them; null when all of them together are not enough.</summary>
    internal static IReadOnlyList<DevicePair>? Trimmed(IReadOnlyList<DevicePair> report, int over, JsonSerializerOptions json)
    {
        var rows = report.ToArray();
        for (var last = rows.Length - 1; last >= 0 && over > 0; last--)
        {
            var left = rows[last].Preview.Count;
            // Each notice takes its own bytes along and, unless it is the pair's first, the comma before it.
            while (left > 0 && over > 0) over -= JsonSerializer.SerializeToUtf8Bytes(rows[last].Preview[--left], json).Length + Math.Sign(left);
            rows[last] = rows[last] with { Preview = [.. rows[last].Preview.Take(left)] };
        }
        return over > 0 ? null : rows;
    }

    /// <summary>The bytes of the file; the same facts give the same bytes.</summary>
    internal byte[] Write() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>Reads the file; a damaged one, or one longer than the largest message to the app, throws <see cref="InvalidDataException"/>.</summary>
    internal static async Task<DeviceRecord> ReadAsync(Stream content, CancellationToken ct)
    {
        if (content.Length > PipeFrame.MaximumPayload) throw new InvalidDataException();
        try
        {
            DeviceRecord record;
            try { record = await Parsed<DeviceRecord>(content, ct); }
            // A later format can give the other fields another shape.
            catch (JsonException e) { return await Parsed<Header>(content, ct) is { Format: > CurrentFormat } later ? new(later.Format, later.Id, later.Name, "", "", []) : throw new InvalidDataException(null, e); }
            if (record.IsNewer) return record with { Device = "", Bin = "", Pairs = [] };
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (record.Pairs.All(pair => pair is not null && LogFiles.IsPairId(pair.Id) && ids.Add(pair.Id))) return record with { Report = await ReportAsync(content, ids, ct) };
        }
        catch (JsonException e) { throw new InvalidDataException(null, e); }
        throw new InvalidDataException();
    }

    // Each reported pair is one of the record's pairs and stands there once.
    private static async Task<IReadOnlyList<DevicePair>?> ReportAsync(Stream content, HashSet<string> pairs, CancellationToken ct)
    {
        try
        {
            var report = (await Parsed<Reported>(content, ct)).Report;
            return report?.All(pair => pair is not null && pairs.Remove(pair.Id) && pair.Preview.All(notice => notice is not null) && pair.Total >= pair.Preview.Count) == true ? report : null;
        }
        catch (JsonException) { return null; }
    }

    private static async Task<T> Parsed<T>(Stream content, CancellationToken ct) where T : class
    {
        content.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(content, Json, ct) ?? throw new JsonException();
    }
}
