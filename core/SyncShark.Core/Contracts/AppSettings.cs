namespace SyncShark.Core.Contracts;

/// <summary>The host's app-wide settings, saved in its settings file; a new one holds the defaults. FixWindowsNames: rename in Dropbox by
/// itself the names Windows cannot use.</summary>
public sealed record AppSettings(bool FixWindowsNames = false, IReadOnlyDictionary<string, DrivePreference>? Drives = null,
    ThemeMode? Theme = null, StatusIconStyle? StatusIcons = null, int? RecycleBinTrimDays = null)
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
