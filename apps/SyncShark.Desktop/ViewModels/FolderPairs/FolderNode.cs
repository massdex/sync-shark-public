using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;
using PathNames = SyncShark.Core.Contracts.PathNames;
using LogFiles = SyncShark.Cli.Shared.LogFiles;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A visible node keeps its pair and path even when the workspace selection changes.</summary>
public sealed class FolderNode : ViewModelBase
{
    private readonly PairsViewModel page;
    private readonly PairDef pair;
    private readonly string side, path;
    private bool expanded;
    private readonly FolderSelection owner;
    private PairDef? listedPair;
    private bool Appeared => appeared && InPair is {Length:>0} && FolderListings.SameRules(listedPair,page.Selected?.Definition);
    private bool appeared;
    /// <summary>Creates an explorer node at its absolute address.</summary>
    public FolderNode(PairsViewModel page,PairDef pair,string side,string path,string name,bool folder,bool appeared=false) {
        owner=page.Folders.Selection; listedPair=pair;
        this.page=page;this.pair=pair;this.side=side;this.path=path;Name=name; IsFile=!folder; this.appeared=appeared;
        Nodes=folder ? [null] : []; // WPF shows an expander before the first listing.
        // Retry passes nothing; a read that is no press of Retry passes its caller, and is not logged.
        Load=Bind(async caller=>{
            if(caller==null) LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString());
            ClearError(); var listed=page.Selected?.Definition;
            var rows=await page.Folders.Listing(side,path);
            if(!page.Folders.CurrentTree(owner) || side==SetExclusion.Remote && pair.ConnectionId!=page.Account) return;
            var kept=Nodes.OfType<FolderNode>().DistinctBy(n=>(n.Name,n.IsFile)).ToDictionary(n=>(n.Name,n.IsFile));
            Nodes=FolderPicker.ListOrder(rows,ExplorerOrder.Names).Select(row=> {
                var child=kept.GetValueOrDefault((row.Name,!row.IsFolder)) ?? new FolderNode(page,pair,side,FolderSelection.Child(side,path,row.Name),row.Name,row.IsFolder);
                child.listedPair=listed; return child.Observe(row);
            }).ToArray(); OnPropertyChanged(nameof(Nodes));
            if(Nodes.Any(n=>n?.IsFile==false)) await page.Folders.Counterpart(side,path);
        },_=>true);
        Load.CanExecuteChanged+=(_,_)=>{ OnPropertyChanged(nameof(Loading)); (side==SetExclusion.Remote?page.Folders.Browser:page.Folders.PcBrowser)?.ListingChanged(); };
        Toggle=Command(async ()=>{ await page.Folders.ExplorerToggle(side,path,Included,()=>Appeared); NotifyState(); },()=>!Reserved && page.Folders.CurrentTree(owner) && (side!=SetExclusion.Remote || page.Account==pair.ConnectionId) && (!IsFile || !page.Folders.ProjectUnchanged && InPair is {Length:>0}));
        Keep=Command(()=>page.PinPath(pair,InPair!,true),()=>InPair is {Length:>0}); Free=Command(()=>page.PinPath(pair,InPair!,false),()=>InPair is {Length:>0});
    }
    public bool Loading=>Load.IsExecuting;
    private string? InPair=>page.Folders.SavedPath(side,path);
    // The folder that no pair syncs: inside the saved pair it opens, but its tick cannot change.
    private bool Reserved=>!IsFile && InPair is {Length:>0} rel && IgnoreRule.IsIgnored(PathNames.Name(rel),true,[IgnoreRule.Reserved]);
    internal string Address=>path;
    public string RelativePath=>InPair??path;
    public string Name {get;}
    public bool IsFile {get;}
    public bool NotSynced => !IsFile && page.Folders.Both(side,path) && (InPair is {Length:>0} rel ? page.Broken(pair,rel) : page.Folders.DraftBroken(side,path));
    public FolderNode?[] Nodes {get;private set;}
    public string? FileName => IsFile ? Name : null;
    internal async Task OpenChildren() {
        if(!expanded) SetProperty(ref expanded,true,nameof(Expanded));
        await Load.ExecuteAsync(this);
        if(HasError) throw new IOException(ErrorMessage);
    }
    private FolderNameEdit? edit;
    /// <summary>The inline editor exists only on the newly created row.</summary>
    public FolderNameEdit? Edit { get=>edit; internal set=>SetProperty(ref edit,value); }
    public bool Expanded { get=>expanded; set { if(SetProperty(ref expanded,value) && value) Load.Execute(this); } }
    public bool? Included => page.Folders.ExplorerTick(side,path,Appeared);
    internal void NotifyState() { Toggle.RaiseCanExecuteChanged(); OnPropertyChanged(nameof(Included)); OnPropertyChanged(nameof(NotSynced)); foreach(var node in Nodes) node?.NotifyState(); }
    // A relisted parent keeps this node (and its expansion and children) and takes only the fresh status flag.
    private FolderNode Observe(FolderChild row) { appeared=row.Appeared; OnPropertyChanged(nameof(NotSynced)); OnPropertyChanged(nameof(Included)); return this; }
    public AsyncRelayCommand Load {get;}
    public AsyncRelayCommand Toggle {get;}
    public AsyncRelayCommand Keep {get;}
    public AsyncRelayCommand Free {get;}
}
