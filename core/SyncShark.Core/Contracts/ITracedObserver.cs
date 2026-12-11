namespace SyncShark.Core.Contracts;

/// <summary>Optional observer diagnostics. Each pair run owns its sink and one bounded allowance.</summary>
public interface ITracedObserver
{
    void SetTrace(PairDef pair, ObservationTrace trace);
}
