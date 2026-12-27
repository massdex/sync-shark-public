namespace SyncShark.Android.Tests;

/// <summary>Passes every call on to the real observer; a test overrides the call that it looks at or disturbs.</summary>
internal abstract class PassedOn(ILocalObserver real) : ILocalObserver
{
    public bool WalksEveryStart => real.WalksEveryStart;
    public JournalPosition Head() => real.Head();
    public bool CaughtUp(string pairId, JournalPosition head) => real.CaughtUp(pairId, head);
    public Task ReachedAsync(string pairId, JournalPosition head) => real.ReachedAsync(pairId, head);
    public virtual Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string, int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string, long, bool>? reconcile = null) => real.AttachAsync(pair, scope, start, changed, repair, ct, stillLinked, reconcile);
    public virtual void Detach(string pairId) => real.Detach(pairId);
    public Task RunAsync(CancellationToken ct) => real.RunAsync(ct);
    public virtual IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, CancellationToken ct, bool owned = false, Action<string, long, bool>? reconcile = null) => real.WalkAsync(pair, scope, rangeRoot, ct, owned, reconcile);
    public virtual LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string, long, bool>? reconcile) => real.ReadRangeRoot(pair, path, owned, scope, reconcile);
    public virtual ValueTask DisposeAsync() => real.DisposeAsync();
}
