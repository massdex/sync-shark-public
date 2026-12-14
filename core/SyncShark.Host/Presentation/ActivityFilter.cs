using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>The shared activity filter: its Show and Period choices, defaults and which lines a period holds.</summary>
public static class ActivityFilter
{
    public const string FileChanges = "FileChanges", Runs = "Runs", AllActivity = "AllActivity";
    public const string Today = "Today", SevenDays = "SevenDays", ThirtyDays = "ThirtyDays", Retention = "Retention";
    public const string DefaultShow = FileChanges, DefaultPeriod = Today;
    public static bool IsActive(string show, string period, string? pairId) => show != DefaultShow || period != DefaultPeriod || !string.IsNullOrEmpty(pairId);
    public static int Days(string period) => period switch { SevenDays => 7, ThirtyDays => 30, _ => 1 };

    /// <summary>The local-time interval covering the selected days, including the last day.</summary>
    public static (DateTime Since, DateTime Until) Bounds(DateTime lastDay, int days)
    {
        const int followingDay = 1;
        var until = lastDay.AddDays(followingDay);
        return (until.AddDays(-days), until);
    }

    /// <summary>
    /// The retained read of one log for the local-time period [<paramref name="since"/>, <paramref name="until"/>): its lines, and, unless
    /// only file changes show, whole runs that overlap it, so a run started before the period still shows. File lines always come,
    /// because counts and file rows need them and the live reader sends them anyway.
    /// </summary>
    public static RunLines PeriodRead(string pair, string log, string show, DateTime since, DateTime until, HistoryPath? scope = null) =>
        new(pair, log, ShowFiles: true, Since: since.ToUniversalTime(), Until: until.ToUniversalTime(), RunWindow: show != FileChanges, Scope: scope);

    /// <summary>Whether a shown line belongs to the local-time period [<paramref name="since"/>, <paramref name="until"/>): a run by its run window, any other line by its own time.</summary>
    public static bool InPeriod(RunLine line, RunHistory? run, DateTime since, DateTime until) =>
        run?.InWindow(line.At, since, until, run.Outcome == RunHistory.Running) ?? line.At?.LocalDateTime is {} at && at >= since && at < until;
}
