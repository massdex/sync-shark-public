using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Previews the exact batch being confirmed. A superseded preview cannot enable Confirm.
/// With a notice reason, both calls carry it and Confirm carries each row's previewed outcome, so the host acts only while the notice and outcome still hold.</summary>
public sealed class FolderSave : ViewModelBase
{
    private readonly Func<SetExclusion,Task<ApiResult>> send;
    private readonly ConfirmRequest? question;
    /// <summary>The heading: the question this Save asks, or that folders change.</summary>
    public string Title => question?.Title ?? ClientText.Get(ClientKey.ConfirmFolders);
    public string? Endpoints => question?.Message;
    /// <summary>The first-sync choices of a new or moved pair, or null.</summary>
    public SyncChoices? Choices => question?.Choices;
    private readonly string pair;
    private PairDef? mapping;
    private readonly string? notice;
    private IReadOnlyDictionary<string,string> previewed=new Dictionary<string,string>(PathNames.Comparer);
    private IReadOnlyDictionary<string,string[]>? siblings;
    private int generation;
    private bool ready;
    public FolderChangeRow[] Rows { get; }
    public bool Ready { get => ready; private set => SetProperty(ref ready,value); }
    /// <summary>Prepares the box for these rows; <paramref name="question"/> is what else the same Save asks.</summary>
    public FolderSave(IStructuredHost host,string pair,FolderChangeRow[] rows,string? notice=null,Func<SetExclusion,Task<ApiResult>>? submit=null,ConfirmRequest? question=null) {
        send=submit ?? (batch=>host.Call(HostMethods.PairSetExclusion,batch)); this.question=question; this.pair=pair; Rows=rows; this.notice=notice;
        var byPath=rows.ToDictionary(row=>row.Path,PathNames.Comparer);
        foreach(var row in rows) { foreach(var above in PathNames.Ancestors(row.Path)) if(byPath.TryGetValue(above,out var folder)) folder.Fixed=row.Fixed=true; row.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(row.Outcome)) _=Preview(); }; row.Choices.PropertyChanged+=ChoicesChanged; }
    }
    private void ChoicesChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e) { if(e.PropertyName is nameof(SyncChoices.Differs) or nameof(SyncChoices.OneSide)) _=Preview(); }
    private SetExclusion Batch(bool preview) => FolderChangeBatch.Batch(pair,Rows.Select(r=>(r.Path,r.Outcome.Value,r.ShowChoices?r.Choices.DiffersValue:null,r.ShowChoices?r.Choices.OneSide.Value:null)),notice,preview ? null : previewed) with { Siblings=siblings, ExpectedRoots=mapping?.Roots };
    public async Task Preview() {
        var version=++generation; Ready=false; ClearError();
        try {
            var request=Batch(true);
            var reply=await send(request);
            if(version!=generation) return;
            if(!reply.IsOk()) { ErrorMessage=HostOutcomeText.Display(reply); return; }
            var states=ApiExchange.Optional<FolderStates>(reply); siblings=states?.Siblings;
            var data=states?.Rows ?? ApiExchange.Optional<Page<FolderStateOutcome>>(reply)?.Items;
            foreach(var (row,info) in Rows.Zip(FolderChangeBatch.Match(data,request.Rows,DesktopText.Device))) row.ApplyPreview(info);
            previewed=FolderChangeBatch.Outcomes(data!);
            if(version==generation) Ready=true;
        } catch(Exception e) when(e is not OutOfMemoryException) { if(version==generation) ErrorMessage=Report(e); }
    }
    // The editor keeps the question's choices after the box closes, so the box follows them only while it is open.
    private bool Ask(IDialogService dialogs) {
        if(Choices is {} open) open.PropertyChanged+=ChoicesChanged;
        try { return dialogs.ConfirmFolders(this) && Ready; }
        finally { if(Choices is {} closed) closed.PropertyChanged-=ChoicesChanged; }
    }
    internal static async Task<ApiResult?> Confirm(IStructuredHost host,IDialogService dialogs,string pair,FolderChangeRow[] rows,string? notice=null,Func<SetExclusion,Task<ApiResult>>? submit=null,ConfirmRequest? question=null,PairDef? mapping=null,FolderListings? listings=null) {
        var form=new FolderSave(host,pair,rows,notice,submit,question) { mapping=mapping };
        if(mapping!=null) form.siblings=listings?.Siblings(mapping,form.Batch(true).Rows);
        await form.Preview();
        if(!form.Ready) return new(ApiResult.Failed,Reason:form.ErrorMessage);
        while(true) {
            if(!form.Ask(dialogs)) return null;
            var batch=form.Batch(false);
            var reply=await form.send(batch);
            if(submit==null && (HostOutcomeText.TryAgain(reply,dialogs) || reply.Reason==ApiResult.Stale)) { form.siblings=null; await form.Preview(); if(form.Ready) continue; return reply; }
            return reply;
        }
    }
}
