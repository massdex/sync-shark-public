namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The selected retained lines, or the host’s unavailable/refused answer.</summary>
public sealed record RunLinesResult(
    RunLinesStatus Status,
    IReadOnlyList<RunLine> Lines,
    ChangeOutcome Outcome,
    string? RefusalText);
