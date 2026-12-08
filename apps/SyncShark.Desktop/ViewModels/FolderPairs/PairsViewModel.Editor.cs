using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames=SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private SyncChoices restartChoices=new();
    public SyncChoices EditorChoices=>restartChoices;
    // The host gives a pair its identity when it creates it.
    private static bool Unsaved(PairDef pair) => pair.Id.Length==0;
    // A saved pair's newly chosen account and Dropbox folder; Save moves the pair to them. A new pair holds them itself.
    private PairDef? moving;
    private PairDef? Editing => moving ?? Selected?.Definition;
    // The Dropbox folder is chosen through the account, not listed through a saved pair.
    private bool Choosing(PairDef pair) => Unsaved(pair) || moving!=null;
    /// <summary>The account can change until the pair has ever completed its first sync, and not while a saved pair has other unsaved edits.</summary>
    public bool AccountEditable => Selected is {} p && (Unsaved(p.Definition) || !p.Definition.Rules.FirstSynced && !Edited);
    /// <summary>False while an account and Dropbox folder change is staged: one Save is either that move or other edits.</summary>
    public bool EditsAllowed => Editable && moving==null;
    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => Accounts.Options.Where(o => Accounts.Names.ContainsKey(o.Key) || o.Key == Selected?.Definition.ConnectionId);
    /// <summary>The account picker's tooltip: what it is, or why it is locked.</summary>
    public string AccountTip => DesktopText.Get(AccountEditable ? "Account" : Selected?.Definition.Rules.FirstSynced==true ? "PairAccountLocked" : "SaveOrDiscardFirst");
    /// <summary>The open pair's account. Choosing another clears the Dropbox folder, to be chosen again in that account; Save applies both.</summary>
    public string? Account { get => Editing?.ConnectionId; set {
        if(!AccountEditable || Editing is not {} d || value==null || value==d.ConnectionId) return;
        Define(d with {ConnectionId=value,RemoteRoot=""});
    } }
    // Moves a saved pair to the account and Dropbox folder chosen in the editor; its first sync starts afresh with the shown choices.
    private async Task<bool> Move(PairInfo p) {
        var d=moving!; var choices=restartChoices;
        if(d.RemoteRoot.Length==0) { Output=DesktopText.Format("PairFolderMissing",DesktopText.Get("Dropbox")); return false; }
        if(!Confirm(p with {Definition=d},"ConfirmResetRoots",choices)) return false;
        var reply=await host.Call("pair.acceptRoots",new AcceptRoots(d.Id,"first-sync",choices.DiffersValue,choices.OneSide.Value,d.ConnectionId,d.RemoteRoot));
        Output=HostOutcomeText.ForPair(d.Name,reply);
        if(!reply.IsOk() || HostOutcomeText.Data<PairDef>(reply) is not {} moved || Selected?.Definition.Id!=d.Id) return false;
        moving=null; selected=p with {Definition=moved}; LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); NotifySelection(); return true;
    }
    // The ignore rules a Save stores: the list plus the typed rule; null, with the reason shown, when one does not parse.
    private IgnoreRule[]? StagedIgnores() {
        try { return IgnoreRule.Normalize(IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(RuleInput)).ToArray()).ToArray(); }
        catch(InvalidDataException e) { Output=e.Message; return null; }
    }
    /// <summary>Connects an account and, while the account can change, chooses it.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    private PairInfo NewPair(PairDef? template) {
        var account=template!=null && Accounts.Names.ContainsKey(template.ConnectionId) ? template.ConnectionId : Accounts.Names.Keys.FirstOrDefault() ?? "";
        // A template's Dropbox folder belongs to its account; under another account it is chosen again.
        return new(new("",template?.Name ?? DesktopText.Get("NewPair"),template?.LocalRoot ?? "",template?.ConnectionId==account ? template.RemoteRoot : "","",account,new([],[]),null,null),false,null,null,null);
    }
    private void Define(PairDef pair) {
        var before=Editing!;
        // A saved pair back at its own account and Dropbox folder is not moving.
        if(!Unsaved(pair)) moving=pair.ConnectionId==selected!.Definition.ConnectionId && pair.RemoteRoot==selected.Definition.RemoteRoot ? null : pair;
        else { selected=selected! with {Definition=pair}; if(SelectedRow is {} row) row.Facts=selected; }
        if(before.LocalRoot!=pair.LocalRoot || before.RemoteRoot!=pair.RemoteRoot || before.ConnectionId!=pair.ConnectionId) LoadTrees(selected);
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountOptions)); OnPropertyChanged(nameof(EditsAllowed));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=NameDraft; var choices=restartChoices;
        if(d.LocalRoot.Length==0 || d.RemoteRoot.Length==0) { Output=DesktopText.Format("PairFolderMissing",DesktopText.Get(d.LocalRoot.Length==0 ? "PairThisComputer" : "Dropbox")); return false; }
        if(string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(d.LocalRoot) || !Directory.Exists(d.LocalRoot) || !d.RemoteRoot.StartsWith('/') || d.ConnectionId.Length==0) { Output=DesktopText.Get("InvalidPairFields"); return false; }
        if(StagedIgnores() is not {} rules) return false;
        var message=string.Join(Environment.NewLine,name,d.LocalRoot,d.RemoteRoot,DesktopText.AccountLabel(Accounts.Names,d.ConnectionId));
        if(!dialogs.Confirm(new(DesktopText.Get("AddPair"),message,DesktopText.Get("CreatePair"),DesktopText.Get("Cancel"),false,Choices:choices))) return false;
        // The staged ignore rules are part of the new pair, so its first run already honours them.
        var request=new AddPair(name,d.LocalRoot,d.RemoteRoot,d.ConnectionId,choices.DiffersValue,choices.OneSide.Value,rules);
        var reply=await host.Call("pair.add",request);
        Output=HostOutcomeText.ForPair(name,reply);
        if(!reply.IsOk() || HostOutcomeText.Data<PairDef>(reply) is not {} created || selected is not {} open || !Unsaved(open.Definition)) return false;
        // The open card becomes the created pair; its staged folders are saved to it next. Its choices were used up by this action.
        selected=host.Pairs.FirstOrDefault(p=>p.Definition.Id==created.Id) ?? open with {Definition=created};
        pendingName=null; RuleInput=""; LoadDraft(selected); LoadTrees(selected); restartChoices=new(); OnPropertyChanged(nameof(EditorChoices)); Refresh(); NotifySelection(); return true;
    }
    internal DropboxFolderBrowser? Browser() {
        if(Editing is not {} pair || pair.ConnectionId.Length==0) return null;
        return new(this,host,Choosing(pair) ? null : pair,pair.ConnectionId);
    }
    internal void ChooseRemote(DropboxFolderBrowser browser,FolderNode node) {
        if(Editing is not {} pair) return;
        if(browser.Pair==null && Choosing(pair) && pair.ConnectionId==browser.AccountId) Define(pair with {RemoteRoot="/"+node.RelativePath});
        else if(browser.Pair?.Id==pair.Id) ShowRemoteFolder(node);
    }
    internal async Task<FolderChild[]> AccountChildren(string account,string path) {
        var children=new List<FolderChild>();
        var reply=await host.StreamAsync(HostMethods.For<FolderChildren>(),new FolderChildren(null,null,path,true,account),frame=>{
            var rows=frame.Deserialize<FolderChild[]>(ApiWire.Json)??throw new InvalidDataException();
            children.AddRange(rows.Where(c=>PathNames.IsSingleSegment(c.Name))); return Task.CompletedTask;
        },default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        return children.ToArray();
    }
}
