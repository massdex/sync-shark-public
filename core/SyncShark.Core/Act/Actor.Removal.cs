using System.Globalization;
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
        if (!await Unchanged(root, side, ct, removed, removal: true) || side == Side.Local && removed.Any(x => LocalFacts.IsPointer(x.Read.Local))) return false;
        if (side == Side.Local)
        {
            if (files.Read(pair, removal.Path) is not { IsFolder: true } now || now.FileId.ToString(CultureInfo.InvariantCulture) != removal.RootId || !pending()) return false;
            try { await files.Recycle(pair, removal.Path, now, ct); }
            catch (Exception error) { appLog.Result(nameof(OneStep),error.GetType().Name,removal.Path,pair.Id); throw; }
            return Removal(removal.Path,nameof(files.Recycle),true);
        }
        if ((await reader.ReadOneAsync(Remote(removal.Path), ct)).Facts?.Id != removal.RootId || !pending()) return false;
        return await RemoveRemote(removal.Path, removal.RootId, null, ct);
    }

    private const string IdentityGone = nameof(IdentityGone), Absent = nameof(Absent), Left = nameof(Left);
    private bool Removal(string path,string outcome,bool removed) { appLog.Result(nameof(RemoveAsync),outcome,path,pair.Id); return removed; }
    private async Task<bool> RemoveRemote(string relative, string id, string? revision, CancellationToken ct)
    {
        var path = Remote(relative);
        try {
            var replies = await writer.DeleteAsync([new(path, revision, id)], ct);
            if (replies is [{ Outcome: Outcome.Done }]) return Removal(relative,nameof(writer.DeleteAsync),true);
            if (replies.Count != 1 || replies[0].Outcome == Outcome.Lost)
            {
                // Only the sent identity can prove the delete: the path may be empty after a move or hold a replacement.
                if ((await reader.ReadOneAsync(id, ct)).Facts == null) return Removal(relative,IdentityGone,true);
                throw new ItemFailedException(path, TextKey.FailDropboxOutcomeUnknown, null);
            }
            return Limited(replies[0]) ? false : Removal(relative,replies[0].Outcome.ToString(),false);
        } catch (Exception error) { appLog.Result(nameof(RemoveRemote),error.GetType().Name,relative,pair.Id); throw; }
    }

    // Removes one item only if it still matches its record: a file by id and version, a folder by id and a complete look that finds it empty.
    private async Task<bool> RemoveItem(ItemRow row, Side side, string? folderId, string? rootVersion, CancellationToken ct)
    {
        try
        {
            if (side == Side.Local)
            {
                var now = files.Read(pair, row.Path);
                if (now == null) return Removal(row.Path,Absent,true);
                var file = !now.IsFolder;
                var same = row.Base is { } b
                    ? now.IsFolder == b.IsFolder && now.FileId == b.LocalFileId && (now.IsFolder || now.Size == b.LocalSize && now.MtimeTicks == b.LocalMtimeTicks)
                    : now.FileId.ToString(CultureInfo.InvariantCulture) == folderId && (now.IsFolder ? rootVersion == null : rootVersion == PendingRemoval.VersionOf(row with { Local = now }, side));
                if (!same || !file && files.HasEntries(pair, row.Path)) return Removal(row.Path,same ? Left : nameof(Outcome.Changed),false);
                await files.Recycle(pair, row.Path, now, ct, reader.NewHash);
                return Removal(row.Path,nameof(files.Recycle),true);
            }
            var path = Remote(row.Path);
            var seen = (await reader.ReadOneAsync(path, ct)).Facts;
            if (seen == null) return Removal(row.Path,Absent,true);
            if (!seen.IsFolder)
            {
                var rev = row.Base is { } saved ? saved.RemoteRev : seen.Id == folderId ? rootVersion : null;
                return rev != null && seen.Id == (row.Base?.RemoteId ?? folderId) && seen.Rev == rev ? await RemoveRemote(row.Path, seen.Id, rev, ct) : Removal(row.Path,nameof(Outcome.Changed),false);
            }
            if (seen.Id != (row.Base?.RemoteId ?? folderId) || rootVersion != null) return Removal(row.Path,nameof(Outcome.Changed),false);
            if (!await Empty(row with { Remote = seen }, side, ct)) return Removal(row.Path,Left,false);
            return await RemoveRemote(row.Path, seen.Id, null, ct);
        }
        // Already gone, a parent included. Only the local files' own read decides absence: an item it cannot read stays.
        catch (Exception e) when (side == Side.Local && (e is DirectoryNotFoundException or FileNotFoundException || e is IOException io && LocalErrors.Missing(io.HResult))) { return Removal(row.Path,Absent,true); }
        catch (Exception e) when (!ct.IsCancellationRequested && side == Side.Local && e is ChangedUnderneathException or ItemFailedException or IOException or UnauthorizedAccessException)
        {
            log.Line(LogLine.Of(nameof(RecordKind.Failed), nameof(RemoveAsync), row.Path, e.Message, nameof(Outcome.Transient)));
            return false;
        }
    }
}
