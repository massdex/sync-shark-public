using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One sorted folder; list pages merge linearly and deltas locate the old row by its item.</summary>
internal sealed class FilesRows
{
    private readonly Dictionary<FilesRow,FilesRow> byItem=new(FilesRow.Identity);
    internal List<FilesRow> Items {get;private set;}=[];
    internal string Sort {get;private set;}=nameof(FilesRow.Name);
    internal bool Descending {get;private set;}
    internal void Clear() { Items=[]; byItem.Clear(); }
    internal void Order(string key,bool descending) { Sort=key; Descending=descending; Items.Sort(Compare); }
    private int Compare(FilesRow a,FilesRow b) {
        int folders=FolderPicker.FoldersFirst(a.Item,b.Item); if(folders!=0) return folders;
        if(!a.Item.IsFolder && Sort!=nameof(FilesRow.Name)) {
            var x=Sort==nameof(FilesRow.Size)?a.Item.Size:a.Item.Modified; var y=Sort==nameof(FilesRow.Size)?b.Item.Size:b.Item.Modified;
            if(x.HasValue!=y.HasValue) return x.HasValue?-1:1;
            int value=Nullable.Compare(x,y); if(value!=0) return Descending?-value:value;
        }
        int name=ExplorerOrder.Names.Compare(a.Name,b.Name);
        if(name==0) name=string.CompareOrdinal(a.Account,b.Account) is var id and not 0 ? id : string.CompareOrdinal(a.Path,b.Path);
        return Descending?-name:name;
    }
    internal bool Merge(IEnumerable<FilesRow> rows) {
        var page=rows.Where(row=>byItem.TryAdd(row,row)).ToList();
        if(page.Count==0) return false;
        page.Sort(Compare);
        int i=Items.Count,j=page.Count;
        if(i==0) { Items=page; return true; }
        System.Runtime.InteropServices.CollectionsMarshal.SetCount(Items,i+j);
        // Merge backwards so the untouched prefix stays in place, even across page boundaries.
        while(j>0) {
            int target=i+j-1;
            if(i>0 && Compare(Items[i-1],page[j-1])>0) Items[target]=Items[--i];
            else Items[target]=page[--j];
        }
        return true;
    }
    internal void Change(FilesRow row,bool showDeleted=false) {
        if(byItem.Remove(row,out var old)) { int at=Items.BinarySearch(old,Comparer<FilesRow>.Create(Compare)); if(at>=0) Items.RemoveAt(at); row.Selected=old.Selected && row.Item.Id==old.Item.Id && row.Item.Deleted==old.Item.Deleted; }
        if(!showDeleted && row.Item.Deleted==true) return;
        int index=Items.BinarySearch(row,Comparer<FilesRow>.Create(Compare)); Items.Insert(index<0?~index:index,row); byItem.Add(row,row);
    }
}
