using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed record DueBatch(IReadOnlyList<ItemRow> Rows, IReadOnlyList<MoveMatch> Moves, PairDef Pair, PathScope Scope)
{
    internal static DueBatch Read(StoreConnection c, PairDef pair, PathScope scope, long nowMs, int limit, CancellationToken ct)
    {
        var rows = c.Rows(SqlKey.Due, StoreConnection.Row, ("p", pair.Id), ("now", nowMs), ("limit", limit));
        var moves = new List<MoveMatch>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Base != null)
                continue;
            void Match(Side side, object id)
            {
                var matches = c.Rows(side == Side.Local ? SqlKey.MoveLocal : SqlKey.MoveRemote, StoreConnection.Row, ("p", pair.Id), ("id", id));
                if (matches.Count == 1)
                    moves.Add(new(matches[0], row, side));
            }

            if (row.Local is { FileId: not 0 } l)
                Match(Side.Local, l.FileId);
            if (row.Remote is { Id.Length: > 0 } r)
                Match(Side.Remote, r.Id);
        }

        return new(rows, moves, pair, scope);
    }
}
