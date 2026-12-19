using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record DueBatch(IReadOnlyList<ItemRow> Rows, IReadOnlyList<MoveMatch> Moves, PairDef Pair, PathScope Scope)
{
    internal static bool Covered(Db db, PairDef pair, MoveMatch move, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var c = db.Connect();
            ObservedStore.Scope(c, pair);
            return c.Scalar(SqlKey.MoveGap, ("p", pair.Id), ("k", move.From.Key), ("to", move.To.Key)) == null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && (e is Microsoft.Data.Sqlite.SqliteException or InsufficientSpaceException || LocalErrors.IsFileFailure(e))) { return false; } // Unproven coverage leaves ordinary sync in charge.
    }

    internal static (DueBatch Batch, long? NextDueMs) Read(Db db, string pairId, long nowMs, int limit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.Connect();
        using var tx = c.Connection.BeginTransaction(deferred: true);
        c.Transaction = tx;
        var pair = PairStore.One(c, pairId);
        var scope = ObservedStore.Scope(c, pair);
        SetMoveReadiness(c, pair.Id, nowMs, ct, scope);
        var (selected, candidates) = ReadCandidates(c, pair, nowMs, limit);
        var moves = Match(c, pair.Id, candidates, nowMs, ct, scope);
        foreach (var m in moves) selected.TryAdd(m.To.Key, m.To);
        return (new(selected.Values.ToArray(), moves, pair, scope), selected.Count == 0
            ? c.Scalar(SqlKey.NextDue, ("p", pairId), ("after", nowMs)) as long? : null);
    }

    // A failed move records its deadline on the source only. Keep that source as the idle
    // wake-up, but don't let its arrival or either subtree consume a due slot before then.
    // A move refused for its new name holds only the arrival it names, so any other name pairs as a move.
    internal static void SetMoveReadiness(StoreConnection c, string pairId, long nowMs, CancellationToken ct, PathScope scope)
    {
        var waiting = c.Rows(SqlKey.WaitingMoveFolders, r => (Row: StoreConnection.Row(r), Refused: r.GetBoolean(r.GetOrdinal("refused"))),
            ("p", pairId), ("now", nowMs), ("never", long.MaxValue), ("refused", nameof(TextKey.FailNameForbidden)));
        var refused = waiting.Where(w => w.Refused).Select(w => w.Row.Key).ToHashSet();
        var roots = new HashSet<string>();
        var arrivals = new HashSet<string>();
        foreach (var m in Match(c, pairId, waiting.ConvertAll(w => w.Row), long.MaxValue, ct, scope))
        {
            if (refused.Contains(m.From.Key))
            {
                if (m.From.LastError?.Split('\t', 2) is [nameof(TextKey.FailNameForbidden), var named] && PathNames.Key(named) == m.To.Key)
                {
                    roots.Add(m.To.Key);
                    arrivals.Add(m.To.Key);
                }
                continue;
            }
            if (m.MovedOn == Side.Local ? m.To.Local?.IsFolder != true || m.To.Remote != null
                                        : m.To.Remote?.IsFolder != true || m.To.Local != null) continue;
            roots.Add(m.From.Key);
            roots.Add(m.To.Key);
            arrivals.Add(m.To.Key);
        }
        bool Ready(string key) => roots.Count == 0 || !arrivals.Contains(key) && !PathNames.Ancestors(key).Any(roots.Contains);
        c.Connection.CreateFunction<string, bool>("move_ready", Ready, isDeterministic: true);
    }

    private static List<MoveMatch> Match(StoreConnection c, string pairId, List<ItemRow> candidates, long nowMs, CancellationToken ct, PathScope scope)
    {
        var arrivals = new Dictionary<string, ItemRow>();
        void FindArrival(SqlKey query, object id)
        {
            var found = c.Rows(query, StoreConnection.Row, ("p", pairId), ("id", id), ("now", nowMs));
            if (found.Count == 1) arrivals.TryAdd(found[0].Key, found[0]);
        }
        foreach (var row in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Base is not { } saved) arrivals.TryAdd(row.Key, row);
            else
            {
                if (row.Local == null && saved.LocalFileId is long id && id != 0) FindArrival(SqlKey.DueLocalArrival, id);
                if (row.Remote == null && saved.RemoteId is { Length: > 0 } remoteId) FindArrival(SqlKey.DueRemoteArrival, remoteId);
            }
        }

        var moves = new List<MoveMatch>();
        foreach (var arrival in arrivals.Values)
        {
            ct.ThrowIfCancellationRequested();
            void Add(Side side, object id)
            {
                var sources = c.Rows(side == Side.Local ? SqlKey.MoveLocal : SqlKey.MoveRemote, StoreConnection.Row, ("p", pairId), ("id", id));
                // Rows in a pending range are decided by that range, never moved there or from there.
                if (sources.Count != 1 || scope.Range(sources[0].Key) != null || scope.Range(arrival.Key) != null) return;
                moves.Add(new(sources[0], arrival, side));
            }
            if (arrival.Local is { FileId: not 0 } l) Add(Side.Local, l.FileId);
            if (arrival.Remote is { Id.Length: > 0 } r) Add(Side.Remote, r.Id);
        }

        return moves;
    }

    private static (Dictionary<string, ItemRow> Selected, List<ItemRow> Candidates) ReadCandidates(StoreConnection c, PairDef pair, long nowMs, int limit)
    {
        var rows = c.Rows(SqlKey.Due, StoreConnection.Row, ("p", pair.Id), ("now", nowMs), ("limit", limit));
        var selected = rows.ToDictionary(row => row.Key);
        // Match the seed paths and their enclosing folders in the same snapshot. PlanMoves lets
        // an outer folder move carry its subtree, regardless of which endpoint became due first.
        var ancestors = rows.SelectMany(r => PathNames.Ancestors(r.Key)).Distinct().Where(k => !selected.ContainsKey(k)).ToArray();
        var candidates = new List<ItemRow>(rows);
        if (ancestors.Length != 0)
            candidates.AddRange(c.Rows(SqlKey.DueMoveFolders, StoreConnection.Row, ("p", pair.Id), ("now", nowMs),
                ("ancestors", System.Text.Json.JsonSerializer.Serialize(ancestors))));
        return (selected, candidates);
    }
}
