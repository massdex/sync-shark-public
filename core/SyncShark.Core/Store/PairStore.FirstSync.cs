namespace SyncShark.Core.Store;

internal sealed partial class PairStore
{
    public Task BeginFirstSyncAsync(string pairId, string rangeKey, CancellationToken ct) => db.Write(c =>
    {
        ObservedStore.Scope(c, pairId);
        return c.Exec(SqlKey.BeginNames, ("p", pairId), ("k", rangeKey));
    }, ct);
    public Task<bool> SettleAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId); var rules = pair.Rules;
        var key = PathNames.Key(range.Path);
        ObservedStore.Scope(c, pairId);
        // A later Save may have replaced the range or added one inside it; either keeps it pending.
        if (!rules.FirstSyncs.Any(range.SameAction) || rules.FirstSyncs.Any(r => !r.SameAction(range) && (key.Length == 0 ? r.Path.Length != 0 : PathNames.IsUnderKey(PathNames.Key(r.Path), key)))
            || (long)c.Scalar(SqlKey.RangeDirty, ("p", pairId), ("k", key))! != 0) return false;
        ClearNames(c, pairId, key);
        Save(c, pair with { Rules = rules with { FirstSyncs = rules.FirstSyncs.Where(r => !r.SameAction(range)).ToArray(), FirstSynced = rules.FirstSynced || key.Length == 0 } });
        DropFinished(c);
        return true;
    }, ct);
    /// <summary>Records that a range's Repair completed, unless a later Save replaced the range.</summary>
    public Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct) => db.Write(c =>
    {
        var pair = One(c, pairId); var rules = pair.Rules;
        if (!rules.FirstSyncs.Any(range.SameAction)) return 0;
        Save(c, pair with { Rules = rules with { FirstSyncs = rules.FirstSyncs.Select(r => r.SameAction(range) ? r with { Scanned = true } : r).ToArray() } });
        return 1;
    }, ct);
    private static void ClearNames(StoreConnection c, string p, string key)
    {
        if ((long)c.Scalar(SqlKey.DeletedTable)! != 0)
            c.Exec(SqlKey.ClearNames, ("p", p), ("k", key));
    }
}
