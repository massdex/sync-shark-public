namespace SyncShark.Core.Store;

/// <summary>Records what each side was seen to hold, with the position its changes were read to.</summary>
public interface IObservedStore
{
    /// <summary>Next private copy of this version, ordered by entry; releases the reader before device I/O.</summary>
    Task<(string Entry, string Path)?> RecoveryAsync(string id, string hash, string after, CancellationToken ct);
    Task ForgetLocalCursorAsync(string pairId, CancellationToken ct);
    // True for pushed, false for kept, null when no ancestor carries a pin.
    Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct);
    IAsyncEnumerable<ItemRow> OnlineOnlyListAsync(string pairId, CancellationToken ct, string after = "");
    Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct);
    /// <summary>The same write, answered with the rules that stand after it, as a left-out item that moved takes its rule along. A store without rules answers with those given.</summary>
    async Task<PathScope> ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, PathScope scope, CancellationToken ct)
    {
        await ApplyLocalAsync(pairId, seen, cursor, ct);
        return scope;
    }
    /// <summary>The same write for looks at stored items: one whose PC side is not as it was read any more stays as it is now. Returns the keys of the others.</summary>
    Task<IReadOnlySet<string>> ApplyLocalAsync(string pairId, IReadOnlyList<(ItemRow Read, LocalSeen Seen)> looks, CancellationToken ct) => throw new NotSupportedException();
    Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct);
    Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct);
    IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct);
    /// <summary>Rows at the requested keys or matching a last-synced ID or a dirty row's current remote ID, once per key.</summary>
    Task<IReadOnlyList<ItemRow>> RemoteRowsAsync(string pairId, string[] ids, string[] keys, CancellationToken ct) => throw new NotSupportedException();
    Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct);
    /// <summary>The paths of the folders recorded as unread on the PC, by key.</summary>
    Task<IReadOnlyList<string>> UnreadFoldersAsync(string pairId, CancellationToken ct);
    Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct);
    Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct);
    IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct, string after = "");
    /// <summary>What the PC is recorded to hold at this path, or null.</summary>
    async Task<LocalFacts?> LocalAsync(string pairId, string path, CancellationToken ct)
    {
        var key = PathNames.Key(path);
        return await SubtreeAsync(pairId, key, ct).FirstOrDefaultAsync(ct) is { } row && row.Key == key ? row.Local : null;
    }
    Task<long?> NextDueAsync(string pairId, CancellationToken ct);
    /// <summary>The keys at or below which something synced is now at another PC place where it was never synced, so its move or its upload still has to run, or at one that cannot be read; and the keys whose own item the PC has again, in the kind that Dropbox has.</summary>
    Task<IReadOnlySet<string>> MovedOutAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct);
    /// <summary>The items at or below key that Dropbox now has under a name where they were never synced, so their move still has to run or this
    /// device cannot use the name, each with its next try.</summary>
    Task<IReadOnlyDictionary<string, long>> MovedInDropboxAsync(string pairId, string key, CancellationToken ct);
    Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct);
    // The recorded rows under key, deepest first: a removal's targets.
    IAsyncEnumerable<ItemRow> RemovalTargetsAsync(string pairId, string key, CancellationToken ct);
}
