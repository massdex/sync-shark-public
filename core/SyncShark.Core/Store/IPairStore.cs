namespace SyncShark.Core.Store;

/// <summary>The pairs with their rules, first syncs, removals and notices.</summary>
public interface IPairStore
{
    Task<IReadOnlyList<PairDef>> ListAsync(CancellationToken ct);
    PairDef? Find(string id);
    /// <summary>Returns unfinished whole-pair work, independent of the pair's settings.</summary>
    PendingRepair? RepairOwed(string pairId);
    /// <summary>Samples the live request under the writer, clearing only an empty slot or taking after commit.</summary>
    Task<PendingRepair?> SetRepairOwedAsync(string pairId, Func<PendingRepair?> pending, bool clear, CancellationToken ct, Action<PendingRepair?>? take = null);
    ItemRow? Find(string pairId,string key);
    IAsyncEnumerable<PairDef> After(string after,CancellationToken ct);
    /// <summary>Adds a pair and invalidates affected local cursors in the same transaction.</summary>
    Task AddAsync(PairDef pair, CancellationToken ct, IEnumerable<string>? invalidate = null);
    /// <summary>Removes a pair and invalidates affected local cursors in the same transaction. When its own is among them, its Windows link is still to be ended.</summary>
    Task RemoveAsync(string pairId, CancellationToken ct, IEnumerable<string>? invalidate = null);
    /// <summary>The removed pairs, with their id and folder alone, whose Windows link was not yet seen to have ended.</summary>
    IReadOnlyList<PairDef> RemovedLinks();
    /// <summary>Forgets a removed pair once its Windows link has ended.</summary>
    Task RemovedLinkEndedAsync(string pairId, CancellationToken ct);
    /// <summary>Edit the writer's current rules. Only a change saves; a null pending result keeps existing debt. A live edit publishes the folded request after commit.</summary>
    Task SetRulesAsync(string pairId, Func<PairRules, PairRules> edit, CancellationToken ct, Func<PairDef, PendingRepair?>? pending = null, Action<PendingRepair?>? publish = null);
    Task SetNameAsync(string pairId, string name, CancellationToken ct);
    Task SetDropboxIconAsync(string pairId, bool dropbox, CancellationToken ct);
    Task SetPausedAsync(IEnumerable<string> pairIds, bool paused, CancellationToken ct, DateTimeOffset? resumeAt = null);
    /// <summary>Accepts the confirmed mapping and invalidates affected local cursors atomically.</summary>
    Task AcceptRootsAsync(PairDef target, RootIds roots, FirstSyncRange? first, CancellationToken ct, IEnumerable<string>? invalidate = null);
    /// <summary>Fills the missing drive type only if the same roots are still bound.</summary>
    Task<bool> SeedDriveTypeAsync(string pairId, RootIds roots, DriveType type, CancellationToken ct);
    Task SetPairErrorAsync(string pairId, string? error, CancellationToken ct);
    /// <summary>Replaces only the observed pair error, returning whether the row matched.</summary>
    Task<bool> TrySetPairErrorAsync(string pairId, string? expected, string? error, CancellationToken ct);
    Task BeginFirstSyncAsync(string pairId, string rangeKey, CancellationToken ct);
    Task<bool> SettleAsync(string pairId, FirstSyncRange range, CancellationToken ct);
    Task MarkScannedAsync(string pairId, FirstSyncRange range, CancellationToken ct);
    /// <summary>Counts a skipped scan on the row of a range's unread folder, unless a later Save replaced the range.</summary>
    Task MarkSkippedAsync(string pairId, FirstSyncRange range, CancellationToken ct);
    /// <summary>Plan and write rules atomically, reading any requested notice roots inside that write. Publish gets the result, unless it is null, after the commit and before the next write or the next read that takes the store's gate, as that of a turn's batch does; Find and StillToSync do not take it.</summary>
    Task<T> SaveRulesAsync<T>(string pairId, IEnumerable<string>? noticeKeys, Func<PairDef, Func<string, ItemRow?>, Func<string, ItemRow?>, (PairRules Rules, IReadOnlyList<RangeEffect> Effects, T Result)> plan, CancellationToken ct, Action<T>? publish = null);
    (long Files, long Bytes) Counts(string pairId, string key, Side side);
    /// <summary>The changes at or under each key that still wait to sync, to the PC and to Dropbox; one indexed range aggregate for each key.</summary>
    IReadOnlyList<(long ToPc, long ToDropbox)> Waits(PairDef pair, IEnumerable<string> keys);
    /// <summary>The keys in or under which something still waits to sync: an item that will be tried, whatever its notice says, or a
    /// first sync that has not looked there yet. An item that is not tried again, as a name Windows cannot use, does not wait. One read over the pair's due index, however many keys.
    /// What a waiting removal leaves on the kept side does not hold up the <paramref name="starting"/> of that removal alone: a Save can take the removal back, and then the item syncs first.</summary>
    IReadOnlySet<string> StillToSync(string pairId, IReadOnlyCollection<string> keys, bool starting = false);
    Task FinishRemovalAsync(string pairId, PendingRemoval removal, string? notice, CancellationToken ct);
    /// <summary>Return matches in input order in one write: null queues retry, true hides, false restores. Character groups require the listed path and error detail to match.
    /// A retried row comes back as <see cref="RetryAsync"/> gives it.</summary>
    Task<(bool Found, ItemRow? Unread)[]> ApplyNoticesAsync(string pairId, IReadOnlyList<Notice> rows, bool? ignored, bool byCharacter, CancellationToken ct);
    /// <summary>Queues the chosen version only while this file is still waiting for an answer.</summary>
    Task<bool> ChooseVersionAsync(string pairId, string path, Side side, string? notice, CancellationToken ct);
    /// <summary>Makes an item due now when it still has the given notice, and gives its row when a pressed Retry has to scan it.</summary>
    Task<(bool Found, ItemRow? Unread)> RetryAsync(string pairId, string path, CancellationToken ct, string? notice = null);
    ItemRow? VisibleNotice(string pairId, string path);
    /// <summary>Find rows and visible notices on one connection. Lookups read live until Load starts a preview snapshot, batching its keys and reading each further key once.
    /// An always-ignored item keeps syncing, so its notice counts as visible here; VisibleNotice leaves it out.</summary>
    T Lookup<T>(string pairId, Func<Func<string, ItemRow?>, Func<string, ItemRow?>, Action<IEnumerable<string>>, T> read);
    Task<bool> WithVisibleNoticeAsync(string pairId, string path, Action<PairDef, ItemRow> action, CancellationToken ct);
    /// <summary>Hide or restore one issue, or mute the item regardless of its current issue.</summary>
    /// <param name="pairId">Pair owning the item.</param>
    /// <param name="path">Pair-relative item path.</param>
    /// <param name="ct">Cancels the store write.</param>
    /// <param name="hidden">True to hide the issue; false to restore it.</param>
    /// <param name="notice">Expected reason, or the mute marker when restoring the item.</param>
    /// <param name="mute">Hide all issues for the item until restored, without excluding it from sync.</param>
    /// <returns>Whether a matching row was updated.</returns>
    Task<bool> IgnoreAsync(string pairId, string path, CancellationToken ct, bool hidden = true, string? notice = null, bool mute = false);
}
