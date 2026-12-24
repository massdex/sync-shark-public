using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

public sealed partial class PairLoop
{
    private static bool Departure(ItemRow row) => row.Base != null && row.Local == null;
    private static bool Arrival(ItemRow row) => row.Base == null && row.Local != null;

    private ObservationTrace? trace;

    private void AttachTrace()
    {
        // One store batch of trace records per observation session, not one UI page over the entire run.
        if (volume is ITracedObserver traced) traced.SetTrace(current, trace = new(current.Id, log, settings.StoreBatchRows));
    }

    internal void BeginDecisionTrace(DueBatch batch)
    {
        if (trace is not { Enabled: true } t) return;
        var matched = batch.Moves.Where(m => m.MovedOn == Side.Local).Select(m => m.To.Key).ToHashSet();
        foreach (var row in batch.Rows)
            if (Arrival(row)) t.Line(ObservationTrace.DecisionStart, row.Path, ObservationTrace.Decision, matched.Contains(row.Key) ? ObservationTrace.MoveMatch : ObservationTrace.NoMoveMatch);
            else if (Departure(row)) t.Line(ObservationTrace.DecisionStart, row.Path, ObservationTrace.Decision, ObservationTrace.Compare);
    }

    internal void EndDecisionTrace(List<Step> steps)
    {
        if (trace is not { Enabled: true } t) return;
        foreach (var step in steps)
        {
            if (Arrival(step.Row) || Departure(step.Row)) t.Line(ObservationTrace.DecisionEnd, step.Row.Path, ObservationTrace.Decision, step.Op.ToString());
            if (step.Op == Op.MoveRemote && step.Other != null) t.Line(ObservationTrace.DecisionEnd, step.Other.Path, ObservationTrace.Decision, nameof(Op.MoveRemote));
        }
    }
}
