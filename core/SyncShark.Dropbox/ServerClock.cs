namespace SyncShark.Dropbox;

/// <summary>Dropbox's clock against this device's, sampled from the newest successful
/// reply.</summary>
internal sealed class ServerClock(TimeProvider clock)
{
    private const int DateResolutionSeconds = 1;
    private readonly object gate = new();
    private long? lastReceipt;
    private (TimeSpan, TimeSpan)? sample;
    /// <summary>How far Dropbox's clock is ahead of this device's, by what a reply proves, and how
    /// much further it may be, or null before the first reply.</summary>
    internal (TimeSpan Offset, TimeSpan Uncertainty)? Offset
    {
        get
        {
            lock (gate)
                return sample;
        }
    }

    /// <summary>Takes the date of a successful reply to the request sent at
    /// <paramref name="start"/>, when this device's clock showed
    /// <paramref name="sentAt"/>.</summary>
    internal void Observe(HttpResponseMessage response, long start, DateTimeOffset sentAt)
    {
        var receipt = clock.GetTimestamp();
        var now = clock.GetUtcNow();
        if (response.Headers.Date is { } date && response.IsSuccessStatusCode)
            lock (gate)
                if (lastReceipt == null || receipt >= lastReceipt)
                {
                    lastReceipt = receipt;
                    // The timestamp may stand still while the device sleeps; a request that seems
                    // too short would prove too much.
                    var elapsed = Math.Max(clock.GetElapsedTime(start, receipt).Ticks,
                        (now - sentAt).Ticks);
                    // Dropbox set the date between sending and receipt, cut to the whole second.
                    var lower = (date - now).Ticks;
                    var upper = lower + elapsed
                        + TimeSpan.FromSeconds(DateResolutionSeconds).Ticks;
                    // The value nearest to zero, so a right clock is not corrected.
                    var proved = Math.Clamp(0, lower, upper);
                    sample = (TimeSpan.FromTicks(proved), TimeSpan.FromTicks(upper - proved));
                }
    }
}
