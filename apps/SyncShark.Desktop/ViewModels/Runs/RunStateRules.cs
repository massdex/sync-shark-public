using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>
/// The one owner of run-state ordering. A terminal state is
/// authoritative for its identity: an older Running observation never replaces it (R02/R15).
/// </summary>
public static class RunStateRules
{
    /// <summary>A finished fixture is never replaced by an older running observation.</summary>
    public static bool IsTerminal(RunOutcome outcome) => outcome != RunOutcome.Running;

    /// <summary>Only a running fixture may advance for the same identity.</summary>
    public static bool IsForward(RunRowViewModel? current, RunRowViewModel candidate) =>
        current == null || current.RunId != candidate.RunId || !IsTerminal(current.Outcome);
}
