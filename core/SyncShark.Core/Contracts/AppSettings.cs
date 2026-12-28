using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>The host's app-wide settings, saved in its settings file; a new one holds the defaults. FixWindowsNames: rename in Dropbox by
/// itself the names Windows cannot use. MobileData, PinFilesHeader and MagicCapsule are choices of the phone app; Windows only keeps them.
/// An unset PinFilesHeader means pinned, an unset MagicCapsule means shown. DeviceName: the user's name for this device, unset until it is renamed.</summary>
public sealed record AppSettings(bool FixWindowsNames = false, IReadOnlyDictionary<string, DrivePreference>? Drives = null,
    ThemeMode? Theme = null, StatusIconStyle? StatusIcons = null, int? RecycleBinTrimDays = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MobileData = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PinFilesHeader = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? MagicCapsule = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? DeviceName = null)
{
    /// <summary>How many days the host keeps recovered files when it trims at startup.</summary>
    public int TrimDays(EngineSettings defaults) => RecycleBinTrimDays ?? defaults.RecycleBinTrimDays;

    /// <summary>Entries older than this UTC instant expire; a retention longer than recorded time expires nothing.</summary>
    public static DateTime TrimCutoff(TimeProvider clock, int days)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return days > now.Ticks / TimeSpan.TicksPerDay ? DateTime.MinValue : now.AddDays(-days);
    }
}
