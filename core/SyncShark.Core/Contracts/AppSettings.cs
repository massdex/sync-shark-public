using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>The host's app-wide settings, saved in its settings file; a new one holds the defaults. FixWindowsNames: rename in Dropbox by
/// itself the names Windows cannot use. MobileData, PinFilesHeader and MagicCapsule are choices of the phone app; Windows only keeps them.
/// An unset PinFilesHeader means pinned, an unset MagicCapsule means shown. DeviceName: the user's name for this device, unset until it is renamed.
/// RecycleBinMaxGigabytes: 0 means no limit, unset means the default.</summary>
public sealed record AppSettings(bool FixWindowsNames = false, IReadOnlyDictionary<string, DrivePreference>? Drives = null,
    ThemeMode? Theme = null, StatusIconStyle? StatusIcons = null, int? RecycleBinTrimDays = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MobileData = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PinFilesHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MagicCapsule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeviceName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RecycleBinMaxGigabytes = null)
{
    /// <summary>The editable rules inherited by every pair on this device.</summary>
    public IReadOnlyList<IgnoreRule> Ignores { get; init; } = IgnoreRule.Defaults;

    /// <summary>How many days the host keeps recovered files when it trims at startup.</summary>
    public int TrimDays(EngineSettings defaults) => RecycleBinTrimDays ?? defaults.RecycleBinTrimDays;

    private const long BytesPerGigabyte = 1_000_000_000; // As in the sizes that are shown.

    /// <summary>How many gigabytes the recovery bins may hold together when the host starts; 0 means no limit.</summary>
    public int BinGigabytes(EngineSettings defaults) => RecycleBinMaxGigabytes ?? defaults.RecycleBinMaxGigabytes;

    /// <summary>How many bytes the recovery bins may hold together when the host starts, or null without a limit.</summary>
    public long? BinLimit(EngineSettings defaults) => BinGigabytes(defaults) is not 0 and var limit ? limit * BytesPerGigabyte : null;

    /// <summary>Entries older than this UTC instant expire; a retention longer than recorded time expires nothing.</summary>
    public static DateTime TrimCutoff(TimeProvider clock, int days)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return days > now.Ticks / TimeSpan.TicksPerDay ? DateTime.MinValue : now.AddDays(-days);
    }
}
