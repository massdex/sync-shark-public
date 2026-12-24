namespace SyncShark.Core.Act;

/// <summary>Which entries a recovery bin gives up when its volume is too full for a write.</summary>
public static class BinRoom
{
    /// <summary>Whether this many bytes fit into the free blocks.</summary>
    public static bool Fits((long Blocks, long BlockBytes) free, long bytes) => free.Blocks > bytes / free.BlockBytes;

    /// <summary>Deletes the oldest entries, and only as many as needed, until <paramref name="bytes"/> fit. False when they would not fit even
    /// without all of them, which then stay as they are.</summary>
    public static bool Make<T>(long bytes, Func<(long Blocks, long BlockBytes)> free, Func<IReadOnlyList<T>> oldestFirst,
        Func<T, long> size, Action<T> delete, CancellationToken ct)
    {
        var now = free();
        if (Fits(now, bytes)) return true;
        var entries = oldestFirst();
        if (now.Blocks * now.BlockBytes + entries.Sum(size) <= bytes) return false;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            delete(entry);
            if (Fits(free(), bytes)) return true;
        }
        return false;
    }
}
