namespace SyncShark.Dropbox;

/// <summary>Dropbox's clock against this device's, sampled from the newest successful
/// reply.</summary>
internal sealed class ServerClock(TimeProvider clock)
{
    private const int DateResolutionSeconds = 1;
    private readonly object gate = new();
    private long? lastReceipt;
    private (TimeSpan, TimeSpan)? sample;
    /// <summary>The offset and how far off it may be, or null before the first reply.</summary>
    internal (TimeSpan Offset, TimeSpan Uncertainty)? Offset
    {
        get
        {
            lock (gate)
                return sample;
        }
    }

    /// <summary>Takes the date of a successful reply to the request sent at
    /// <paramref name="start"/>.</summary>
    internal void Observe(HttpResponseMessage response, long start)
    {
        var receipt = clock.GetTimestamp();
        var now = clock.GetUtcNow();
        if (response.Headers.Date is { } date && response.IsSuccessStatusCode)
            lock (gate)
                if (lastReceipt == null || receipt >= lastReceipt)
                {
                    lastReceipt = receipt;
                    // HTTP Date has second precision.
                    sample = (date - now, clock.GetElapsedTime(start,
                        receipt) + TimeSpan.FromSeconds(DateResolutionSeconds));
                }
    }
}
