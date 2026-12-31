using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SyncShark.Core.Store;

/// <summary>The user's settings file beside the database: the app settings and each pair's definition by pair id. It holds no sync
/// state and no secrets. Read once when the store opens, replaced whole before committing the matching store stamp.</summary>
internal sealed record SettingsFile(int Version, bool FixWindowsNames, IReadOnlyDictionary<string, PairSettings> Pairs,
    IReadOnlyDictionary<string, DrivePreference>? Drives = null,
    ThemeMode? Theme = null,
    StatusIconStyle? StatusIcons = null,
    int? RecycleBinTrimDays = null,
    bool? MobileData = null,
    bool? PinFilesHeader = null,
    bool? MagicCapsule = null,
    string? DeviceName = null,
    int? RecycleBinMaxGigabytes = null)
{
    // Absent only in files written before the app had a global list.
    public IReadOnlyList<IgnoreRule> Ignores { get; init; } = null!;

    // An omitted stamp predates stamped saves; an explicit null is not a valid stamp.
    public string? SaveTimestamp
    {
        get;
        init => field = DateTime.TryParseExact(value, LogLine.TimestampFormat, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var stamp) && stamp.Kind == DateTimeKind.Utc
            ? value : throw new JsonException(nameof(SaveTimestamp));
    }

    private const int OldestVersion = 1, CurrentVersion = 3;
    // Required fields must be present and not null, so an unknown shape never reads as no pairs.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter<ThemeMode>(allowIntegerValues: false),
            new JsonStringEnumConverter<StatusIconStyle>(allowIntegerValues: false), new JsonStringEnumConverter() },
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false, NumberHandling = JsonNumberHandling.Strict
    };
    // A newer version may hold settings this one does not know, so its number is read without the rest.
    private sealed record Versioned(int Version);
    private static readonly JsonSerializerOptions VersionJson = new(Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };
    internal static readonly SettingsFile Empty = new(CurrentVersion, false, new Dictionary<string, PairSettings>()) { Ignores = IgnoreRule.Defaults };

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
            return Valid(JsonSerializer.Deserialize<SettingsFile>(reader.ReadToEnd(), Json), path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { throw Unreadable(path, e); }
    }
    /// <summary>The same checks on a file the user chose, parsed as it streams.</summary>
    internal static async Task<SettingsFile> ReadAsync(Stream input, string path, CancellationToken ct) =>
        Valid(await JsonSerializer.DeserializeAsync<SettingsFile>(input, Json, ct).ConfigureAwait(false), path);
    /// <summary>Why the file cannot be used: it is from a newer version, or it cannot be read.</summary>
    internal static InvalidDataException Unreadable(string path, Exception e) => e is JsonException && VersionOf(path) is { } version && version > CurrentVersion
        ? new(Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, path), (TextArg.Value, version.ToString(System.Globalization.CultureInfo.InvariantCulture))), e)
        : new(Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, path)), e);
    private static int? VersionOf(string path)
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return JsonSerializer.Deserialize<Versioned>(file, VersionJson)?.Version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    private static SettingsFile Valid(SettingsFile? saved, string path)
    {
        if (saved is null || saved.Version is < OldestVersion or > CurrentVersion || saved.RecycleBinTrimDays is < 1 || saved.RecycleBinMaxGigabytes is < 0 || saved.DeviceName is { } name && string.IsNullOrWhiteSpace(name) || saved.Pairs.Values.Any(p => p is null || p.Exclusions.Any(x => x is null) || p.Ignores.Any(x => x is null)))
            throw new JsonException(path);
        if (saved.Version == CurrentVersion)
        {
            if (saved.Ignores == null || saved.Ignores.Any(rule => rule == null)) throw new JsonException(path);
            return saved;
        }
        // Earlier defaults were file rules only. A folder rule was always the pair's own choice.
        var former = IgnoreRule.Defaults.Where(rule => rule.Kind != IgnoreRule.KindName.FolderName).ToHashSet(IgnoreRule.ByKindAndValue);
        return saved with
        {
            Version = CurrentVersion,
            Ignores = IgnoreRule.Defaults,
            Pairs = saved.Pairs.ToDictionary(p => p.Key, p => p.Value with
            {
                Ignores = [.. p.Value.Ignores.Where(rule => !former.Contains(rule))]
            })
        };
    }

    /// <summary>The app settings in this file.</summary>
    internal AppSettings App() => new(FixWindowsNames, Drives, Theme, StatusIcons, RecycleBinTrimDays, MobileData, PinFilesHeader, MagicCapsule, DeviceName, RecycleBinMaxGigabytes) { Ignores = Ignores };

    internal Task WriteAsync(Stream output, CancellationToken ct = default) => JsonSerializer.SerializeAsync(output, this, Json, ct);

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
            throw new InvalidDataException(Text.Get(TextKey.SettingsSaveMismatch, (TextArg.Path, path)));
        try { Restore(path); }
        catch (Exception error) when (LocalErrors.IsFileFailure(error) || error is ItemFailedException)
        { throw new InvalidDataException(Text.Get(TextKey.SettingsSaveMismatch, (TextArg.Path, path)), error); }
        log?.Line(Text.Get(TextKey.SettingsSaveRestored));
        return previous;
    }

    // Reuse the same private scratch name for both durable publications. Never truncate an existing link.
    internal async Task ReplaceAsync(string path, SettingsFile committed)
    {
        var temporary = path + ResourceNames.SettingsTemporarySuffix;
        File.Delete(temporary);
        // The live file can hold settings whose commit failed, so the backup is written from the committed ones.
        foreach (var (settings, target) in new[] { (committed, path + ResourceNames.SettingsPreviousSuffix), (this, path) })
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await settings.WriteAsync(stream).ConfigureAwait(false);
                stream.Flush(true);
            }
            Replace(temporary, target);
        }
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
