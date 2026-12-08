using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Previews the exact batch being confirmed. A superseded preview cannot enable Confirm.</summary>
public sealed class FolderSave : ViewModelBase
{
    private readonly IStructuredHost host;
    private readonly string pair;
    private int generation;
    private bool ready;
    public FolderChangeRow[] Rows { get; }
    public bool Ready { get => ready; private set => SetProperty(ref ready,value); }
    public FolderSave(IStructuredHost host,string pair,FolderChangeRow[] rows) {
        this.host=host; this.pair=pair; Rows=rows;
        foreach(var row in rows) { row.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(row.Outcome)) _=Preview(); }; row.Choices.PropertyChanged+=(_,e)=>{ if(e.PropertyName is nameof(SyncChoices.Differs) or nameof(SyncChoices.OneSide)) _=Preview(); }; }
    }
    private SetExclusion Batch(bool preview) => new(pair,Rows.Select(r=>new FolderStateChange(r.Path,r.Outcome.Value,r.ShowChoices?r.Choices.DiffersValue:null,r.ShowChoices?r.Choices.OneSide.Value:null)).ToArray(),preview);
    public async Task Preview() {
        var version=++generation; Ready=false; ClearError();
        try {
            var reply=await host.Call("pair.setExclusion",Batch(true));
            if(version!=generation) return;
            if(!reply.IsOk()) { ErrorMessage=HostOutcomeText.Display(reply); return; }
            var data=HostOutcomeText.Data<FolderStates>(reply)?.Rows;
            if(data==null || data.Count!=Rows.Length) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
            var byPath=data.ToDictionary(r=>r.Path,PathNames.Comparer);
            foreach(var row in Rows) {
                if(!byPath.TryGetValue(row.Path,out var info)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
                row.ApplyPreview(info);
            }
            if(version==generation) Ready=true;
        } catch(Exception e) when(e is not OutOfMemoryException) { if(version==generation) ErrorMessage=e.Message; }
    }
    internal static async Task<ApiResult?> Confirm(IStructuredHost host,IDialogService dialogs,string pair,FolderChangeRow[] rows) {
        var form=new FolderSave(host,pair,rows); await form.Preview();
        if(!form.Ready) return new(ApiResult.Failed,Reason:form.ErrorMessage);
        if(!dialogs.ConfirmFolders(form) || !form.Ready) return null;
        var batch=form.Batch(false);
        var reply=await host.Call("pair.setExclusion",batch);
        return reply.Status is ApiResult.Refused or ApiResult.Failed && batch.Rows.Any(row=>row.State==FolderStateChange.PcOnly)
            ? reply with { Reason=DesktopText.Format("PcOnlySaveFailed",HostOutcomeText.Display(reply)) } : reply;
    }
}
