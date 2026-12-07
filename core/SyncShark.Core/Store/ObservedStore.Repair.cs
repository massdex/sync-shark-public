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
            foreach (var s in batch)
            {
                ct.ThrowIfCancellationRequested();
                store.Apply(c, p, scope, s.Path, s.Facts, null, Side.Local, true, needsMark:s.NeedsMark);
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
                        if (local) StoreConnection.Bind(merge,"complete",remoteComplete);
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
}
