using Massdex.SyncShark.Desktop.Services;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One sorted folder; list pages merge linearly and deltas locate the old row by its item.</summary>
internal sealed class FilesRows
{
    private readonly Dictionary<FilesRow,FilesRow> byItem=new(FilesRow.Identity);
    internal List<FilesRow> Items {get;private set;}=[];
    internal string Sort {get;private set;}=nameof(FilesRow.Name);
    internal bool Descending {get;private set;}
    private Func<FolderChild,long?>? value; // what Sort reads from a file; null sorts by name
    internal void Clear() { Items=[]; byItem.Clear(); }
    internal void Order(string key,bool descending) {
        Sort=key; Descending=descending;
        value=key==nameof(FilesRow.Name)?null:key==nameof(FilesRow.Size)?item=>item.Size:item=>item.Modified;
        Items.Sort(Compare);
    }
    private int Compare(FilesRow a,FilesRow b)=>FolderPicker.CompareRows((a.Item,a.Account,a.Path),(b.Item,b.Account,b.Path),value,Descending,ExplorerOrder.Names);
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
