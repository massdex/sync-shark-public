using System.Text.Json;
using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>The user's settings file beside the database: the app settings and each pair's definition by pair id. It holds no sync
/// state and no secrets. Read once when the store opens, replaced whole after each commit that changes it. Version 0 marks the app
/// settings the host saved before pairs moved here, read only while the database still holds the definitions.</summary>
internal sealed record SettingsFile(int Version, bool FixWindowsNames, IReadOnlyDictionary<string, PairSettings> Pairs)
{
    internal const int CurrentVersion = 1;
    private const string TemporarySuffix = ".new";
    // Every field the record declares must be present and not null, so a file of another shape is refused rather than read as no pairs.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, NumberHandling = JsonNumberHandling.Strict
    };
    internal static readonly SettingsFile Empty = new(CurrentVersion, false, new Dictionary<string, PairSettings>());

    /// <summary>The settings file of the database at <paramref name="database"/>.</summary>
    internal static string PathFor(string database) => Path.Combine(Path.GetDirectoryName(database)!, ResourceNames.SettingsFile);

    /// <summary>The saved settings, or null when there is no file. A file that cannot be read, is not of this shape, or is from a newer
    /// version throws: it is never replaced by defaults, which would lose the user's pairs at the next save.</summary>
    internal static SettingsFile? Read(string path)
    {
        try { return Parse(File.ReadAllText(path), path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { throw new InvalidDataException(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path), (TextArg.Reason, e.Message)), e); }
    }
    private static SettingsFile Parse(string text, string path)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException(path);
        if (root.GetPropertyCount() == 1 && root.TryGetProperty("fixWindowsNames", out var app) && app.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return Empty with { Version = 0, FixWindowsNames = app.GetBoolean() };
        var saved = root.Deserialize<SettingsFile>(Json);
        if (saved is null || saved.Version < 1 || saved.Pairs.Values.Any(p => p is null || p.Exclusions.Any(x => x is null) || p.Ignores.Any(x => x is null)))
            throw new JsonException(path);
        return saved.Version == CurrentVersion ? saved : throw new InvalidDataException(Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, path),
            (TextArg.Value, saved.Version.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>These settings with the pair's definition added or replaced.</summary>
    internal SettingsFile With(string pairId, PairSettings pair) => this with { Pairs = new Dictionary<string, PairSettings>(Pairs) { [pairId] = pair } };

    /// <summary>These settings without the pair.</summary>
    internal SettingsFile Without(string pairId)
    {
        var pairs = new Dictionary<string, PairSettings>(Pairs);
        return pairs.Remove(pairId) ? this with { Pairs = pairs } : this;
    }

    /// <summary>Saves the settings at the current version through a flushed temporary file beside it and a replace, so the file is always
    /// the old or the new one whole.</summary>
    internal async Task WriteAsync(string path)
    {
        var temporary = path + TemporarySuffix;
        await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write))
        {
            await JsonSerializer.SerializeAsync(stream, this with { Version = CurrentVersion }, Json);
            stream.Flush(true);
        }
        File.Move(temporary, path, true);
    }
}
