using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

/// <summary>The user's settings file beside the database: the app settings and each pair's definition by pair id. It holds no sync
/// state and no secrets. Read once when the store opens, replaced whole before committing the matching store stamp.</summary>
internal sealed record SettingsFile(int Version, bool FixWindowsNames, IReadOnlyDictionary<string, PairSettings> Pairs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, DrivePreference>? Drives = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemeMode? Theme = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StatusIconStyle? StatusIcons = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RecycleBinTrimDays = null)
{
    // An omitted stamp predates stamped saves; an explicit null is not a valid stamp.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SaveTimestamp
    {
        get;
        init => field = DateTime.TryParseExact(value, LogLine.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var stamp) && stamp.Kind == DateTimeKind.Utc
            ? value : throw new JsonException(nameof(SaveTimestamp));
    }

    private const int CurrentVersion = 1;
    // Required fields must be present and not null, so an unknown shape never reads as no pairs.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<ThemeMode>(allowIntegerValues: false),
            new JsonStringEnumConverter<StatusIconStyle>(allowIntegerValues: false), new JsonStringEnumConverter() },
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, NumberHandling = JsonNumberHandling.Strict
    };
    internal static readonly SettingsFile Empty = new(CurrentVersion, false, new Dictionary<string, PairSettings>());

    /// <summary>The settings file of the database at <paramref name="database"/>.</summary>
    internal static string PathFor(string database) => Path.Combine(Path.GetDirectoryName(database)!, ResourceNames.SettingsFile);

    /// <summary>The saved settings, or null when there is no file. A file that cannot be read, is not of this shape, or is from a newer
    /// version throws: it is never replaced by defaults, which would lose the user's pairs at the next save.</summary>
    internal static SettingsFile? Read(string path)
    {
        try
        {
            // A launch read must not block the host's atomic replacement.
            using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            return Parse(reader.ReadToEnd(), path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { throw new InvalidDataException(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path), (TextArg.Reason, e.Message)), e); }
    }
    private static SettingsFile Parse(string text, string path)
    {
        var saved = JsonSerializer.Deserialize<SettingsFile>(text, Json);
        if (saved is null || saved.Version < 1 || saved.RecycleBinTrimDays is < 1 || saved.Pairs.Values.Any(p => p is null || p.Exclusions.Any(x => x is null) || p.Ignores.Any(x => x is null)))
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

    internal static SettingsFile Recover(string path, SettingsFile? live, string? stamp, ILog? log)
    {
        if (live?.SaveTimestamp == stamp) return live ?? Empty;
        var previous = Read(path + ResourceNames.SettingsPreviousSuffix);
        if (previous == null || previous.SaveTimestamp != stamp)
            throw new InvalidDataException(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path),
                (TextArg.Reason, Text.Get(TextKey.SettingsSaveMismatch))));
        try { Restore(path); }
        catch (Exception error) when (LocalErrors.IsFileFailure(error) || error is ItemFailedException)
        { throw new InvalidDataException(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path), (TextArg.Reason, Text.Get(TextKey.SettingsSaveMismatch))), error); }
        log?.Line(Text.Get(TextKey.SettingsSaveRestored));
        return previous;
    }

    // Reuse the same private scratch name for both durable publications. Never truncate an existing link.
    internal async Task ReplaceAsync(string path, SettingsFile committed)
    {
        var temporary = path + ResourceNames.SettingsTemporarySuffix;
        File.Delete(temporary);
        await using (var backup = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            FileStream? source;
            try { source = File.OpenRead(path); }
            catch (FileNotFoundException) when (committed.SaveTimestamp == null) { source = null; }
            if (source == null) await JsonSerializer.SerializeAsync(backup, Empty, Json).ConfigureAwait(false);
            else await using (source) await source.CopyToAsync(backup).ConfigureAwait(false);
            backup.Flush(true);
        }
        Replace(temporary, path + ResourceNames.SettingsPreviousSuffix);
        await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, this, Json).ConfigureAwait(false);
            stream.Flush(true);
        }
        Replace(temporary, path);
    }

    internal static void Restore(string path) => Replace(path + ResourceNames.SettingsPreviousSuffix, path);
    internal static void Confirm(string path, ILog? log)
    {
        try { File.Delete(path + ResourceNames.SettingsPreviousSuffix); }
        catch (Exception e) when (LocalErrors.IsFileFailure(e)) { log.Result(nameof(Confirm), e.GetType().Name); }
    }

    // Win32 MoveFileExW: REPLACE_EXISTING | WRITE_THROUGH. On Android the directory needs its own fsync.
    private static void Replace(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint ReplaceExisting = 0x1, WriteThrough = 0x8;
            if (!MoveFileExW(from, to, ReplaceExisting | WriteThrough)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            return;
        }
        File.Move(from, to, true);
        var fd = OpenDirectory(Path.GetDirectoryName(to)!, 0); // POSIX O_RDONLY
        if (fd < 0) throw new ItemFailedException(to, TextKey.RequestFailed, new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        try
        {
            if (Sync(fd) != 0) throw new ItemFailedException(to, TextKey.RequestFailed, new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally { Close(fd); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool MoveFileExW(string from, string to, uint flags);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)] private static extern int OpenDirectory(string path, int flags);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)] private static extern int Sync(int fd);
    [DllImport("libc", EntryPoint = "close")] private static extern int Close(int fd);
}
