using Massdex.SyncShark.Desktop.Host;
using System.Globalization;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Runs;

/// <summary>One row of a pair's recent runs.</summary>
public sealed record RunRowViewModel(string RunId,RunKind Kind,DateTimeOffset? EndedAt,RunOutcome Outcome,DateTimeOffset? StartedAt=null)
{
    internal static IEnumerable<RunRowViewModel> Recent(IReadOnlyList<RunInfo> rows,PairInfo? facts) {
        var member=rows.FirstOrDefault(r=>r.Current)??rows.FirstOrDefault();
        if(member!=null) yield return new(member.Log,RunKind.AutoSync,null,member.Current?RunOutcome.Running:RunOutcome.Unavailable,member.CreationUtc);
        foreach(var span in new[]{facts?.RunningFull,facts?.LastEndedFull}.OfType<RepairSpan>().Distinct()) yield return new(LiveHost.SpanKey(span),RunKind.Repair,span.EndTime,span==facts?.RunningFull?RunOutcome.Running:span.Successful switch {true=>RunOutcome.Completed,false=>RunOutcome.Failed,_=>RunOutcome.Unavailable},span.StartTime);
    }
    internal static string LocalTime(DateTimeOffset? time) => time?.ToLocalTime().ToString("ddd d MMM yyyy HH:mm", CultureInfo.CurrentCulture) ?? DesktopText.Get("Unavailable");

    /// <summary>The kind in words.</summary>
    public string KindText => RunKindText(Kind);

    /// <summary>When the run started.</summary>
    public string StartText => LocalTime(StartedAt);

    /// <summary>When the run ended, or the honest running answer.</summary>
    public string EndText => EndedAt is { } endedAt
        ? LocalTime(endedAt)
        : DesktopText.Get(IsRunning ? "StillRunning" : "Unavailable");

    /// <summary>How the run ended in words.</summary>
    public string OutcomeText => RunOutcomeText(Outcome);

    /// <summary>The theme resource key for the outcome colour.</summary>
    public string OutcomeBrushKey => RunOutcomeBrushKey(Outcome);

    /// <summary>Whether the run is still going.</summary>
    public bool IsRunning => Outcome == RunOutcome.Running;
    /// <summary>The run kind in words.</summary>
    public static string RunKindText(RunKind kind)
    {
        return kind switch
        {
            RunKind.RepairRequested => DesktopText.Get("RunKindRepairRequested"),
            RunKind.RepairAutomatic => DesktopText.Get("RunKindRepairAutomatic"),
            RunKind.Repair => DesktopText.Get("RunKindRepair"),
            RunKind.AutoSync => DesktopText.Get("RunKindAutoSync"),
            _ => DesktopText.Get("Unavailable"),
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
