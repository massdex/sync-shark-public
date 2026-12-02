namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>One run in a pair's recent list.</summary>
public sealed record RunSummary(
    string RunId,
    string PairId,
    RunKind Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    RunOutcome Outcome);
