using System.Globalization;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Removes the confirmed side of a folder: one step when safe, otherwise item by item over the rows that were
    /// clean at the Save commit, each only while it still matches its record. Returns how many items stayed, or null when a later Save cancelled it.</summary>
    public async Task<int?> RemoveAsync(PendingRemoval removal, bool oneStep, Func<bool> pending, CancellationToken ct)
    {
        var key = PathNames.Key(removal.Path);
        await using (var rows = observed.SubtreeAsync(pair.Id, key, ct).GetAsyncEnumerator(ct))
            if (oneStep && pending() && await rows.MoveNextAsync() && rows.Current.Key == key && await OneStep(removal, rows.Current, pending, ct)) return 0;
        int left = 0;
        await foreach (var row in observed.RemovalTargetsAsync(pair.Id, key, ct))
        {
            if (!pending()) return null;
            if (!await RemoveItem(row, removal.Side, row.Base!.IsFolder ? Id(row.Base, removal.Side) : null, null, ct)) left++;
        }
        if (!pending()) return null;
        var root = new ItemRow(key, removal.Path, null, null, null, null, null, 0, null);
        return left + (await RemoveItem(root, removal.Side, removal.RootId, removal.Version, ct) ? 0 : 1);
    }

    private static string? Id(BaseFacts saved, Side side) => side == Side.Local ? saved.LocalFileId?.ToString(CultureInfo.InvariantCulture) : saved.RemoteId;

    // One Recycle Bin move or one Dropbox folder delete, only when the root is still the confirmed one and every recorded item under it is unchanged.
    private async Task<bool> OneStep(PendingRemoval removal, ItemRow root, Func<bool> pending, CancellationToken ct)
    {
        var side = removal.Side;
        if (root.Base is not { IsFolder: true } || (side == Side.Local ? root.Local : (object?)root.Remote) is null) return false;
        if ((side == Side.Local ? root.Local!.FileId.ToString(CultureInfo.InvariantCulture) : root.Remote!.Id) != removal.RootId) return false;
        var removed = new List<Recorded>();
        if (!await Unchanged(root, side, ct, removed, removal: true) || side == Side.Local && removed.Any(x => LocalWrites.Pointer(x.Read.Local))) return false;
        if (side == Side.Local)
        {
            using var t = new LocalWrites.Target(pair, removal.Path);
            if (LocalStat.Read(t.Full) is not { IsFolder: true } now || now.FileId.ToString(CultureInfo.InvariantCulture) != removal.RootId || !pending()) return false;
            await LocalWrites.Recycle(t, now, ct);
            return true;
        }
        if ((await reader.ReadOneAsync(Remote(removal.Path), ct)).Facts?.Id != removal.RootId || !pending()) return false;
        return (await writer.DeleteAsync([new(Remote(removal.Path), null)], ct)) is [{ Outcome: Outcome.Done }];
    }

    // Removes one item only if it still matches its record: a file by id and version, a folder by id and a complete look that finds it empty.
    private async Task<bool> RemoveItem(ItemRow row, Side side, string? folderId, string? rootVersion, CancellationToken ct)
    {
        try
        {
            if (side == Side.Local)
            {
                if (!Path.Exists(Path.Combine(pair.LocalRoot, row.Path))) return true; // Already gone, a parent included.
                using var t = new LocalWrites.Target(pair, row.Path);
                var now = LocalStat.Read(t.Full);
                if (now == null) return true;
                var file = !now.IsFolder;
                var same = row.Base is { } b
                    ? now.IsFolder == b.IsFolder && now.FileId == b.LocalFileId && (now.IsFolder || now.Size == b.LocalSize && now.MtimeTicks == b.LocalMtimeTicks)
                    : now.FileId.ToString(CultureInfo.InvariantCulture) == folderId && (now.IsFolder ? rootVersion == null : rootVersion == PendingRemoval.VersionOf(row with { Local = now }, side));
                if (!same || !file && Directory.EnumerateFileSystemEntries(t.Full).Any()) return false;
                await LocalWrites.Recycle(t, now, ct, reader.NewHash);
                return true;
            }
            var path = Remote(row.Path);
            var seen = (await reader.ReadOneAsync(path, ct)).Facts;
            if (seen == null) return true;
            if (!seen.IsFolder)
            {
                var rev = row.Base is { } saved ? saved.RemoteRev : seen.Id == folderId ? rootVersion : null;
                return rev != null && seen.Rev == rev && (await writer.DeleteAsync([new(path, rev)], ct)) is [{ Outcome: Outcome.Done }];
            }
            if (seen.Id != (row.Base?.RemoteId ?? folderId) || rootVersion != null || !await Empty(row with { Remote = seen }, side, ct)) return false;
            return (await writer.DeleteAsync([new(path, null)], ct)) is [{ Outcome: Outcome.Done }];
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException) { return true; } // Already gone.
        catch (Exception e) when (!ct.IsCancellationRequested && e is ChangedUnderneathException or ItemFailedException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            log.Line(LogLine.Of(nameof(RecordKind.Failed), nameof(RemoveAsync), row.Path, e.Message, nameof(Outcome.Transient)));
            return false;
        }
    }
}
