using SyncShark.Cli.Shared;

namespace SyncShark.Host;

public sealed partial class RunLog
{
    private RunHistory? session, repair;
    internal volatile string? StopReason;

    internal bool IsOpen(RunHistory run) { lock(gate) return (run.Kind == RunHistory.AutoSync ? session : repair)?.Start == run.Start; }

    internal void StartSession(bool requested)
    {
        lock (gate) {
            session = new(RunHistory.AutoSync, requested ? LogLine.Requested : LogLine.Automatic, DateTimeOffset.UtcNow, RunHistory.Running);
            Line(session.Line());
        }
    }
    internal void FinishSession()
    {
        lock (gate) {
            if (session == null) return;
            var end = session with { Outcome = StopReason ?? RunHistory.Failure };
            session = null;
            Line(end.Line());
        }
    }
    private void Track(RunEvent item, DateTimeOffset at)
    {
        if (session == null) return;
        if (item.RepairStage) {
            if (item.Outcome == LogLine.InProgressOutcome) {
                repair = new(RunHistory.Repair, item.Detail, at, RunHistory.Running);
                Line(repair.Line());
            } else if (repair != null && item.Outcome == LogLine.EndedOutcome) {
                var end = repair with { Outcome = item.Detail == LogLine.Stopped ? LogLine.Stopped : StopReason ?? (item.SuccessfulRepairEnd ? RunHistory.Completed : RunHistory.Failure) };
                repair = null;
                Line(end.Line());
            }
            return;
        }
        session = session.Count(item);
        if (repair != null) repair = repair.Count(item);
    }
}
