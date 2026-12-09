namespace SyncShark.Host.Presentation;

/// <summary>The shared time range and defaults for activity filters.</summary>
public static class ActivityFilter
{
    public const string DefaultShow = "FileChanges", DefaultPeriod = "Today";
    public static bool IsActive(string show, string period, string? pairId) => show != DefaultShow || period != DefaultPeriod || !string.IsNullOrEmpty(pairId);
    public static int Days(string period) => period switch { "SevenDays" => 7, "ThirtyDays" => 30, _ => 1 };
}
