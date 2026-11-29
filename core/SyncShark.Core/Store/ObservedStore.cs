using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record MoveMatch(ItemRow From, ItemRow To, Side MovedOn);

public sealed record DueBatch(IReadOnlyList<ItemRow> Rows, IReadOnlyList<MoveMatch> Moves);

public sealed record DirtyKey(string Key, long NextTryMs, bool Ignored);

public interface IObservedStore
{
    Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct);
    Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct);
    Task MarkLocalSubtreeAbsentAsync(string pairId, string key, CancellationToken ct);
    Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct);
    Task<DueBatch> TakeDueAsync(string pairId, long nowMs, int limit, CancellationToken ct);
    Task MakeDueAsync(string pairId, IReadOnlyList<string>? keys, CancellationToken ct);
    Task ParkAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct);
    Task MarkRangeDirtyAsync(string pairId, string key, CancellationToken ct);
    IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct);
    Task<IReadOnlyList<string>> PathsByLocalIdAsync(string pairId, long fileId, CancellationToken ct);
    Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct);
    Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct);
    IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct);
    Task<long?> NextDueAsync(string pairId, CancellationToken ct);
    Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct);
}

public interface IRepairSession : IAsyncDisposable
{
    Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct);
    Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct);
    Task AddUnreadAsync(string key, bool isFolder, bool skipped, CancellationToken ct);
    Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct);
    Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct);
}
