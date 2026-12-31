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
    /// <summary>Creates an explorer node at its absolute address.</summary>
    public FolderNode(PairsViewModel page,PairDef pair,string side,string path,string name,bool folder) {
        var owner=page.Folders.Selection;
        this.page=page;this.pair=pair;this.side=side;this.path=path;Name=name; IsFile=!folder;
        Nodes=folder ? [null] : []; // WPF shows an expander before the first listing.
        // The cloud tree counts only while its account and its chosen folder are the open pair's.
        bool Right()=>page.Folders.CurrentTree(owner) && (side!=SetExclusion.Remote || pair.ConnectionId==page.Account && pair.RemoteRootId==page.Editing?.RemoteRootId);
        // Retry passes nothing; a read that is no press of Retry passes its caller, and is not logged.
        Load=Bind(async caller=>{
            if(caller==null) LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, ClientKey.Retry.ToString());
            ClearError();
            while(true) {
                var listings=page.Folders.Listings; FolderChild[] rows;
                try { rows=await page.Folders.Listing(side,path); }
                catch(Exception e) when(e is not OutOfMemoryException && page.Folders.Listings!=listings && Right()) { continue; }
                if(!Right()) return;
                if(page.Folders.Listings!=listings) continue;
                var kept=Nodes.OfType<FolderNode>().DistinctBy(n=>(n.Name,n.IsFile)).ToDictionary(n=>(n.Name,n.IsFile));
                Nodes=FolderPicker.ListOrder(rows,ExplorerOrder.Names).Select(row=>kept.GetValueOrDefault((row.Name,!row.IsFolder)) ??
                    new FolderNode(page,pair,side,FolderSelection.Child(side,path,row.Name),row.Name,row.IsFolder)).ToArray();
                OnPropertyChanged(nameof(Nodes));
                if(Nodes.Any(n=>n?.IsFile==false)) await page.Folders.Counterpart(side,path);
                if(!Right() || page.Folders.Listings==listings) return;
            }
        },_=>true);
        Load.CanExecuteChanged+=(_,_)=>{ OnPropertyChanged(nameof(Loading)); (side==SetExclusion.Remote?page.Folders.Browser:page.Folders.PcBrowser)?.ListingChanged(); };
        Toggle=Command(async ()=>{ var seen=Appeared; await page.Folders.ExplorerToggle(side,path,page.Folders.ExplorerTick(side,path,seen),()=>seen); NotifyState(); },()=>!Reserved && !DriveRoot && Right() && (!IsFile || InPair is {Length:>0}));
        Keep=Command(()=>page.PinPath(pair,InPair!,true),CanPin); Free=Command(()=>page.PinPath(pair,InPair!,false),CanPin);
    }
    public bool Loading=>Load.IsExecuting;
    private string? InPair=>page.Folders.SavedPath(side,path);
    // The folder that no pair syncs: inside the saved pair it opens, but its tick cannot change.
    private bool Reserved=>!IsFile && InPair is {Length:>0} rel && IgnoreRule.IsIgnored(PathNames.Name(rel),true,[IgnoreRule.Reserved]);
    // Google Drive's chosen folder is the pair's root; only the folder chooser changes it.
    private bool DriveRoot=>side==SetExclusion.Remote && path==FolderPicker.Location && pair.RemoteRootId!=null;
    // A pair with Google Drive has no online-only files.
    private bool CanPin()=>pair.RemoteRootId==null && InPair is {Length:>0};
    internal string Address=>path;
    public string RelativePath=>InPair??path;
    public string Name {get;internal set=>SetProperty(ref field,value);}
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
    private bool Appeared => InPair is {Length:>0} rel && page.Appeared(rel);
    public bool? Included => page.Folders.ExplorerTick(side,path,Appeared);
    internal void NotifyState() { Toggle.RaiseCanExecuteChanged(); OnPropertyChanged(nameof(Included)); OnPropertyChanged(nameof(NotSynced)); foreach(var node in Nodes) node?.NotifyState(); }
    public AsyncRelayCommand Load {get;}
    public AsyncRelayCommand Toggle {get;}
    public AsyncRelayCommand Keep {get;}
    public AsyncRelayCommand Free {get;}
}
