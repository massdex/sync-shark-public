using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IPairStore
{
    Task<IReadOnlyList<PairDef>> ListAsync(CancellationToken ct);
    PairDef? Find(string id);
    ItemRow? Find(string pairId,string key);
    IAsyncEnumerable<PairDef> After(string after,CancellationToken ct);
    Task AddAsync(PairDef pair, CancellationToken ct);
    Task RemoveAsync(string pairId, CancellationToken ct);
    Task SetRulesAsync(string pairId, PairRules rules, CancellationToken ct);
    Task SetNameAsync(string pairId, string name, CancellationToken ct);
    Task SetDropboxIconAsync(string pairId, bool dropbox, CancellationToken ct);
    Task SetPausedAsync(IEnumerable<string> pairIds, bool paused, CancellationToken ct, DateTimeOffset? resumeAt = null);
    Task SetEnabledAsync(string pairId, bool enabled, CancellationToken ct);
    Task AcceptRootsAsync(string pairId, RootIds roots, bool keep, CancellationToken ct);
    Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct);
    Task BeginFirstSyncAsync(string pairId, CancellationToken ct);
    Task FinishFirstSyncAsync(string pairId, CancellationToken ct);
    IAsyncEnumerable<Notice> NoticesAsync(string? pairId, CancellationToken ct, bool ignored = false, string? after = null);
    Task<(bool Found, bool Unread)> RetryAsync(string pairId, string path, CancellationToken ct);
    ItemRow? VisibleNotice(string pairId, string path);
    Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct);
    Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true);
}
