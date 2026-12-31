namespace SyncShark.Host;

/// <summary>The size of the recovery bins to show: the last count, moved since by what went in and out. It can be a little off until the next count,
/// so nothing may decide by it.</summary>
internal sealed class BinSize(Func<CancellationToken, Task<long>> count)
{
    private readonly Lock state = new();
    private readonly CancellationTokenSource stop = new();
    private Task<long> counting = Task.FromResult(0L);
    private long? size;
    private long moved;

    internal void Move(long bytes)
    {
        lock (state)
        {
            moved += bytes;
            if (size is {} known) size = Math.Max(0, known + bytes);
        }
    }

    /// <summary>The number as it stands, or the result of a count: when one is asked for or none has ended yet. A count that runs is that one.</summary>
    internal Task<long> Read(bool recount)
    {
        lock (state)
        {
            if (!recount && size is {} known) return Task.FromResult(known);
            return counting.IsCompleted ? counting = Count() : counting;
        }
    }

    private async Task<long> Count()
    {
        moved = 0;
        var counted = await count(stop.Token);
        lock (state)
        {
            size = Math.Max(0, counted + moved);
            return size.Value;
        }
    }

    /// <summary>Ends a count that runs, so that it holds no folder of a bin any more.</summary>
    internal async Task Stop()
    {
        await stop.CancelAsync();
        await Task.WhenAny(counting);
    }
}
