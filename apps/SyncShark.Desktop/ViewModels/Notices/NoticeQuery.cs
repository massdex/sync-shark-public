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
    /// <summary>Hands every row of every page of <paramref name="query"/> to <paramref name="each"/>, one page at a time; returns why a page read failed, or null.</summary>
    internal static async Task<string?> Walk(IStructuredHost host,ItemList query,Func<ItemInfo,Task> each)
    {
        for (;;) {
            var (rows,next,error) = await Read(host,query,whole:false);
            if (error != null) return error;
            foreach (var item in rows) await each(item);
            if (next == null) return null;
            query = query with { After = next };
        }
    }
}
