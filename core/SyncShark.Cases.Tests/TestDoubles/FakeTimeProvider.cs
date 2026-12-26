namespace SyncShark.Cases.Tests.TestDoubles;

/// <summary>Advance one scheduled callback at a time, in registration order for equal deadlines.</summary>
public sealed class FakeTimeProvider : TimeProvider
{
    private readonly List<Timer> pending = [];
    private static readonly DateTimeOffset Epoch = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private long ticks;
    /// <summary>Separate successive fixture saves at the precision of a UTC stamp without firing a timer.</summary>
    public void AdvanceSave() { lock (pending) ticks++; }
    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => Epoch.AddTicks(GetTimestamp());
    /// <inheritdoc/>
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    /// <inheritdoc/>
    public override long GetTimestamp() { lock (pending) return ticks; }
    /// <inheritdoc/>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state); timer.Change(dueTime, period); return timer;
    }
    /// <summary>Moves the clock to the earliest timer and fires it; false when none is set.</summary>
    public bool AdvanceToNextTimer()
    {
        Timer? next;
        lock (pending) {
            next = pending.MinBy(t => t.At);
            if (next is null) return false;
            ticks = next.At;
            next.Schedule(next.Period > TimeSpan.Zero ? next.Period : Timeout.InfiniteTimeSpan);
        }
        next.Fire(); return true;
    }
    private sealed class Timer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        internal long At;
        internal TimeSpan Period;
        private bool disposed;
        internal void Fire() => callback(state);
        internal void Schedule(TimeSpan due) {
            owner.pending.Remove(this);
            if (due == Timeout.InfiniteTimeSpan) return;
            At = checked(owner.ticks + due.Ticks); owner.pending.Add(this);
        }
        public bool Change(TimeSpan dueTime, TimeSpan period) {
            if (dueTime < TimeSpan.Zero && dueTime != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(dueTime));
            if (period < TimeSpan.Zero && period != Timeout.InfiniteTimeSpan) throw new ArgumentOutOfRangeException(nameof(period));
            lock (owner.pending) { if (disposed) return false; Period = period; Schedule(dueTime); return true; }
        }
        public void Dispose() { lock (owner.pending) { disposed = true; owner.pending.Remove(this); } }
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
