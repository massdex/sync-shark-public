using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

// One writer owns observed facts and dirty markers in the same SQLite transactions.
internal sealed class ObservedStore(Db db) : IObservedStore, IDisposable
{
    private readonly object lookupLock = new();
    private StoreConnection? lookup;
    private bool disposed;
    private readonly string suffix = SettingsParser.Load().CaseRenameSuffix;
    internal const string InUse = nameof(TextKey.FailLocalInUse), Ambiguous = nameof(TextKey.FailLocalInUseOrAccessDenied);
    internal static PathScope Scope(StoreConnection c, string p) => Scope(c, c.Rows(SqlKey.OnePair, PairStore.Pair, ("p", p)).Single());
    private static PathScope Scope(StoreConnection c, PairDef pair)
    {
        var scope = new PathScope(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType);
        c.Connection.CreateFunction<long, string, bool, bool>("in_scope", (side, path, folder) => !scope.Excludes(side == (int)Side.Local ? path : null, side == (int)Side.Remote ? path : null, folder), isDeterministic: true);
        c.Connection.CreateFunction<string, bool?, bool>("ignored_path", (path, folder) => !scope.CoversKey(Side.Local, PathNames.Key(path)) && scope.Ignores(path, folder), isDeterministic: true);
        return scope;
    }

    private static int MarkAbsent(StoreConnection c, string p, string key, Side side) => key.Length == 0
        ? c.Exec(side == Side.Local ? SqlKey.AbsentLocalPair : SqlKey.AbsentRemotePair, ("p", p))
        : c.Exec(side == Side.Local ? SqlKey.AbsentLocal : SqlKey.AbsentRemote, ("p", p), ("k", key));

    private const string Skipped = nameof(TextKey.FailSkipped), LocalUnread = nameof(TextKey.FailLocalUnreadable), RemoteUnread = nameof(TextKey.FailRemoteUnreadable);
    private int Apply(StoreConnection c, string p, PathScope scope, string path, LocalFacts? l, RemoteFacts? r, Side side, bool stage, bool skipped = false)
    {
        if (path.Length == 0)
            return l != null || r != null || stage ? 0 : MarkAbsent(c, p, path, side);
        var local = side == Side.Local;
        path = local ? PathNames.NormalizeRelative(path) : PathNames.NormalizeInventoryPath(path);
        var leaf = PathNames.Name(path);
        if (StageNames.IsStage(leaf) || scope.Excludes(local ? path : null, local ? null : path, l?.IsFolder ?? r?.IsFolder))
            return 0;
        if (!local && PathNames.CaseHopOf(leaf, suffix)is string original)
        {
            var candidate = path[..(path.Length - leaf.Length)] + original;
            if (r is null && c.Find(p, PathNames.Key(candidate))?.RemoteName == leaf)
                return 0;
            if (r != null && c.Scalar(SqlKey.Hop, ("p", p), ("k", PathNames.Key(candidate)), ("id", r.Id))is string mapped)
                path = mapped;
        }

        var k = PathNames.Key(path);
        if (l is null && r is null)
            return stage ? 0 : MarkAbsent(c, p, k, side);
        if (!stage && l is { IsFolder: true, Size: >= 0 } && c.Find(p, k)?.Local is { } previous && previous.FileId != l.FileId)
            MarkAbsent(c, p, k, side);
        if (!stage && r is { IsFolder: false, Size: >= 0 } && c.Find(p, k)?.Remote?.IsFolder == true)
            MarkAbsent(c, p, k, side);
        using var cmd = c.Cmd(local ? (stage ? SqlKey.StageLocal : SqlKey.ObserveLocal) : (stage ? SqlKey.StageRemote : SqlKey.ObserveRemote), ("p", p), ("k", k), ("path", path), ("use", InUse), ("amb", Ambiguous));
        StoreConnection.Bind(cmd, "unread", skipped ? Skipped : l?.Size == -1 ? LocalUnread : r?.Size == -1 ? RemoteUnread : null);
        BindUnreadKeys(cmd);
        StoreConnection.Facts(cmd, l, r, local ? leaf : null, local ? null : leaf);
        return cmd.ExecuteNonQuery();
    }

    private static void BindUnreadKeys(Microsoft.Data.Sqlite.SqliteCommand cmd)
    {
        StoreConnection.Bind(cmd, "localUnread", LocalUnread);
        StoreConnection.Bind(cmd, "skipped", Skipped);
        StoreConnection.Bind(cmd, "remoteUnread", RemoteUnread);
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
                    r => PathNames.Folder(r.GetString(0)) + r.GetString(1), ("p", p), ("id", id));
                if (destinations.Count == 1) PairStore.MoveExclusions(c, p, old.Path, destinations[0]);
            }
        };
    }

    public Task ForgetLocalCursorAsync(string pairId, CancellationToken ct) => db.Write(c => c.Exec(SqlKey.ForgetLocalCursor, ("p", pairId)), ct);
    public Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        var pin = c.Scalar(SqlKey.PinnedAncestor, ("p", pairId), ("ancestors", System.Text.Json.JsonSerializer.Serialize(PathNames.Ancestors(key))),
            ("pushed", (int)LocalFacts.Unpinned), ("pins", (int)(LocalFacts.Unpinned | LocalFacts.Pinned)));
        return Task.FromResult(pin is long value ? (bool?)(value != 0) : null);
    }

    public Task<(IAsyncEnumerable<ItemRow> Rows, IReadOnlyList<Exclusion> Exclusions)> OnlineOnlyListAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        var pair = c.Rows(SqlKey.OnePair, PairStore.Pair, ("p", pairId)).Single();
        return Task.FromResult((db.Stream(SqlKey.OnlineOnlyList, StoreConnection.Row,
            [("p", pairId), ("fileMask", StoreConnection.OnlineFileMask), ("pushed", (int)LocalFacts.Unpinned)], ct), pair.Rules.Exclusions));
    }

    public Task ApplyLocalAsync(string pairId, IReadOnlyList<LocalSeen> seen, JournalPosition? cursor, CancellationToken ct, IReadOnlyList<(string Key, bool IsFolder)>? skipped = null) => db.Write(c =>
    {
        var scope = Scope(c, pairId);
        var carry = seen.Count == 0 ? null : ObserveRenames(c, pairId, scope, Side.Local, id => seen.Any(s => Equals(s.Facts?.FileId, id)));
        foreach (var s in seen)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, pairId, scope, s.Path, s.Facts, null, Side.Local, false);
        }

        if (skipped != null) foreach (var (path, folder) in skipped)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, pairId, scope, path, LocalFacts.Unread(folder), null, Side.Local, false, skipped: true);
        }
        carry?.Invoke();
        return cursor == null ? 0 : c.Exec(SqlKey.SaveLocal, ("p", pairId), ("j", unchecked((long)cursor.JournalId)), ("u", unchecked((long)cursor.NextUsn)));
    }, ct);
    public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => db.Write(c =>
    {
        var scope = Scope(c, pairId);
        var carry = seen.Count == 0 ? null : ObserveRenames(c, pairId, scope, Side.Remote, id => seen.Any(s => Equals(s.Facts?.Id, id)));
        foreach (var s in seen)
        {
            ct.ThrowIfCancellationRequested();
            Apply(c, pairId, scope, s.Path, null, s.Facts, Side.Remote, false);
        }

        carry?.Invoke();
        return cursor == null ? 0 : c.Exec(SqlKey.SaveRemote, ("p", pairId), ("v", cursor));
    }, ct);
    public Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var c = db.Connect();
        try
        {
            var scope = Scope(c, pairId);
            c.Exec(SqlKey.CreateTemp);
            return Task.FromResult<IRepairSession>(new RepairSession(this, db, c, scope, pairId, firstSync, rangeKey ?? string.Empty));
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    private sealed class RepairSession(ObservedStore store, Db db, StoreConnection c, PathScope scope, string p, bool first, string range) : IRepairSession
    {
        private readonly SemaphoreSlim gate = new(1);
        private async Task Stage(Action action, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var tx = c.Connection.BeginTransaction(deferred: true);
                c.Transaction = tx;
                try
                {
                    action();
                    ct.ThrowIfCancellationRequested();
                    tx.Commit();
                }
                finally
                {
                    c.Transaction = null;
                }
            }
            finally
            {
                gate.Release();
            }
        }

        public Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct) => Stage(() =>
        {
            foreach (var s in batch)
            {
                ct.ThrowIfCancellationRequested();
                store.Apply(c, p, scope, s.Path, s.Facts, null, Side.Local, true);
            }
        }, ct);
        public Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct) => Stage(() =>
        {
            foreach (var s in batch)
            {
                ct.ThrowIfCancellationRequested();
                store.Apply(c, p, scope, s.Path, null, s.Facts, Side.Remote, true);
            }
        }, ct);
        public Task AddUnreadAsync(string key, bool isFolder, bool skipped, CancellationToken ct) => Stage(() => store.Apply(c, p, scope, key, LocalFacts.Unread(isFolder), null, Side.Local, true, skipped), ct);
        public Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct) => Stage(() =>
        {
            if (first)
                foreach (var k in keys)
                    c.Exec(SqlKey.TempName, ("k", k));
        }, ct);
        public async Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var total = 0;
                foreach (var side in new[] { Side.Local, Side.Remote })
                {
                    var local = side == Side.Local;
                    if (!(local ? localComplete : remoteComplete))
                        continue;
                    total += await db.Write<int>(x =>
                    {
                        var carry = store.ObserveRenames(x, p, Scope(x, p), side);
                        using var merge = x.Cmd(local ? SqlKey.MergeLocal : SqlKey.MergeRemote, ("k", range), ("use", InUse), ("amb", Ambiguous));
                        BindUnreadKeys(merge);
                        var n = merge.ExecuteNonQuery();
                        n += x.Exec(local ? SqlKey.MissingLocal : SqlKey.MissingRemote, ("p", p), ("k", range));
                        if (!local && localComplete)
                        {
                            n += x.Exec(SqlKey.ImportedMissing, ("p", p), ("k", range));
                            x.Exec(SqlKey.RetireIgnoredFailures, ("p", p), ("k", range));
                        }
                        if (!local && first)
                            x.Exec(SqlKey.MergeNames, ("p", p));
                        carry();
                        return Task.FromResult(n);
                    }, ct, c).ConfigureAwait(false);
                }

                return total;
            }
            finally
            {
                gate.Release();
            }
        }

        public ValueTask DisposeAsync()
        {
            c.Dispose();
            gate.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    public Task<DueBatch> TakeDueAsync(string pairId, long nowMs, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        var pair = c.Rows(SqlKey.OnePair, PairStore.Pair, ("p", pairId)).Single();
        var scope = Scope(c, pair);
        return Task.FromResult(DueBatch.Read(c, pair, scope, nowMs, limit, ct));
    }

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
            ObjectDisposedException.ThrowIf(disposed, this);
            // Closing the last WAL connection creates journal events that wake the volume feed again.
            lookup ??= db.Connect();
            return Task.FromResult(lookup.Rows(SqlKey.PathsById, r => ((long)r["local_file_id"], (string)r["path"]), ("p", pairId), ("ids", System.Text.Json.JsonSerializer.Serialize(fileIds))).ToLookup(r => r.Item1, r => r.Item2));
        }
    }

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
        return Task.FromResult(c.Rows(SqlKey.CursorLocal, r => new JournalPosition(unchecked((ulong)r.GetInt64(0)), unchecked((ulong)r.GetInt64(1))), ("p", pairId)).SingleOrDefault());
    }

    public Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        return Task.FromResult(c.Scalar(SqlKey.CursorRemote, ("p", pairId)) as string);
    }

    public IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct) => db.Stream(SqlKey.Subtree, StoreConnection.Row, [("p", pairId), ("k", key)], ct);
    public Task<long?> NextDueAsync(string pairId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        Scope(c, pairId);
        return Task.FromResult(c.Scalar(SqlKey.NextDue, ("p", pairId)) as long? );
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
