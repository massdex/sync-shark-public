namespace SyncShark.Dropbox;

/// <summary>Admits file transfers of one account, growing with finished transfers and shrinking
/// with each busy period.</summary>
internal sealed class TransferSlots(int initialLevel)
{
    /// <summary>A full round of finished transfers doubles the level until the first slow-down of
    /// the run, then adds one.</summary>
    private const int GrowthFactor = 2;
    /// <summary>One busy period halves the admission level, never below one.</summary>
    private const int ShrinkDivisor = 2;
    /// <summary>The floor of "never below one": a level of zero would admit nothing.</summary>
    private const int MinimumLevel = 1;

    private readonly object _gate = new();
    private readonly LinkedList<TaskCompletionSource?> _waiters = new();
    private int _level = initialLevel;
    private int _active;
    private int _roundSuccesses;
    private bool _slowedThisRun;

    /// <summary>Admits one file transfer, FIFO, until released or cancelled; one slot is one file
    /// transfer in progress.</summary>
    // One function: a waiter joins, is admitted or leaves the queue under the same lock and node.
    public async Task<IDisposable> AdmitAsync(CancellationToken ct)
    {
        var node = new LinkedListNode<TaskCompletionSource?>(null);
        lock (_gate)
            _waiters.AddLast(node);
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
                    var completion = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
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
    public void Finished(bool success)
    {
        if (!success)
            return;
        lock (_gate)
        {
            Grow();
            Pulse();
        }
    }

    /// <summary>Applies one slow-down for a new busy period; the caller decides the
    /// period.</summary>
    public void SlowDown()
    {
        lock (_gate)
        {
            _level = Math.Max(MinimumLevel, _level / ShrinkDivisor);
            _slowedThisRun = true;
            _roundSuccesses = 0;
        }
    }

    // Callers hold _gate.
    private void Grow()
    {
        _roundSuccesses = _roundSuccesses == int.MaxValue ? int.MaxValue : _roundSuccesses + 1;
        if (_roundSuccesses < _level)
            return;
        _roundSuccesses = 0;
        if (_slowedThisRun)
            _level = _level == int.MaxValue ? int.MaxValue : _level + 1;
        else
            _level = _level >= int.MaxValue / GrowthFactor ? int.MaxValue : _level * GrowthFactor;
    }

    // Callers hold _gate; asynchronous continuations never run inside the state transition.
    private void Pulse()
    {
        if (_active < _level)
            _waiters.First?.Value?.TrySetResult();
    }

    private sealed class Permit(TransferSlots owner) : IDisposable
    {
        private bool _released;

        /// <summary>Returns the slot: drops the active count and wakes the next waiter.</summary>
        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_released)
                    return;
                _released = true;
                owner._active -= 1;
                owner.Pulse();
            }
        }
    }
}
