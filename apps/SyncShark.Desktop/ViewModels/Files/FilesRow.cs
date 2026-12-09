using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed class FilesRow(FolderChild item,string parent,Connections.ConnectionsViewModel.AccountRow? account=null) : ObservableObject
{
    public FolderChild Item {get;}=item;
    public string Name=>Item.Name;
    public string Parent=>Item.Folder??parent;
    public string Path=>PathNames.Child(Parent,Name);
    public string? Account=>account?.Id;
    public string MiddleColumn=>account?.Provider??Modified;
    public string LastColumn=>account?.Space??Size;
    public string Icon=>account?.Icon ?? (Item.IsFolder?"folder":"file");
    public string? IconFile=>Item.IsFolder?null:Name;
    public string Size=>Item.Size is {} bytes?DesktopText.FormatSize((ulong)bytes):string.Empty;
    public string Modified=>Item.Modified is {} time?DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.ToString("g"):string.Empty;
    public string Kind=>DesktopText.Get(Item.IsFolder?"FilesFolder":"FilesFile");
    public string Help=>string.Join(", ",new[]{Kind,Size,Modified}.Where(s=>s.Length!=0));
    private bool selected;
    public bool Selected {get=>selected;internal set=>SetProperty(ref selected,value);}
}
