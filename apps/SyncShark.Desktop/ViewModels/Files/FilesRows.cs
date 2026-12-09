using Massdex.SyncShark.Desktop.Services;
using PathNames = SyncShark.Core.Contracts.PathNames;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One sorted folder; list pages merge linearly and deltas locate the old row by path.</summary>
internal sealed class FilesRows
{
    private readonly Dictionary<string,FilesRow> byPath=new(PathNames.Comparer);
    internal List<FilesRow> Items {get;private set;}=[];
    internal string Sort {get;private set;}=nameof(FilesRow.Name);
    internal bool Descending {get;private set;}
    internal void Clear() { Items=[]; byPath.Clear(); }
    internal void Order(string key,bool descending) { Sort=key; Descending=descending; Items.Sort(Compare); }
    private int Compare(FilesRow a,FilesRow b) {
        if(a.Item.IsFolder!=b.Item.IsFolder) return a.Item.IsFolder?-1:1;
        if(!a.Item.IsFolder && Sort!=nameof(FilesRow.Name)) {
            var x=Sort==nameof(FilesRow.Size)?a.Item.Size:a.Item.Modified; var y=Sort==nameof(FilesRow.Size)?b.Item.Size:b.Item.Modified;
            if(x.HasValue!=y.HasValue) return x.HasValue?-1:1;
            int value=Nullable.Compare(x,y); if(value!=0) return Descending?-value:value;
        }
        int name=ExplorerOrder.Names.Compare(a.Name,b.Name);
        if(name==0) name=StringComparer.Ordinal.Compare(a.Account??a.Path,b.Account??b.Path);
        return Descending?-name:name;
    }
    internal void Merge(IEnumerable<FilesRow> rows) {
        var page=rows.Where(row=>byPath.TryAdd(row.Account??row.Path,row)).ToList(); page.Sort(Compare);
        var merged=new List<FilesRow>(Items.Count+page.Count); int i=0,j=0;
        while(i<Items.Count || j<page.Count) merged.Add(j==page.Count || i<Items.Count && Compare(Items[i],page[j])<=0?Items[i++]:page[j++]);
        Items=merged;
    }
    internal void Change(FilesRow row) {
        if(byPath.Remove(row.Path,out var old)) { int at=Items.BinarySearch(old,Comparer<FilesRow>.Create(Compare)); if(at>=0) Items.RemoveAt(at); row.Selected=old.Selected; }
        if(row.Item.Deleted==true) return;
        int index=Items.BinarySearch(row,Comparer<FilesRow>.Create(Compare)); Items.Insert(index<0?~index:index,row); byPath.Add(row.Path,row);
    }
}
