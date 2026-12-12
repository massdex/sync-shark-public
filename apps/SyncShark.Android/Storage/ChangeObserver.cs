#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Handler = Android.OS.Handler;
using Looper = Android.OS.Looper;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>Observes primary-storage pairs independently using the kernel facility behind Android FileObserver.</summary>
public sealed class ChangeObserver(IObservedStore store, EngineSettings settings, LocalWrites writes) : ILocalObserver, ITracedObserver
{
    private readonly Dictionary<string, Member> pairs = [];
    private readonly ulong generation = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray());
    private ulong position;
    // Head also serves idle/caught-up probes; retain no per-probe history.
    // Repair takes Head and invokes its walk in the same async flow.
    private readonly AsyncLocal<ulong?> boundary = new();
    private readonly CancellationTokenSource lifetime = new();
    private bool closed;

    private sealed class Member(PairDef pair, int bufferSize)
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
        internal Action? Repair, Changed;
        internal Func<PathScope>? Scope;
        internal ObservationTrace? Trace;
        internal bool Lost;
        internal Task? Pump;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool WalksEveryStart => true;

    public JournalPosition Head()
    {
        lock (pairs)
        {
            // Draining can synchronously restart a pair through its repair callback.
            foreach (var member in pairs.Values.ToArray())
            {
                Drain(member);
                if (!member.Lost && member.Pending.Count != 0 && member.CanRecord) member.Queue.Wake();
            }
            boundary.Value = position;
            return new(generation, position);
        }
    }

    public bool CaughtUp(string pairId, JournalPosition head)
    {
        lock (pairs) return pairs.TryGetValue(pairId, out var m) && !m.Lost && m.Scope != null &&
            head.JournalId == generation && m.CanRecord && !(m.Recording <= head.NextUsn) && !m.Pending.Values.Any(p => p.First <= head.NextUsn);
    }

    public async Task ReachedAsync(string pairId, JournalPosition head)
    {
        while (true)
        {
            Task signal;
            lock (pairs)
            {
                if (!pairs.TryGetValue(pairId, out var m) || m.Lost || CaughtUp(pairId, head)) return;
                signal = m.Progress.Task;
            }
            await signal.ConfigureAwait(false);
        }
    }

    public LocalSeen? ReadRangeRoot(PairDef pair, string rangeKey, bool owned, PathScope scope, Action<string, long, bool>? reconcile)
    {
        var m = MemberFor(pair);
        lock (pairs) BeginWalk(m);
        try { return LocalInventory.RangeRoot(pair, rangeKey, scope); }
        catch { lock (pairs) Lose(m); throw; }
    }

    private void BeginWalk(Member m)
    {
        var start = boundary.Value ?? position;
        if (m.LastApplied > start || m.Recording != null) Lose(m);
        m.Walking = true;
    }

    public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, string? rangeKey, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        bool owned = false, Action<string, long, bool>? reconcile = null)
    {
        var m = MemberFor(pair);
        await m.Writer.WaitAsync(ct).ConfigureAwait(false);
        try { lock (pairs) BeginWalk(m); }
        finally { m.Writer.Release(); }
        bool complete = false;
        try
        {
            await foreach (var batch in LocalInventory.Walk(pair, scope, rangeKey, folder => Watch(m, folder), settings.StoreBatchRows, ct))
                yield return batch;
            complete = true;
        }
        finally
        {
            if (!complete) lock (pairs) Lose(m);
        }
    }

    /// <summary>Gives the pair's member the current run's trace sink; observation continues when the allowance is spent.</summary>
    public void SetTrace(PairDef pair, ObservationTrace trace) { lock (pairs) MemberFor(pair).Trace = trace; }

    private Member MemberFor(PairDef pair)
    {
        lock (pairs)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (pairs.TryGetValue(pair.Id, out var existing)) return existing;
            var m = new Member(pair, settings.JournalPageBufferBytes);
            if (pairs.Count == 0) writes.BeforeDirectoryMove += WatchDestination;
            pairs.Add(pair.Id, m);
            return m;
        }
    }

    // The writer has checked/created the parent. Install its watch before rename can emit MOVED_TO.
    private void WatchDestination(PairDef pair, string parent)
    {
        lock (pairs)
        {
            if (!pairs.TryGetValue(pair.Id, out var m)) return;
            Drain(m); // A queued rename may still label the destination watch with its old path.
            try { Watch(m, parent); }
            catch (IOException) { } // Watch already requested repair; observation must not abort the move.
        }
    }

    private void Watch(Member m, string folder)
    {
        lock (pairs)
        {
            if (m.Lost) return;
            try { if (!m.Queue.Watch(folder)) Lose(m); }
            catch (IOException) { Lose(m); throw; }
        }
    }

    private static void Pulse(Member m)
    {
        m.Progress.TrySetResult();
        m.Progress = NewSignal();
    }

    internal event Action<string, string, bool>? ObservationLost;

    private void Lose(Member m, [System.Runtime.CompilerServices.CallerMemberName] string reason = "", Exception? failure = null)
    {
        if (m.Lost) return;
        m.Lost = true;
        m.Trace?.Line(nameof(ObservationLost), "", "watcher", failure?.GetType().Name ?? reason);
        ObservationLost?.Invoke(m.Pair.Id, failure?.Message ?? reason, m.Queue.AwaitingDestination);
        Pulse(m);
        m.Repair?.Invoke();
    }

    private void Drain(Member m)
    {
        while (!m.Lost)
        {
            if (!m.Queue.Read(out var bytes)) { Lose(m, nameof(InotifyQueue.Read)); return; }
            if (bytes.IsEmpty) return;
            while (!bytes.IsEmpty)
            {
                if (m.Queue.Decode(ref bytes, out var folder, out var leaf, out var arrival, out var kind) is { } reason) { Lose(m, reason); return; }
                if (leaf == null || StageNames.IsStage(leaf)) continue;
                var path = PathNames.Child(folder, leaf);
                if (kind != null) m.Trace?.Line("Observed", path, "watcher", kind);
                ++position;
                m.Pending[path] = m.Pending.TryGetValue(path, out var prior)
                    ? (prior.First, prior.Arrival || arrival) : (position, arrival);
                if (m.Pending.Count >= settings.StoreBatchRows) { Lose(m, nameof(Member.Pending)); return; }
            }
        }
    }

    public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start,
        Action changed, Action repair, CancellationToken ct, bool owned = false, Action<string, long, bool>? reconcile = null)
    {
        var m = MemberFor(pair);
        await m.Writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (pairs)
            {
                m.Scope = scope; m.Repair = repair; m.Changed = changed;
                Drain(m);
                if (m.Lost || start.JournalId != generation || !m.Walking || start.NextUsn > position) { repair(); return () => false; }
                m.Walking = false;
            }
            try { await Record(m, ct, start).ConfigureAwait(false); }
            catch { lock (pairs) Lose(m); throw; }
            lock (pairs) m.Pump ??= Task.Factory.StartNew(() => PollThread(m), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            return () => false;
        }
        finally { m.Writer.Release(); }
    }

    private async Task Record(Member m, CancellationToken ct, JournalPosition? start = null)
    {
        (string Path, bool Arrival)[] paths; JournalPosition end;
        lock (pairs)
        {
            Drain(m);
            if (m.Lost) return;
            if (!m.CanRecord || m.Pending.Count == 0 && start == null) return;
            paths = m.Pending.Select(p => (p.Key, p.Value.Arrival)).ToArray();
            m.Recording = paths.Length == 0 ? null : m.Pending.Values.Min(p => p.First);
            m.Pending.Clear();
            end = new(generation, position);
        }
        LocalInventory.CheckRoot(m.Pair);
        await ObservationRecorder.ApplyAsync(store, settings.StoreBatchRows, m.Pair, m.Scope!(), paths, end, folder => Watch(m, folder), ct, m.Trace).ConfigureAwait(false);
        lock (pairs)
        {
            m.Recording = null;
            if (paths.Length != 0) m.LastApplied = end.NextUsn;
            Pulse(m);
        }
        m.Changed!();
    }

    private Task PollThread(Member m)
    {
        try
        {
            Looper.Prepare();
            using var looper = Looper.MyLooper()!;
            using var handler = new Handler(looper);
            SynchronizationContext.SetSynchronizationContext(new PollContext(handler));
            var pump = Pump(m, looper);
            Looper.Loop();
            return pump;
        }
        catch (Exception e) when (!m.Stop.IsCancellationRequested)
        {
            lock (pairs) Lose(m, failure: e);
            return Task.CompletedTask;
        }
    }

    private async Task Pump(Member m, Looper looper)
    {
        var ct = m.Stop.Token;
        try
        {
            using var stop = ct.Register(m.Queue.Wake);
            var fds = m.Queue.PollDescriptors();
            while (!ct.IsCancellationRequested)
            {
                bool pending;
                lock (pairs) { if (m.Lost) return; pending = m.CanRecord && m.Pending.Count != 0; }
                if (!pending)
                {
                    m.Trace?.Line("Poll", "", "watcher", "Idle");
                    m.Queue.Wait(fds);
                }
                // Resume on this attachment's looper before entering the next native wait.
                await m.Writer.WaitAsync(ct);
                try { ct.ThrowIfCancellationRequested(); await Record(m, ct); }
                finally { m.Writer.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (!ct.IsCancellationRequested) { lock (pairs) Lose(m, failure: e); }
        finally { looper.Quit(); }
    }

    public void Detach(string pairId)
    {
        lock (pairs)
        {
            if (!pairs.Remove(pairId, out var m)) return;
            if (pairs.Count == 0) writes.BeforeDirectoryMove -= WatchDestination;
            m.Lost = true;
            m.Stop.Cancel();
            Pulse(m);
            _ = CloseAsync(m);
        }
    }

    private static async Task CloseAsync(Member m)
    {
        try { if (m.Pump != null) await m.Pump.ConfigureAwait(false); }
        finally { m.Queue.Dispose(); m.Stop.Dispose(); }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        try { await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        lock (pairs)
        {
            if (closed) return ValueTask.CompletedTask;
            closed = true;
            lifetime.Cancel();
            foreach (var id in pairs.Keys.ToArray()) Detach(id);
        }
        return ValueTask.CompletedTask;
    }
}
