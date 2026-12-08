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
    /// <summary>The account can change until the pair has completed its first sync.</summary>
    public bool AccountEditable => Selected is {} p && (Unsaved(p.Definition) || !p.Definition.FirstSyncDone);
    /// <summary>Connected accounts to choose from, plus the open pair's own account so it stays displayed.</summary>
    public IEnumerable<KeyValuePair<string,string>> AccountOptions => Accounts.Options.Where(o => Accounts.Names.ContainsKey(o.Key) || o.Key == Selected?.Definition.ConnectionId);
    /// <summary>The account picker's tooltip: what it is, or why it is locked.</summary>
    public string AccountTip => DesktopText.Get(AccountEditable ? "Account" : "PairAccountLocked");
    /// <summary>The open pair's account. A new pair stages it and clears its Dropbox folder; a saved pair moves to it at once.</summary>
    public string? Account { get => Selected?.Definition.ConnectionId; set {
        if(!AccountEditable || Selected is not {} p || value==null || value==p.Definition.ConnectionId) return;
        if(Unsaved(p.Definition)) Define(p.Definition with {ConnectionId=value,RemoteRoot=""}); else _=MoveAccount(p,value);
    } }
    private async Task MoveAccount(PairInfo p,string account) {
        var reply=await host.Call("pair.update",new PairUpdate(p.Definition.Id,Account:account));
        Output=HostOutcomeText.ForPair(p.Definition.Name,reply);
        if(reply.IsOk() && Selected is {} current && current.Definition.Id==p.Definition.Id && HostOutcomeText.Data<PairDef>(reply) is {} saved) Define(saved);
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountEditable)); OnPropertyChanged(nameof(AccountTip));
    }
    /// <summary>Connects an account and, while the account can change, chooses it.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    private PairInfo NewPair(PairDef? template) {
        var account=template!=null && Accounts.Names.ContainsKey(template.ConnectionId) ? template.ConnectionId : Accounts.Names.Keys.FirstOrDefault() ?? "";
        return new(new("",template?.Name ?? DesktopText.Get("NewPair"),template?.LocalRoot ?? "",template?.RemoteRoot ?? "","",account,new([],[]),null,null),false,null,null,null);
    }
    private void Define(PairDef pair) {
        var before=selected!.Definition; selected=selected with {Definition=pair};
        if(SelectedRow is {} row) row.Facts=selected;
        if(before.LocalRoot!=pair.LocalRoot || before.RemoteRoot!=pair.RemoteRoot || before.ConnectionId!=pair.ConnectionId) LoadTrees(selected);
        OnPropertyChanged(nameof(Account)); OnPropertyChanged(nameof(AccountOptions));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=NameDraft; var choices=restartChoices;
        if(d.LocalRoot.Length==0 || d.RemoteRoot.Length==0) { Output=DesktopText.Format("PairFolderMissing",DesktopText.Get(d.LocalRoot.Length==0 ? "PairThisComputer" : "Dropbox")); return false; }
        if(string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(d.LocalRoot) || !Directory.Exists(d.LocalRoot) || !d.RemoteRoot.StartsWith('/') || d.ConnectionId.Length==0) { Output=DesktopText.Get("InvalidPairFields"); return false; }
        IgnoreRule[] rules;
        try { rules=IgnoreRule.Normalize(IgnoreRule.ParseForEdit(Draft).Concat(IgnoreRule.Parse(RuleInput)).ToArray()).ToArray(); }
        catch(InvalidDataException e) { Output=e.Message; return false; }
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
        if(Selected?.Definition is not {} pair || pair.ConnectionId.Length==0) return null;
        return new(this,host,Unsaved(pair) ? null : pair,pair.ConnectionId);
    }
    internal void ChooseRemote(DropboxFolderBrowser browser,FolderNode node) {
        if(Selected?.Definition is not {} pair) return;
        if(browser.Pair==null && Unsaved(pair) && pair.ConnectionId==browser.AccountId) Define(pair with {RemoteRoot="/"+node.RelativePath});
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
