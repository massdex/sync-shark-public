using SyncShark.Core.Store;

namespace SyncShark.Core.RemoteFeed;

/// <summary>Records what changes in one pair's Dropbox folder, page by page from a saved cursor; it takes <paramref name="storing"/> while it does.</summary>
public sealed class RemoteFeed(PairDef pair, IRemoteReader reader, IObservedStore store, SemaphoreSlim storing)
{
    /// <summary>True from the last page of a listing until the wait for the next change ends.</summary>
    public bool CaughtUp => CompletedCursor != null;
    internal string? CompletedCursor => completedCursor;
    private volatile string? completedCursor;

    // A lost local observation can end the session before the first continuation saves its page.
    internal static Task SaveStartAsync(IObservedStore store, string pairId, string cursor, CancellationToken ct) =>
        store.ApplyRemoteAsync(pairId, [], cursor, ct);

    /// <summary>Reads from <paramref name="cursor"/> until cancelled; <paramref name="changed"/> wakes the pair after a page is stored.</summary>
    public async Task RunAsync(string cursor, Action changed, CancellationToken ct)
    {
        var root = PathNames.TrimDropboxRoot(pair.RemoteRoot);
        while (true)
        {
            await storing.WaitAsync(ct);
            var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.RemoteReadToken++;
            try {
                do {
                    ct.ThrowIfCancellationRequested();
                    var page = await reader.ContinueAsync(cursor, ct);
                    if (page.Entries.Any(e => e.Facts == null && PathNames.Same(PathNames.TrimDropboxRoot(e.Path), root)))
                        throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
                    // The store asks the rules: a write that moves one also stores what the page names below the old name.
                    var rows = page.Entries.Select(e => PathNames.RelativeUnderDropboxRoot(root, e.Path) is { } path ? e with { Path = path } : null).OfType<RemoteSeen>().ToArray();
                    await store.ApplyRemoteAsync(pair.Id, rows, page.Cursor, ct);
                    cursor = page.Cursor;
                    completedCursor = page.HasMore ? null : cursor;
                    if (rows.Length != 0 || !page.HasMore) changed();
                    if (page.HasMore && slot!=null) lock(slot) slot.ListingOrdinal++;
                } while(!CaughtUp);
            } finally { storing.Release(); if(slot!=null) lock(slot) slot.RemoteReadToken--; }
            try { while (!await reader.WaitForChangeAsync(cursor, ct)) ct.ThrowIfCancellationRequested(); }
            finally { completedCursor = null; }
        }
    }
}
