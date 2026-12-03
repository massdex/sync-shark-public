using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record DueBatch(IReadOnlyList<ItemRow> Rows, IReadOnlyList<MoveMatch> Moves, PairDef Pair, PathScope Scope)
{
    internal static DueBatch Read(StoreConnection c, PairDef pair, PathScope scope, long nowMs, int limit, CancellationToken ct)
    {
        var (selected, candidates) = ReadCandidates(c, pair, nowMs, limit);

        var arrivals = new Dictionary<string, ItemRow>();
        void FindArrival(SqlKey query, object id)
        {
            var found = c.Rows(query, StoreConnection.Row, ("p", pair.Id), ("id", id), ("now", nowMs));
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
            void Match(Side side, object id)
            {
                var sources = c.Rows(side == Side.Local ? SqlKey.MoveLocal : SqlKey.MoveRemote, StoreConnection.Row, ("p", pair.Id), ("id", id));
                if (sources.Count != 1) return;
                selected.TryAdd(arrival.Key, arrival);
                moves.Add(new(sources[0], arrival, side));
            }
            if (arrival.Local is { FileId: not 0 } l) Match(Side.Local, l.FileId);
            if (arrival.Remote is { Id.Length: > 0 } r) Match(Side.Remote, r.Id);
        }

        return new(selected.Values.ToArray(), moves, pair, scope);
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
