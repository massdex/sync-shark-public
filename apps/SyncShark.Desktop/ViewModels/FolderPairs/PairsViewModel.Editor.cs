using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Services;
using OptionKeys=SyncShark.Cli.Shared.OptionKeys;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private SyncChoices restartChoices=new();
    public SyncChoices EditorChoices=>restartChoices;
    // A saved pair's newly chosen account and Dropbox folder; Save moves the pair to them. A new pair holds them itself.
    private PairDef? moving;
    internal PairDef? Editing => moving ?? Selected?.Definition;
    /// <summary>The account can change except while a saved pair has other unsaved edits.</summary>
    public bool AccountEditable => Selected is {} p && PairDraft.AccountEditable(p.Definition,Edited);
    /// <summary>False while a change of the account or the folders is not finished: one Save is either that change or other edits.</summary>
    public bool EditsAllowed => Editable && moving==null;
    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => PairDraft.AccountOptions(Accounts.Ids,Accounts.Names,Selected?.Definition.ConnectionId);
    /// <summary>The account picker's tooltip: what it is, or why it is locked.</summary>
    public string AccountTip => PairDraft.AccountTip(Selected?.Definition,AccountEditable);
    /// <summary>The open pair's account. Choosing another clears the Dropbox folder, to be chosen again in that account; Save applies both.</summary>
    public string? Account { get => Editing?.ConnectionId; set {
        if(!AccountEditable || Editing is not {} d || value==null || value==d.ConnectionId) return;
        Folders.SeedChoices(); Define(PairDraft.WithAccount(d,value));
    } }
    // Accepts a pair's roots, kept or started afresh; with <paramref name="to"/>, a saved pair also moves to the account and Dropbox folder chosen in the editor.
    // A fresh first sync of the open pair uses the editor's choices, which only an accepted request uses up.
    private async Task<bool> AcceptRoots(PairInfo p,string choice,IStructuredHost bound,PairDef? to=null) {
        var d=to ?? p.Definition;
        if(to!=null && PairDraft.MissingFolder(to,ClientText.Get(ClientKey.PairThisComputer)) is {} missing) { ErrorMessage=missing; return false; }
        var choices=choice==OptionKeys.KeepValue ? null : d.Id==Selected?.Definition.Id ? restartChoices : new SyncChoices();
        // Built for each send: the choices can change while the box is open.
        Task<ApiResult> Send(bool download,FolderStateChange[]? rows=null,bool preview=false) => bound.Call(HostMethods.PairAcceptRoots,
            new AcceptRoots(d.Id,choice,choices?.DiffersValue,choices?.OneSide.Value,to?.ConnectionId,to?.RemoteRoot,to?.LocalRoot,rows,preview,p.Definition.Roots,download));
        var reply=to!=null ? await SaveScope(d,ConfirmRequest.Roots(d,choices),(rows,preview)=>ConfirmRequest.SendOrAskDownload(dialogs.Confirm,download=>Send(download,rows,preview)))
            : await ConfirmRequest.AskRoots(dialogs,bound,d,choices,download=>Send(download));
        if(reply is null or { Status: ApiResult.Cancelled }) return false;
        ErrorMessage=HostOutcomeText.Failure(d.Name,reply);
        if ((to == null || Selected?.Definition.Id == p.Definition.Id && moving == to) && HostOutcomeText.TryAgain(reply, dialogs))
            return await AcceptRoots(p,choice,bound,to);
        if(!reply.IsOk()) return false;
        if(ReferenceEquals(choices,restartChoices)) { restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); }
        if(to==null) return true;
        if(ApiExchange.Optional<PairDef>(reply) is not {} moved || Selected?.Definition.Id!=d.Id) return false;
        moving=null; selected=p with {Definition=moved}; LoadDraft(selected); Folders.LoadTrees(selected.Definition); NotifySelection(); return true;
    }
    // The ignore rules a Save stores: the list plus the typed rule; null, with the reason shown, when one does not parse.
    private IgnoreRule[]? StagedIgnores(string? pairName=null) {
        try { return PairDraft.Ignores(Draft,RuleInput); }
        catch(InvalidDataException e) { ErrorMessage=pairName!=null && string.IsNullOrWhiteSpace(RuleInput) ? HostOutcomeText.ForPair(pairName,e.Message) : e.Message; return null; }
    }
    /// <summary>Connects an account without changing the pair draft.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    internal void Define(PairDef pair) {
        var before=Editing!;
        // A saved pair back at its own account and Dropbox folder is not moving.
        if(!PairDraft.IsUnsaved(pair)) moving=PairDraft.Move(selected!.Definition,pair);
        else { selected=selected! with {Definition=pair}; if(SelectedRow is {} row) row.Facts=selected; }
        if(before.ConnectionId != pair.ConnectionId) { Folders.Selection.Replace(SetExclusion.Remote,""); Folders.BuildTrees(pair); }
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=SelectedRow?.PendingName ?? d.Name; var choices=restartChoices;
        if(PairDraft.MissingFolder(d,ClientText.Get(ClientKey.PairThisComputer)) is {} missing) { ErrorMessage=missing; return false; }
        if(PairDraft.Invalid(d,name,root=>Path.IsPathFullyQualified(root) && Directory.Exists(root),DesktopText.Device) is {} invalid) { ErrorMessage=invalid; return false; }
        var submitted=(Draft,RuleInput);
        if(StagedIgnores() is not {} rules) return false;
        var message=string.Join(Environment.NewLine,name,d.LocalRoot,d.RemoteRoot,AccountName.Label(Accounts.Names,d.ConnectionId));
        // The staged ignore rules are part of the new pair, so its first run already honours them.
        var reply=await SaveScope(d,new(ClientText.Get(ClientKey.AddPair),message,ClientText.Get(ClientKey.CreatePair),ClientText.Get(ClientKey.Cancel),false,Choices:choices),
            (rows,preview)=>ConfirmRequest.SendOrAskDownload(dialogs.Confirm,download=>host.Call(HostMethods.PairAdd,
                new AddPair(name,d.LocalRoot,d.RemoteRoot,d.ConnectionId,choices.DiffersValue,choices.OneSide.Value,rules,rows,preview,download))));
        if(reply is null or { Status: ApiResult.Cancelled }) return false;
        ErrorMessage=HostOutcomeText.Failure(name,reply);
        if (selected?.Definition == d && submitted == (Draft,RuleInput) && HostOutcomeText.TryAgain(reply,dialogs)) return await Create(pair);
        if(!reply.IsOk() || ApiExchange.Optional<PairDef>(reply) is not {} created || selected is not {} open || open.Definition!=d || submitted!=(Draft,RuleInput)) return false;
        // The open card becomes the created pair; its first launch already has its scope. Its choices were used up by this action.
        selected=host.Pairs.FirstOrDefault(p=>p.Definition.Id==created.Id) ?? open with {Definition=created};
        RuleInput=""; LoadDraft(open with {Definition=created}); Folders.LoadTrees(selected.Definition); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); Refresh(); NotifySelection(); return true;
    }
    // Asks once: one box holds the question, its first-sync choices and every folder that will not simply sync. Null when the user cancels.
    private async Task<ApiResult?> SaveScope(PairDef d,ConfirmRequest question,Func<FolderStateChange[]?,bool,Task<ApiResult>> send) {
        var scope=Folders.Selection; var projected=await scope.Project(Folders.Listing);
        while(Editing?.SameEndpoints(d)==true && Folders.CurrentTree(scope)) {
            var rows=projected.Select(r=>new FolderChangeRow(r.Path,FolderChangeRow.Synced,FolderChangeRow.State(r.State!))).ToArray();
            var snapshot=Folders.Listings; FolderStateChange[]? refreshed=null;
            async Task<ApiResult> Submit(SetExclusion batch) {
                if(Editing?.SameEndpoints(d)!=true || !Folders.CurrentTree(scope)) return new(ApiResult.Stale);
                if(!batch.Preview && snapshot!=Folders.Listings) {
                    var fresh=await scope.Project(Folders.Listing);
                    if(!fresh.ToHashSet().SetEquals(projected)) { refreshed=fresh; return new(ApiResult.Stale); }
                }
                // An empty scope has no exclusions to preview or send on the wire.
                var scopeRows=batch.Rows is [] ? null : batch.Rows.ToArray();
                return await send(scopeRows,batch.Preview);
            }
            var reply=rows.Length!=0 ? await FolderSave.Confirm(host,dialogs,d.Id,rows,submit:Submit,question:question)
                : dialogs.Confirm(question) ? await Submit(new(d.Id,[])) : null;
            if(refreshed==null) return reply;
            projected=refreshed;
        }
        return new(ApiResult.Stale);
    }
    /// <summary>Resolves pending ignore edits and reports whether the requested navigation may proceed.</summary>
    public async Task<bool> ResolveDraft()
    {
        if (saving != null) return false; // a save in flight (a create is never resent) keeps the editor open
        // An unsaved pair is itself a pending edit.
        if (!(Selected is {} open && PairDraft.IsUnsaved(open.Definition)) && moving==null && !Folders.ProjectUnchanged && !Folders.SelectionError && !Edited) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveOnce();
        if (answer == DraftChoice.Cancel) return false;
        Discard.Execute(null); return true;
    }
    // Unsaved edits other than an account move: folders, ignore rules, the typed rule and the name.
    internal bool Edited => Edits(folderDraft.Staged.Count);
    internal bool Edits(int ticks) => PairDraft.HasEdits(ticks,RuleInput,Draft,baseline,SelectedRow?.PendingName,Selected?.Definition.Name);
    private void EditsChanged() { OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); OnPropertyChanged(nameof(EditsAllowed)); }
    // Save may wait for an edit, but the edit never reports a successful Save.
    private Task<bool>? saving;
    /// <summary>False while staging ticks or saving: the editor's inputs are read-only, so no edit made meanwhile is lost.</summary>
    public bool Editable => saving == null;
    private Task<bool> SaveOnce(Action? edit=null) {
        if (saving != null) return saving;
        var run = Saving(edit); if (!run.IsCompleted) { saving = run; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); } // a save that finished at once has nothing left to share
        return run;
    }
    private async Task<bool> Saving(Action? edit) {
        try {
            if(Folders.SelectionError || Selected is not {} pair) return false;
            if((edit!=null || moving==null && Folders.ProjectUnchanged) && !await StageTicks(pair.Definition,edit)) return false;
            return edit==null && await SaveDraft(pair);
        }
        // Not every way into Save awaits it, so a failure is shown here and the draft stays open.
        catch(Exception e) when(e is not OutOfMemoryException) { ErrorMessage=Report(e); return false; }
        finally { saving = null; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); }
    }
    private void LoadDraft(PairInfo? target) => Draft=baseline=target==null?"":PairDraft.IgnoreText(target.Definition.Rules.Ignores);
    // One Save: the shared order runs this editor's steps.
    private async Task<bool> SaveDraft(PairInfo p) {
        // A rename already sent for this card (focus loss) is this Save's rename: its reply, even a refusal, is used rather than sending again.
        var sending=SelectedRow?.NameSend;
        return await PairDraft.Save(PairDraft.IsUnsaved(p.Definition),moving!=null,
            () => Create(p),
            () => AcceptRoots(p,OptionKeys.FirstSyncValue,host.BindCommand(),moving),
            () => SaveFolders(p),
            async () => (sending != null ? await sending : SelectedRow is not {PendingName: not null} row || await renames.Commit(row)) && Selected?.Definition.Id == p.Definition.Id,
            () => SaveIgnores(p));
    }
    private async Task<bool> SaveIgnores(PairInfo p) {
        if (Draft == baseline && string.IsNullOrWhiteSpace(RuleInput)) return true;
        var submitted=(Draft,RuleInput,baseline);
        if (StagedIgnores(p.Definition.Name) is not {} rules) return false;
        if (PairDraft.IgnoreEdit(p.Definition.Id,baseline,rules) is {} edit) {
            var reply=await host.Call(HostMethods.For<PairUpdate>(),edit);
            if (Selected?.Definition.Id != p.Definition.Id || submitted!=(Draft,RuleInput,baseline)) return false;
            ErrorMessage=HostOutcomeText.Failure(p.Definition.Name,reply);
            if(HostOutcomeText.TryAgain(reply,dialogs)) return await SaveIgnores(p);
            if (!reply.IsOk() || ApiExchange.Optional<PairDef>(reply) is not {} saved) return false;
            baseline=PairDraft.IgnoreText(saved.Rules.Ignores);
        }
        Draft=baseline; RuleInput=""; return true;
    }
}
