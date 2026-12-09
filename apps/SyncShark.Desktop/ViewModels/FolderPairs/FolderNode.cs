using Massdex.SyncShark.Desktop.Services;
using PathNames = SyncShark.Core.Contracts.PathNames;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A visible node keeps its pair and path even when the workspace selection changes.</summary>
public sealed class FolderNode : ViewModelBase
{
    private readonly PairsViewModel page;
    private readonly PairDef? pair;
    private readonly string side, path;
    private bool expanded;
    private bool observedBoth;
    /// <summary>Without a pair, the node lists through the account, or below the absolute PC folder root.</summary>
    public FolderNode(PairsViewModel page,PairDef? pair,string side,string path,string name,bool folder,bool notSynced=false,string? account=null,string? root=null) {
        this.page=page;this.pair=pair;this.side=side;this.path=path;Name=name; IsFile=!folder; observedBoth=notSynced;
        Nodes=folder && (pair!=null || account!=null || root!=null) ? [null] : []; // WPF shows an expander before the first listing; a node nothing can list has none.
        Load=Command(async ()=>{ ClearError(); var rows=pair!=null ? await page.Children(pair.Id,side,path) : account!=null ? await page.AccountChildren(account,path) : await page.Children(null,side,Path.Join(root,path)); var kept=Nodes.OfType<FolderNode>().DistinctBy(n=>(n.Name,n.IsFile)).ToDictionary(n=>(n.Name,n.IsFile)); Nodes=rows.OrderByDescending(row=>row.IsFolder).ThenBy(row=>row.Name,ExplorerOrder.Names).Select(row=>kept.TryGetValue((row.Name,!row.IsFolder),out var node) ? node.Observe(row.NotSynced==true) : new FolderNode(page,pair,side,PathNames.Child(path,row.Name),row.Name,row.IsFolder,row.NotSynced==true,account,root)).ToArray(); OnPropertyChanged(nameof(Nodes)); OnPropertyChanged(nameof(Folders)); });
        Load.CanExecuteChanged+=(_,_)=>OnPropertyChanged(nameof(Loading));
        Toggle=Command(async ()=>{ if(pair!=null) await page.SetIncluded(pair,side,path,Included!=true,NotSynced); NotifyState(); },()=>pair!=null && path.Length!=0);
        Keep=Command(()=>pair==null ? Task.CompletedTask : page.PinPath(pair,path,true)); Free=Command(()=>pair==null ? Task.CompletedTask : page.PinPath(pair,path,false));
    }
    public bool Loading=>Load.IsExecuting;
    public IEnumerable<FolderNode?> Folders=>Nodes.Where(n=>n?.IsFile!=true);
    public string RelativePath=>path;
    public string Name {get;}
    public bool IsFile {get;}
    public bool NotSynced => observedBoth && pair!=null && page.HasRule(pair,path);
    public FolderNode?[] Nodes {get;private set;}
    public string? FileName => IsFile ? Name : null;
    public bool Expanded { get=>expanded; set { if(SetProperty(ref expanded,value) && value) Load.Execute(null); } }
    public bool? Included => pair==null ? null : page.Tick(pair,path,side,NotSynced);
    internal void NotifyState() { OnPropertyChanged(nameof(Included)); OnPropertyChanged(nameof(NotSynced)); foreach(var node in Nodes) node?.NotifyState(); }
    // A relisted parent keeps this node (and its expansion and children) and takes only the fresh status flag.
    private FolderNode Observe(bool notSynced) { observedBoth=notSynced; OnPropertyChanged(nameof(NotSynced)); return this; }
    public AsyncRelayCommand Load {get;}
    public AsyncRelayCommand Toggle {get;}
    public AsyncRelayCommand Keep {get;}
    public AsyncRelayCommand Free {get;}
}
