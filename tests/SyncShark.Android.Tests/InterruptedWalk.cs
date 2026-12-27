namespace SyncShark.Android.Tests;

/// <summary>Stops at an actual Android walk batch and injects failures at the public observer boundary.</summary>
internal sealed class InterruptedWalk(ILocalObserver inner, Func<WalkBatch, CancellationToken, Task> interrupt, Func<Task>? afterDispose = null) : PassedOn(inner)
{
    internal Action<string, int?>? Lose { get; private set; }
    /// <summary>Runs after the watcher has read a batch of changes and before it records them.</summary>
    internal Action? BeforeRecording { private get; set; }
    public override Task<Func<bool>> AttachAsync(PairDef p, Func<PathScope> s, JournalPosition j, Action changed, Action<string, int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string,long,bool>? reconcile = null)
    {
        Lose = repair;
        return base.AttachAsync(p, () => { BeforeRecording?.Invoke(); return s(); }, j, changed, repair, ct, stillLinked, reconcile);
    }
    public override async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef p, PathScope s, LocalSeen? rangeRoot, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
    {
        await foreach (var batch in base.WalkAsync(p, s, rangeRoot, ct, owned, reconcile))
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
    public override async ValueTask DisposeAsync() { await base.DisposeAsync(); if (afterDispose != null) await afterDispose(); }
}
