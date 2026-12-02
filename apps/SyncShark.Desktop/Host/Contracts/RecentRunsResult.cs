namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>A pair's recent runs and how the read ended.</summary>
public sealed record RecentRunsResult(
    ChangeOutcome Outcome,
    IReadOnlyList<RunSummary> Runs,
    string? RefusalText);
