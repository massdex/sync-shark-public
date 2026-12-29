using System.Runtime.CompilerServices;

namespace SyncShark.Core.Store;

/// <summary>Reads and counts the notices of a pair: the stored ones and those that follow from its rules.</summary>
public sealed class NoticeStore(Db db)
{
    /// <summary>One pair's notices in key order, after a key and of one reason or name when asked; none when the pair no longer exists.</summary>
    public async IAsyncEnumerable<Notice> NoticesAsync(string pairId, [EnumeratorCancellation] CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null)
    {
        using var c = db.Connect();
        if (PairStore.Find(c, pairId) is not {} pair) yield break;
        await foreach (var notice in Merged(c, pair, ct, ignored, after, reason, search).ToAsyncEnumerable())
            yield return !ignored && notice is { Error: nameof(TextKey.RecycleUnavailable), Argument: not null, Path: {} path }
                ? notice with { Item = c.Find(pair.Id, PathNames.Key(path)) } : notice;
    }
    /// <summary>The pairs of one account in the order of their IDs, each with the number of its open notices and the first of them in the order of the listing:
    /// all from one commit, and no more than <paramref name="limit"/> notices for the whole account.</summary>
    public IReadOnlyList<(PairDef Pair, long Total, IReadOnlyList<Notice> First)> Report(string account, int limit, CancellationToken ct) => db.Read(c =>
    {
        List<(PairDef, long, IReadOnlyList<Notice>)> report = [];
        foreach (var pair in PairStore.Pairs(c, SqlKey.ListPairs).Where(pair => pair.ConnectionId == account))
        {
            long total = 0;
            List<Notice> first = [];
            foreach (var notice in Merged(c, pair, ct))
            {
                total++;
                if (limit == 0) continue;
                first.Add(notice);
                limit--;
            }
            report.Add((pair, total, first));
        }
        return report;
    }, ct);
    private static IEnumerable<Notice> Merged(StoreConnection c, PairDef pair, CancellationToken ct, bool ignored = false, string? after = null, string? reason = null, string? search = null)
    {
        var find = search == null ? null : PathNames.Key(search);
        var scope = new PathScope(pair);
        // Derived, not stored: a one-side folder whose emptied side holds something, merged in the stored key order for paging.
        var derived = new Queue<Notice>(ignored ? [] : c.Appeared(pair).Where(n => (after == null || StoreConnection.KeyOrder(PathNames.Key(n.Path!), after) > 0)
            && (reason == null || n.Error == reason) && Found(n, find)).OrderBy(n => PathNames.Key(n.Path!), Comparer<string>.Create(StoreConnection.KeyOrder)));
        using var stored = reason == null ? c.Cmd(ignored ? SqlKey.IgnoredNotices : SqlKey.Notices, ("p", pair.Id), ("after", after), ("search", find))
            : c.Cmd(SqlKey.NoticeReasonPage, ("p", pair.Id), ("ignored", ignored), ("reason", reason), ("after", after), ("search", find));
        ct.ThrowIfCancellationRequested();
        using var rows = stored.ExecuteReader();
        for (ct.ThrowIfCancellationRequested(); rows.Read(); ct.ThrowIfCancellationRequested())
        {
            var notice = StoreConnection.ReadNotice(rows);
            if (notice.Path != null && Hiding(scope, notice.Error)?.HidesKey(Side.Local, PathNames.Key(notice.Path)) == true) continue;
            while (notice.Path != null && derived.TryPeek(out var next) && StoreConnection.KeyOrder(PathNames.Key(next.Path!), PathNames.Key(notice.Path)) <= 0) yield return derived.Dequeue();
            yield return notice;
        }
        while (derived.TryDequeue(out var rest)) yield return rest;
    }
    /// <summary>Notices per reason, over the rows that the listing shows for the same search.</summary>
    public async Task<IReadOnlyDictionary<string, long>?> NoticeCountsAsync(string pairId, bool ignored, CancellationToken ct, string? search = null)
    {
        var find = search == null ? null : PathNames.Key(search);
        using var c = db.Connect();
        if (PairStore.Find(c, pairId) is not {} pair) return null;
        var scope = new PathScope(pair);
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await foreach (var (reason, key) in db.Stream(SqlKey.NoticeCounts, r => (r.GetString(0), r.GetString(1)), [("p", pair.Id), ("ignored", ignored), ("search", find)], ct))
            if (Hiding(scope, reason)?.HidesKey(Side.Local, key) != true) counts[reason] = counts.GetValueOrDefault(reason) + 1;
        if (!ignored) foreach (var n in c.Appeared(pair).Where(n => Found(n, find))) counts[n.Error] = counts.GetValueOrDefault(n.Error) + 1;
        return counts;
    }
    private static PathScope? Hiding(PathScope scope, string reason) => reason == nameof(TextKey.MutedItem) ? null : scope; // No rule hides the note of a left-out item: it offers the way back.
    private static bool Found(Notice derived, string? find) => find == null || PathNames.Key(derived.Path!).Contains(find, StringComparison.Ordinal);
}
