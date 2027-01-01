using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

// One writer owns observed facts and dirty markers in the same SQLite transactions.
internal sealed partial class ObservedStore(Db db) : IObservedStore, IDisposable
{
    private readonly object lookupLock = new();
    private StoreConnection? lookup;
    private bool disposed;
    private readonly string suffix = SettingsParser.Load().CaseRenameSuffix;
    // Column positions in the rename-destination and local-cursor results.
    private const int PathColumn = 0, NameColumn = 1, JournalColumn = 0, UsnColumn = 1;
    internal const string InUse = nameof(TextKey.FailLocalInUse), Ambiguous = nameof(TextKey.FailLocalInUseOrAccessDenied);
    internal static PathScope Scope(StoreConnection c, string p) => Scope(c, PairStore.One(c, p));
    internal static PathScope Scope(StoreConnection c, PairDef pair)
    {
        var scope = new PathScope(pair);
        c.Connection.CreateFunction<long, string, bool, bool>("in_scope", (side, path, folder) => !scope.Excludes(side == (int)Side.Local ? path : null, side == (int)Side.Remote ? path : null, folder), isDeterministic: true);
        c.Connection.CreateFunction<string, bool?, bool>("ignored_path", (path, folder) => !scope.CoversKey(Side.Local, PathNames.Key(path)) && scope.Ignores(path, folder), isDeterministic: true);
        c.Connection.CreateFunction<long, string, bool, bool>("observed", (side, path, folder) => !scope.Hides(side == (int)Side.Local ? path : null, side == (int)Side.Remote ? path : null, folder), isDeterministic: true);
        c.Connection.CreateFunction<string, string?>("range_owner", key => scope.Range(key) is { } range ? PathNames.Key(range.Path) : null, isDeterministic: true);
        // An item is decided only when no ancestor is unread; the ancestors are looked up by key, never by scanning unread rows.
        // Nor is one whose new place, or that of a folder above it, cannot be read: moved is not deleted, whatever has the old name now.
        // The row of the moved item itself waits too: recording what has its name now would drop the number that tells where it went.
        c.Connection.CreateFunction<string, string>("key_ancestors", key => System.Text.Json.JsonSerializer.Serialize(PathNames.Ancestors(key)), isDeterministic: true);
        // Rows owned by a pending range are decided only after that range's scan has completed (its record says Scanned).
        c.Connection.CreateFunction<string, bool>("held", key => scope.Range(key) is { Scanned: false }, isDeterministic: true);
        c.Connection.CreateFunction<string, bool, bool, bool>("stays_alone", scope.StaysAlone, isDeterministic: true);
        // A folder move's set-based statements ask the scope which descendants a rule keeps, and compare stored names with the path's leaf.
        c.Connection.CreateFunction<string, bool>("rule_covers", key => scope.CoversKey(Side.Remote, key), isDeterministic: true);
        c.Connection.CreateFunction<string, string>("path_name", PathNames.Name, isDeterministic: true);
        // A reason that names its item is the same one in any capitals that are one path, and an unread folder has the same one with or without a watch left for it.
        c.Connection.CreateFunction<string?, string?, bool>("same_path", static (a, b) => PathNames.Same(a == Unwatched ? LocalUnread : a, b == Unwatched ? LocalUnread : b), isDeterministic: true);
        return scope;
    }

    // An item whose name the device's rule refuses is still there. It is recorded, under a spelling every device refuses when no stored path
    // may hold the name, so it alone fails where it is used. No folder holds an item called "", "." or "..": that path stays refused.
    private string LocalPath(string path)
    {
        try { return db.LocalPath(path); }
        catch (ArgumentException) when (!path.Split('/').Any(part => part is "" or "." or "..")) { return RelativePaths.StoredPath(path); }
    }

    // An absence is the place's next change: it clears that side's unread or skipped mark, as a readable observation does, and ends a clash of kinds.
    internal static int MarkAbsent(StoreConnection c, string p, string key, Side side, Microsoft.Data.Sqlite.SqliteCommand? deletedNames = null)
    {
        // A folder tombstone can be the only evidence for its children. Capture them before clearing their facts.
        if (deletedNames != null)
        {
            deletedNames.Parameters["$k"].Value = key;
            deletedNames.ExecuteNonQuery();
        }
        using var cmd = key.Length == 0 ? c.Cmd(side == Side.Local ? SqlKey.AbsentLocalPair : SqlKey.AbsentRemotePair, ("p", p))
            : c.Cmd(side == Side.Local ? SqlKey.AbsentLocal : SqlKey.AbsentRemote, ("p", p), ("k", key));
        BindUnreadKeys(cmd, side, gone: true);
        return cmd.ExecuteNonQuery();
    }

    private const string Skipped = nameof(TextKey.FailSkipped), LocalUnread = nameof(TextKey.FailLocalUnreadable), RemoteUnread = nameof(TextKey.FailRemoteUnreadable);
    private static readonly string AnySkip = SavedNotice.Of(Skipped, "*"); // The SQL pattern of a skip with any detail.
    private static readonly string Unwatched = SavedNotice.Of(LocalUnread, nameof(TextKey.RootLocalNoWatchLeft));
    // Only a folder already observed under its intermediate name can carry its children with it.
    private string RemoteParent(StoreConnection c, string p, string path)
    {
        var start = 0;
        while (path.IndexOf(suffix, start, StringComparison.Ordinal) is var at && at >= 0)
        {
            var end = at + suffix.Length;
            if (end == path.Length) break;
            start = at + 1;
            if (path[end] != PathNames.PathSeparator[0]) continue;
            var name = PathNames.Name(path[..end]);
            if (PathNames.CaseHopOf(name, suffix) == null) continue;
            var folder = c.Find(p, PathNames.Fold(path[..at]));
            if (folder?.Remote is not { IsFolder: true } || !PathNames.Same(folder.RemoteName, name)) continue;
            path = string.Concat(folder.Path, path.AsSpan(end));
            start = folder.Path.Length + 1;
        }
        return path;
    }

    // One job in over 40 lines: admitting one observation keeps the path, any fact it clears, and the row it writes in the same decision.
    private int Apply(StoreConnection c, Microsoft.Data.Sqlite.SqliteCommand cmd, string p, PathScope scope, string path, LocalFacts? l, RemoteFacts? r, Side side, bool stage,
        bool needsMark = false, Microsoft.Data.Sqlite.SqliteCommand? deletedNames = null)
    {
        using var reading=PairActivitySlot.Current.Value?.At(side==Side.Local?PairActivityKind.ReadLocal:PairActivityKind.CheckRemote,path);
        if (path.Length == 0)
            return l != null || r != null || stage ? 0 : MarkAbsent(c, p, path, side);
        var local = side == Side.Local;
        path = PathNames.Composed(local ? LocalPath(path) : PathNames.NormalizeInventoryPath(path));
        if (!local && suffix.Length != 0) path = RemoteParent(c, p, path);
        var leaf = PathNames.Name(path);
        if (StageNames.IsStage(leaf) || scope.Hides(local ? path : null, local ? null : path, l?.IsFolder ?? r?.IsFolder))
            return 0;
        if (!local && PathNames.CaseHopOf(leaf, suffix)is string original)
        {
            var candidate = path[..(path.Length - leaf.Length)] + original;
            if (r is null && c.Find(p, PathNames.Key(candidate))?.RemoteName == leaf)
                return 0;
            // Only a device that has the item under another spelling is changing its capitals; for every other one this is the item's new name.
            if (r != null && c.Scalar(SqlKey.Hop, ("p", p), ("k", PathNames.Key(candidate)), ("id", r.Id), ("original", original))is string mapped)
                path = mapped;
        }

        var k = PathNames.Fold(path);
        if (l is null && r is null)
            return stage ? 0 : MarkAbsent(c, p, k, side, deletedNames);
        // Another folder at the place clears the old tree at once, also while its own content is unread: a listing adds to what is left here.
        if (!stage && l is { Size: >= 0 } or { IsFolder: true, FileId: not 0 } &&
            // An unread folder can have the number 0; only its last sync then tells whether another folder took the place.
            (l.IsFolder ? c.Find(p, k) is { Local: { } previous } row && (previous.FileId == 0 ? row.Base?.LocalFileId ?? l.FileId : previous.FileId) != l.FileId
                        : c.Find(p, k)?.Local is not { IsFolder: false, Size: >= 0 }))
            MarkAbsent(c, p, k, side);
        if (!stage && l is { Size: < 0 } &&
            PathNames.Ancestors(k).Any(a => c.Find(p, a)?.Local is { IsFolder: false, Size: >= 0 }))
            return 0;
        if (!stage && r is { IsFolder: false, Size: >= 0 } && c.Find(p, k)?.Remote?.IsFolder == true)
            MarkAbsent(c, p, k, side);

        BindObservation(c, cmd, p, k, path, leaf, l, r, side, local, stage, needsMark);
        if (!stage && cmd.Parameters["$unread"].Value is string unread) PairStore.EndIgnore(c, p, k, local, unread);
        return cmd.ExecuteNonQuery();
    }

    private static void BindObservation(StoreConnection c, Microsoft.Data.Sqlite.SqliteCommand cmd, string p, string k,
        string path, string leaf, LocalFacts? l, RemoteFacts? r, Side side, bool local, bool stage, bool needsMark)
    {
        cmd.Parameters.Clear();
        if (c.DueAt is long due)
            StoreConnection.Bind(cmd, "due", due);
        StoreConnection.Bind(cmd, "p", p);
        StoreConnection.Bind(cmd, "k", k);
        StoreConnection.Bind(cmd, "path", path);
        StoreConnection.Bind(cmd, "use", InUse);
        StoreConnection.Bind(cmd, "amb", Ambiguous);
        StoreConnection.Bind(cmd, "unread", l?.SkipReason == TextKey.RootLocalNoWatchLeft ? Unwatched : l?.SkipReason is { } why && why != TextKey.SkipUnreadable
            ? SavedNotice.Of(Skipped, Text.Get(why, (TextArg.Path, path)))
            : l?.Size == -1 ? LocalUnread
            : r is { Size: -1 } ? SavedNotice.OfDrive(r, (c, p, k, path), static i => i.c.Find(i.p, i.k)?.Path ?? i.path) ?? RemoteUnread : null);
        if (stage && local)
            StoreConnection.Bind(cmd, "mark", needsMark);
        BindUnreadKeys(cmd, side);
        if (l?.SkipReason is not null)
            l = LocalFacts.Unread(l.IsFolder, listedId: l.FileId);
        StoreConnection.Facts(cmd, l, r, local ? leaf : null, local ? null : leaf);
    }

    /// <summary>Binds the unread and skipped marks; the clear marks are the ones a readable observation or an absence on side clears. With gone also the clash of kinds, which only the statements of an absence read.</summary>
    internal static void BindUnreadKeys(Microsoft.Data.Sqlite.SqliteCommand cmd, Side side, bool gone = false)
    {
        StoreConnection.Bind(cmd, "skipped", Skipped);
        StoreConnection.Bind(cmd, "skipDetail", AnySkip);
        StoreConnection.Bind(cmd, "remoteUnread", RemoteUnread);
        bool local = side == Side.Local; // A skip reason is a PC fact; Dropbox clears only its own unread mark.
        StoreConnection.Bind(cmd, "clearUnread", local ? LocalUnread : RemoteUnread);
        StoreConnection.Bind(cmd, "clearSkipped", local ? Skipped : null);
        if (gone) StoreConnection.Bind(cmd, "kindDiffers", nameof(TextKey.FailKindDiffers)); // Read again, both are still there.
    }

    // Only a rule or its ancestors can carry an exclusion. Snapshot their identities before tombstones clear them. The action tells whether a rule moved.
    private Func<bool> ObserveRenames(StoreConnection c, string p, PathScope scope, Side side, IEnumerable<(string Path, object? Id)>? arriving = null)
    {
        bool local = side == Side.Local;
        // The number 0 of an unread item is not known: its last sync answers, as for one that is gone. A file stored unread, with a
        // number or without, is followed only to a name that arrives in the same write.
        object? Id(ItemRow row) => !local ? row.Remote?.Id : row.Local is { FileId: not 0 and var id } ? id : null;
        // One statement for all rules, before the write and after it: the work of a page must not grow by a statement for each rule.
        Dictionary<string, ItemRow> Read(IEnumerable<string> keys) => c.Rows(SqlKey.ReadRows, StoreConnection.Row,
            ("p", p), ("keys", System.Text.Json.JsonSerializer.Serialize(keys))).ToDictionary(r => r.Key);
        var rules = scope.Exclusions.SelectMany(e => PathNames.Ancestors(e.Path).Prepend(e.Path)).Select(PathNames.Key).Distinct().ToArray();
        ItemRow[] watched = rules.Length == 0 ? [] : [.. Read(rules).Values];
        // In Dropbox the new name is due, whatever it held before, as no turn runs between two pages; once settled, its last sync has the number.
        List<string> Elsewhere(ItemRow old, object id, bool folder) => c.Rows(local ? SqlKey.LocalRenameDestination : SqlKey.RemoteRenameDestination,
            r => PathNames.Folder(r.GetString(PathColumn)) + r.GetString(NameColumn), ("p", p), ("id", id), ("folder", folder), ("k", old.Key));
        var arrived = new Lazy<HashSet<object?>?>(() => arriving?.Select(a => a.Id).ToHashSet());
        // A phone gives the number of a deleted item to the next one it makes, so the number is followed with the kind it was read with.
        var followed = new List<(ItemRow Old, object Id, bool Folder, List<string>? Known)>();
        foreach (var old in watched)
        {
            var observed = Id(old);
            var id = observed ?? (local ? (object?)old.Base?.LocalFileId : old.Base?.RemoteId);
            if (id is null or 0L or "" || (observed == null || local && old.Local is { IsFolder: false, Size: < 0 }) && arrived.Value?.Contains(id) == false) continue;
            var folder = observed == null ? old.Base!.IsFolder : local ? old.Local!.IsFolder : old.Remote!.IsFolder;
            // An edit at a known name must not undo a tick. An unread item can still be there while the feed lists its new name.
            var missing = local ? old.Local == null : old.Remote == null;
            followed.Add((old, id, folder, observed == null && (arriving == null || missing) ? Elsewhere(old, id, folder) : null));
        }
        return () =>
        {
            if (followed.Count == 0) return false;
            var current = Read(followed.Select(f => f.Old.Key));
            var moves = new List<(string From, string To, bool Copy, bool Tree)>(); var there = new List<ItemRow>();
            foreach (var (old, id, folder, known) in followed)
            {
                var now = current.GetValueOrDefault(old.Key);
                // An item stored unread before and after this write has not gone, whatever other name has its number.
                if (local && old.Local is { FileId: 0 } && now?.Local is { FileId: 0 }) continue;
                // The number an unread folder keeps is what was known last: a folder that was read with it elsewhere is where the item went.
                if (now != null && Equals(id, Id(now)) && !(local && now.Local is { IsFolder: true, Size: < 0 } &&
                    Elsewhere(old, id, folder).Any(d => c.Find(p, PathNames.Key(d))?.Local is { Size: >= 0 })))
                {
                    there.Add(old);
                    continue;
                }
                var destinations = Elsewhere(old, id, folder);
                // A rule root renamed on one side while the other side still holds the old path keeps its rule there too.
                // Only a renamed file with a folder on the other side is another item: the folder's choices stay with the folder.
                var other = local ? (object?)now?.Remote : now?.Local;
                var otherFolder = local ? now?.Remote?.IsFolder : now?.Local?.IsFolder;
                var copy = other != null && (scope.IsRuleRoot(old.Key) || !folder && otherFolder == true);
                if (destinations.Count == 1 && known?.Any(path => PathNames.Key(path) == PathNames.Key(destinations[0])) != true)
                {
                    // A save can rename the file to a backup. Keep its name without following a moved parent as well.
                    if (!folder && (local ? now?.Local?.IsFolder : now?.Remote?.IsFolder) == false) moves.Add((old.Path, old.Path, true, false));
                    moves.Add((old.Path, destinations[0], copy, folder));
                }
            }
            if (moves.Count == 0) return false;
            // What this write names in its place, or a scan finds there, did not go with a folder above it. A row can also stand for what is no
            // longer there: Dropbox names another folder at a name without its old content, below an unread folder nothing is known, and a scan does
            // not enter what is left out.
            var named = arriving?.Select(a => PathNames.Key(a.Path)).ToHashSet();
            bool Unread(string key) => current.GetValueOrDefault(key) is { } above && (local ? above.Local?.Size : above.Remote?.Size) < 0;
            moves.AddRange(there.Where(old => named?.Contains(old.Key) ?? !scope.HidesKey(side, old.Key) && !PathNames.Ancestors(old.Key).Any(Unread)).Select(old => (old.Path, old.Path, false, true)));
            // What the other side still has at a left-out name stays left out there when a folder above it moves here. If that folder is moved there as a
            // whole, the record of that move takes the rule along.
            moves.AddRange(watched.Where(old => scope.IsRuleRoot(old.Key) && (local ? old.Remote : (object?)old.Local) != null).Select(old => (old.Path, old.Path, true, true)));
            // Together: one item can take the name another one left in the same write.
            if (!PairStore.MoveExclusions(c, p, moves)) return false;
            // The old names of left-out items that the other side does not have there any more, also when a folder above them was renamed.
            // Below such a name stands what was known when it was left out: on this side it went along, and the other has nothing there. So what is
            // found there from now on is new. A rule kept at an empty name must not follow its old number on the next scan.
            var stayed = new PrefixSet();
            foreach (var key in moves.Where(m => !m.Copy && m.From == m.To).Select(m => PathNames.Key(m.From)))
                if (scope.HidesKey(Side.Remote, key)) stayed.Add(key);
            var after = Scope(c, p);
            bool Kept(string key) => stayed.Covers(key) && after.CoversKey(Side.Remote, key);
            // A kept name hides its children from ordinary observations, not from clearing the tree that went with the move.
            c.Connection.CreateFunction<long, string, bool, bool>("observed", (which, path, folder) =>
            {
                var key = PathNames.Key(path);
                return after.CoversKey(Side.Remote, key) ? !Kept(key) :
                    !after.Hides(which == (int)Side.Local ? path : null, which == (int)Side.Remote ? path : null, folder);
            }, isDeterministic: true);
            var freed = watched.Select(old => old.Key).Where(key => scope.IsRuleRoot(key) && !after.CoversKey(Side.Remote, key));
            using var cmd = c.Cmd(local ? SqlKey.ObserveLocal : SqlKey.ObserveRemote);
            foreach (var key in freed)
            {
                var root = c.Find(p, key);
                MarkAbsent(c, p, key, Side.Local);
                MarkAbsent(c, p, key, Side.Remote);
                BaseStore.ClearBase(c, p, key, all: true, kept: Kept);
                if (root != null && (local ? root.LocalName : root.RemoteName) is { } name)
                    Apply(c, cmd, p, after, PathNames.Folder(root.Path) + name, local ? root.Local : null, local ? null : root.Remote, side, false);
            }
            return true;
        };
    }

    public Task<(string Entry, string Path)?> RecoveryAsync(string id, string hash, string after, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            using var cmd = Lookup.Cmd(SqlKey.FindRecovery, ("id", id), ("hash", hash), ("after", after));
            using var row = cmd.ExecuteReader();
            return Task.FromResult<(string, string)?>(row.Read() ? ((string)row["entry"], (string)row["relative_path"]) : null);
        }
    }

    public Task ForgetLocalCursorAsync(string pairId, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.ForgetLocalCursor, ("p", pairId)), ct);
    public Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            var pin = Lookup.Scalar(SqlKey.PinnedAncestor, ("p", pairId), ("ancestors", System.Text.Json.JsonSerializer.Serialize(PathNames.Ancestors(key))),
                ("pushed", (int)LocalFacts.Unpinned), ("pins", (int)(LocalFacts.Unpinned | LocalFacts.Pinned)));
            return Task.FromResult(pin is long value ? (bool?)(value != 0) : null);
        }
    }

    public IAsyncEnumerable<ItemRow> OnlineOnlyListAsync(string pairId, CancellationToken ct, string after = "") =>
        db.Stream(SqlKey.OnlineOnlyList, StoreConnection.Row, [("p", pairId),("after",after)], ct);

    public Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct) => db.Write(c => StoreLocal(c, pairId, seen, cursor, ct), ct);
    public Task<PathScope> ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, PathScope before, CancellationToken ct) => db.Write(c => StoreLocal(c, pairId, seen, cursor, ct), ct);
    public Task<IReadOnlySet<string>> ApplyLocalAsync(string pairId, IReadOnlyList<(ItemRow Read, LocalSeen Seen)> looks, CancellationToken ct) => db.Write<IReadOnlySet<string>>(c =>
    {
        var same = looks.Where(look => c.Find(pairId, look.Read.Key) is { } now && (now.LocalName, now.Local) == (look.Read.LocalName, look.Read.Local)).ToArray();
        var scope = Scope(c, pairId);
        var names = c.Rows(SqlKey.PathsById, r => ((long)r["local_file_id"], (string)r["path"]), ("p", pairId), ("ids", System.Text.Json.JsonSerializer.Serialize(
            same.Where(l => l.Read.Local is { FileId: 0 }).Select(l => l.Seen.Facts?.FileId ?? 0).Where(id => id != 0)))).ToLookup(n => n.Item1, n => PathNames.Key(n.Item2));
        same = [.. same.Where(l => l.Read.Local is not { FileId: 0 } || l.Seen.Facts is not { } now || !names[now.FileId].Any(key =>
            key != l.Read.Key && scope.IsRuleRoot(key) && c.Find(pairId, key)?.Local is { IsFolder: false }))];
        StoreLocal(c, pairId, [.. same.Select(look => look.Seen)], null, ct);
        return same.Select(look => look.Read.Key).ToHashSet();
    }, ct);
    private PathScope StoreLocal(StoreConnection c, string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct)
    {
        var scope = Scope(c, pairId);
        var carry = seen.Count == 0 ? null : ObserveRenames(c, pairId, scope, Side.Local, seen.Select(s => (s.Path, (object?)s.Facts?.FileId)));
        using var cmd = c.Cmd(SqlKey.ObserveLocal);
        foreach (var s in seen)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, cmd, pairId, scope, s.Path, s.Facts, null, Side.Local, false);
        }

        if (carry?.Invoke() == true)
        {
            var before = scope;
            scope = Scope(c, pairId);
            // A name freed by the move needs its unread reason after all.
            foreach (var s in seen.Where(s => s.Facts is { Size: < 0 } && before.IsRuleRoot(PathNames.Key(s.Path))))
                Apply(c, cmd, pairId, scope, s.Path, s.Facts, null, Side.Local, false);
        }
        if (seen.Any(s => s.Facts == null)) RefusedNameGone(c, pairId);
        if (cursor != null) SaveLocalCursor(c, pairId, cursor);
        return scope;
    }
    private static void SaveLocalCursor(StoreConnection c, string p, JournalPosition at) =>
        c.Exec(SqlKey.SaveLocal, ("p", p), ("j", unchecked((long)at.JournalId)), ("u", unchecked((long)at.NextUsn)));
    private static JournalPosition? LocalCursor(StoreConnection c, string p) =>
        c.Rows(SqlKey.CursorLocal, r => new JournalPosition(unchecked((ulong)r.GetInt64(JournalColumn)), unchecked((ulong)r.GetInt64(UsnColumn))), ("p", p)).SingleOrDefault();
    public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => db.Write(c =>
    {
        var pair = PairStore.One(c, pairId);
        var scope = Scope(c, pair);
        using var deletedNames = pair.Rules.FirstSyncs.Count != 0 && seen.Any(s => s.Facts == null) && c.Scalar(SqlKey.DeletedTable) is 1L
            ? c.Cmd(SqlKey.AbsentRemoteNames, ("p", pairId), ("k", null)) : null;
        // What a rule hides says nothing about where a left-out item is.
        var shown = seen.Where(s => !scope.Hides(null, s.Path, s.Facts?.IsFolder)).ToArray();
        var carry = shown.Length == 0 ? null : ObserveRenames(c, pairId, scope, Side.Remote, shown.Select(s => (s.Path, (object?)s.Facts?.Id)));
        using var cmd = c.Cmd(SqlKey.ObserveRemote);
        foreach (var s in shown)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, cmd, pairId, scope, s.Path, null, s.Facts, Side.Remote, false, deletedNames: deletedNames);
        }

        if (carry?.Invoke() == true)
        {
            var after = Scope(c, pairId);
            // What this page names below the old name of a left-out item is not left out any more, so it is stored after all, in the page's order.
            foreach (var s in seen.Where(s => scope.CoversKey(Side.Remote, PathNames.Key(s.Path))))
                Apply(c, cmd, pairId, after, s.Path, null, s.Facts, Side.Remote, false);
        }
        if (seen.Any(s => s.Facts == null)) RefusedNameGone(c, pairId);
        return cursor == null ? 0 : c.Exec(SqlKey.SaveRemote, ("p", pairId), ("v", cursor));
    }, ct);

    // An item whose new name in Dropbox this device refused waits for that name alone, and a deleted folder above it waits for the item. Once
    // Dropbox no longer has the item there, both are due.
    private static void RefusedNameGone(StoreConnection c, string p) => c.Exec(SqlKey.RefusedNameGone, ("p", p), ("reason", nameof(TextKey.FailNameForbidden)));

    public async IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        Scope(c, pairId);
        using var cmd = c.Cmd(SqlKey.Dirty, ("p", pairId));
        using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) yield return new(rows.GetString(0), rows.GetInt64(1), rows.GetBoolean(2));
    }
    /// <inheritdoc/>
    public Task<IReadOnlyList<ItemRow>> RemoteRowsAsync(string pairId, string[] ids, string[] keys, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ItemRow>>(Lookup.Rows(SqlKey.RemoteRows, StoreConnection.Row, ("p", pairId),
                ("ids", System.Text.Json.JsonSerializer.Serialize(ids)), ("keys", System.Text.Json.JsonSerializer.Serialize(keys))));
        }
    }

    public Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Lookup.Rows(SqlKey.PathsById, r => ((long)r["local_file_id"], (string)r["path"]), ("p", pairId), ("ids", System.Text.Json.JsonSerializer.Serialize(fileIds))).ToLookup(r => r.Item1, r => r.Item2));
        }
    }

    public Task<IReadOnlyList<string>> UnreadFoldersAsync(string pairId, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<string>>(Lookup.Rows(SqlKey.UnreadFolders, r => r.GetString(PathColumn), ("p", pairId)));
        }
    }

    // Closing the last WAL connection creates journal events that wake the volume feed again.
    private StoreConnection Lookup { get { ObjectDisposedException.ThrowIf(disposed, this); return lookup ??= db.Connect(); } }

    public void Dispose()
    {
        lock (lookupLock)
        {
            disposed = true;
            lookup?.Dispose();
            lookup = null;
        }
    }

    public Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult(LocalCursor(c, pairId));
    }

    public Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult(c.Scalar(SqlKey.CursorRemote, ("p", pairId)) as string);
    }

    public IAsyncEnumerable<ItemRow> RemovalTargetsAsync(string pairId, string key, CancellationToken ct) => db.Stream(SqlKey.RemovalTargets, StoreConnection.Row, [("p", pairId), ("k", key)], ct);
    public IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct, string after = "") => db.Stream(SqlKey.Subtree, StoreConnection.Row, [("p", pairId), ("k", key),("after",after)], ct);
    public Task<long?> NextDueAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        Scope(c, pairId);
        return Task.FromResult(DueBatch.NextDue(c, pairId, long.MinValue).DueMs);
    }

    public Task<IReadOnlySet<string>> MovedOutAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        Scope(c, pairId);
        return Task.FromResult<IReadOnlySet<string>>(c.Rows(SqlKey.MovedOut, r => r.GetString(PathColumn), ("p", pairId), ("keys", System.Text.Json.JsonSerializer.Serialize(keys))).ToHashSet());
    }

    public Task<IReadOnlyDictionary<string, long>> MovedInDropboxAsync(string pairId, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        Scope(c, pairId);
        return Task.FromResult<IReadOnlyDictionary<string, long>>(c.Rows(SqlKey.MovedInDropbox, r => ((string)r["key"], (long)r["next_try"]), ("p", pairId), ("k", key), ("reason", nameof(TextKey.FailNameForbidden))).ToDictionary());
    }

    public Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            var c = Lookup;
            using var tx = c.Connection.BeginTransaction(deferred: true);
            c.Transaction = tx;
            try { return Task.FromResult(c.Scalar(SqlKey.DeletedTable)is 1L && c.Scalar(SqlKey.HasName, ("p", pairId), ("k", key))is 1L); }
            finally { c.Transaction = null; }
        }
    }
}
