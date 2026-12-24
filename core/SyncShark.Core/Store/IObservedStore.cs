using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IObservedStore
{
    /// <summary>Next private copy of this version, ordered by entry; releases the reader before device I/O.</summary>
    Task<(string Entry, string Path)?> RecoveryAsync(string id, string hash, string after, CancellationToken ct);
    Task ForgetLocalCursorAsync(string pairId, CancellationToken ct);
    // True for pushed, false for kept, null when no ancestor carries a pin.
    Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct);
    IAsyncEnumerable<ItemRow> OnlineOnlyListAsync(string pairId, CancellationToken ct, string after = "");
    Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct);
    Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct);
    Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct);
    IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct);
    Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct);
    Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct);
    Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct);
    IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct, string after = "");
    Task<long?> NextDueAsync(string pairId, CancellationToken ct);
    Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct);
    // Rows under key that were clean and recorded at the Save commit, deepest first: a removal's pinned targets.
    IAsyncEnumerable<ItemRow> RemovalTargetsAsync(string pairId, string key, CancellationToken ct);
}
