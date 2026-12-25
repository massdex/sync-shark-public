namespace SyncShark.Core.Contracts;

/// <summary>Waits on a supplied clock, however long the wait is.</summary>
public static class ClockWait
{
    // Task.Delay uses Timer.MaxSupportedTimeout (0xfffffffe ms); uint.MaxValue is the infinite sentinel.
    internal const uint MaximumTimerMilliseconds = uint.MaxValue - 1;
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(MaximumTimerMilliseconds);

    /// <summary>Wait a positive provider-requested time on the supplied clock in supported Task.Delay chunks, never shortening it.</summary>
    public static async Task WaitAsync(TimeSpan delay, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(clock);
        // A zero or missing time is no time given: the attempt owner waits its adopted retry schedule instead.
        if (delay <= TimeSpan.Zero) return;
        while (delay > MaximumTimerDelay)
        {
            await Task.Delay(MaximumTimerDelay, clock, ct).ConfigureAwait(false);
            delay -= MaximumTimerDelay;
        }
        await Task.Delay(delay, clock, ct).ConfigureAwait(false);
    }
}
