namespace Massdex.SyncShark.Desktop.ViewModels.Notices;

internal static class NoticePreviewRows
{
    // Rows of the same search stay until their pair's page replaces them, so a refresh never blanks the list and a slow pair holds up no other;
    // a pair no longer admitted (PreviewPairs is empty while the view is hidden or unusable), or another search's rows, leave at once.
    internal static async Task ReadPreview(NoticesViewModel view, IReadOnlyList<PairInfo> owners,long read,CancellationToken ct) {
        view.Reading=true; view.ShowReadError(null);
        Dictionary<string,NoticeRow[]> kept=view.PreviewSearch==view.HostSearch ? view.Roots.GroupBy(r=>r.Target.PairId).ToDictionary(g=>g.Key,g=>g.ToArray()) : new();
        view.PreviewSearch=view.HostSearch;
        var parts=owners.Select(o=>kept.GetValueOrDefault(o.Definition.Id) ?? []).ToArray();
        void Show() => view.ShowPreview([.. parts.SelectMany(p => p)]);
        if(view.Roots.Length!=parts.Sum(p=>p.Length)) Show();
        string? error=null;
        async Task ReadOne(int at) {
            IReadOnlyList<ItemInfo> items=[]; string? failed=null;
            try { var page=await NoticePages.Read(view.ReadList,view.Choices.Filter.Page(owners[at].Definition.Id,false,null,view.HostSearch),false,ct); items=page.Rows; failed=page.Failed is {} reply ? NoticesViewModel.ReadFailure(reply) : null; }
            catch(Exception e) when(!ct.IsCancellationRequested) {view.Report(e); failed=ClientText.Get(ClientKey.NoticeUnreadable);}
            error??=failed;
            if(read!=view.Generation) return;
            // A failed read keeps the pair's shown notices, under the pair's current name, until a complete reply replaces them.
            if(failed!=null) items=[..parts[at].Select(r=>r.Target.Item)];
            var next=items.Select(i=>view.ToRow(owners[at],i,false)).ToArray();
            // An unchanged page keeps the shown rows, so the list is published only when this pair's rows change.
            if(next.Length==parts[at].Length && next.Zip(parts[at]).All(x=>Same(x.First.Target,x.Second.Target))) return;
            parts[at]=next; Show();
        }
        try { await Task.WhenAll(owners.Select((_,at)=>ReadOne(at))); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {return;}
        if(read!=view.Generation) return;
        view.ShowReadError(error); view.Reading=false;
    }
    private static bool Same(NoticeTarget a,NoticeTarget b) => a with { Item=b.Item } == b && a.Item with { Actions=null } == b.Item with { Actions=null } && (a.Item.Actions ?? []).SequenceEqual(b.Item.Actions ?? []);
}
