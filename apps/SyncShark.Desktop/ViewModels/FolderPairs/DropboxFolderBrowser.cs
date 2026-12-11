using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames=SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Browse folders in one pair. Search uses Dropbox, not the already expanded nodes.</summary>
public sealed class DropboxFolderBrowser(PairsViewModel page,IStructuredHost host,PairDef pair) : ViewModelBase,IDisposable
{
    private CancellationTokenSource? searching;
    private FolderNode[]? matches;
    private string search="";
    /// <summary>Matching folders during a search, otherwise the editor’s root nodes.</summary>
    public FolderNode[] Roots=>matches??page.RemoteTree;
    internal IEnumerable<FolderNode> Matches=>matches??[];
    /// <summary>Display name of the account being browsed.</summary>
    public string Account=>AccountName.Label(page.Accounts.Names,pair.ConnectionId);
    private AsyncRelayCommand? submitSearch,refresh;
    /// <summary>Searches immediately with the text on screen, without waiting for the typing delay.</summary>
    public AsyncRelayCommand SubmitSearch=>submitSearch??=Bind(async value=>{
        SetProperty(ref search,(string)value!,nameof(Search)); await Find();
    },value=>value is string);
    /// <summary>Repeats the search or reloads the selected folder.</summary>
    public AsyncRelayCommand Refresh=>refresh??=Bind(async selected=>{
        if(Search.Trim().Length!=0) await Find();
        else { page.NewListingSnapshot(); await (selected is FolderNode {IsFile:false} folder ? folder : page.RemoteTree[0]).Load.ExecuteAsync(); }
    },_=>true);
    private string childName="";
    private AsyncRelayCommand? create;
    /// <summary>Name entered for a folder under the selected node.</summary>
    public string ChildName { get=>childName; set { if(SetProperty(ref childName,value)) NewFolder.RaiseCanExecuteChanged(); } }
    /// <summary>Creates the named child on Dropbox and reloads its parent.</summary>
    public AsyncRelayCommand NewFolder => create ??= Bind(async selected => {
        var parent=(FolderNode)selected!; ClearError();
        var reply=await host.Call(HostMethods.For<CreateFolder>(),new CreateFolder(pair.ConnectionId,parent.Address,ChildName));
        if(!reply.IsOk()) { ErrorMessage=HostOutcomeText.Display(reply); return; }
        if(page.Browser!=this) return;
        ChildName=""; page.NewListingSnapshot();
        if(parent.Expanded) await parent.Load.ExecuteAsync(); else parent.Expanded=true;
    },selected=>selected is FolderNode { IsFile:false } && childName.Length!=0);
    /// <summary>Whether Dropbox is answering the current search.</summary>
    public bool Loading=>searching!=null;
    /// <summary>Feedback for a completed search with no matches.</summary>
    public string? Empty=>!Loading && !HasError && matches is {Length:0}?DesktopText.Format("FilesNoResults",search):null;
    /// <summary>Searches account folders as the query changes.</summary>
    public string Search {get=>search;set {if(SetProperty(ref search,value)) _=Find();}}
    private async Task Find(){
        Dispose(); ClearError(); var query=Search.Trim(); matches=query.Length==0?null:[];
        using var request=query.Length==0?null:new CancellationTokenSource(); searching=request; Changed();
        if(request==null){page.RemoteTree[0].Expanded=true;return;}
        try {
            var rows=new List<(FolderChild Child,string Path)>(); var result=await host.Stream(FolderPicker.Search(pair.ConnectionId,FolderPicker.Location,query),children=>{
                foreach(var child in children) if(FolderPicker.Found(child,FolderPicker.Location) is {} path) rows.Add((child,path));
            },request.Token);
            if(request.IsCancellationRequested)return;
            matches=FolderPicker.ResultOrder(rows,r=>r.Child.Name,r=>r.Path,ExplorerOrder.Names).Select(r=>new FolderNode(page,pair,SetExclusion.Remote,PathNames.RootedDropboxPath(FolderPicker.Location,r.Path),r.Child.Name,true,r.Child.NotSynced==true,appeared:r.Child.Appeared,explorer:true)).ToArray();
            if(!result.IsOk())ErrorMessage=HostOutcomeText.Display(result);
        }catch(OperationCanceledException) when(request.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!request.IsCancellationRequested)ErrorMessage=ex.Message;}
        finally{if(searching==request){searching=null;Changed();}}
    }
    private void Changed(){OnPropertyChanged(nameof(Roots));OnPropertyChanged(nameof(Loading));OnPropertyChanged(nameof(Empty));}
    /// <inheritdoc/>
    public void Dispose(){searching?.Cancel();searching=null;}
}
