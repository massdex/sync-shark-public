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
        c.Connection.CreateFunction<string, string>("key_ancestors", key => System.Text.Json.JsonSerializer.Serialize(PathNames.Ancestors(key)), isDeterministic: true);
        // Rows owned by a pending range are decided only after that range's scan has completed (its record says Scanned).
        c.Connection.CreateFunction<string, bool>("held", key => scope.Range(key) is { Scanned: false }, isDeterministic: true);
        // A folder move's set-based statements ask the scope which descendants a rule keeps, and compare stored names with the path's leaf.
        c.Connection.CreateFunction<string, bool>("rule_covers", key => scope.CoversKey(Side.Remote, key), isDeterministic: true);
        c.Connection.CreateFunction<string, string>("path_name", PathNames.Name, isDeterministic: true);
        return scope;
    }

    // An absence is the place's next change: it clears that side's unread or skipped mark, as a readable observation does.
    private static int MarkAbsent(StoreConnection c, string p, string key, Side side, Microsoft.Data.Sqlite.SqliteCommand? deletedNames = null)
    {
        // A folder tombstone can be the only evidence for its children. Capture them before clearing their facts.
        if (deletedNames != null)
        {
            deletedNames.Parameters["$k"].Value = key;
            deletedNames.ExecuteNonQuery();
        }
        using var cmd = key.Length == 0 ? c.Cmd(side == Side.Local ? SqlKey.AbsentLocalPair : SqlKey.AbsentRemotePair, ("p", p))
            : c.Cmd(side == Side.Local ? SqlKey.AbsentLocal : SqlKey.AbsentRemote, ("p", p), ("k", key));
        BindUnreadKeys(cmd, side);
        return cmd.ExecuteNonQuery();
    }

    private const string Skipped = nameof(TextKey.FailSkipped), LocalUnread = nameof(TextKey.FailLocalUnreadable), RemoteUnread = nameof(TextKey.FailRemoteUnreadable);
    private int Apply(StoreConnection c, Microsoft.Data.Sqlite.SqliteCommand cmd, string p, PathScope scope, string path, LocalFacts? l, RemoteFacts? r, Side side, bool stage,
        bool needsMark = false, Microsoft.Data.Sqlite.SqliteCommand? deletedNames = null)
    {
        using var reading=PairActivitySlot.Current.Value?.At(side==Side.Local?PairActivityKind.ReadLocal:PairActivityKind.CheckRemote,path);
        if (path.Length == 0)
            return l != null || r != null || stage ? 0 : MarkAbsent(c, p, path, side);
        var local = side == Side.Local;
        path = PathNames.Composed(local ? db.LocalPath(path) : PathNames.NormalizeInventoryPath(path));
        var leaf = PathNames.Name(path);
        if (StageNames.IsStage(leaf) || scope.Hides(local ? path : null, local ? null : path, l?.IsFolder ?? r?.IsFolder))
            return 0;
        if (!local && PathNames.CaseHopOf(leaf, suffix)is string original)
        {
            var candidate = path[..(path.Length - leaf.Length)] + original;
            if (r is null && c.Find(p, PathNames.Key(candidate))?.RemoteName == leaf)
                return 0;
            if (r != null && c.Scalar(SqlKey.Hop, ("p", p), ("k", PathNames.Key(candidate)), ("id", r.Id))is string mapped)
                path = mapped;
        }

        var k = PathNames.Fold(path);
        if (l is null && r is null)
            return stage ? 0 : MarkAbsent(c, p, k, side, deletedNames);
        if (!stage && l is { Size: >= 0 } &&
            (l.IsFolder ? c.Find(p, k)?.Local is { } previous && previous.FileId != l.FileId
                        : c.Find(p, k)?.Local is not { IsFolder: false, Size: >= 0 }))
            MarkAbsent(c, p, k, side);
        if (!stage && l is { Size: < 0 } &&
            PathNames.Ancestors(k).Any(a => c.Find(p, a)?.Local is { IsFolder: false, Size: >= 0 }))
            return 0;
        if (!stage && r is { IsFolder: false, Size: >= 0 } && c.Find(p, k)?.Remote?.IsFolder == true)
            MarkAbsent(c, p, k, side);

        BindObservation(c, cmd, p, k, path, leaf, l, r, side, local, stage, needsMark);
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
        StoreConnection.Bind(cmd, "unread", l?.SkipReason is { } why && why != TextKey.SkipUnreadable
            ? Skipped + "\t" + Text.Get(why, (TextArg.Path, path))
            : l?.Size == -1 ? LocalUnread : r?.Size == -1 ? RemoteUnread : null);
        if (stage && local)
            StoreConnection.Bind(cmd, "mark", needsMark);
        BindUnreadKeys(cmd, side);
        if (l?.SkipReason is not null)
            l = LocalFacts.Unread(l.IsFolder); // An unread object is never a rename identity.
        StoreConnection.Facts(cmd, l, r, local ? leaf : null, local ? null : leaf);
    }

    /// <summary>Binds the unread and skipped marks; the clear marks are the ones a readable observation or an absence on side clears.</summary>
    internal static void BindUnreadKeys(Microsoft.Data.Sqlite.SqliteCommand cmd, Side side)
    {
        StoreConnection.Bind(cmd, "skipped", Skipped);
        StoreConnection.Bind(cmd, "skipDetail", Skipped + "\t*");
        StoreConnection.Bind(cmd, "remoteUnread", RemoteUnread);
        bool local = side == Side.Local; // A skip reason is a PC fact; Dropbox clears only its own unread mark.
        StoreConnection.Bind(cmd, "clearUnread", local ? LocalUnread : RemoteUnread);
        StoreConnection.Bind(cmd, "clearSkipped", local ? Skipped : null);
        StoreConnection.Bind(cmd, "clearSkipDetail", local ? Skipped + "\t*" : null);
    }

    // Only a rule or its ancestors can carry an exclusion. Snapshot their identities before tombstones clear them.
    private Action ObserveRenames(StoreConnection c, string p, PathScope scope, Side side, Func<object, bool>? arrived = null)
    {
        bool local = side == Side.Local;
        object? Id(ItemRow row) => local ? row.Local?.FileId : row.Remote?.Id;
        string? Name(ItemRow row) => local ? row.LocalName : row.RemoteName;
        var watched = scope.Exclusions.SelectMany(e => PathNames.Ancestors(e.Path).Prepend(e.Path))
            .Select(PathNames.Key).Distinct().Select(k => c.Find(p, k)).OfType<ItemRow>().ToArray();
        return () =>
        {
            foreach (var old in watched)
            {
                var id = Id(old) ?? (local ? (object?)old.Base?.LocalFileId : old.Base?.RemoteId);
                if (id is null or 0L or "" || Id(old) == null && arrived != null && !arrived(id)) continue;
                var now = c.Find(p, old.Key);
                if (now != null && Equals(id, Id(now)))
                {
                    var name = Name(now);
                    var previous = Name(old) ?? PathNames.Name(old.Path);
                    if (name != null && PathNames.CaseOnly(previous, name))
                        PairStore.MoveExclusions(c, p, PathNames.Folder(old.Path) + previous, PathNames.Folder(old.Path) + name);
                    continue;
                }
                var destinations = c.Rows(local ? SqlKey.LocalRenameDestination : SqlKey.RemoteRenameDestination,
                    r => PathNames.Folder(r.GetString(PathColumn)) + r.GetString(NameColumn), ("p", p), ("id", id));
                // A rule root renamed on one side while the other side still holds the old path keeps its rule there too.
                var copy = scope.IsRuleRoot(old.Key) && (local ? now?.Remote : (object?)now?.Local) != null;
                if (destinations.Count == 1) PairStore.MoveExclusions(c, p, old.Path, destinations[0], copy);
            }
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

    public Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct) => db.Write(c =>
    {
        var scope = Scope(c, pairId);
        var carry = seen.Count == 0 ? null : ObserveRenames(c, pairId, scope, Side.Local, id => seen.Any(s => Equals(s.Facts?.FileId, id)));
        using var cmd = c.Cmd(SqlKey.ObserveLocal);
        foreach (var s in seen)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, cmd, pairId, scope, s.Path, s.Facts, null, Side.Local, false);
        }

        carry?.Invoke();
        return cursor == null ? 0 : c.Exec(SqlKey.SaveLocal, ("p", pairId), ("j", unchecked((long)cursor.JournalId)), ("u", unchecked((long)cursor.NextUsn)));
    }, ct);
    public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => db.Write(c =>
    {
        var pair = PairStore.One(c, pairId);
        var scope = Scope(c, pair);
        using var deletedNames = pair.Rules.FirstSyncs.Count != 0 && seen.Any(s => s.Facts == null) && c.Scalar(SqlKey.DeletedTable) is 1L
            ? c.Cmd(SqlKey.AbsentRemoteNames, ("p", pairId), ("k", null)) : null;
        var carry = seen.Count == 0 ? null : ObserveRenames(c, pairId, scope, Side.Remote, id => seen.Any(s => Equals(s.Facts?.Id, id)));
        using var cmd = c.Cmd(SqlKey.ObserveRemote);
        foreach (var s in seen)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, cmd, pairId, scope, s.Path, null, s.Facts, Side.Remote, false, deletedNames: deletedNames);
        }

        carry?.Invoke();
        return cursor == null ? 0 : c.Exec(SqlKey.SaveRemote, ("p", pairId), ("v", cursor));
    }, ct);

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
    public Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId, long[] fileIds, CancellationToken ct)
    {
        lock (lookupLock)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Lookup.Rows(SqlKey.PathsById, r => ((long)r["local_file_id"], (string)r["path"]), ("p", pairId), ("ids", System.Text.Json.JsonSerializer.Serialize(fileIds))).ToLookup(r => r.Item1, r => r.Item2));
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
        return Task.FromResult(c.Rows(SqlKey.CursorLocal, r => new JournalPosition(unchecked((ulong)r.GetInt64(JournalColumn)), unchecked((ulong)r.GetInt64(UsnColumn))), ("p", pairId)).SingleOrDefault());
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
        DueBatch.SetMoveReadiness(c, pairId, db.NowMs, ct, Scope(c, pairId));
        return Task.FromResult(c.Scalar(SqlKey.NextDue, ("p", pairId), ("after", long.MinValue)) as long? );
    }

    public Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        return Task.FromResult(c.Scalar(SqlKey.DeletedTable)is 1L && c.Scalar(SqlKey.HasName, ("p", pairId), ("k", key))is 1L);
    }
}
