using System.Runtime.InteropServices;
using PathNames = SyncShark.Core.Contracts.PathNames;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>A visible node keeps its pair and path even when the workspace selection changes.</summary>
public sealed class FolderNode : ViewModelBase
{
    private readonly PairsViewModel page;
    private readonly PairDef pair;
    private readonly string side, path;
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern int StrCmpLogicalW(string left,string right);
    internal static readonly IComparer<string> ExplorerOrder=Comparer<string>.Create(StrCmpLogicalW);
    private bool expanded;
    public FolderNode(PairsViewModel page,PairDef pair,string side,string path,string name,bool folder) {
        this.page=page;this.pair=pair;this.side=side;this.path=path;Name=name; IsFile=!folder;
        Nodes=folder ? [null] : []; // WPF shows an expander before the first listing.
        Load=Command(async ()=>{ ClearError(); var rows=await page.Children(pair,side,path); Nodes=rows.OrderByDescending(row=>row.IsFolder).ThenBy(row=>row.Name,ExplorerOrder).Select(row=>new FolderNode(page,pair,side,PathNames.Child(path,row.Name),row.Name,row.IsFolder)).ToArray(); OnPropertyChanged(nameof(Nodes)); OnPropertyChanged(nameof(Folders)); });
        Load.CanExecuteChanged+=(_,_)=>OnPropertyChanged(nameof(Loading));
        Toggle=Command(async ()=>{ await page.SetIncluded(pair,side,path,Included!=true); NotifyState(); },()=>path.Length!=0);
        Keep=Command(()=>page.PinPath(pair,path,true)); Free=Command(()=>page.PinPath(pair,path,false));
    }
    public bool Loading=>Load.IsExecuting;
    public IEnumerable<FolderNode?> Folders=>Nodes.Where(n=>n?.IsFile!=true);
    public string RelativePath=>path;
    public string Name {get;}
    public bool IsFile {get;}
    public FolderNode?[] Nodes {get;private set;}
    public string? FileName => IsFile ? Name : null;
    public bool Expanded { get=>expanded; set { if(SetProperty(ref expanded,value) && value) Load.Execute(null); } }
    public bool? Included { get { var rules=page.Current(pair).Rules.Exclusions; var key=PathNames.Key(path);
        if(rules.Any(r=>PathNames.IsSelfOrUnderKey(key,PathNames.Key(r.Path)))) return false;
        return rules.Any(r=>path.Length==0 || PathNames.IsUnderKey(PathNames.Key(r.Path),key)) ? null : true; } }
    internal void NotifyState() { OnPropertyChanged(nameof(Included)); foreach(var node in Nodes) node?.NotifyState(); }
    public AsyncRelayCommand Load {get;}
    public AsyncRelayCommand Toggle {get;}
    public AsyncRelayCommand Keep {get;}
    public AsyncRelayCommand Free {get;}
}
