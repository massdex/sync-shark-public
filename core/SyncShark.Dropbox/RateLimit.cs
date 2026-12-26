using System.Collections.Concurrent;
using System.Globalization;

namespace SyncShark.Dropbox;

/// <summary>Monotonic floors for one authorization and the namespaces shared by the host.</summary>
internal sealed class RateLimit
{
    private sealed class Floor
    {
        internal readonly SemaphoreSlim Commit = new(1, 1);
        private long start;
        private TimeSpan duration;
        internal TimeSpan Left(TimeProvider clock)
        {
            lock (this)
                return duration == default ? default : duration - clock.GetElapsedTime(start);
        }
        // Whether the pause is longer than the one it takes the place of, whose length was told.
        internal bool Extend(TimeProvider clock, TimeSpan wait)
        {
            lock (this)
            {
                if (wait <= Left(clock))
                    return false;
                bool longer = wait > duration;
                start = clock.GetTimestamp();
                duration = wait;
                return longer;
            }
        }
    }
    /// <summary>The account's file transfers in progress; a busy period of the account slows them
    /// down.</summary>
    internal TransferSlots Transfers { get; }
    private readonly int initialLevel;
    private readonly Floor authorization = new();
    private readonly ConcurrentDictionary<string, Floor> namespaces;
    private readonly TimeProvider clock;
    private readonly EngineSettings.BackoffSettings backoff;
    public RateLimit(TimeProvider clock, EngineSettings settings)
        : this(clock, settings.Backoff, new(), settings.InitialLimiterLevel) { }
    private RateLimit(TimeProvider clock, EngineSettings.BackoffSettings backoff,
        ConcurrentDictionary<string, Floor> namespaces, int initialLevel) =>
        (this.clock, this.backoff, this.namespaces, this.initialLevel, Transfers) =
            (clock, backoff, namespaces, initialLevel, new TransferSlots(initialLevel));
    internal RateLimit NewAuthorization() => new(clock, backoff, namespaces, initialLevel);
    private Floor For(string ns) => namespaces.GetOrAdd(ns, static _ => new());
    public TimeSpan Pause(string ns, bool writesOnly, TimeSpan? providerWait, int failures,
        ILog? log = null)
    {
        var wait = providerWait ?? backoff.RetryDelay(failures);
        var floor = writesOnly ? For(ns) : authorization;
        bool told;
        lock (floor)
        {
            bool fresh = floor.Left(clock) <= TimeSpan.Zero;
            if (fresh && !writesOnly)
                Transfers.SlowDown();
            told = floor.Extend(clock, wait) || fresh;
        }
        if (told && log != null)
            log.Line(LogLine.Of("Wait", "", "", writesOnly ? Text.Get(TextKey.WaitTooManyWrites) :
            Text.Get(TextKey.WaitTooManyRequests,
                (TextArg.Seconds, Math.Ceiling(wait.TotalSeconds).ToString(
                CultureInfo.InvariantCulture))), ""));
        return wait;
    }
    public TimeSpan Remaining(string ns, bool write)
    {
        var wait = authorization.Left(clock);
        if (write && namespaces.TryGetValue(ns, out var floor))
            wait = TimeSpan.FromTicks(Math.Max(wait.Ticks, floor.Left(clock).Ticks));
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }
    internal async Task WaitAsync(string ns, bool write, CancellationToken ct,
        string? itemPath = null)
    {
        while (Remaining(ns, write) is var wait && wait > TimeSpan.Zero)
            await Wait(wait, PairActivityKind.WaitForDropbox, ct, itemPath).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }
    internal Task WaitForRetryAsync(int failures, TimeSpan? wait, CancellationToken ct,
        bool limited = false, string? itemPath = null) =>
        Wait(wait ?? backoff.RetryDelay(failures), limited ? PairActivityKind.WaitForDropbox
            : PairActivityKind.WaitForRetry, ct, itemPath);
    private async Task Wait(TimeSpan duration, PairActivityKind kind, CancellationToken ct,
        string? itemPath)
    {
        var slot = PairActivitySlot.Current.Value;
        PairActivityInfo? fact = null;
        if (slot == null || duration <= TimeSpan.Zero)
        {
            await ClockWait.WaitAsync(duration, clock, ct).ConfigureAwait(false);
            return;
        }
        bool limited = kind == PairActivityKind.WaitForDropbox;
        lock (slot)
        {
            if (limited)
                slot.DropboxWaits.WaitToken++;
            if (slot.Wait == null || limited
                && (slot.Wait.Kind != kind || slot.Wait.RetryAtUtc == null))
            {
                var now = clock.GetUtcNow();
                slot.Wait = fact = new(kind, ReadPath: itemPath,
                    RetryAtUtc: DateTimeOffset.MaxValue - now >= duration ? now + duration : null);
            }
        }
        try
        {
            await ClockWait.WaitAsync(duration, clock, ct).ConfigureAwait(false);
        }
        finally
        {
            lock (slot)
            {
                if (limited && --slot.DropboxWaits.WaitToken == 0 || fact != null
                    && ReferenceEquals(slot.Wait, fact))
                    slot.Wait = slot.DropboxWaits.WaitToken > 0 ? new(PairActivityKind.WaitForDropbox) : null;
            }
        }
    }
    internal SemaphoreSlim Commit(string ns) => For(ns).Commit;
}
