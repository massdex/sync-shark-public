using System.Collections.Concurrent;
using System.Globalization;

namespace SyncShark.Dropbox;

/// <summary>Monotonic floors for one authorization and the namespaces shared by the host.</summary>
public sealed class RateLimit
{
    private sealed class Floor
    {
        internal readonly SemaphoreSlim Commit = new(1, 1);
        private long start;
        private TimeSpan duration;
        internal TimeSpan Left(TimeProvider clock)
        {
            lock (this) return duration == default ? default : duration - clock.GetElapsedTime(start);
        }
        internal void Extend(TimeProvider clock, TimeSpan wait)
        {
            lock (this) { if (wait <= Left(clock)) return; start = clock.GetTimestamp(); duration = wait; }
        }
    }
    /// <summary>Growth until the first slow-down of the run doubles a full round, then one per finished transfer.</summary>
    private const int GrowthFactor = 2;
    /// <summary>One busy period halves the admission level, never below one.</summary>
    private const int ShrinkDivisor = 2;
    /// <summary>The floor of "never below one": a level of zero would admit nothing.</summary>
    private const int MinimumLevel = 1;

    private readonly object _gate = new();
    private readonly LinkedList<TaskCompletionSource?> _waiters = new();
    private int _level;
    private int _active;
    private int _roundSuccesses;
    private bool _slowedThisRun;

    private readonly int initialLevel;
    private readonly Floor authorization = new();
    private readonly ConcurrentDictionary<string, Floor> namespaces;
    private readonly TimeProvider clock;
    private readonly EngineSettings.BackoffSettings backoff;
    public RateLimit(TimeProvider clock, EngineSettings settings) : this(clock, settings.Backoff, new(), settings.InitialLimiterLevel) { }
    private RateLimit(TimeProvider clock, EngineSettings.BackoffSettings backoff, ConcurrentDictionary<string, Floor> namespaces, int initialLevel) =>
        (this.clock, this.backoff, this.namespaces, this.initialLevel, _level) = (clock, backoff, namespaces, initialLevel, initialLevel);
    internal RateLimit NewAuthorization() => new(clock, backoff, namespaces, initialLevel);
    private Floor For(string ns) => namespaces.GetOrAdd(ns, static _ => new());
    public TimeSpan Pause(string ns, bool writesOnly, TimeSpan? providerWait, int failures, ILog? log = null)
    {
        var wait = providerWait ?? backoff.RetryDelay(failures);
        var floor = writesOnly ? For(ns) : authorization;
        bool fresh;
        lock (floor) { fresh = floor.Left(clock) <= TimeSpan.Zero; if (fresh && !writesOnly) SlowDown(); floor.Extend(clock, wait); }
        if (fresh && log != null) log.Line(LogLine.Of("Wait", "", "", writesOnly ? Text.Get(TextKey.WaitTooManyWrites) :
            Text.Get(TextKey.WaitTooManyRequests, (TextArg.Seconds, Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture))), ""));
        return wait;
    }
    public TimeSpan Remaining(string ns, bool write)
    {
        var wait = authorization.Left(clock);
        if (write && namespaces.TryGetValue(ns, out var floor)) wait = TimeSpan.FromTicks(Math.Max(wait.Ticks, floor.Left(clock).Ticks));
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }
    internal async Task WaitAsync(string ns, bool write, CancellationToken ct,string? itemPath=null)
    {
        while (Remaining(ns, write) is var wait && wait > TimeSpan.Zero)
            await Wait(wait,PairActivityKind.WaitForDropbox,ct,itemPath).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
    internal Task WaitForRetryAsync(int failures, TimeSpan? wait, CancellationToken ct,bool limited=false,string? itemPath=null) =>
        Wait(wait ?? backoff.RetryDelay(failures),limited?PairActivityKind.WaitForDropbox:PairActivityKind.WaitForRetry,ct,itemPath);
    private async Task Wait(TimeSpan duration,PairActivityKind kind,CancellationToken ct,string? itemPath) {
        var slot=PairActivitySlot.Current.Value; PairActivityInfo? fact=null;
        if(slot==null || duration<=TimeSpan.Zero) { await backoff.WaitAsync(duration,clock,ct).ConfigureAwait(false); return; }
        bool limited=kind==PairActivityKind.WaitForDropbox;
        lock(slot) {
            if(limited) slot.WaitToken++;
            if(slot.Wait==null || limited && (slot.Wait.Kind!=kind || slot.Wait.RetryAtUtc==null)) {
                var now=clock.GetUtcNow(); slot.Wait=fact=new(kind,ReadPath:itemPath,RetryAtUtc:DateTimeOffset.MaxValue-now>=duration?now+duration:null);
            }
        }
        try { await backoff.WaitAsync(duration,clock,ct).ConfigureAwait(false); }
        finally { lock(slot) {
            if(limited && --slot.WaitToken==0 || fact!=null && ReferenceEquals(slot.Wait,fact))
                slot.Wait=slot.WaitToken>0?new(PairActivityKind.WaitForDropbox):null;
        } }
    }
    internal SemaphoreSlim Commit(string ns) => For(ns).Commit;
    /// <summary>The current admission level; one slot is one file transfer in progress.</summary>
    public int Level
    {
        get { lock (_gate) return _level; }
    }

    /// <summary>Admits one file transfer, FIFO, until released or cancelled.</summary>
    public async Task<IAsyncDisposable> AdmitAsync(CancellationToken ct)
    {
        var node = new LinkedListNode<TaskCompletionSource?>(null);
        lock (_gate) _waiters.AddLast(node);
        try
        {
            while (true)
            {
                Task changed;
                lock (_gate)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_active < _level && node == _waiters.First)
                    {
                        _waiters.Remove(node);
                        _active += 1;
                        Pulse();
                        return new Permit(this);
                    }
                    var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    node.Value = completion;
                    changed = completion.Task;
                }
                await changed.WaitAsync(ct).ConfigureAwait(false);
            }
        }
        catch
        {
            lock (_gate)
            {
                if (node.List is not null)
                {
                    node.List.Remove(node);
                    Pulse();
                }
            }
            throw;
        }
    }

    /// <summary>Grows the level only after a finished successful file transfer.</summary>
    public void TransferFinished(bool success)
    {
        if (!success) return;
        lock (_gate)
        {
            Grow();
            Pulse();
        }
    }

    /// <summary>Applies one slow-down for a new busy period; the caller decides the period.</summary>
    public void SlowDown()
    {
        lock (_gate)
        {
            _level = Math.Max(MinimumLevel, _level / ShrinkDivisor);
            _slowedThisRun = true;
        }
    }

    // Callers hold _gate.
    private void Grow()
    {
        if (_slowedThisRun)
        {
            if (_level < int.MaxValue) _level += 1;
            return;
        }
        _roundSuccesses = _roundSuccesses == int.MaxValue ? int.MaxValue : _roundSuccesses + 1;
        if (_roundSuccesses < _level) return;
        _roundSuccesses = 0;
        _level = _level >= int.MaxValue / GrowthFactor ? int.MaxValue : _level * GrowthFactor;
    }

    // Callers hold _gate; asynchronous continuations never run inside the state transition.
    private void Pulse()
    {
        if (_active < _level) _waiters.First?.Value?.TrySetResult();
    }

    private sealed class Permit(RateLimit owner) : IAsyncDisposable
    {
        private bool _released;

        /// <summary>Returns the slot: drops the active count and wakes the next waiter.</summary>
        public ValueTask DisposeAsync()
        {
            lock (owner._gate)
            {
                if (_released) return ValueTask.CompletedTask;
                _released = true;
                owner._active -= 1;
                owner.Pulse();
            }
            return ValueTask.CompletedTask;
        }
    }
}
