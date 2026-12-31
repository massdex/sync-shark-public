using System.Globalization;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

public sealed partial class Actor
{
    /// <summary>Removes the confirmed side of a folder: one step when safe, otherwise item by item over the recorded rows, a file only while
    /// both sides hold its recorded version. proven says that the rows still show what both sides held when the Save hid the folder.
    /// Returns how many items stayed, or null when a later Save cancelled it. A delete that Dropbox was too busy for or never got is no answer
    /// about its item: the rest goes on, and then the pass ends as a failed one, so that the removal is taken up again.</summary>
    public async Task<int?> RemoveAsync(PendingRemoval removal, bool proven, Func<bool> pending, CancellationToken ct)
    {
        var key = PathNames.Key(removal.Path);
        var root = await At(key, ct);
        // One activity for the whole pass: its items show none of their own.
        using var removing = PairActivitySlot.Show(new(PairActivityKind.Delete, WriteSide: removal.Side, WritePath: removal.Path)
        {
            IsFolder = root?.Base?.IsFolder,
            Reason = Text.Get(TextKey.ReasonSelection)
        });
        if (proven && root != null && pending() && await OneStep(removal, root, pending, ct) == true) return 0;
        int left = 0; bool unanswered = false;
        bool Gone(bool? removed) { if (removed == false) left++; unanswered |= removed == null; return removed == true; }
        await foreach (var row in observed.RemovalTargetsAsync(pair.Id, key, ct))
        {
            if (!pending()) return null;
            Gone(await RemoveItem(row, removal.Side, Id(row.Base!, removal.Side), null, proven, pending, ct));
        }
        if (!pending()) return null;
        root ??= new ItemRow(key, removal.Path, null, null, null, null, null, 0, null);
        if (!Gone(await RemoveItem(root, removal.Side, removal.RootId, removal.Version, false, pending, ct)) && !pending()) return null;
        return unanswered ? throw new IOException(Text.Get(TextKey.WaitItemRetry)) : left;
    }

    // The recorded item at this key, or null.
    private async Task<ItemRow?> At(string key, CancellationToken ct)
    {
        await using var rows = observed.SubtreeAsync(pair.Id, key, ct).GetAsyncEnumerator(ct);
        return await rows.MoveNextAsync() && rows.Current.Key == key ? rows.Current : null;
    }
    // A removal names its root by this text, so it stays as it was saved.
    private static string? IdText(long? fileId) => fileId?.ToString(CultureInfo.InvariantCulture);
    private static string? Id(BaseFacts saved, Side side) => side == Side.Local ? IdText(saved.LocalFileId) : saved.RemoteId;
    private static string? Id(ItemRow row, Side side) => side == Side.Local ? IdText(row.Local?.FileId) : row.Remote?.Id;
    // Whether both sides hold the recorded version, so that side's copy may go. A PC file without its content keeps nothing; a folder alone holds none.
    private static bool BothHold(ItemRow r, Side side) => Matches(r, side) &&
        (r.Base!.IsFolder || (side == Side.Local ? Matches(r, Side.Remote) : Matches(r, Side.Local) && !LocalFacts.IsPointer(r.Local)));

    // One Recycle Bin move or one Dropbox folder delete, only when the root is still the confirmed one and every recorded item under it is unchanged.
    private async Task<bool?> OneStep(PendingRemoval removal, ItemRow root, Func<bool> pending, CancellationToken ct)
    {
        var side = removal.Side;
        if (root.Base is not { IsFolder: true } || Id(root, side) is not { } id || id != removal.RootId) return false;
        // Below a folder that could not be listed there can be an item nobody has seen; only the look at each folder finds it.
        foreach (var above in PathNames.Ancestors(root.Key)) if (await At(above, ct) is { } folder && SideUnread(folder)) return false;
        if (side == Side.Local)
        {
            if (!await Unchanged(root, side, ct, removal: true)) return false;
            try
            {
                if (files.Read(pair, removal.Path) is not { IsFolder: true } now || IdText(now.FileId) != id || !pending()) return false;
                await files.Recycle(pair, removal.Path, now, ct);
            }
            // One locked file keeps the whole folder from moving, and so does a refused look at it; item by item everything else still goes. A lost pair folder ends the pass instead.
            catch (Exception error) when (LocalErrors.RootStop(error) == null && error is ChangedUnderneathException or ItemFailedException or IOException or UnauthorizedAccessException) { return Removal(removal.Path,error.GetType().Name,false); }
            return Removal(removal.Path,nameof(files.Recycle),true);
        }
        return await RemoveRemote(removal.Path, id, null, token => Unchanged(root, side, token, removal: true), pending, ct);
    }

    private const string IdentityGone = nameof(IdentityGone), Absent = nameof(Absent), Left = nameof(Left);
    private bool Removal(string path,string outcome,bool removed) { appLog.Result(nameof(RemoveAsync),outcome,path,pair.Id); return removed; }
    // Null when the delete was not carried out for now: Dropbox is busy, or it was never sent.
    private async Task<bool?> RemoveRemote(string relative, string id, string? revision, Func<CancellationToken, Task<bool>> look, Func<bool> pending, CancellationToken ct)
    {
        var path = Remote(relative);
        try {
            var (held, answer) = await SendDelete(path, id, revision, look, pending, ct);
            if (!held) return Removal(relative,Left,false);
            if (answer.Outcome == Outcome.Done) return Removal(relative,nameof(writer.DeleteAsync),true);
            if (answer.Outcome == Outcome.Lost)
            {
                // Only the identity can prove the delete: the path may be empty after a move or hold a replacement.
                if ((await reader.ReadOneAsync(id, ct)).Facts == null) return Removal(relative,IdentityGone,true);
                throw new ItemFailedException(path, TextKey.FailDropboxOutcomeUnknown, null);
            }
            if (!Limited(answer)) Removal(relative,answer.Outcome.ToString(),false);
            return answer.Outcome == Outcome.Transient ? null : false;
        } catch (Exception error) { appLog.Result(nameof(RemoveRemote),error.GetType().Name,relative,pair.Id); throw; }
    }

    // Removes one item only while it is the confirmed one: a file while both sides hold its recorded version, a folder once a complete look finds
    // it empty. With known, the row says what Dropbox keeps; the PC is always read.
    private async Task<bool?> RemoveItem(ItemRow row, Side side, string? id, string? version, bool known, Func<bool> pending, CancellationToken ct)
    {
        var at = side; // The side being read: an item the PC cannot read stays, while a failed Dropbox read or a lost pair folder ends the pass.
        async Task<bool> Kept(CancellationToken token)
        {
            at = side == Side.Local ? Side.Remote : Side.Local;
            var both = at == Side.Local ? row with { Local = files.Read(pair, row.Path) } : known ? row : row with { Remote = (await reader.ReadOneAsync(Remote(row.Path), token)).Facts };
            at = side;
            return BothHold(both, side);
        }
        try
        {
            row = side == Side.Local ? row with { Local = files.Read(pair, row.Path) } : row with { Remote = (await reader.ReadOneAsync(Remote(row.Path), ct)).Facts };
            if (Id(row, side) is not { } now) return Removal(row.Path,Absent,true);
            if (now != id || version != null && version != PendingRemoval.VersionOf(row, side)) return Removal(row.Path,nameof(Outcome.Changed),false);
            var folder = side == Side.Local ? row.Local!.IsFolder : row.Remote!.IsFolder;
            if (side == Side.Remote) return await RemoveRemote(row.Path, now, folder ? null : row.Remote!.Rev, folder ? token => Empty(row, side, token) : Kept, pending, ct);
            if (folder ? files.HasEntries(pair, row.Path) : !await Kept(ct)) return Removal(row.Path,Left,false);
            if (folder) await files.RecycleEmptied(pair, row.Path, row.Local!, ct);
            else await files.Recycle(pair, row.Path, row.Local!, ct, reader.NewHash);
            return Removal(row.Path,nameof(files.Recycle),true);
        }
        // Already gone, a parent included. Only the local files' own read decides absence: an item it cannot read stays.
        catch (Exception e) when (side == Side.Local && at == Side.Local && (e is DirectoryNotFoundException or FileNotFoundException || e is IOException io && LocalErrors.Missing(io.HResult))) { return Removal(row.Path,Absent,true); }
        catch (Exception e) when (!ct.IsCancellationRequested && at == Side.Local && LocalErrors.RootStop(e) == null && e is ChangedUnderneathException or ItemFailedException or IOException or UnauthorizedAccessException)
        {
            log.Line(LogLine.Of(nameof(RecordKind.Failed), nameof(RemoveAsync), row.Path, "", nameof(Outcome.Transient), e));
            return false;
        }
    }
}
