using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// Reads notices from the host for every client: one query's rows, or one page of the list over several pairs with its summaries.
/// <c>call</c> is the client's way to send a query. A reply that cannot be read is given back, for the client to word.
/// </summary>
public static class NoticePages
{
    /// <summary>One query's first page, or with <paramref name="whole"/> the rows of every page.</summary>
    public static async Task<(IReadOnlyList<ItemInfo> Rows, string? Next, ApiResult? Failed)> Read(
        Func<ItemList, CancellationToken, Task<ApiResult>> call, ItemList query, bool whole, CancellationToken ct)
    {
        List<ItemInfo>? gathered = null;
        for (;;) {
            var reply = await call(query, ct);
            if (!reply.IsOk() || ApiExchange.Optional<Page<ItemInfo>>(reply) is not {} listed) return ([], null, reply);
            if (!whole || listed.Next == null && gathered == null) return (listed.Items, listed.Next, null);
            (gathered ??= []).AddRange(listed.Items);
            if (listed.Next == null) return (gathered, null, null);
            query = query with { After = listed.Next };
        }
    }

    /// <summary>
    /// One page of <paramref name="query"/> over <paramref name="owners"/> from <paramref name="start"/>. A host cursor belongs to one
    /// pair, so the pair goes with it; the summaries count the whole filter on every page. A pair that cannot be read leaves the other pairs' rows
    /// in place; <c>Failed</c> is the first such reply.
    /// </summary>
    public static async Task<(List<(PairInfo Owner, ItemInfo Item)> Rows, List<(PairInfo Owner, ItemInfo Item)> Reasons, List<(PairInfo Owner, ItemInfo Item)> Parts,
        (string Pair, string? Key)? Next, ApiResult? Failed)> Read(Func<ItemList, CancellationToken, Task<ApiResult>> call, IEnumerable<PairInfo> owners,
        ItemList query, bool hidden, bool characters, (string Pair, string? Key)? start, int pageSize, CancellationToken ct)
    {
        List<(PairInfo, ItemInfo)> rows = [], reasons = [], parts = [];
        (string Pair, string? Key)? next = null;
        ApiResult? failed = null;
        var pending = start?.Pair;
        foreach (var owner in owners) {
            var id = owner.Definition.Id;
            if (pending == id) pending = null;
            var summary = await Read(call, NoticeFilter.Summary(id, hidden, query.Search), true, ct);
            if (summary.Failed != null) { failed ??= summary.Failed; continue; }
            // The host counts the pair's own notice in its reason's summary, as it decides at NoticeLists.Notices; no set action reaches it.
            var own = hidden || query.Search != null ? null : SavedNotice.Read(owner.Definition.LastError).Reason;
            reasons.AddRange(summary.Rows.SelectMany(row => own != null && row.Code == own ? PairApart(row) : new[] { row }).Select(row => (owner, row)));
            if (characters) {
                var listed = await Read(call, NoticeFilter.CharacterSummary(id, hidden, query.Search), true, ct);
                if (listed.Failed != null) { failed ??= listed.Failed; continue; }
                parts.AddRange(NoticeFilter.WindowsParts(listed.Rows).Select(row => (owner, row)));
            }
            if (next != null || pending != null) continue;
            if (rows.Count >= pageSize) { next = (id, null); continue; }
            var page = await Read(call, query with { Pair = id, After = start?.Pair == id ? start.Value.Key : null }, false, ct);
            if (page.Failed != null) { failed ??= page.Failed; continue; }
            rows.AddRange(page.Rows.Select(row => (owner, row)));
            if (page.Next != null) next = (id, page.Next);
        }
        return (rows, reasons, parts, next, failed);
    }

    // The pair's own notice stands apart without actions, so the set actions leave it out and the totals add it back by reason.
    private static ItemInfo[] PairApart(ItemInfo row) =>
        row.Count > 1 ? [row with { Count = row.Count - 1 }, row with { Count = 1, Actions = null }] : [row with { Actions = null }];
}
