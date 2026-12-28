using System.Text.Json;
using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>A device's record in the device history: its name, its words for itself and its bin, and the pairs whose history is there.
/// The format number, the ID and the name keep their place in every later format. The folder's name says which device it is, not <paramref name="Id"/>.</summary>
internal sealed record DeviceRecord(int Format, string Id, string Name, string Device, string Bin, IReadOnlyList<DeviceRecord.Pair> Pairs)
{
    internal sealed record Pair(string Id, string Name);
    private sealed record Header(int Format, string Id, string Name);
    // Any change to the line format of the logs raises it too.
    private const int CurrentFormat = 1;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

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

    /// <summary>The bytes of the file; the same facts give the same bytes.</summary>
    internal byte[] Write() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>Reads the file; a damaged one throws <see cref="InvalidDataException"/>.</summary>
    internal static async Task<DeviceRecord> ReadAsync(Stream content, CancellationToken ct)
    {
        try
        {
            var header = await Parsed<Header>(content, ct);
            if (header.Format > CurrentFormat) return new(header.Format, header.Id, header.Name, "", "", []);
            var record = await Parsed<DeviceRecord>(content, ct);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (record.Pairs.All(pair => pair is not null && LogFiles.IsPairId(pair.Id) && ids.Add(pair.Id))) return record;
        }
        catch (JsonException e) { throw new InvalidDataException(null, e); }
        throw new InvalidDataException();
    }

    private static async Task<T> Parsed<T>(Stream content, CancellationToken ct) where T : class
    {
        content.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(content, Json, ct) ?? throw new JsonException();
    }
}
