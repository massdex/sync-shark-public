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
    // Dropbox is searched by its service; this PC and Google Drive only among the folders already listed.
    private readonly bool listed=local || pair.RemoteRootId!=null;
    // The running search or, in a Google Drive tree, the read of its folder's name.
    private CancellationTokenSource? searching;
    private FolderNode[]? matches;
    private string search="",query="";
    /// <summary>Matching folders during a search, otherwise the editor’s root nodes.</summary>
    public FolderNode[] Roots=>matches??(local?page.Folders.LocalTree:page.Folders.RemoteTree);
    internal IEnumerable<FolderNode> Matches=>matches??[];
    /// <summary>Display name of the account being browsed.</summary>
    public string Account=>AccountName.Label(page.Accounts.PairNames,pair.ConnectionId);
    /// <summary>Dropbox retains its provider refresh action.</summary>
    public bool Remote=>!local;
    /// <summary>Describes the scope of this tree search.</summary>
    public string SearchLabel=>ClientText.Get(listed?ClientKey.SearchListedFolders:ClientKey.FilesSearch);
    private AsyncRelayCommand? submitSearch,refresh,clear,create;
    /// <summary>True when the search field is not empty.</summary>
    public bool FilterActive=>Search.Trim().Length!=0;
    /// <summary>Returns the tree to its unfiltered state.</summary>
    public AsyncRelayCommand ClearFilters=>clear??=Command(()=>{ Search=""; });
    /// <summary>Submits the search field on Enter.</summary>
    public AsyncRelayCommand SubmitSearch=>submitSearch??=Restarting(()=>listed || !FilterActive ? Task.CompletedTask : Find());
    /// <summary>Repeats a Dropbox search or reloads the selected folder before filtering the listing.</summary>
    public AsyncRelayCommand Refresh=>refresh??=Bind(async selected=>{
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.RefreshFolders));
        if(!FilterActive || listed) {
            page.Folders.NewListingSnapshot();
            await (selected is FolderNode {IsFile:false} folder ? folder : page.Folders.RemoteTree[0]).Load.ExecuteAsync(this);
        }
        if(FilterActive) await Find();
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
    },selected=>(local || pair.RemoteRootId==null) && selected is FolderNode { IsFile:false,Loading:false });
    internal Action<FolderNode>? RevealCreated {private get;set;}
    internal void ListingChanged()=>create?.RaiseCanExecuteChanged();
    private FolderNode? editing;
    /// <summary>Whether Dropbox is answering the current search.</summary>
    public bool Loading=>!listed && searching!=null;
    /// <summary>Feedback for a completed search with no matches.</summary>
    public string? Empty=>!Loading && !HasError && matches is {Length:0}?ClientText.Format(ClientKey.FilesNoResults,query):null;
    /// <summary>The search text. Folders already listed are filtered as it changes; Dropbox is asked on Enter, and clearing it shows the tree again.</summary>
    public string Search {get=>search;set {if(SetProperty(ref search,value)){OnPropertyChanged(nameof(FilterActive)); if(listed || !FilterActive) _=Find();}}}
    private async Task Find(){
        if(!listed) Dispose(); // Typing a filter does not end the read of the name.
        ClearError(); query=Search.Trim(); matches=query.Length==0?null:[];
        if(listed) {
            matches=query.Length==0?null:Listed(local?page.Folders.LocalTree:page.Folders.RemoteTree).Where(n=>n.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)).ToArray();
            Changed(); return;
        }
        using var request=query.Length==0?null:new CancellationTokenSource(); searching=request; Changed();
        if(request==null){page.Folders.RemoteTree[0].Expanded=true;return;}
        try {
            var rows=new List<(FolderChild Child,string Path)>(); var result=await host.Stream(FolderPicker.Search(pair.ConnectionId,FolderPicker.Location,query),children=>{
                foreach(var child in children) if(FolderPicker.Found(child,FolderPicker.Location) is {} path) rows.Add((child,path));
            },request.Token);
            if(request.IsCancellationRequested)return;
            matches=FolderPicker.ResultOrder(rows,r=>r.Child.Name,r=>r.Path,ExplorerOrder.Names).Select(r=>new FolderNode(page,pair,SetExclusion.Remote,PathNames.RootedDropboxPath(FolderPicker.Location,r.Path),r.Child.Name,true)).ToArray();
            if(!result.IsOk())ErrorMessage=HostOutcomeText.Display(result);
        }catch(OperationCanceledException) when(request.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!request.IsCancellationRequested)ErrorMessage=Report(ex);}
        finally{if(searching==request){searching=null;Changed();}}
    }
    // The pair keeps only the folder's ID. The read ends with this tree, and an answer after that counts for nothing.
    internal async Task ReadName() {
        using var reading=new CancellationTokenSource();
        searching=reading;
        try {
            var reply=await host.Stream(new FolderChildren(null,null,"",true,pair.ConnectionId,ParentId:pair.RemoteRootId),_=>{ },reading.Token);
            if(reading.IsCancellationRequested) return;
            if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
            if(ApiExchange.Optional<FolderCursor>(reply) is not { ParentName: { Length:>0 } name }) return;
            page.Folders.Chosen=(pair.RemoteRootId!,name);
            page.Folders.RemoteTree[0].Name=name;
            if(FilterActive) await Find();
        }
        catch(Exception e) when(e is not OutOfMemoryException) {
            if(!reading.IsCancellationRequested) page.Report(e); // To the log only: the service's name stays.
        }
        finally { if(searching==reading) searching=null; }
    }
    private static IEnumerable<FolderNode> Listed(IEnumerable<FolderNode?> nodes) {
        foreach(var n in nodes) if(n is {IsFile:false}) { yield return n; foreach(var child in Listed(n.Nodes))yield return child; }
    }
    private void Changed(){OnPropertyChanged(nameof(Roots));OnPropertyChanged(nameof(Loading));OnPropertyChanged(nameof(Empty));}
    /// <inheritdoc/>
    public void Dispose(){searching?.Cancel();searching=null;}
}
