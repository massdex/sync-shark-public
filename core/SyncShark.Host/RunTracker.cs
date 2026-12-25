using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>Counts what the running session and its Repair did and writes their start and end records. The log serializes the calls.</summary>
internal sealed class RunTracker(Action<string> write)
{
    private RunHistory? session, repair;
    internal volatile string? StopReason;
    internal bool Active => session != null;
    internal bool IsOpen(RunHistory run) => (run.Kind == RunHistory.AutoSync ? session : repair)?.Start == run.Start;
    internal void Start(bool requested)
    {
        session = new(RunHistory.AutoSync, requested ? LogLine.Requested : LogLine.Automatic, DateTimeOffset.UtcNow, RunHistory.Running);
        write(session.Line());
    }
    internal void Finish()
    {
        if (session == null) return;
        var end = session with { Outcome = StopReason ?? RunHistory.Failure };
        session = null;
        write(end.Line());
    }
    internal void Track(RunEvent item, DateTimeOffset at)
    {
        if (session == null) return;
        if (item.RepairStage) {
            if (item.Outcome == LogLine.InProgressOutcome) {
                repair = new(RunHistory.Repair, item.Detail, at, RunHistory.Running);
                write(repair.Line());
            } else if (repair != null && item.RepairEnd is {} outcome) {
                var end = repair with { Outcome = outcome == LogLine.Stopped ? outcome : StopReason ?? outcome };
                repair = null;
                write(end.Line());
            }
            return;
        }
        session = session.Count(item);
        if (repair != null) repair = repair.Count(item);
    }
}
