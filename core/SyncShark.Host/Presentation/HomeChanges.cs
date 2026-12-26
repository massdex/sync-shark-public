using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;

namespace SyncShark.Host.Presentation;

/// <summary>Completed changes in a local-time period, accumulated from retained pages and live lines alike.</summary>
public sealed class HomeChanges(DateTime since, DateTime until)
{
    public static IReadOnlyList<(int Category,ClientKey Label)> Categories { get; } = Array.AsReadOnly<(int,ClientKey)>([
        (RunHistory.Upload,ClientKey.HomeUploads), (RunHistory.Download,ClientKey.HomeDownloads),
        (RunHistory.Deletion,ClientKey.HomeDeletions), (RunHistory.Move,ClientKey.HomeMoves)]);
    private readonly long[] counts = new long[Categories.Count];
    public long this[int category] => counts[category];
    /// <summary>Counts one line when it is a completed change inside the period.</summary>
    public void Add(RunLine line) {
        int kind=RunHistory.Category(line.Event);
        if (kind>=0 && kind<counts.Length && ActivityFilter.InPeriod(line,null,since,until)) counts[kind]++;
    }
}
