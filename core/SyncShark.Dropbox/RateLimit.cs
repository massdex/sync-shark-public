using System.Collections.Concurrent;
using System.Globalization;

namespace SyncShark.Dropbox;

/// <summary>Monotonic floors for one authorization and the namespaces shared by the host.</summary>
internal sealed class RateLimit
{
    private sealed class Floor
    {
        internal readonly SemaphoreSlim Commit = new(1, 1);
        internal long Start;
        internal TimeSpan Duration;
        internal CancellationTokenSource? Moved;
        internal TimeSpan Left(TimeProvider clock) => Duration == default ? default : Duration - clock.GetElapsedTime(Start);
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
        CancellationTokenSource? wake;
        bool told;
        lock (floor)
        {
            var left = floor.Left(clock);
            bool fresh = left <= TimeSpan.Zero;
            if (fresh && !writesOnly) Transfers.SlowDown();
            if (wait <= left) return wait;
            told = fresh || wait > floor.Duration;
            floor.Start = clock.GetTimestamp();
            floor.Duration = wait;
            wake = floor.Moved;
            floor.Moved = null;
        }
        wake?.Cancel();
        if (told && log != null)
            log.Line(LogLine.Of("Wait", "", "", writesOnly ? Text.Get(TextKey.WaitTooManyWrites) :
            Text.Get(TextKey.WaitTooManyRequests,
                (TextArg.Seconds, Math.Ceiling(wait.TotalSeconds).ToString(
                CultureInfo.InvariantCulture))), ""));
        return wait;
    }
    public TimeSpan Remaining(string ns, bool write) => Remaining(ns, write, out _, out _);
    private TimeSpan Remaining(string ns, bool write, out CancellationToken account, out CancellationToken folder)
    {
        var space = write ? For(ns) : null;
        lock (authorization)
        {
            var wait = authorization.Left(clock);
            folder = default;
            if (space != null) lock (space)
            {
                wait = TimeSpan.FromTicks(Math.Max(wait.Ticks, space.Left(clock).Ticks));
                if (wait > TimeSpan.Zero) folder = (space.Moved ??= new()).Token;
            }
            account = wait > TimeSpan.Zero ? (authorization.Moved ??= new()).Token : default;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
    }
    /// <summary>Waits out the pauses that hold the request. Only sends tells whether a change waits, not
    /// which pauses count.</summary>
    internal Task WaitAsync(string ns, bool write, CancellationToken ct, string? itemPath = null,
        bool sends = false) =>
        Wait(default, PairActivityKind.WaitForDropbox, ct, itemPath, sends, ns, write);
    internal Task WaitForRetryAsync(int failures, TimeSpan? wait, CancellationToken ct,
        bool limited = false, string? itemPath = null, bool sends = false) =>
        Wait(wait ?? backoff.RetryDelay(failures), limited ? PairActivityKind.WaitForDropbox
            : PairActivityKind.WaitForRetry, ct, itemPath, sends);
    private async Task Wait(TimeSpan duration, PairActivityKind kind, CancellationToken ct,
        string? itemPath, bool sends, string? ns = null, bool write = false)
    {
        var slot = PairActivitySlot.Current.Value;
        Action? end = null;
        CancellationToken account = default, folder = default;
        try
        {
            while (ns == null || (duration = Remaining(ns, write, out account, out folder)) > TimeSpan.Zero)
            {
                if (slot != null && duration > TimeSpan.Zero)
                {
                    var now = clock.GetUtcNow();
                    Tell(slot, ref end, new(kind, WriteSide: sends ? Side.Remote : null, ReadPath: itemPath,
                        RetryAtUtc: DateTimeOffset.MaxValue - now >= duration ? now + duration : null));
                }
                if (ns == null)
                {
                    await ClockWait.WaitAsync(duration, clock, ct).ConfigureAwait(false);
                    return;
                }
                using var delay = folder.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(ct, account, folder)
                    : CancellationTokenSource.CreateLinkedTokenSource(ct, account);
                try { await ClockWait.WaitAsync(duration, clock, delay.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && delay.IsCancellationRequested) { }
            }
            ct.ThrowIfCancellationRequested();
        }
        finally
        {
            if (slot != null && end != null)
                Tell(slot, ref end, null);
        }
    }
    private static void Tell(PairActivitySlot slot, ref Action? end, PairActivityInfo? begun)
    {
        lock (slot)
        {
            end?.Invoke();
            end = begun == null ? null : slot.DropboxWaits.Begin(begun);
            slot.Wait = slot.DropboxWaits.Shown;
        }
    }
    internal SemaphoreSlim Commit(string ns) => For(ns).Commit;
}
