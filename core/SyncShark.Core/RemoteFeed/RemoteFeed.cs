using SyncShark.Core.Store;

namespace SyncShark.Core.RemoteFeed;

public sealed class RemoteFeed(PairDef pair, Func<PathScope> scope, IRemoteReader reader, IObservedStore store)
{
    public bool CaughtUp => caughtUp;
    private volatile bool caughtUp;

    public async Task RunAsync(string cursor, Action changed, CancellationToken ct)
    {
        var root = PathNames.TrimDropboxRoot(pair.RemoteRoot);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            caughtUp = false;
            var slot=PairActivitySlot.Current.Value; if(slot!=null) lock(slot) slot.RemoteReadToken++;
            try {
                do {
                    ct.ThrowIfCancellationRequested();
                    var page = await reader.ContinueAsync(cursor, ct);
                    if (page.Entries.Any(e => e.Facts == null && PathNames.Same(PathNames.TrimDropboxRoot(e.Path), root)))
                        throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
                    var rules = scope();
                    var rows = page.Entries.Select(e => (Entry:e, Path:PathNames.RelativeUnderDropboxRoot(root, e.Path)))
                        .Where(x => x.Path != null && !StageNames.IsStage(PathNames.Name(x.Path)) && !rules.Excludes(null,x.Path,x.Entry.Facts?.IsFolder))
                        .Select(x => x.Entry with { Path = PathNames.NormalizeInventoryPath(x.Path!) }).ToArray();
                    // One item per page, held while the page is saved: Home samples it, no per-entry work.
                    using (rows.Length == 0 || slot == null ? default : slot.At(PairActivityKind.CheckRemote, rows[^1].Path))
                        await store.ApplyRemoteAsync(pair.Id, rows, page.Cursor, ct);
                    cursor = page.Cursor;
                    caughtUp = !page.HasMore;
                    if (rows.Length != 0 || caughtUp) changed();
                    if (!caughtUp && slot!=null) lock(slot) slot.ListingOrdinal++;
                } while(!caughtUp);
            } finally { if(slot!=null) lock(slot) slot.RemoteReadToken--; }
            try { while (!await reader.WaitForChangeAsync(cursor, ct)) ct.ThrowIfCancellationRequested(); }
            finally { caughtUp = false; }
        }
    }
}
