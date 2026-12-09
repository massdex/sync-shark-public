using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames=SyncShark.Core.Contracts.PathNames;
using OptionKeys=SyncShark.Cli.Shared.OptionKeys;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private SyncChoices restartChoices=new();
    public SyncChoices EditorChoices=>restartChoices;
    // A saved pair's newly chosen account and Dropbox folder; Save moves the pair to them. A new pair holds them itself.
    private PairDef? moving;
    private PairDef? Editing => moving ?? Selected?.Definition;
    // The Dropbox folder is chosen through the account, not listed through a saved pair.
    private bool Choosing(PairDef pair) => PairDraft.IsUnsaved(pair) || moving!=null;
    /// <summary>The account can change until the pair has ever completed its first sync, and not while a saved pair has other unsaved edits.</summary>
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
        Define(PairDraft.WithAccount(d,value));
    } }
    // Accepts a pair's roots, kept or started afresh; with <paramref name="to"/>, a saved pair also moves to the account and Dropbox folder chosen in the editor.
    // A fresh first sync of the open pair uses the editor's choices, which only an accepted request uses up.
    private async Task<bool> AcceptRoots(PairInfo p,string choice,PairDef? to=null) {
        var d=to ?? p.Definition;
        if(to!=null && PairDraft.MissingFolder(to,DesktopText.Get("PairThisComputer")) is {} missing) { Output=missing; return false; }
        var choices=choice==OptionKeys.KeepValue ? null : d.Id==Selected?.Definition.Id ? restartChoices : new SyncChoices();
        if(!Confirm(p with {Definition=d},choice==OptionKeys.KeepValue ? "ConfirmKeepRoots" : "ConfirmResetRoots",choices)) return false;
        var reply=await host.Call(HostMethods.PairAcceptRoots,new AcceptRoots(d.Id,choice,choices?.DiffersValue,choices?.OneSide.Value,to?.ConnectionId,to?.RemoteRoot));
        Output=HostOutcomeText.ForPair(d.Name,reply);
        if(!reply.IsOk()) return false;
        if(ReferenceEquals(choices,restartChoices)) { restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); }
        if(to==null) return true;
        if(HostOutcomeText.Data<PairDef>(reply) is not {} moved || Selected?.Definition.Id!=d.Id) return false;
        moving=null; selected=p with {Definition=moved}; LoadDraft(selected); LoadTrees(selected); NotifySelection(); return true;
    }
    // The ignore rules a Save stores: the list plus the typed rule; null, with the reason shown, when one does not parse.
    private IgnoreRule[]? StagedIgnores() {
        try { return PairDraft.Ignores(Draft,RuleInput); }
        catch(InvalidDataException e) { Output=e.Message; return null; }
    }
    /// <summary>Connects an account and, while the account can change, chooses it.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    private void Define(PairDef pair) {
        var before=Editing!;
        // A saved pair back at its own account and Dropbox folder is not moving.
        if(!PairDraft.IsUnsaved(pair)) moving=PairDraft.Move(selected!.Definition,pair);
        else { selected=selected! with {Definition=pair}; if(SelectedRow is {} row) row.Facts=selected; }
        if(PairDraft.RootsChanged(before,pair)) LoadTrees(selected);
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=SelectedRow?.PendingName ?? d.Name; var choices=restartChoices;
        if(PairDraft.MissingFolder(d,DesktopText.Get("PairThisComputer")) is {} missing) { Output=missing; return false; }
        if(PairDraft.Invalid(d,name,root=>Path.IsPathFullyQualified(root) && Directory.Exists(root),DesktopText.Device) is {} invalid) { Output=invalid; return false; }
        if(StagedIgnores() is not {} rules) return false;
        var message=string.Join(Environment.NewLine,name,d.LocalRoot,d.RemoteRoot,AccountName.Label(Accounts.Names,d.ConnectionId));
        if(!dialogs.Confirm(new(DesktopText.Get("AddPair"),message,DesktopText.Get("CreatePair"),DesktopText.Get("Cancel"),false,Choices:choices))) return false;
        // The staged ignore rules are part of the new pair, so its first run already honours them.
        var request=new AddPair(name,d.LocalRoot,d.RemoteRoot,d.ConnectionId,choices.DiffersValue,choices.OneSide.Value,rules);
        var reply=await host.Call(HostMethods.PairAdd,request);
        Output=HostOutcomeText.ForPair(name,reply);
        if(!reply.IsOk() || HostOutcomeText.Data<PairDef>(reply) is not {} created || selected is not {} open || !PairDraft.IsUnsaved(open.Definition)) return false;
        // The open card becomes the created pair; its staged folders are saved to it next. Its choices were used up by this action.
        selected=host.Pairs.FirstOrDefault(p=>p.Definition.Id==created.Id) ?? open with {Definition=created};
        RuleInput=""; LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); Refresh(); NotifySelection(); return true;
    }
    // One Save: the shared order runs this editor's steps.
    private async Task<bool> SaveDraft() {
        if(Selected is not {} p) return false;
        // A rename already sent for this card (focus loss) is this Save's rename: its reply, even a refusal, is used rather than sending again.
        var sending=SelectedRow?.NameSend;
        return await PairDraft.Save(PairDraft.IsUnsaved(p.Definition),moving!=null,
            async () => { if (!await Create(p)) return false; p=Selected!; return true; },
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
                var reply=await host.Call(HostMethods.For<PairUpdate>(),new PairUpdate(p.Definition.Id,IgnoreRuleDelta:change)); Output=HostOutcomeText.ForPair(p.Definition.Name,reply);
                if (!reply.IsOk() || Selected?.Definition.Id != p.Definition.Id) return false;
                if(change.Added) before.Add(change.Rule); else before.Remove(change.Rule);
                baseline=PairDraft.IgnoreText(before);
            }
            baseline=PairDraft.IgnoreText(rules); if(Draft!=submitted) return false; Draft=baseline; return true;
        } catch(InvalidDataException e) { Output=HostOutcomeText.ForPair(p.Definition.Name,e.Message); return false; }
    }
    internal DropboxFolderBrowser? Browser() {
        if(Editing is not {} pair || pair.ConnectionId.Length==0) return null;
        return new(this,host,Choosing(pair) ? null : pair,pair.ConnectionId);
    }
    internal void ChooseRemote(DropboxFolderBrowser browser,FolderNode node) {
        if(Editing is not {} pair) return;
        if(browser.Pair==null && Choosing(pair) && pair.ConnectionId==browser.AccountId) Define(pair with {RemoteRoot=FolderPicker.ChosenRoot(node.RelativePath)});
        else if(browser.Pair?.Id==pair.Id) ShowRemoteFolder(node);
    }
    internal async Task<FolderChild[]> AccountChildren(string account,string path) {
        var children=new List<FolderChild>();
        var reply=await host.StreamAsync(HostMethods.For<FolderChildren>(),new FolderChildren(null,null,path,true,account),frame=>{
            var rows=frame.Deserialize<FolderChild[]>(ApiWire.Json)??throw new InvalidDataException();
            children.AddRange(FolderPicker.Listable(rows)); return Task.CompletedTask;
        },default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        return children.ToArray();
    }
}
