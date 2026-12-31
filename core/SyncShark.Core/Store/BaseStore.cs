using Microsoft.Data.Sqlite;
using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

internal sealed class BaseStore(Db db) : IBaseStore
{
    public IAsyncEnumerable<ItemRow> RestoreRowsAsync(string pairId, CancellationToken ct) =>
        db.Stream(SqlKey.RestoreRows, StoreConnection.Row, [("p", pairId)], ct);
    public Task ForgetAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct) => db.Write(c => keys.Sum(key => ClearBase(c, pairId, key, all: true, kept: below => below != key)), ct);
    public Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct) => db.Write(c =>
    {
        // Rows under a rule stay as they were at the Save: an effect that finishes afterwards, a move included, records nothing there.
        var pair = PairStore.One(c, pairId);
        var scope = ObservedStore.Scope(c, pair);
        var slot=PairActivitySlot.Current.Value;
        using var saving=slot?.Enter(new(PairActivityKind.Record,ItemCount:results.Count,WritePath:results.Count==1?results[0].Read.Path:null));
        using var save = results.Any(r => r is { Recovery: not null, Read.Remote: null }) ? c.Cmd(SqlKey.SaveRecovery,
            ("id", null), ("hash", null), ("entry", null), ("path", null)) : null;
        foreach (var result in results)
        {
            ct.ThrowIfCancellationRequested();
            using var item=slot?.At(PairActivityKind.Record,result.Read.Path);
            // Not recorded: any result below a rule root, and a move whose source or destination is at or under a rule.
            if (scope.HidesKey(Side.Remote, result.Read.Key) || result.Other is { } to && (scope.CoversKey(Side.Remote, to.Key) || scope.CoversKey(Side.Remote, result.Read.Key))) continue;
            if (result is { Recovery: {} copy, Read: { Remote: null, Local.IsFolder: false,
                Base: { IsFolder: false, RemoteId: { Length: > 0 } id, RemoteHash: { Length: > 0 } hash } } })
            {
                var values = save!.Parameters;
                values["$id"].Value = id; values["$hash"].Value = hash;
                values["$entry"].Value = copy.Entry; values["$path"].Value = copy.Path;
                save.ExecuteNonQuery();
            }
            // A rule root is never decided, so a result there comes from an effect begun before the Save: it records its facts but no note.
            Record(c, pairId, scope.IsRuleRoot(result.Read.Key) ? result with { Note = null } : result, scope.Range(result.Read.Key) is { Scanned: true }, ct);
            if (result is { Kind: RecordKind.Synced, Other: { } moved, Read.Base.IsFolder: true }) MoveDescendants(c, pairId, result.Read, moved);
        }

        // The deletion a first sync found under a name is answered by the name's first result: what is made there afterwards is new. A folder that
        // Sync Shark itself moved or deleted in Dropbox takes all names below it along: Dropbox can report them as deleted before the result comes.
        if (pair.Rules.FirstSyncs.Count != 0 && c.Scalar(SqlKey.DeletedTable) is 1L)
        {
            string Keys(IEnumerable<Recorded> of) => System.Text.Json.JsonSerializer.Serialize(of.Select(r => r.Read.Key));
            var settled = results.Where(r => r.Kind is RecordKind.Synced or RecordKind.Unbase).ToArray();
            c.Exec(SqlKey.SettledNames, ("p", pairId), ("keys", Keys(settled)),
                ("left", Keys(settled.Where(r => r.Read.Remote is { IsFolder: true } && (r.Other != null || r.Remote == null)))));
        }
        return results.Count;
    }, ct);
    // The descendants of a moved folder follow it in a fixed number of statements over the folder's key range, except a child at or under a
    // rule on either side: nothing is recorded at its new name. What was left out at the old name went along with its rule, so its rows there
    // go; without the rule they would read as changes of an item that is not there. Descendants have no captured
    // snapshot: a source on the PC is compared against its own base, never a newly arrived observation. The destination range never overlaps
    // the source range, because a folder cannot move into its own subtree or onto its ancestor. Dropbox confirms our move with the folder's
    // facts alone and reports each descendant at its new name later. Until then the facts of its last sync stand there, whatever its old name
    // shows, so one not reported yet does not read as deleted; what is already reported there stays.
    private static void MoveDescendants(StoreConnection c, string p, ItemRow row, ItemRow to)
    {
        (string, object?)[] move = [("p", p), ("k", row.Key), ("from", PathNames.Composed(row.Path)), ("to", to.Key), ("path", PathNames.Composed(to.Path)), ("local", row.Remote == null)];
        c.Exec(SqlKey.SeedMove, move);
        c.Exec(SqlKey.MoveDescendant, move);
        DueBatch.Wait(c, p, row.Key, to.Key, waits: false);
    }
    private static bool MovedEdited(string? note) => SavedNotice.Read(note).Reason == nameof(TextKey.InfoFolderMovedEdited);
    // A recorded effect updates its baseline and observed sides in the same transaction.
    private static void Record(StoreConnection c, string p, Recorded a, bool ranged, CancellationToken ct)
    {
        var row = a.Read;
        if (a.Kind == RecordKind.Synced && a.Other is { } to)
        {
            var localTarget = row.Remote == null;
            PairStore.MoveExclusions(c, p, row.Path, to.Path, row.Base?.IsFolder == true);
            // Dropbox confirmed that this very folder moved: what it had added at the old name went along and is reported at the new one.
            var same = row is { Base: { IsFolder: true, RemoteId: { Length: > 0 } id }, Remote: { IsFolder: true } planned } && planned.Id == id && a.Remote?.Id == id;
            if (same && c.Find(p, row.Key)?.Remote is { IsFolder: true } still && still.Id == row.Base!.RemoteId)
                c.Exec(SqlKey.RetireAdditions, ("p", p), ("k", row.Key), ("to", to.Key), ("export", RemoteFacts.NonDownloadable));
            Move(c, p, row, to, localTarget, a.Local, a.Remote);
            if (same && MovedEdited(a.Note)) c.Exec(SqlKey.SetNotice, ("p", p), ("k", to.Key), ("note", a.Note));
            return;
        }

        // An item in a scanned folder that syncs again became another kind: its record stays from the deletion of the old copy until the new item
        // stands on both sides, and so does the notice of that deletion. The next turn then follows the change; without a record the choice of the folder would decide.
        var cleared = ranged && a.Kind == RecordKind.Unbase && row is { Local: not null, Remote: not null } && (a.Local == null || a.Remote == null);
        var stands = ranged && a.Kind == RecordKind.Synced && row.Base is { } last && (row.Local == null || row.Remote == null) && a.Local is { } made && made.IsFolder != last.IsFolder;
        var note = a.Note ?? (stands && row.LastError is { } told && NoticeKeys.Informs(told) ? told : null);
        var nextPath = a.NewPath == null ? null : PathNames.Composed(a.NewPath);
        // The same new capitals on both sides are the agreed ones from here on: the next rename is told from them.
        var agreed = nextPath ?? (a.Kind == RecordKind.Synced && row is { Local: not null, Remote: not null, LocalName: { } both } && both == row.RemoteName &&
            !row.Path.EndsWith(both, StringComparison.Ordinal) ? PathNames.Composed(PathNames.Folder(row.Path) + both) : null);
        var statement = a.Kind switch
        {
            RecordKind.Synced or RecordKind.Unbase => SqlKey.Record,
            RecordKind.Refused or RecordKind.Lost => SqlKey.Refused,
            RecordKind.Waiting => SqlKey.Waiting,
            RecordKind.Failed => SqlKey.Failed,
            RecordKind.ExportOnly => SqlKey.ExportOnly,
            RecordKind.Split => SqlKey.Split,
            _ => throw new ArgumentOutOfRangeException(nameof(a))};
        using var cmd = c.Cmd(statement, ("p", p), ("k", row.Key), ("note", note), ("old_error", row.LastError), ("old_tries", row.Tries), ("next", a.NextTryMs), ("dirty", a.Kind == RecordKind.Unbase || a.Kind == RecordKind.Synced && a.Again), ("new", agreed), ("path", row.Path),
            // The observer can tell the replacing file only after its record: the same baseline once more leaves the notice of the version that won.
            ("moved", MovedEdited(row.LastError)), ("replaced", !cleared && (NoticeKeys.ReplacedLocal(row.LastError) || row.LastError == nameof(TextKey.InfoNewestPcWon))));
        StoreConnection.Facts(cmd, row.Local, row.Remote, row.LocalName, row.RemoteName, "old_");
        var name = nextPath == null ? null : PathNames.Name(nextPath);
        StoreConnection.Facts(cmd, a.Local, a.Remote, a.Local == null ? null : name ?? row.LocalName ?? PathNames.Name(row.Path), a.Remote == null ? null : name ?? row.RemoteName ?? PathNames.Name(row.Path));
        BindBase(cmd, cleared ? row.Base : a.Kind != RecordKind.Synced || a.Local == null && a.Remote == null ? null : new(a.Local?.IsFolder ?? a.Remote!.IsFolder, a.Local?.FileId, a.Local?.Size, a.Local?.MtimeTicks, a.Remote?.Id, a.Remote?.Rev, a.Remote?.Hash, a.Remote?.Size, a.Remote?.Modified));
        cmd.ExecuteNonQuery();
        if (a.Kind == RecordKind.Refused && a.Remote != row.Remote)
            c.Exec(SqlKey.SetNotice, ("p", p), ("k", row.Key), ("note", note));
        // The new name of an unfinished move gets its old name's next try, unless it changed meanwhile: then the next turn decides it.
        if (a is { Kind: not RecordKind.Synced, Other: { } arrival } && c.Find(p, arrival.Key) is { } now && now.Local == arrival.Local && now.Remote == arrival.Remote)
            DueBatch.Wait(c, p, row.Key, arrival.Key);
        if (a.Kind == RecordKind.Synced)
            c.Exec(SqlKey.Prune, ("p", p), ("k", row.Key));
    }

    /// <summary>Clears the baseline of a range's rows: all of them, or only rows that are not clean. The rows whose key kept names keep theirs.</summary>
    internal static int ClearBase(StoreConnection c, string p, string key, bool all, Func<string, bool>? kept = null)
    {
        c.Connection.CreateFunction<string, bool>("rule_covers", k => kept?.Invoke(k) == true, isDeterministic: true);
        return c.Exec(SqlKey.ClearBase, ("p", p), ("k", key), ("all", all));
    }

    /// <summary>What the scan of a range found the same on both sides counts as synced from here on, by the rule a first sync uses without
    /// reading a file: one size and one second. What the first scan found different on both sides, and changed since an old record, loses that
    /// record: the choices of the range decide it. So a change after the scan is told from what the scan already found. What no turn may decide
    /// yet keeps its old record. A rejoined folder that respects deletes marks those missed files so their versions can be compared later.</summary>
    internal static int ScannedBase(StoreConnection c, string p, string key, bool first, bool respectDeletes = false)
    {
        var now = DateTimeOffset.FromUnixTimeMilliseconds(c.DueAt!.Value);
        c.Connection.CreateFunction<long, long, bool>("same_time", (ticks, seconds) =>
            TimeRules.Compare(new(ticks, TimeSpan.Zero), DateTimeOffset.FromUnixTimeSeconds(seconds), now) == TimeOrder.Equal, isDeterministic: true);
        if (first && respectDeletes && key.Length != 0) MarkMissed(c, p, key, skipped: false);
        if (first) c.Exec(SqlKey.ScannedChanged, ("p", p), ("k", key));
        return c.Exec(SqlKey.ScannedBase, ("p", p), ("k", key));
    }

    internal static void MarkMissed(StoreConnection c, string p, string key, bool skipped) =>
        c.Exec(SqlKey.MarkMissed, ("p", p), ("k", key), ("skipped", skipped));

    // Only a parked row has no turn in flight. Leave the chosen side different from the baseline so the ordinary turn sends it.
    internal static bool ChooseVersion(StoreConnection c, string p, string key, Side side, string? notice)
    {
        const string reason = nameof(TextKey.FailChooseVersion);
        return (notice == null || notice == reason) && c.Exec(SqlKey.ChooseVersion, ("p", p), ("k", key),
            ("local", side == Side.Local), ("reason", reason), ("named", notice != null)) != 0;
    }

    private static void Move(StoreConnection c, string p, ItemRow from, ItemRow to, bool local, LocalFacts? l, RemoteFacts? r)
    {
        var b = from.Base ?? throw new InvalidDataException(from.Path);
        var moved = local ? b with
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
        };
        void Leg(ItemRow old, BaseFacts? basis, LocalFacts? left, RemoteFacts? right, string? name, string? remoteName)
        {
            using var cmd = c.Cmd(local ? SqlKey.MoveLegLocal : SqlKey.MoveLegRemote, ("p", p), ("k", old.Key), ("from", from.Key));
            StoreConnection.Facts(cmd, old.Local, old.Remote, old.LocalName, old.RemoteName, "old_");
            StoreConnection.Facts(cmd, left, right, name, remoteName);
            BindBase(cmd, basis);
            cmd.ExecuteNonQuery();
        }

        var leaf = PathNames.Name(PathNames.Composed(to.Path));
        Leg(to, moved, l, r, l == null ? null : leaf, leaf);
        // The destination takes the live mute before the source leg clears it.
        Leg(from, null, null, null, null, null);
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
        Add("base_missed", b?.Missed == true ? 1 : null);
    }
}
