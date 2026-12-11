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

    private void BeginDecisionTrace(DueBatch batch)
    {
        if (trace?.Enabled == true) TraceDecisionStart(trace, batch);
    }

    private void EndDecisionTrace(List<Step> steps)
    {
        if (trace?.Enabled == true) TraceDecisionEnd(trace, steps);
    }

    private static void TraceDecisionStart(ObservationTrace trace, DueBatch batch)
    {
        var matched = batch.Moves.Where(m => m.MovedOn == Side.Local).Select(m => m.To.Key).ToHashSet();
        foreach (var row in batch.Rows)
            if (Arrival(row)) trace.Line("DecisionStart", row.Path, "decision", matched.Contains(row.Key) ? "MoveMatch" : "NoMoveMatch");
            else if (Departure(row)) trace.Line("DecisionStart", row.Path, "decision", "Compare");
    }

    private static void TraceDecisionEnd(ObservationTrace trace, List<Step> steps)
    {
        foreach (var step in steps)
        {
            if (Arrival(step.Row) || Departure(step.Row)) trace.Line("DecisionEnd", step.Row.Path, "decision", step.Op.ToString());
            if (step.Op == Op.MoveRemote && step.Other != null) trace.Line("DecisionEnd", step.Other.Path, "decision", nameof(Op.MoveRemote));
        }
    }
}
