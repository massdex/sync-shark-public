namespace SyncShark.Android.Tests;

/// <summary>Stops at an actual Android walk batch and injects failures at the public observer boundary.</summary>
internal sealed class InterruptedWalk(ILocalObserver inner, Func<WalkBatch, CancellationToken, Task> interrupt, Func<Task>? afterDispose = null) : ILocalObserver
{
    public bool WalksEveryStart => inner.WalksEveryStart;
    public JournalPosition Head() => inner.Head();
    public bool CaughtUp(string id, JournalPosition head) => inner.CaughtUp(id, head);
    public Task ReachedAsync(string id, JournalPosition head) => inner.ReachedAsync(id, head);
    internal Action<string, int?>? Lose { get; private set; }
    /// <summary>Runs after the watcher has read a batch of changes and before it records them.</summary>
    internal Action? BeforeRecording { private get; set; }
    public Task<Func<bool>> AttachAsync(PairDef p, Func<PathScope> s, JournalPosition j, Action changed, Action<string, int?> repair, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
    {
        Lose = repair;
        return inner.AttachAsync(p, () => { BeforeRecording?.Invoke(); return s(); }, j, changed, repair, ct, owned, reconcile);
    }
    public void Detach(string id) => inner.Detach(id);
    public Task RunAsync(CancellationToken ct) => inner.RunAsync(ct);
    public LocalSeen? ReadRangeRoot(PairDef p, string path, bool owned, PathScope s, Action<string,long,bool>? reconcile) => inner.ReadRangeRoot(p, path, owned, s, reconcile);
    public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef p, PathScope s, LocalSeen? rangeRoot, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
    {
        await foreach (var batch in inner.WalkAsync(p, s, rangeRoot, ct, owned, reconcile))
        {
            // Interrupt after one observed row without changing the production queue's event limit.
            if (batch.Seen.Count == 0) { yield return batch; continue; }
            var first = new WalkBatch([batch.Seen[0]], []);
            yield return first;
            await interrupt(first, ct);
            if (batch.Seen.Count > 1 || batch.Unread.Count != 0)
                yield return new(batch.Seen.Skip(1).ToArray(), batch.Unread);
        }
    }
    public async ValueTask DisposeAsync() { await inner.DisposeAsync(); if (afterDispose != null) await afterDispose(); }
}
