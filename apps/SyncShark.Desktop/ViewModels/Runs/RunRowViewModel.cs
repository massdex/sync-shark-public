using System.Globalization;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One row of a pair's recent runs.</summary>
public sealed class RunRowViewModel
{
    /// <summary>Wraps one run summary.</summary>
    public RunRowViewModel(RunSummary summary)
    {
        Summary = summary;
    }

    /// <summary>The host's run summary.</summary>
    public RunSummary Summary { get; }

    /// <summary>The run identity.</summary>
    public string RunId => Summary.RunId;

    internal static string LocalTime(DateTimeOffset time) => time.ToLocalTime().ToString("ddd d MMM yyyy HH:mm", CultureInfo.CurrentCulture);

    /// <summary>The kind in words.</summary>
    public string KindText => RunKindText(Summary.Kind);

    /// <summary>When the run started.</summary>
    public string StartText => LocalTime(Summary.StartedAt);

    /// <summary>When the run ended, or the honest running answer.</summary>
    public string EndText => Summary.EndedAt is { } endedAt
        ? LocalTime(endedAt)
        : DesktopText.Get("StillRunning");

    /// <summary>How the run ended in words.</summary>
    public string OutcomeText => RunOutcomeText(Summary.Outcome);

    /// <summary>The theme resource key for the outcome colour.</summary>
    public string OutcomeBrushKey => RunOutcomeBrushKey(Summary.Outcome);

    /// <summary>Whether the run is still going.</summary>
    public bool IsRunning => Summary.Outcome == RunOutcome.Running;
    /// <summary>The run kind in words.</summary>
    public static string RunKindText(RunKind kind)
    {
        return kind switch
        {
            RunKind.RepairRequested => DesktopText.Get("RunKindRepairRequested"),
            RunKind.RepairAutomatic => DesktopText.Get("RunKindRepairAutomatic"),
            _ => DesktopText.Get("RunKindAutoSync"),
        };
    }

    /// <summary>How a run ended in words.</summary>
    public static string RunOutcomeText(RunOutcome outcome)
    {
        return outcome switch
        {
            RunOutcome.Running => DesktopText.Get("RunOutcomeRunning"),
            RunOutcome.Completed => DesktopText.Get("RunOutcomeCompleted"),
            RunOutcome.Failed => DesktopText.Get("RunOutcomeFailed"),
            RunOutcome.StoppedByPause => DesktopText.Get("RunOutcomeStoppedByPause"),
            RunOutcome.StoppedByHostStop => DesktopText.Get("RunOutcomeStoppedByHostStop"),
            _ => DesktopText.Get("Unavailable"),
        };
    }

    /// <summary>The theme resource key for a run outcome.</summary>
    public static string RunOutcomeBrushKey(RunOutcome outcome)
    {
        return outcome switch
        {
            RunOutcome.Running => "RunningBrush",
            RunOutcome.Completed => "FinishedBrush",
            RunOutcome.Failed => "AttentionBrush",
            RunOutcome.StoppedByPause => "PausedBrush",
            RunOutcome.StoppedByHostStop => "PausedBrush",
            _ => "MutedInkBrush",
        };
    }
}
