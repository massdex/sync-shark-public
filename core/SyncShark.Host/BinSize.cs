namespace SyncShark.Host;

/// <summary>The size of each recovery bin to show: its last count, moved since by what went in and out. It can be a little off until the next count,
/// so nothing may decide by it.</summary>
internal sealed class BinSize(Func<CancellationToken, Task<IReadOnlyList<string>>> folders, Func<string, CancellationToken, Task<long>> count)
{
    private sealed class Total
    {
        internal Task Counting = Task.CompletedTask;
        internal long? Size;
        internal long Moved;
    }

    private readonly Lock state = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, Total> totals = new(StringComparer.OrdinalIgnoreCase);

    internal void Move(string folder, long bytes)
    {
        lock (state)
        {
            if (!totals.TryGetValue(folder, out var total)) return; // Its first count finds them.
            total.Moved += bytes;
            if (total.Size is {} known) total.Size = Math.Max(0, known + bytes);
        }
    }

    /// <summary>The bins that are there now with their numbers as they stand, once each bin that is asked for has one. A bin is counted when a count is asked for
    /// or none has ended yet; a count that runs is that one. Counted is faulted when a count that was waited for failed.</summary>
    internal async Task<(IReadOnlyList<PrivateBinSize> Bins, Task Counted)> Read(bool recount, string? folder = null)
    {
        var found = await folders(stop.Token);
        Task counted;
        lock (state)
        {
            foreach (var gone in totals.Keys.Except(found, totals.Comparer).ToArray()) totals.Remove(gone);
            foreach (var bin in found) totals.TryAdd(bin, new());
            counted = Task.WhenAll(found.Where(bin => folder == null || totals.Comparer.Equals(bin, folder)).Select(bin => Counting(bin, totals[bin], recount)).ToArray());
        }
        await Task.WhenAny(counted);
        lock (state) return ([.. found.Select(bin => new PrivateBinSize(bin, totals.GetValueOrDefault(bin)?.Size))], counted);
    }

    private Task Counting(string folder, Total total, bool recount)
    {
        if (!recount && total.Size != null) return Task.CompletedTask;
        return total.Counting.IsCompleted ? total.Counting = Count(folder, total) : total.Counting;
    }

    private async Task Count(string folder, Total total)
    {
        total.Moved = 0;
        var counted = await count(folder, stop.Token);
        lock (state) total.Size = Math.Max(0, counted + total.Moved);
    }

    /// <summary>Ends the counts that run, so that they hold no folder of a bin any more.</summary>
    internal async Task Stop()
    {
        await stop.CancelAsync();
        Task counts;
        lock (state) counts = Task.WhenAll(totals.Values.Select(total => total.Counting).ToArray());
        await Task.WhenAny(counts);
    }
}
