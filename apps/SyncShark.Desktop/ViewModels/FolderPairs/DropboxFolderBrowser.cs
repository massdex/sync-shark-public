using Massdex.SyncShark.Desktop.Services;
using System.Text.Json;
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
    private readonly FolderNode[] root=[new(page,pair,SetExclusion.Remote,"",pair?.RemoteRoot??"/",true,account:account)];
    public FolderNode[] Roots=>matches??root;
    internal PairDef? Pair=>pair;
    internal string AccountId=>account;
    public string Location=>pair?.RemoteRoot??"/";
    public string Account=>DesktopText.AccountLabel(page.Accounts.Names,account);
    public bool Loading=>searching!=null;
    public string? Empty=>!Loading && !HasError && matches is {Length:0}?DesktopText.Format("FilesNoResults",search):null;
    public string Search {get=>search;set {if(SetProperty(ref search,value)) _=Find();}}
    internal async Task Find(){
        Dispose(); ClearError(); var query=Search.Trim(); matches=query.Length==0?null:[];
        using var request=query.Length==0?null:new CancellationTokenSource(); searching=request; Changed();
        if(request==null){root[0].Expanded=true;return;}
        try {
            var rows=new List<FolderNode>(); var result=await host.StreamAsync(HostMethods.For<ItemSearch>(),new ItemSearch(account,Location.Trim('/'),query),frame=>{
                foreach(var child in frame.Deserialize<FolderChild[]>(ApiWire.Json)??throw new InvalidDataException()) {
                    if(!child.IsFolder || !PathNames.IsSingleSegment(child.Name))continue;
                    var full=PathNames.RootedDropboxPath("/"+(child.Folder??""),child.Name);
                    if(PathNames.RelativeUnderDropboxRoot(PathNames.TrimDropboxRoot(Location),full) is {} path)
                        rows.Add(new(page,pair,SetExclusion.Remote,path,child.Name,true,child.NotSynced==true,account));
                }
                return Task.CompletedTask;
            },request.Token);
            if(request.IsCancellationRequested)return;
            matches=rows.OrderBy(n=>n.Name,ExplorerOrder.Names).ThenBy(n=>n.RelativePath,ExplorerOrder.Names).ToArray();
            if(!result.IsOk())ErrorMessage=HostOutcomeText.Display(result);
        }catch(OperationCanceledException) when(request.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!request.IsCancellationRequested)ErrorMessage=ex.Message;}
        finally{if(searching==request){searching=null;Changed();}}
    }
    private void Changed(){OnPropertyChanged(nameof(Roots));OnPropertyChanged(nameof(Loading));OnPropertyChanged(nameof(Empty));}
    public void Dispose(){searching?.Cancel();searching=null;}
}
