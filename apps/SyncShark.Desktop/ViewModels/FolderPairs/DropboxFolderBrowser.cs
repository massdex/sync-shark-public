using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames=SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>Browse folders in one pair. Search uses Dropbox, not the already expanded nodes.</summary>
internal sealed class DropboxFolderBrowser(PairsViewModel page,IStructuredHost host,PairDef? pair,string account) : ViewModelBase,IDisposable
{
    private CancellationTokenSource? searching;
    private FolderNode[]? matches;
    private string search="";
    private readonly FolderNode[] root=[new(page,pair,SetExclusion.Remote,"",FolderPicker.Location(pair),true,account:account)];
    public FolderNode[] Roots=>matches??root;
    internal PairDef? Pair=>pair;
    internal string AccountId=>account;
    public string Location=>FolderPicker.Location(pair);
    public string Account=>AccountName.Label(page.Accounts.Names,account);
    private string childName="";
    private AsyncRelayCommand? create;
    public string ChildName { get=>childName; set { if(SetProperty(ref childName,value)) NewFolder.RaiseCanExecuteChanged(); } }
    public AsyncRelayCommand NewFolder => create ??= Bind(async selected => {
        var parent=(FolderNode)selected!; ClearError();
        var reply=await host.Call(HostMethods.For<CreateFolder>(),new CreateFolder(account,PathNames.RootedDropboxPath(Location,parent.RelativePath),ChildName));
        if(!reply.IsOk()) { ErrorMessage=HostOutcomeText.Display(reply); return; }
        ChildName="";
        if(parent.Expanded) await parent.Load.ExecuteAsync(); else parent.Expanded=true;
    },selected=>selected is FolderNode && childName.Length!=0);
    public bool Loading=>searching!=null;
    public string? Empty=>!Loading && !HasError && matches is {Length:0}?DesktopText.Format("FilesNoResults",search):null;
    public string Search {get=>search;set {if(SetProperty(ref search,value)) _=Find();}}
    internal async Task Find(){
        Dispose(); ClearError(); var query=Search.Trim(); matches=query.Length==0?null:[];
        using var request=query.Length==0?null:new CancellationTokenSource(); searching=request; Changed();
        if(request==null){root[0].Expanded=true;return;}
        try {
            var rows=new List<(FolderChild Child,string Path)>(); var result=await host.Stream(FolderPicker.Search(account,Location,query),children=>{
                foreach(var child in children) if(FolderPicker.Found(child,Location) is {} path) rows.Add((child,path));
            },request.Token);
            if(request.IsCancellationRequested)return;
            matches=FolderPicker.ResultOrder(rows,r=>r.Child.Name,r=>r.Path,ExplorerOrder.Names).Select(r=>new FolderNode(page,pair,SetExclusion.Remote,r.Path,r.Child.Name,true,r.Child.NotSynced==true,account,appeared:r.Child.Appeared)).ToArray();
            if(!result.IsOk())ErrorMessage=HostOutcomeText.Display(result);
        }catch(OperationCanceledException) when(request.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!request.IsCancellationRequested)ErrorMessage=ex.Message;}
        finally{if(searching==request){searching=null;Changed();}}
    }
    private void Changed(){OnPropertyChanged(nameof(Roots));OnPropertyChanged(nameof(Loading));OnPropertyChanged(nameof(Empty));}
    public void Dispose(){searching?.Cancel();searching=null;}
}
