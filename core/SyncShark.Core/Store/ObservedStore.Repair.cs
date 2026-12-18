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
        var scope = Scope(c, pairId);
        c.Exec(SqlKey.CreateTemp);
        return new RepairSession(this, db, c, scope, pairId, firstSync, rangeKey ?? string.Empty);
    }

    private sealed class RepairSession(ObservedStore store, Db db, StoreConnection c, PathScope scope, string p, bool first, string range) : IRepairSession
    {
        public ObservationTrace? Trace { private get; set; }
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
        public Task AddUnreadAsync(string key, bool isFolder, CancellationToken ct) => Stage(() =>
        {
            using var cmd = c.Cmd(SqlKey.StageLocal);
            store.Apply(c, cmd, p, scope, key, LocalFacts.Unread(isFolder), null, Side.Local, true);
        }, ct);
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
                    if (!(side == Side.Local ? localComplete : remoteComplete))
                        continue;
                    total += await MergeTraced(x => MergeSide(x, side, localComplete, remoteComplete), ct).ConfigureAwait(false);
                }

                return total;
            }
            finally
            {
                gate.Release();
            }
        }

        // One complete side's merge, missing update and follow-ups, inside the caller's write.
        private (int Count, List<string>? Missing) MergeSide(StoreConnection x, Side side, bool localComplete, bool remoteComplete)
        {
            var local = side == Side.Local;
            var carry = store.ObserveRenames(x, p, Scope(x, p), side);
            using var merge = x.Cmd(local ? SqlKey.MergeLocal : SqlKey.MergeRemote, ("k", range), ("use", InUse), ("amb", Ambiguous));
            if (local) StoreConnection.Bind(merge,"complete",remoteComplete);
            BindUnreadKeys(merge, side);
            var n = merge.ExecuteNonQuery();
            // Capture only the bounded paths the existing missing update will change, in its transaction.
            var missing = local && Trace is { Enabled: true } trace ? x.Rows(SqlKey.TraceMissingLocal, row => row.GetString(PathColumn), ("p", p), ("k", range), ("limit", trace.SampleLimit)) : null;
            using (var gone = x.Cmd(local ? SqlKey.MissingLocal : SqlKey.MissingRemote, ("p", p), ("k", range)))
            {
                BindUnreadKeys(gone, side);
                n += gone.ExecuteNonQuery();
            }
            if (!local && localComplete)
            {
                n += x.Exec(SqlKey.ImportedMissing, ("p", p), ("k", range));
                x.Exec(SqlKey.RetireIgnoredFailures, ("p", p), ("k", range));
            }
            if (!local && first)
                x.Exec(SqlKey.MergeNames, ("p", p), ("k", range));
            carry();
            return (n, missing);
        }

        private async Task<int> MergeTraced(Func<StoreConnection, (int Count, List<string>? Missing)> work, CancellationToken ct)
        {
            List<string>? missing = null;
            var count = await db.Write<int>(x =>
            {
                var (written, sample) = work(x);
                missing = sample;
                return Task.FromResult(written);
            }, ct, c).ConfigureAwait(false);
            if (missing != null) foreach (var path in missing) Trace!.Line(ObservationTrace.Recorded, path, ObservationTrace.Walk, ObservationTrace.Absent);
            return count;
        }

        public ValueTask DisposeAsync()
        {
            c.Dispose();
            gate.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
