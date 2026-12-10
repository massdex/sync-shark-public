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
    private readonly bool explorer;
    private readonly FolderSelection owner;
    private object? evidenceRules;
    private bool Appeared => appeared && (!explorer || InPair is {Length:>0}) && page.Selected?.Definition.Rules.Exclusions is {} rules && ReferenceEquals(rules,evidenceRules);
    private bool listedNotSynced, appeared;
    /// <summary>Without a pair, the node lists through the account, or below the absolute PC folder root.</summary>
    public FolderNode(PairsViewModel page,PairDef? pair,string side,string path,string name,bool folder,bool notSynced=false,string? account=null,string? root=null,bool appeared=false,bool explorer=false) {
        this.explorer=explorer; owner=page.Selection; evidenceRules=pair?.Rules.Exclusions;
        this.page=page;this.pair=pair;this.side=side;this.path=path;Name=name; IsFile=!folder; listedNotSynced=notSynced; this.appeared=appeared;
        Nodes=folder && (pair!=null || account!=null || root!=null) ? [null] : []; // WPF shows an expander before the first listing; a node nothing can list has none.
        Load=Command(async ()=>{
            ClearError(); var rules=page.Selected?.Definition.Rules.Exclusions;
            var rows=explorer ? await page.Listing(side,path) : pair!=null ? await page.Children(pair.Id,side,path) : account!=null ? await page.AccountChildren(account,path) : await page.Children(null,side,Path.Join(root,path));
            if(explorer && (!page.CurrentTree(owner) || side==SetExclusion.Remote && pair?.ConnectionId!=page.CurrentAccount)) return;
            var kept=Nodes.OfType<FolderNode>().DistinctBy(n=>(n.Name,n.IsFile)).ToDictionary(n=>(n.Name,n.IsFile));
            Nodes=FolderPicker.ListOrder(rows,ExplorerOrder.Names).Select(row=> {
                var child=kept.GetValueOrDefault((row.Name,!row.IsFolder)) ?? new FolderNode(page,pair,side,explorer ? FolderSelection.Child(side,path,row.Name) : PathNames.Child(path,row.Name),row.Name,row.IsFolder,account:account,root:root,explorer:explorer);
                child.evidenceRules=rules; return child.Observe(row);
            }).ToArray(); OnPropertyChanged(nameof(Nodes)); OnPropertyChanged(nameof(Folders));
            if(explorer && Nodes.Any(n=>n?.IsFile==false)) await page.Counterpart(side,path);
        });
        Load.CanExecuteChanged+=(_,_)=>OnPropertyChanged(nameof(Loading));
        Toggle=Command(async ()=>{ if(explorer) await page.ExplorerToggle(side,path,IsFile,Included,()=>Appeared); else if(pair!=null) await page.Toggle(pair,side,path,()=>Appeared,Included); NotifyState(); },()=>explorer ? page.CurrentTree(owner) && (side!=SetExclusion.Remote || page.CurrentAccount==pair?.ConnectionId) && (!IsFile || InPair is {Length:>0}) : pair!=null && path.Length!=0);
        Keep=Command(()=>page.PinPath(pair!,InPair!,true),()=>InPair is {Length:>0}); Free=Command(()=>page.PinPath(pair!,InPair!,false),()=>InPair is {Length:>0});
    }
    public bool Loading=>Load.IsExecuting;
    public IEnumerable<FolderNode?> Folders=>Nodes.Where(n=>n?.IsFile!=true);
    private string? InPair=>explorer ? page.SavedPath(side,path) : pair==null ? null : path;
    public string RelativePath=>explorer ? InPair??path : path;
    public string Name {get;}
    public bool IsFile {get;}
    public bool NotSynced => !IsFile && (explorer ? page.Both(side,path) && (InPair is {Length:>0} rel ? page.Broken(pair!,rel,true) : page.DraftBroken(side,path)) : pair!=null && page.Broken(pair,path,listedNotSynced));
    public FolderNode?[] Nodes {get;private set;}
    public string? FileName => IsFile ? Name : null;
    public bool Expanded { get=>expanded; set { if(SetProperty(ref expanded,value) && value) Load.Execute(null); } }
    public bool? Included => explorer ? page.ExplorerTick(side,path,Appeared) : pair==null ? null : page.Tick(pair,path,side,Appeared);
    internal void NotifyState() { OnPropertyChanged(nameof(Included)); OnPropertyChanged(nameof(NotSynced)); foreach(var node in Nodes) node?.NotifyState(); }
    // A relisted parent keeps this node (and its expansion and children) and takes only the fresh status flag.
    private FolderNode Observe(FolderChild row) { listedNotSynced=row.NotSynced==true; appeared=row.Appeared; OnPropertyChanged(nameof(NotSynced)); OnPropertyChanged(nameof(Included)); return this; }
    public AsyncRelayCommand Load {get;}
    public AsyncRelayCommand Toggle {get;}
    public AsyncRelayCommand Keep {get;}
    public AsyncRelayCommand Free {get;}
}
