using Massdex.SyncShark.Desktop.Presentation;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

/// <summary>One file, folder or account as the Files list shows it.</summary>
public sealed class FilesRow(FolderChild item,string parent,Connections.AccountRow? account=null) : ObservableObject
{
    public FolderChild Item {get;}=item;
    public string Name=>Item.Name;
    public string Parent {get;}=item.Folder??parent;
    public string Path {get;}=PathNames.Child(item.Folder??parent,item.Name); // built once: identity and range selection compare it per row
    public string? Account=>account?.Id;
    public string MiddleColumn=>account?.Provider??Modified;
    public string LastColumn=>account?.Space??Size;
    public string Icon=>account?.Icon ?? (Item.Deleted==true?"delete":Item.IsFolder?"folder":"file");
    public string? IconFile=>Item.IsFolder || Item.Deleted==true?null:Name;
    public string Size=>Item.Size is {} bytes?ClientText.FormatSize((ulong)bytes):string.Empty;
    public string Modified=>Item.Modified is {} time?DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.ToString("g"):string.Empty;
    public string Kind=>ClientText.Get(Item.Deleted==true?ClientKey.FilesDeleted:Item.IsFolder?ClientKey.FilesFolder:ClientKey.FilesFile);
    public string Help=>string.Join(", ",new[]{Kind,Size,Modified}.Where(s=>s.Length!=0));
    /// <summary>One item across refreshes: an account row by its ID, compared exactly; any other row by its path, compared as paths are.</summary>
    internal static IEqualityComparer<FilesRow> Identity {get;}=EqualityComparer<FilesRow>.Create(
        (a,b)=>a is null || b is null ? a is null && b is null : a.Account!=null || b.Account!=null ? string.Equals(a.Account,b.Account,StringComparison.Ordinal) : PathNames.Comparer.Equals(a.Path,b.Path),
        row=>row.Account?.GetHashCode(StringComparison.Ordinal) ?? PathNames.Comparer.GetHashCode(row.Path));
    private bool selected;
    public bool Selected {get=>selected;internal set=>SetProperty(ref selected,value);}
}
