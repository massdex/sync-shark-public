using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

/// <summary>Reads notices queries from the host, page by page; a failed read says why.</summary>
internal static class NoticeQuery
{
    internal static string ReadFailure(ApiResult reply) => reply.ShownReason() ?? ClientText.Get(reply.Status switch {
        ApiResult.NotRunning => ClientKey.ConnectionNotRunningTitle, ApiResult.NotTrusted => ClientKey.ConnectionNotTrustedTitle,
        ApiResult.Unsupported => ClientKey.ConnectionIncompatibleTitle, ApiResult.NotReady or ApiResult.Unavailable => ClientKey.ConnectionNoAnswerTitle,
        _ => ClientKey.NoticeUnreadable
    });
    // Host cursors belong to one pair. Carry that pair across pages, but count the whole filter on every page.
    internal static async Task<(List<(PairInfo Owner,ItemInfo Item)> Rows,List<NoticeTarget> Reasons,List<NoticeTarget> Parts,
        (string Pair,string? Key)? Next,string? Error)> Page(IStructuredHost host,IReadOnlyCollection<PairInfo> owners,ItemList query,
        bool hidden,bool characters,(string Pair,string? Key)? start,CancellationToken ct)
    {
        List<NoticeTarget> reasons=[], parts=[];
        List<(PairInfo,ItemInfo)> rows=[];
        (string Pair,string? Key)? next=null;
        var pending=start?.Pair;
        foreach(var owner in owners) {
            var id=owner.Definition.Id;
            NoticeTarget Target(ItemInfo item) => new(id,owner.Definition.Name,item,hidden);
            var summary=await Read(host,NoticeFilter.Summary(id,hidden,query.Search),true,ct);
            if(summary.Error!=null) return (rows,reasons,parts,null,summary.Error);
            reasons.AddRange(summary.Rows.Select(Target));
            if(characters) {
                var partsPage=await Read(host,NoticeFilter.CharacterSummary(id,hidden,query.Search),true,ct);
                if(partsPage.Error!=null) return (rows,reasons,parts,null,partsPage.Error);
                parts.AddRange(NoticeFilter.WindowsParts(partsPage.Rows).Select(Target));
            }
            if(next!=null || pending!=null && pending!=id) continue;
            pending=null;
            if(rows.Count>=Runs.RunsViewModel.DisplayLimit) { next=(id,null); continue; }
            var page=await Read(host,query with { Pair=id, After=start?.Pair==id ? start.Value.Key : null },false,ct);
            if(page.Error!=null) return (rows,reasons,parts,null,page.Error);
            rows.AddRange(page.Rows.Select(item=>(owner,item)));
            if(page.Next!=null) next=(id,page.Next);
        }
        return (rows,reasons,parts,next,null);
    }

    /// <summary>One notices query's first page as decoded, or with <paramref name="whole"/> every page gathered; a failed read says why.</summary>
    internal static async Task<(IReadOnlyList<ItemInfo> Rows,string? Next,string? Error)> Read(IStructuredHost host,ItemList query,bool whole,CancellationToken ct = default)
    {
        List<ItemInfo>? gathered = null;
        for (;;) {
            var reply = await host.Call(HostMethods.For<ItemList>(),query,ct);
            if (!reply.IsOk() || HostOutcomeText.Data<Page<ItemInfo>>(reply) is not {} listed) return ([],null,ReadFailure(reply));
            if (!whole || listed.Next == null && gathered == null) return (listed.Items,listed.Next,null);
            (gathered ??= []).AddRange(listed.Items);
            if (listed.Next == null) return (gathered,null,null);
            query = query with { After = listed.Next };
        }
    }
}
