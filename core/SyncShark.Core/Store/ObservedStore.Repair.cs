using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

internal sealed partial class ObservedStore
{
    public Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        StoreConnection? c = null;
        try
        {
            c = db.Connect();
            return Task.FromResult(OpenRepair(c, pairId, firstSync, rangeKey));
        }
        catch (Exception e)
        {
            c?.Dispose();
            if (SqliteFull.Normalize(e) is { } full) throw full;
            throw;
        }
    }

    internal IRepairSession OpenRepair(StoreConnection c, string pairId, bool firstSync, string? rangeKey)
    {
        var pair = PairStore.One(c, pairId);
        var scope = Scope(c, pair);
        c.Exec(SqlKey.CreateTemp);
        return new RepairSession(this, db, c, scope, pairId, firstSync, rangeKey ?? string.Empty, rangeKey is { Length: > 0 } && pair.Provider == PairDef.GoogleDrive);
    }

    private sealed class RepairSession(ObservedStore store, Db db, StoreConnection c, PathScope scope, string p, bool first, string range, bool drive) : IRepairSession
    {
        PathScope IRepairSession.Scope => scope;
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
            catch (Exception e) when (SqliteFull.Normalize(e) is { } full) { throw full; }
            finally
            {
                gate.Release();
            }
        }

        public Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct) => Stage(() =>
        {
            using var cmd = c.Cmd(SqlKey.StageLocal);
            foreach (var s in batch)
            {
                ct.ThrowIfCancellationRequested();
                store.Apply(c, cmd, p, scope, s.Path, s.Facts, null, Side.Local, true, needsMark:s.NeedsMark);
            }
        }, ct);
        public Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct) => Stage(() =>
        {
            using var cmd = c.Cmd(SqlKey.StageRemote);
            foreach (var s in batch)
            {
                ct.ThrowIfCancellationRequested();
                store.Apply(c, cmd, p, scope, s.Path, null, s.Facts, Side.Remote, true);
            }
        }, ct);
        public Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct) => Stage(() =>
        {
            if (first)
                foreach (var k in keys)
                    c.Exec(SqlKey.TempName, ("k", k));
        }, ct);
        public async Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct, JournalPosition? start = null)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var total = 0;
                Side[] order = [Side.Local, Side.Remote];
                foreach (var sides in order.Where(side => side == Side.Local ? localComplete : remoteComplete).Chunk(range.Length == 0 ? 1 : order.Length))
                    total += await db.Write<int>(x =>
                    {
                        var changed = sides.Sum(side => MergeSide(x, side, localComplete, remoteComplete));
                        if (start != null && sides.Contains(Side.Local) && LocalCursor(x, p) is { } saved && (saved.JournalId != start.JournalId || saved.NextUsn > start.NextUsn))
                            SaveLocalCursor(x, p, start);
                        return Task.FromResult(changed);
                    }, ct, c).ConfigureAwait(false);

                return total;
            }
            finally
            {
                gate.Release();
            }
        }

        // One complete side's merge, missing update and follow-ups, inside the caller's write.
        private int MergeSide(StoreConnection x, Side side, bool localComplete, bool remoteComplete)
        {
            var local = side == Side.Local;
            var before = Scope(x, p);
            var carry = store.ObserveRenames(x, p, before, side);
            // A folder of Google Drive cannot tell where an item is that is held in it, so nothing takes its place there; only the whole listing can tell.
            using var merge = x.Cmd(local ? SqlKey.MergeLocal : SqlKey.MergeRemote, ("k", range), ("use", InUse), ("amb", Ambiguous), ("drive", drive));
            if (local) StoreConnection.Bind(merge,"complete",remoteComplete);
            BindUnreadKeys(merge, side);
            int Merge(string key)
            {
                PairStore.EndIgnore(x, p, key, local, drive: drive);
                merge.Parameters["$k"].Value = key;
                return merge.ExecuteNonQuery();
            }
            var n = Merge(range);
            // Only what the listing looked at can be missing: seen by the rules it was opened with, and by those saved now.
            x.Connection.CreateFunction<long, string, bool, bool>("observed", (_, path, folder) =>
                !scope.Hides(local ? path : null, local ? null : path, folder) && !before.Hides(local ? path : null, local ? null : path, folder), isDeterministic: true);
            var missing = 0;
            using (var gone = x.Cmd(local ? SqlKey.MissingLocal : SqlKey.MissingRemote, ("p", p), ("k", range), ("drive", drive)))
            {
                BindUnreadKeys(gone, side, gone: true);
                missing = gone.ExecuteNonQuery();
                n += missing;
            }
            if (!local && localComplete)
            {
                n += x.Exec(SqlKey.ImportedMissing, ("p", p), ("k", range));
                x.Exec(SqlKey.RetireIgnoredFailures, ("p", p), ("k", range));
            }
            if (!local && first)
                x.Exec(SqlKey.MergeNames, ("p", p), ("k", range));
            if (carry())
            {
                // What has the old name of a left-out item now is not left out any more: it is merged again, with its reason.
                var now = Scope(x, p);
                foreach (var key in before.Exclusions.Select(e => PathNames.Key(e.Path)).Where(k => !now.IsRuleRoot(k)))
                    n += Merge(key);
            }
            if (!local || missing != 0) RefusedNameGone(x, p);
            return n;
        }

        public ValueTask DisposeAsync()
        {
            c.Dispose();
            gate.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
