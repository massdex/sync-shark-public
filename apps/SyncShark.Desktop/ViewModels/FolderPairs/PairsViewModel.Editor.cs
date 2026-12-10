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
    private PairDef? Editing => moving ?? Selected?.Definition;
    /// <summary>The account can change except while a saved pair has other unsaved edits.</summary>
    public bool AccountEditable => Selected is {} p && PairDraft.AccountEditable(p.Definition,Edited);
    /// <summary>False while an account and Dropbox folder change is staged: one Save is either that move or other edits.</summary>
    public bool EditsAllowed => Editable && moving==null;
    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => PairDraft.AccountOptions(Accounts.Ids,Accounts.Names,Selected?.Definition.ConnectionId);
    /// <summary>The account picker's tooltip: what it is, or why it is locked.</summary>
    public string AccountTip => PairDraft.AccountTip(Selected?.Definition,AccountEditable);
    /// <summary>The open pair's account. Choosing another clears the Dropbox folder, to be chosen again in that account; Save applies both.</summary>
    public string? Account { get => Editing?.ConnectionId; set {
        if(!AccountEditable || Editing is not {} d || value==null || value==d.ConnectionId) return;
        SeedChoices(); Define(PairDraft.WithAccount(d,value));
    } }
    // Accepts a pair's roots, kept or started afresh; with <paramref name="to"/>, a saved pair also moves to the account and Dropbox folder chosen in the editor.
    // A fresh first sync of the open pair uses the editor's choices, which only an accepted request uses up.
    private async Task<bool> AcceptRoots(PairInfo p,string choice,PairDef? to=null) {
        var d=to ?? p.Definition;
        if(to!=null && PairDraft.MissingFolder(to,DesktopText.Get("PairThisComputer")) is {} missing) { ErrorMessage=missing; return false; }
        var choices=choice==OptionKeys.KeepValue ? null : d.Id==Selected?.Definition.Id ? restartChoices : new SyncChoices();
        if(!Confirm(p with {Definition=d},choice==OptionKeys.KeepValue ? "ConfirmKeepRoots" : "ConfirmResetRoots",choices)) return false;
        var request=new AcceptRoots(d.Id,choice,choices?.DiffersValue,choices?.OneSide.Value,to?.ConnectionId,to?.RemoteRoot,to?.LocalRoot,ExpectedRoots:to==null?null:p.Definition.Roots);
        var reply=to==null ? await host.Call(HostMethods.PairAcceptRoots,request) : await SaveScope(d,(rows,preview)=>host.Call(HostMethods.PairAcceptRoots,request with {Rows=rows,Preview=preview}));
        if(reply==null) return false;
        ErrorMessage=HostOutcomeText.Failure(d.Name,reply);
        if(!reply.IsOk()) return false;
        if(ReferenceEquals(choices,restartChoices)) { restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); }
        if(to==null) return true;
        if(HostOutcomeText.Data<PairDef>(reply) is not {} moved || Selected?.Definition.Id!=d.Id) return false;
        moving=null; selected=p with {Definition=moved}; LoadDraft(selected); LoadTrees(selected); NotifySelection(); return true;
    }
    // The ignore rules a Save stores: the list plus the typed rule; null, with the reason shown, when one does not parse.
    private IgnoreRule[]? StagedIgnores() {
        try { return PairDraft.Ignores(Draft,RuleInput); }
        catch(InvalidDataException e) { ErrorMessage=e.Message; return null; }
    }
    /// <summary>Connects an account and, while the account can change, chooses it.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    private void Define(PairDef pair) {
        var before=Editing!;
        // A saved pair back at its own account and Dropbox folder is not moving.
        if(!PairDraft.IsUnsaved(pair)) moving=PairDraft.Move(selected!.Definition,pair);
        else { selected=selected! with {Definition=pair}; if(SelectedRow is {} row) row.Facts=selected; }
        if(before.ConnectionId != pair.ConnectionId) { selection.Replace(SetExclusion.Remote,""); BuildTrees(pair); }
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=SelectedRow?.PendingName ?? d.Name; var choices=restartChoices;
        if(PairDraft.MissingFolder(d,DesktopText.Get("PairThisComputer")) is {} missing) { ErrorMessage=missing; return false; }
        if(PairDraft.Invalid(d,name,root=>Path.IsPathFullyQualified(root) && Directory.Exists(root),DesktopText.Device) is {} invalid) { ErrorMessage=invalid; return false; }
        if(StagedIgnores() is not {} rules) return false;
        var message=string.Join(Environment.NewLine,name,d.LocalRoot,d.RemoteRoot,AccountName.Label(Accounts.Names,d.ConnectionId));
        if(!dialogs.Confirm(new(DesktopText.Get("AddPair"),message,DesktopText.Get("CreatePair"),DesktopText.Get("Cancel"),false,Choices:choices))) return false;
        // The staged ignore rules are part of the new pair, so its first run already honours them.
        var request=new AddPair(name,d.LocalRoot,d.RemoteRoot,d.ConnectionId,choices.DiffersValue,choices.OneSide.Value,rules);
        var reply=await SaveScope(d,(rows,preview)=>host.Call(HostMethods.PairAdd,request with {Rows=rows,Preview=preview}));
        if(reply==null) return false;
        ErrorMessage=HostOutcomeText.Failure(name,reply);
        if(!reply.IsOk() || HostOutcomeText.Data<PairDef>(reply) is not {} created || selected is not {} open || !PairDraft.IsUnsaved(open.Definition)) return false;
        // The open card becomes the created pair; its first launch already has its scope. Its choices were used up by this action.
        selected=host.Pairs.FirstOrDefault(p=>p.Definition.Id==created.Id) ?? open with {Definition=created};
        RuleInput=""; LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); Refresh(); NotifySelection(); return true;
    }
    private async Task<ApiResult?> SaveScope(PairDef d,Func<FolderStateChange[]?,bool,Task<ApiResult>> send) {
        var scope=selection; var projected=await scope.Project(Listing);
        while(Editing?.SameEndpoints(d)==true && ReferenceEquals(selection,scope)) {
            var rows=projected.Select(r=>new FolderChangeRow(r.Path,FolderChangeRow.Synced,FolderChangeRow.State(r.State!))).ToArray();
            var snapshot=listings; FolderStateChange[]? refreshed=null;
            async Task<ApiResult> Submit(SetExclusion batch) {
                if(Editing?.SameEndpoints(d)!=true || !ReferenceEquals(selection,scope)) return new(ApiResult.Stale);
                if(!batch.Preview && snapshot!=listings) {
                    var fresh=await scope.Project(Listing);
                    if(!fresh.ToHashSet().SetEquals(projected)) { refreshed=fresh; return new(ApiResult.Stale); }
                }
                // An empty scope has no exclusions to preview or send on the wire.
                var scopeRows=batch.Rows is [] ? null : batch.Rows.ToArray();
                return await send(scopeRows,batch.Preview);
            }
            var reply=rows.Length==0 ? await Submit(new(d.Id,[])) : await FolderSave.Confirm(host,dialogs,d.Id,rows,submit:Submit,endpoints:string.Join(Environment.NewLine,d.LocalRoot,d.RemoteRoot,ClientText.Get(ClientKey.ScopeNoRemoval)));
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
        if (!(Selected is {} open && PairDraft.IsUnsaved(open.Definition)) && moving==null && !projectUnchanged && !selectionError && !Edited) return true;
        var answer = dialogs.ResolveDraft();
        if (answer == DraftChoice.Save) return await SaveOnce();
        if (answer == DraftChoice.Cancel) return false;
        Discard.Execute(null); return true;
    }
    // Unsaved edits other than an account move: folders, ignore rules, the typed rule and the name.
    private bool Edited => PairDraft.HasEdits(folderDraft.Staged.Count,RuleInput,Draft,baseline,SelectedRow?.PendingName,Selected?.Definition.Name);
    private void EditsChanged() { OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip)); }
    // Every Save entry point shares the one save in flight until the host answers.
    private Task<bool>? saving;
    /// <summary>False while a save is in flight: the editor's inputs are read-only, so no edit made meanwhile is lost.</summary>
    public bool Editable => saving == null;
    private Task<bool> SaveOnce() {
        if (saving != null) return saving;
        var run = Saving(); if (!run.IsCompleted) { saving = run; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); } // a save that finished at once has nothing left to share
        return run;
    }
    private async Task<bool> Saving() { try { return await SaveDraft(); } finally { saving = null; OnPropertyChanged(nameof(Editable)); OnPropertyChanged(nameof(EditsAllowed)); } }
    private void LoadDraft(PairInfo? target) => Draft=baseline=target==null?"":PairDraft.IgnoreText(target.Definition.Rules.Ignores);
    private bool Confirm(PairInfo p,string label,SyncChoices? choices=null)=>dialogs.Confirm(new(DesktopText.Get(label),string.Join(Environment.NewLine,DesktopText.Get(label),p.Definition.Id,p.Definition.Name,p.Definition.LocalRoot,p.Definition.RemoteRoot),DesktopText.Get("ConfirmChange"),DesktopText.Get("Cancel"),true,Choices:choices));
    // One Save: the shared order runs this editor's steps.
    private async Task<bool> SaveDraft() {
        if(selectionError || Selected is not {} p) return false;
        if(projectUnchanged) { await LoadExclusions(); await selection.StageUnchanged(p.Definition,folderDraft,Listing); projectUnchanged=false; NotifyTicks(); }
        // A rename already sent for this card (focus loss) is this Save's rename: its reply, even a refusal, is used rather than sending again.
        var sending=SelectedRow?.NameSend;
        return await PairDraft.Save(PairDraft.IsUnsaved(p.Definition),moving!=null,
            () => Create(p),
            () => AcceptRoots(p,OptionKeys.FirstSyncValue,moving),
            () => SaveFolders(p),
            async () => (sending != null ? await sending : SelectedRow is not {PendingName: not null} row || await RenamePair(row)) && Selected?.Definition.Id == p.Definition.Id,
            async () => { if(!string.IsNullOrWhiteSpace(RuleInput)) { await AddRule.ExecuteAsync(); if(RuleInput.Length!=0) return false; } return true; },
            () => SaveIgnores(p));
    }
    private async Task<bool> SaveIgnores(PairInfo p) {
        if (Draft == baseline) return true;
        var submitted=Draft;
        try { var (rules,before,changes)=PairDraft.IgnoreChanges(baseline,submitted);
            foreach (var change in changes) {
                var reply=await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(p.Definition.Id,IgnoreRuleDelta:change)); ErrorMessage=HostOutcomeText.Failure(p.Definition.Name,reply);
                if (!reply.IsOk() || Selected?.Definition.Id != p.Definition.Id) return false;
                if(change.Added) before.Add(change.Rule); else before.Remove(change.Rule);
                baseline=PairDraft.IgnoreText(before);
            }
            baseline=PairDraft.IgnoreText(rules); if(Draft!=submitted) return false; Draft=baseline; return true;
        } catch(InvalidDataException e) { ErrorMessage=HostOutcomeText.ForPair(p.Definition.Name,e.Message); return false; }
    }
    internal DropboxFolderBrowser? Browser() {
        if(Editing is not {} pair || pair.ConnectionId.Length==0) return null;
        return new(this,host,null,pair.ConnectionId);
    }
    internal void ChooseRemote(DropboxFolderBrowser browser,FolderNode node) {
        if(Editing is not {} pair) return;
        if(pair.ConnectionId==browser.AccountId) PickRoot(SetExclusion.Remote,FolderPicker.ChosenRoot(node.RelativePath));
    }
    internal async Task<IEnumerable<FolderChild>> AccountChildren(string account,string path) {
        var children=new List<FolderChild>();
        var reply=await host.Stream(new FolderChildren(null,null,path,true,account),rows=>children.AddRange(FolderPicker.Listable(rows)),default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        return children;
    }
}
