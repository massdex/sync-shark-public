namespace SyncShark.Core.Contracts;

/// <summary>Optional observer diagnostics. Each pair run owns its sink and one bounded allowance.</summary>
public interface ITracedObserver
{
    /// <summary>Gives this observer the current pair run's trace sink and its bounded allowance.</summary>
    void SetTrace(PairDef pair, ObservationTrace trace);
}
