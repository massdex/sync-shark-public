using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

internal sealed class BaseStore(Db db) : IBaseStore
{
    public IAsyncEnumerable<ItemRow> RestoreRowsAsync(string pairId, CancellationToken ct) =>
        db.Stream(SqlKey.RestoreRows, StoreConnection.Row, [("p", pairId), ("fileMask", StoreConnection.OnlineFileMask)], ct);
    public Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct) => db.Write(c =>
    {
        // Rows under a rule stay as they were at the Save: an effect that finishes afterwards, a move included, records nothing there.
        var scope = ObservedStore.Scope(c, pairId);
        var slot=PairActivitySlot.Current.Value;
        using var saving=slot?.Enter(new(PairActivityKind.Record,ItemCount:results.Count,WritePath:results.Count==1?results[0].Read.Path:null));
        foreach (var result in results)
        {
            ct.ThrowIfCancellationRequested();
            using var item=slot?.At(PairActivityKind.Record,result.Read.Path);
            // A move whose source or destination is at or under a rule is not recorded: what the Save froze keeps the state it had then.
            if (result.Other is { } to && (scope.CoversKey(Side.Remote, to.Key) || scope.CoversKey(Side.Remote, result.Read.Key))) continue;
            // A rule root is never decided, so a result there comes from an effect begun before the Save: it records its facts but no note.
            Record(c, pairId, scope.IsRuleRoot(result.Read.Key) ? result with { Note = null } : result, ct);
            if (result is { Kind: RecordKind.Synced, Other: { } moved, Read.Base.IsFolder: true }) MoveDescendants(c, pairId, result.Read, moved, scope, ct);
        }

        return results.Count;
    }, ct);
    // The descendants of a moved folder follow it, except a child at or under a rule on either side (a nested rule below the moved folder
    // included): it keeps what the Save froze.
    private static void MoveDescendants(StoreConnection c, string p, ItemRow row, ItemRow to, PathScope scope, CancellationToken ct)
    {
        var localTarget = row.Remote == null;
        var after = row.Key;
        while (c.Rows(SqlKey.MoveDescendant, StoreConnection.Row, ("p", p), ("k", row.Key), ("after", after)).SingleOrDefault()is { } child)
        {
            ct.ThrowIfCancellationRequested();
            after = child.Key;
            var path = to.Path + child.Path[row.Path.Length..];
            var key = PathNames.Key(path);
            if (scope.CoversKey(Side.Remote, child.Key) || scope.CoversKey(Side.Remote, key)) continue;
            c.Exec(SqlKey.SeedMove, ("p", p), ("k", key), ("path", path));
            var dest = c.Find(p, key)!;
            // Descendants have no captured snapshot: compare the source against the moved base, never a newly arrived observation.
            var b = child.Base!;
            var l = localTarget ? child.Local : dest.Local;
            if (localTarget && l != null && (l.FileId != b.LocalFileId || l.IsFolder != b.IsFolder ||
                !l.IsFolder && (l.Size != b.LocalSize || l.MtimeTicks != b.LocalMtimeTicks))) l = null;
            var r = b.RemoteId is string rid ? new RemoteFacts(b.IsFolder, rid, b.RemoteRev, b.RemoteHash, b.RemoteSize ?? 0, b.RemoteModified ?? 0) : null;
            var leaf = PathNames.Name(child.Path);
            var expected = child with
            {
                Local = localTarget ? l : child.Local,
                Remote = localTarget ? child.Remote : r,
                LocalName = localTarget ? leaf : child.LocalName,
                RemoteName = localTarget ? child.RemoteName : leaf
            };
            if (localTarget) Move(c, p, expected, dest with { Local = null, LocalName = null }, true, l, r, movedBase: b);
            else Move(c, p, expected, dest, false, l, r, (dest.Remote, dest.RemoteName), b);
        }
    }
    // A recorded effect updates its baseline and observed sides in the same transaction.
    private static void Record(StoreConnection c, string p, Recorded a, CancellationToken ct)
    {
        var row = a.Read;
        if (a.Kind == RecordKind.Synced && a.Other is { } to)
        {
            var localTarget = row.Remote == null;
            PairStore.MoveExclusions(c, p, row.Path, to.Path);
            Move(c, p, row, to, localTarget, a.Local, a.Remote);
            return;
        }

        var statement = a.Kind switch
        {
            RecordKind.Synced or RecordKind.Unbase => SqlKey.Record,
            RecordKind.Refused or RecordKind.Lost => SqlKey.Refused,
            RecordKind.Waiting => SqlKey.Waiting,
            RecordKind.Failed => SqlKey.Failed,
            RecordKind.ExportOnly => SqlKey.ExportOnly,
            RecordKind.Split => SqlKey.Split,
            _ => throw new ArgumentOutOfRangeException(nameof(a))};
        using var cmd = c.Cmd(statement, ("p", p), ("k", row.Key), ("note", a.Note), ("old_error", row.LastError), ("next", a.NextTryMs), ("dirty", a.Kind == RecordKind.Unbase || a.Kind == RecordKind.Synced && a.Again), ("new", a.NewPath), ("path", row.Path));
        StoreConnection.Facts(cmd, row.Local, row.Remote, row.LocalName, row.RemoteName, "old_");
        var name = a.NewPath == null ? null : PathNames.Name(a.NewPath);
        StoreConnection.Facts(cmd, a.Local, a.Remote, a.Local == null ? null : name ?? row.LocalName ?? PathNames.Name(row.Path), a.Remote == null ? null : name ?? row.RemoteName ?? PathNames.Name(row.Path));
        BindBase(cmd, a.Kind != RecordKind.Synced || a.Local == null && a.Remote == null ? null : new(a.Local?.IsFolder ?? a.Remote!.IsFolder, a.Local?.FileId, a.Local?.Size, a.Local?.MtimeTicks, a.Remote?.Id, a.Remote?.Rev, a.Remote?.Hash, a.Remote?.Size, a.Remote?.Modified));
        var written = cmd.ExecuteNonQuery();
        if (written != 0 && a.NewPath != null && a.Kind is RecordKind.Synced or RecordKind.Unbase)
            PairStore.MoveExclusions(c, p, row.Path, a.NewPath);
        if (a.Kind == RecordKind.Synced)
            c.Exec(SqlKey.Prune, ("p", p), ("k", row.Key));
    }

    /// <summary>Clears the baseline of a range's rows: all of them, or only rows that are not clean.</summary>
    internal static int ClearBase(StoreConnection c, string p, string key, bool all) => c.Exec(SqlKey.ClearBase, ("p", p), ("k", key), ("all", all));

    // seen: the Dropbox facts left on the destination row. The reply names the moved item itself; what is inside a moved folder is named only by the feed.
    private static void Move(StoreConnection c, string p, ItemRow from, ItemRow to, bool local, LocalFacts? l, RemoteFacts? r, (RemoteFacts? Facts, string? Name)? seen = null, BaseFacts? movedBase = null)
    {
        var b = from.Base ?? throw new InvalidDataException();
        var moved = movedBase ?? (local ? b with
        {
            LocalFileId = l?.FileId,
            LocalSize = l?.Size,
            LocalMtimeTicks = l?.MtimeTicks
        }

        : b with
        {
            RemoteId = r?.Id,
            RemoteRev = r?.Rev,
            RemoteHash = r?.Hash,
            RemoteSize = r?.Size,
            RemoteModified = r?.Modified
        });
        void Leg(ItemRow old, BaseFacts? basis, LocalFacts? left, RemoteFacts? right, string? name, string? remoteName)
        {
            using var cmd = c.Cmd(local ? SqlKey.MoveLegLocal : SqlKey.MoveLegRemote, ("p", p), ("k", old.Key));
            StoreConnection.Facts(cmd, old.Local, old.Remote, old.LocalName, old.RemoteName, "old_");
            StoreConnection.Facts(cmd, left, right, name, remoteName);
            BindBase(cmd, basis);
            cmd.ExecuteNonQuery();
        }

        Leg(from, null, null, null, null, null);
        Leg(to, moved, l, seen is { } s ? s.Facts : r, l == null ? null : PathNames.Name(to.Path), seen is { } n ? n.Name : PathNames.Name(to.Path));
        c.Exec(SqlKey.PruneMove, ("p", p), ("k", from.Key));
    }

    private static void BindBase(SqliteCommand cmd, BaseFacts? b)
    {
        void Add(string n, object? v) => StoreConnection.Bind(cmd, n, v);
        Add("base_exists", b != null);
        Add("base_is_folder", b?.IsFolder == true);
        Add("base_local_file_id", b?.LocalFileId);
        Add("base_local_size", b?.LocalSize);
        Add("base_local_mtime", b?.LocalMtimeTicks);
        Add("base_remote_id", b?.RemoteId);
        Add("base_remote_rev", b?.RemoteRev);
        Add("base_remote_hash", b?.RemoteHash);
        Add("base_remote_size", b?.RemoteSize);
        Add("base_remote_modified", b?.RemoteModified);
    }
}
