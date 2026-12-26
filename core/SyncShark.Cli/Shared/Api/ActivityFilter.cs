using SyncShark.Cli.Shared;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The shared activity filter: its Show and Period choices, defaults and which lines a period holds.</summary>
public static class ActivityFilter
{
    /// <summary>Visible file progress is sampled about once a second.</summary>
    public static readonly TimeSpan ProgressPeriod = TimeSpan.FromTicks(TimeSpan.TicksPerSecond);
    /// <summary>Show individual file effects.</summary>
    public const string FileChanges = "FileChanges";
    /// <summary>Show run rows only.</summary>
    public const string Runs = "Runs";
    /// <summary>Show events and runs.</summary>
    public const string AllActivity = "AllActivity";
    /// <summary>Select the current local day.</summary>
    public const string Today = "Today";
    /// <summary>Select the last week.</summary>
    public const string SevenDays = "SevenDays";
    /// <summary>Select the last thirty days.</summary>
    public const string ThirtyDays = "ThirtyDays";
    /// <summary>Use the configured log retention period.</summary>
    public const string Retention = "Retention";
    /// <summary>Initial row selection.</summary>
    public const string DefaultShow = FileChanges;
    /// <summary>Initial period selection.</summary>
    public const string DefaultPeriod = Today;
    /// <summary>Whether the selection differs from the unfiltered defaults.</summary>
    public static bool IsActive(string show, string period, string? pairId) => show != DefaultShow || period != DefaultPeriod || !string.IsNullOrEmpty(pairId);
    /// <summary>The width of a fixed period in local days; Retention has no fixed width, so it is refused like an unknown word.</summary>
    public static int Days(string period) => period switch {
        Today => 1,
        SevenDays => 7,
        ThirtyDays => 30,
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, null)
    };

    /// <summary>The local-time interval covering the selected days, including the last day.</summary>
    public static (DateTime Since, DateTime Until) Bounds(DateTime lastDay, int days)
    {
        const int followingDay = 1;
        var until = lastDay.AddDays(followingDay);
        return (until.AddDays(-days), until);
    }

    /// <summary>
    /// The retained read of one log for the local-time period [<paramref name="since"/>, <paramref name="until"/>): its lines, and, unless
    /// only file changes show, whole runs that overlap it, so a run started before the period still shows. File lines come with every
    /// choice, because Home counts them; a reader that shows runs without counts leaves them out.
    /// </summary>
    public static RunLines PeriodRead(string pair, string log, string show, DateTime since, DateTime until, HistoryPath? scope = null) =>
        new(pair, log, ShowFiles: true, Since: since.ToUniversalTime(), Until: until.ToUniversalTime(), RunWindow: show != FileChanges, Scope: scope);

    /// <summary>Whether a shown line belongs to the local-time period [<paramref name="since"/>, <paramref name="until"/>): a run by its run window, any other line by its own time.</summary>
    public static bool InPeriod(RunLine line, RunHistory? run, DateTime since, DateTime until) =>
        run?.InWindow(line.At, since.ToUniversalTime(), until.ToUniversalTime(), run.Outcome == RunHistory.Running) ?? line.At?.LocalDateTime is {} at && at >= since && at < until;
}
