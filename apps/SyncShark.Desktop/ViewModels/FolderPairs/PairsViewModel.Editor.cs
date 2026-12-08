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
    /// <summary>The account can change until the host has created the pair.</summary>
    public bool AccountEditable => Selected is {} p && Unsaved(p.Definition);
    /// <summary>The open pair's account; choosing another clears its Dropbox folder.</summary>
    public string? Account { get => Selected?.Definition.ConnectionId; set { if(Selected is {} p && Unsaved(p.Definition) && value!=null && value!=p.Definition.ConnectionId) Define(p.Definition with {ConnectionId=value,RemoteRoot=""}); } }
    /// <summary>Connects an account and, while the account can change, chooses it.</summary>
    public AsyncRelayCommand ConnectAccount {get;}
    private PairInfo NewPair(PairDef? template) {
        var account=template!=null && Accounts.Ids.Contains(template.ConnectionId) ? template.ConnectionId : Accounts.Ids.FirstOrDefault() ?? "";
        return new(new("",template?.Name ?? DesktopText.Get("NewPair"),true,template?.LocalRoot ?? "",template?.RemoteRoot ?? "","",account,new([],[]),null,null),false,null,null,null);
    }
    private void Define(PairDef pair) {
        selected=selected! with {Definition=pair};
        if(SelectedRow is {} row) row.Facts=selected;
        LoadTrees(selected); OnPropertyChanged(nameof(Account));
    }
    private async Task<bool> Create(PairInfo pair) {
        var d=pair.Definition; var name=NameDraft; var choices=restartChoices;
        if(d.LocalRoot.Length==0 || d.RemoteRoot.Length==0) { Output=DesktopText.Format("PairFolderMissing",DesktopText.Get(d.LocalRoot.Length==0 ? "PairThisComputer" : "Dropbox")); return false; }
        if(string.IsNullOrWhiteSpace(name) || !Path.IsPathFullyQualified(d.LocalRoot) || !Directory.Exists(d.LocalRoot) || !d.RemoteRoot.StartsWith('/') || d.ConnectionId.Length==0) { Output=DesktopText.Get("InvalidPairFields"); return false; }
        var message=string.Join(Environment.NewLine,name,d.LocalRoot,d.RemoteRoot,DesktopText.AccountLabel(Accounts.Names,d.ConnectionId),choices.Differs.Text,choices.OneSide.Text);
        if(!dialogs.Confirm(new(DesktopText.Get("AddPair"),message,DesktopText.Get("CreatePair"),DesktopText.Get("Cancel"),false))) return false;
        var request=new AddPair(name,d.LocalRoot,d.RemoteRoot,d.ConnectionId,choices.DiffersValue,choices.OneSide.Value);
        var reply=await host.Call("pair.add",request);
        Output=HostOutcomeText.ForPair(name,reply);
        if(!reply.IsOk() || HostOutcomeText.Data<PairDef>(reply) is not {} created || selected is not {} open || !Unsaved(open.Definition)) return false;
        // The open card becomes the created pair; its staged folders and rules are saved to it next.
        selected=host.Pairs.FirstOrDefault(p=>p.Definition.Id==created.Id) ?? open with {Definition=created};
        pendingName=null; LoadTrees(selected); Refresh(); NotifySelection(); return true;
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
            children.AddRange(rows.Where(c=>c.IsFolder && PathNames.IsSingleSegment(c.Name))); return Task.CompletedTask;
        },default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        return children.ToArray();
    }
}
