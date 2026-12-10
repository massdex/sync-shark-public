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
    Task AcceptRootsAsync(PairDef target, RootIds roots, FirstSyncRange? first, CancellationToken ct);
    Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct);
    Task BeginFirstSyncAsync(string pairId, string rangeKey, CancellationToken ct);
    Task<bool> SettleAsync(string pairId, FirstSyncRange range, CancellationToken ct);
    Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct);
    Task<T> SaveRulesAsync<T>(string pairId, Func<PairDef, Func<string, ItemRow?>, (PairRules Rules, IReadOnlyList<RangeEffect> Effects, T Result)> plan, CancellationToken ct);
    (long Files, long Bytes) Counts(string pairId, string key, Side side);
    Task FinishRemovalAsync(string pairId, PendingRemoval removal, string? notice, CancellationToken ct);
    IAsyncEnumerable<Notice> NoticesAsync(string? pairId, CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null);
    Task<IReadOnlyDictionary<string, long>> NoticeCountsAsync(string pairId, bool ignored, CancellationToken ct, string? search = null);
    Task<(bool Found, bool Unread)> RetryAsync(string pairId, string path, CancellationToken ct, string? notice = null);
    ItemRow? VisibleNotice(string pairId, string path);
    /// <summary>Runs one read that finds rows by key and visible notices by path on one connection; the two lookups are valid only during the read.</summary>
    T Lookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, T> read);
    /// <summary>Runs one preview read that finds rows by key and visible notices by path on one connection, each key read once; load reads a set of keys
    /// in one query ahead of their lookups. The lookups are valid only during the read.</summary>
    T PreviewLookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, Action<IEnumerable<string>>, T> read);
    Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct);
    Task NameNoticesDueAsync(string pairId, CancellationToken ct);
    Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true, string? notice = null);
}
