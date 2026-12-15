#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Holds one attached pair's observation state for ChangeObserver, which guards it with its own lock.</summary>
internal sealed class PairObservation(PairDef pair, int bufferSize)
{
    internal readonly PairDef Pair = pair;
    internal readonly InotifyQueue Queue = new(pair.LocalRoot, bufferSize);
    // Only paths touched since the last successful attach. When the store batch bound is reached,
    // observation is explicitly lost instead of discarding a path or allocating an unbounded queue.
    internal readonly Dictionary<string, (ulong First, bool Arrival)> Pending = new(StringComparer.Ordinal);
    internal ulong? Recording, LastApplied;
    internal bool Walking;
    internal bool CanRecord => !Walking && !Queue.AwaitingDestination;
    internal readonly SemaphoreSlim Writer = new(1);
    internal readonly CancellationTokenSource Stop = new();
    internal TaskCompletionSource Progress = NewSignal();
    internal Action<string, int?>? Repair;
    internal Action? Changed;
    internal Func<PathScope>? Scope;
    internal ObservationTrace? Trace;
    internal bool Lost;
    internal Task? Pump;

    /// <summary>Waits for this pair's writer and returns this member holding it; the caller releases it.</summary>
    internal async Task<PairObservation> TakeWriterAsync(CancellationToken ct)
    {
        await Writer.WaitAsync(ct).ConfigureAwait(false);
        return this;
    }

    /// <summary>Wakes every waiter on this pair's progress and arms the next signal.</summary>
    internal void Pulse()
    {
        Progress.TrySetResult();
        Progress = NewSignal();
    }

    internal async Task CloseAsync()
    {
        try { if (Pump != null) await Pump.ConfigureAwait(false); }
        finally { Queue.Dispose(); Stop.Dispose(); }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
