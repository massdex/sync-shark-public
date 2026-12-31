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
    private PairFolders? folders;
    private FolderDraft? ticks;
    private Func<bool>? current;
    private readonly System.ComponentModel.PropertyChangedEventHandler outcomeChanged;
    private bool editable=true;
    /// <summary>The previous preview stays visible but cannot be edited while a choice is being planned.</summary>
    public bool Editable { get => editable; private set => SetProperty(ref editable,value); }
    public FolderChangeRow[] Rows { get; private set; }
    public bool Ready { get => ready; private set => SetProperty(ref ready,value); }
    /// <summary>Prepares the box for these rows; <paramref name="question"/> is what else the same Save asks.</summary>
    public FolderSave(IStructuredHost host,string pair,FolderChangeRow[] rows,string? notice=null,Func<SetExclusion,Task<ApiResult>>? submit=null,ConfirmRequest? question=null) {
        send=submit ?? (batch=>host.Call(HostMethods.PairSetExclusion,batch)); this.question=question; this.pair=pair; Rows=rows; this.notice=notice;
        outcomeChanged=(_,e)=>{ if(e.PropertyName==nameof(FolderChangeRow.Outcome)) _=Preview(); };
        foreach(var row in rows) {
            row.PropertyChanged+=outcomeChanged;
            row.Choices.PropertyChanged+=ChoicesChanged;
        }
    }
    private void ChoicesChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e) { if(e.PropertyName is nameof(SyncChoices.Differs) or nameof(SyncChoices.OneSide)) _=Preview(); }
    private SetExclusion Batch(FolderChangeRow[] rows,bool preview) => FolderChangeBatch.Batch(pair,rows.Select(r=>(r.Path,r.Outcome.Value,r.ShowChoices?r.Choices.DiffersValue:null,r.ShowChoices?r.Choices.OneSide.Value:null)),notice,preview ? null : previewed) with { Siblings=siblings, ExpectedRoots=mapping?.Roots };

    // Rows expands mixed folders in place. Never expand either the editor or the ticks the next choice starts from.
    private async Task<FolderChangeRow[]> Project(FolderDraft candidate) {
        var projected=await candidate.Copy().Rows(mapping!,folders!.Listing);
        var answers=Rows.ToDictionary(row=>row.Path,row=>row.Choices,PathNames.Comparer);
        return projected.Select(row=>new FolderChangeRow(row.Key,FolderChangeRow.State(candidate.CurrentState(row.Key)),
            FolderChangeRow.State(row.Value),answers.GetValueOrDefault(row.Key) ?? new SyncChoices { Rejoin=true, Service=ClientText.Service(mapping!) })).ToArray();
    }
    private void Publish(FolderChangeRow[] rows,FolderDraft? candidate,SetExclusion request,ApiResult reply) {
        var states=ApiExchange.Optional<FolderStates>(reply);
        var data=states?.Rows ?? (folders==null ? ApiExchange.Optional<Page<FolderStateOutcome>>(reply)?.Items : null);
        var matched=rows.Length==0 ? Array.Empty<FolderStateOutcome>() : FolderChangeBatch.Match(data,request.Rows,DesktopText.Device).ToArray();
        var outcomes=FolderChangeBatch.Outcomes(matched);
        foreach(var (row,info) in rows.Zip(matched)) {
            if((candidate ?? ticks) is not {} draft) { row.ApplyPreview(info); continue; }
            var mixed=draft.Tick(row.Path,global::SyncShark.Cli.Shared.OptionKeys.LocalValue,info.Appeared)==null;
            row.ApplyPreview(info,FolderDraft.Choices(info,mapping!,folders!.Listings),mixed);
            row.Choose=state=>{
                if(!Editable || current?.Invoke()==false) return Task.CompletedTask;
                var next=draft.Copy(); next.Choose(row.Path,state.Value,info.Appeared);
                return Preview(next,row);
            };
        }
        siblings=states?.Siblings; previewed=outcomes;
        if(candidate==null) return;
        Detach(); ticks=candidate; Rows=rows;
        foreach(var row in rows) row.Choices.PropertyChanged+=ChoicesChanged;
        OnPropertyChanged(nameof(Rows));
    }
    /// <summary>Checks the first-sync answers, or the initial rows, without saving.</summary>
    public Task Preview() => Preview(null,null);
    private async Task Preview(FolderDraft? candidate,FolderChangeRow? changed) {
        var version=++generation; var restore=changed!=null && Ready;
        Ready=false; Editable=folders==null; ClearError();
        try {
            var rows=candidate==null ? Rows : await Project(candidate);
            if(version!=generation || current?.Invoke()==false) return;
            var request=Batch(rows,true);
            if(candidate!=null) request=request with { Siblings=folders!.Listings.Siblings(mapping!,request.Rows) };
            var reply=rows.Length==0 ? ApiResult.Success : await send(request);
            if(version!=generation || current?.Invoke()==false) return;
            if(!reply.IsOk()) {
                ErrorMessage=HostOutcomeText.Display(reply);
                Ready=restore && reply.Refusal!=TextKey.PairChangedDuringRequest;
                return;
            }
            Publish(rows,candidate,request,reply);
            Ready=true;
        } catch(Exception e) when(e is not OutOfMemoryException) {
            if(version==generation) { ErrorMessage=Report(e); Ready=restore && current?.Invoke()!=false; }
        } finally {
            if(version==generation) { Editable=true; if(HasError) changed?.RestoreSelection(); }
        }
    }
    private void Detach() {
        foreach(var row in Rows) { row.Choose=null; row.PropertyChanged-=outcomeChanged; row.Choices.PropertyChanged-=ChoicesChanged; }
    }
    // The editor keeps the question's choices after the box closes, so the box follows them only while it is open.
    private bool Ask(IDialogService dialogs) {
        if(Choices is {} open) open.PropertyChanged+=ChoicesChanged;
        try { return dialogs.ConfirmFolders(this) && Ready; }
        finally { ++generation; if(Choices is {} closed) closed.PropertyChanged-=ChoicesChanged; }
    }
    internal static async Task<ApiResult?> Confirm(IStructuredHost host,IDialogService dialogs,string pair,FolderChangeRow[] rows,string? notice=null,
        Func<SetExclusion,Task<ApiResult>>? submit=null,ConfirmRequest? question=null,PairDef? mapping=null,PairFolders? folders=null,FolderDraft? draft=null,Func<bool>? current=null) {
        var form=new FolderSave(host,pair,rows,notice,submit,question) { mapping=mapping, folders=folders, current=current };
        try {
            await form.Preview(draft?.Copy(),null);
            if(!form.Ready) return new(ApiResult.Failed,Reason:form.ErrorMessage);
            if(form.Rows.Length==0) return ApiResult.Success;
            while(true) {
                if(!form.Ask(dialogs) || current?.Invoke()==false) return null;
                if(form.Rows.Length==0) return ApiResult.Success;
                var reply=await form.send(form.Batch(form.Rows,false));
                if(submit!=null || current?.Invoke()==false) return reply;
                if(reply.Reason!=ApiResult.Stale && reply.Status!=ApiResult.Stale && !HostOutcomeText.TryAgain(reply,dialogs)) return reply;
                folders?.NewListingSnapshot(); form.siblings=null;
                await form.Preview(form.ticks,null);
                if(!form.Ready) return new(ApiResult.Failed,Reason:form.ErrorMessage);
            }
        } finally { form.Detach(); }
    }
}
