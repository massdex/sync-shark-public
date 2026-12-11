using SyncShark.Core.Store;

namespace SyncShark.Core.RemoteFeed;

public sealed class RemoteFeed(PairDef pair, Func<PathScope> scope, IRemoteReader reader, IObservedStore store)
{
    public bool CaughtUp => CompletedCursor != null;
    internal string? CompletedCursor => completedCursor;
    private volatile string? completedCursor;

    public async Task RunAsync(string cursor, Action changed, CancellationToken ct)
    {
        var root = PathNames.TrimDropboxRoot(pair.RemoteRoot);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.RemoteReadToken++;
            try {
                do {
                    ct.ThrowIfCancellationRequested();
                    var page = await reader.ContinueAsync(cursor, ct);
                    if (page.Entries.Any(e => e.Facts == null && PathNames.Same(PathNames.TrimDropboxRoot(e.Path), root)))
                        throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
                    var rules = scope();
                    var rows = page.Entries.Select(e => (Entry:e, Path:PathNames.RelativeUnderDropboxRoot(root, e.Path)))
                        .Where(x => x.Path != null && !StageNames.IsStage(PathNames.Name(x.Path)) && !rules.Hides(null,x.Path,x.Entry.Facts?.IsFolder))
                        .Select(x => x.Entry with { Path = PathNames.NormalizeInventoryPath(x.Path!) }).ToArray();
                    await store.ApplyRemoteAsync(pair.Id, rows, page.Cursor, ct);
                    cursor = page.Cursor;
                    completedCursor = page.HasMore ? null : cursor;
                    if (rows.Length != 0 || !page.HasMore) changed();
                    if (page.HasMore && slot!=null) lock(slot) slot.ListingOrdinal++;
                } while(!CaughtUp);
            } finally { if(slot!=null) lock(slot) slot.RemoteReadToken--; }
            try { while (!await reader.WaitForChangeAsync(cursor, ct)) ct.ThrowIfCancellationRequested(); }
            finally { completedCursor = null; }
        }
    }
}
