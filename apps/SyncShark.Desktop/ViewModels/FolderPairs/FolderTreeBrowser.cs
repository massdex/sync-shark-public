using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using System.Text.Json;
using PathNames=SyncShark.Core.Contracts.PathNames;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Browse one side of a pair: listed PC folders or the current Dropbox account.</summary>
public sealed class FolderTreeBrowser(PairsViewModel page,IStructuredHost host,PairDef pair,bool local=false) : ViewModelBase,IDisposable
{
    private CancellationTokenSource? searching;
    private FolderNode[]? matches;
    private string search="",query="";
    /// <summary>Matching folders during a search, otherwise the editor’s root nodes.</summary>
    public FolderNode[] Roots=>matches??(local?page.Folders.LocalTree:page.Folders.RemoteTree);
    internal IEnumerable<FolderNode> Matches=>matches??[];
    /// <summary>Display name of the account being browsed.</summary>
    public string Account=>AccountName.Label(page.Accounts.Names,pair.ConnectionId);
    /// <summary>Dropbox retains its provider refresh action.</summary>
    public bool Remote=>!local;
    /// <summary>Describes the scope of this tree search.</summary>
    public string SearchLabel=>ClientText.Get(local?ClientKey.SearchListedFolders:ClientKey.FilesSearch);
    private AsyncRelayCommand? submitSearch,refresh,clear,create;
    /// <summary>True when the search field is not empty.</summary>
    public bool FilterActive=>Search.Trim().Length!=0;
    /// <summary>Returns the tree to its unfiltered state.</summary>
    public AsyncRelayCommand ClearFilters=>clear??=Command(()=>{ Search=""; });
    /// <summary>Submits the search field on Enter.</summary>
    public AsyncRelayCommand SubmitSearch=>submitSearch??=Restarting(()=>local || !FilterActive ? Task.CompletedTask : Find());
    /// <summary>Repeats a search or reloads the selected Dropbox folder.</summary>
    public AsyncRelayCommand Refresh=>refresh??=Bind(async selected=>{
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.RefreshFolders));
        if(FilterActive) await Find();
        else { page.Folders.NewListingSnapshot(); await (selected is FolderNode {IsFile:false} folder ? folder : page.Folders.RemoteTree[0]).Load.ExecuteAsync(this); }
    },_=>!local);
    /// <summary>Creates a non-replacing child and opens its inline rename editor.</summary>
    public AsyncRelayCommand NewFolder=>create??=Bind(async selected=>{
        var parent=(FolderNode)selected!; var reveal=RevealCreated; RevealCreated=null; ClearError();
        if(!parent.Expanded || parent.HasError) await parent.OpenChildren();
        var made=await NewFolderEdit.Create(local,pair.ConnectionId,parent.Address,parent.Nodes.OfType<FolderNode>().Select(n=>n.Name),
            (key,input,output)=>output==null?host.Call(HostMethods.Named(key),input):host.StreamAsync(HostMethods.Named(key),input,output,CancellationToken.None),HostOutcomeText.Display);
        if((local?page.Folders.PcBrowser:page.Folders.Browser)!=this)return;
        page.Folders.NewListingSnapshot(); await parent.OpenChildren();
        var child=parent.Nodes.OfType<FolderNode>().Single(n=>!n.IsFile && PathNames.Same(n.Name,made.Name));
        editing?.Edit=null; editing=child; reveal?.Invoke(child);
        child.Edit=new(child,async leaf=>{
            await made.Rename(leaf);
            page.Folders.NewListingSnapshot(); await parent.OpenChildren();
        });
    },selected=>selected is FolderNode { IsFile:false,Loading:false });
    internal Action<FolderNode>? RevealCreated {private get;set;}
    internal void ListingChanged()=>create?.RaiseCanExecuteChanged();
    private FolderNode? editing;
    /// <summary>Whether Dropbox is answering the current search.</summary>
    public bool Loading=>searching!=null;
    /// <summary>Feedback for a completed search with no matches.</summary>
    public string? Empty=>!Loading && !HasError && matches is {Length:0}?ClientText.Format(ClientKey.FilesNoResults,query):null;
    /// <summary>The search text. Listed PC folders are filtered as it changes; Dropbox is asked on Enter, and clearing it shows the tree again.</summary>
    public string Search {get=>search;set {if(SetProperty(ref search,value)){OnPropertyChanged(nameof(FilterActive)); if(local || !FilterActive) _=Find();}}}
    private async Task Find(){
        Dispose(); ClearError(); query=Search.Trim(); matches=query.Length==0?null:[];
        if(local) {
            matches=query.Length==0?null:Listed(page.Folders.LocalTree).Where(n=>n.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToArray();
            Changed(); return;
        }
        using var request=query.Length==0?null:new CancellationTokenSource(); searching=request; Changed();
        if(request==null){page.Folders.RemoteTree[0].Expanded=true;return;}
        try {
            var rows=new List<(FolderChild Child,string Path)>(); var result=await host.Stream(FolderPicker.Search(pair.ConnectionId,FolderPicker.Location,query),children=>{
                foreach(var child in children) if(FolderPicker.Found(child,FolderPicker.Location) is {} path) rows.Add((child,path));
            },request.Token);
            if(request.IsCancellationRequested)return;
            matches=FolderPicker.ResultOrder(rows,r=>r.Child.Name,r=>r.Path,ExplorerOrder.Names).Select(r=>new FolderNode(page,pair,SetExclusion.Remote,PathNames.RootedDropboxPath(FolderPicker.Location,r.Path),r.Child.Name,true,appeared:r.Child.Appeared)).ToArray();
            if(!result.IsOk())ErrorMessage=HostOutcomeText.Display(result);
        }catch(OperationCanceledException) when(request.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!request.IsCancellationRequested)ErrorMessage=Report(ex);}
        finally{if(searching==request){searching=null;Changed();}}
    }
    private static IEnumerable<FolderNode> Listed(IEnumerable<FolderNode?> nodes) {
        foreach(var n in nodes) if(n is {IsFile:false}) { yield return n; foreach(var child in Listed(n.Nodes))yield return child; }
    }
    private void Changed(){OnPropertyChanged(nameof(Roots));OnPropertyChanged(nameof(Loading));OnPropertyChanged(nameof(Empty));}
    /// <inheritdoc/>
    public void Dispose(){searching?.Cancel();searching=null;}
}
