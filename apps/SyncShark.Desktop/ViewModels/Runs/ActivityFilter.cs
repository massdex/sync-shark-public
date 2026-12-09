namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>The shared time range and defaults for activity filters.</summary>
internal static class ActivityFilter
{
    internal const string DefaultShow = "FileChanges", DefaultPeriod = "Today";
    internal static bool IsActive(string show, string period, string? pairId) => show != DefaultShow || period != DefaultPeriod || !string.IsNullOrEmpty(pairId);
    internal static int Days(string period) => period switch { "SevenDays" => 7, "ThirtyDays" => 30, _ => 1 };
}
