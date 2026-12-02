using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IObservedStore
{
    Task ForgetLocalCursorAsync(string pairId, CancellationToken ct);
    // True for pushed, false for kept, null when no ancestor carries a pin.
    Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct);
    Task<(IAsyncEnumerable<ItemRow> Rows, IReadOnlyList<Exclusion> Exclusions)> OnlineOnlyListAsync(string pairId, CancellationToken ct);
    Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct, IReadOnlyList<(string Key, bool IsFolder)>? skipped = null);
    Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct);
    Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct);
    Task<DueBatch> TakeDueAsync(string pairId, long nowMs, int limit, CancellationToken ct);
    IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct);
    Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct);
    Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct);
    Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct);
    IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct);
    Task<long?> NextDueAsync(string pairId, CancellationToken ct);
    Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct);
}
