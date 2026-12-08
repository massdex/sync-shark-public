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
    private readonly IStructuredHost host;
    private readonly string pair;
    private readonly string? notice;
    private Dictionary<string,string> previewed=new(PathNames.Comparer);
    private int generation;
    private bool ready;
    public FolderChangeRow[] Rows { get; }
    public bool Ready { get => ready; private set => SetProperty(ref ready,value); }
    public FolderSave(IStructuredHost host,string pair,FolderChangeRow[] rows,string? notice=null) {
        this.host=host; this.pair=pair; Rows=rows; this.notice=notice;
        foreach(var row in rows) { row.PropertyChanged+=(_,e)=>{ if(e.PropertyName==nameof(row.Outcome)) _=Preview(); }; row.Choices.PropertyChanged+=(_,e)=>{ if(e.PropertyName is nameof(SyncChoices.Differs) or nameof(SyncChoices.OneSide)) _=Preview(); }; }
    }
    private SetExclusion Batch(bool preview) => new(pair,Rows.Select(r=>new FolderStateChange(r.Path,r.Outcome.Value,r.ShowChoices?r.Choices.DiffersValue:null,r.ShowChoices?r.Choices.OneSide.Value:null,
        notice,preview || notice==null ? null : previewed[r.Path])).ToArray(),preview);
    /// <summary>Why the host did not admit a notice row, or null for an outcome it plans.</summary>
    internal static string? Refusal(string outcome) => outcome switch { NoticeActionResult.Changed => DesktopText.Get("NoticeChanged"), NoticeActionResult.OnPc => DesktopText.Get("NoticeOnPc"), _ => null };
    public async Task Preview() {
        var version=++generation; Ready=false; ClearError();
        try {
            var reply=await host.Call("pair.setExclusion",Batch(true));
            if(version!=generation) return;
            if(!reply.IsOk()) { ErrorMessage=HostOutcomeText.Display(reply); return; }
            var data=HostOutcomeText.Data<FolderStates>(reply)?.Rows ?? HostOutcomeText.Data<Page<FolderStateOutcome>>(reply)?.Items;
            if(data==null || data.Count!=Rows.Length) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
            var byPath=data.ToDictionary(r=>r.Path,PathNames.Comparer);
            foreach(var row in Rows) {
                if(!byPath.TryGetValue(row.Path,out var info)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
                if(Refusal(info.Outcome) is {} refused) throw new InvalidDataException(refused);
                row.ApplyPreview(info);
            }
            previewed=data.ToDictionary(r=>r.Path,r=>r.Outcome,PathNames.Comparer);
            if(version==generation) Ready=true;
        } catch(Exception e) when(e is not OutOfMemoryException) { if(version==generation) ErrorMessage=e.Message; }
    }
    internal static async Task<ApiResult?> Confirm(IStructuredHost host,IDialogService dialogs,string pair,FolderChangeRow[] rows,string? notice=null) {
        var form=new FolderSave(host,pair,rows,notice); await form.Preview();
        if(!form.Ready) return new(ApiResult.Failed,Reason:form.ErrorMessage);
        if(!dialogs.ConfirmFolders(form) || !form.Ready) return null;
        var batch=form.Batch(false);
        var reply=await host.Call("pair.setExclusion",batch);
        return reply.Status is ApiResult.Refused or ApiResult.Failed && batch.Rows.Any(row=>row.State==FolderStateChange.PcOnly)
            ? reply with { Reason=DesktopText.Format("PcOnlySaveFailed",HostOutcomeText.Display(reply)) } : reply;
    }
}
