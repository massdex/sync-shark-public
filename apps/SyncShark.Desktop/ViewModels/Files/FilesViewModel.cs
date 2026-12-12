using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Field=Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.Field;
using PathNames=SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel : ViewModelBase
{
    public sealed record Location(string Account,string Path);
    public sealed record Crumb(string Title,Location Location,bool Current);
    private readonly List<Location> history=[new("","")]; private int position;
    private readonly FilesRows rows=new();
    private readonly IStructuredHost host; private readonly ConnectionsViewModel accounts; private readonly IExternalActions external;
    private string scope="",search="",query=""; private bool grid;
    /// <summary>Connects file browsing and commands to the host, account selection and dialogs.</summary>
    public FilesViewModel(IStructuredHost host,ConnectionsViewModel accounts,IExternalActions external,Action connections,Action clearAccountScope,IDialogService? dialogs=null) {
        this.host=host; this.accounts=accounts; this.external=external;
        Connect=Command(connections); Back=Command(()=>Step(-1),()=>position>0 || query.Length>0); Forward=Command(()=>Step(1),()=>position+1<history.Count);
        Go=Command<Location>(location=>{if(location.Account.Length==0 && scope.Length!=0)clearAccountScope();else if(location!=Current || Searching)Visit(location);});
        SortColumn=Command<string>(key=>SetOrder(key,key==SortKey && !Descending)); ClearFilters=Command(()=>{ SetOrder(nameof(FilesRow.Name),false); ShowDeleted=false; Search=""; }); SubmitSearch=Command(Find);
        Retry=Command(async ()=>{if(All)await accounts.LoadAccounts();else Reload();}); ToggleView=Command(()=>{Grid=!Grid;}); OpenOnline=Command(()=>Online(Selected.Single()),()=>Selected.Count==1 && Current.Account.Length>0 && Selected[0].Item.Deleted!=true);
        this.dialogs=dialogs;
        SetUpActions();
        NewFolder=Command(CreateChild,()=>CanCreate && PathNames.IsSingleSegment(ChildName));
    }
    private bool showDeleted; private string childName="";
    /// <summary>Whether listings include deleted items.</summary>
    public bool ShowDeleted {get=>showDeleted;set {if(SetProperty(ref showDeleted,value))Reset();}}
    /// <summary>Name entered for the new child folder.</summary>
    public string ChildName {get=>childName;set {if(SetProperty(ref childName,value))NewFolder.RaiseCanExecuteChanged();}}
    /// <summary>Whether the current location permits folder creation.</summary>
    public bool CanCreate=>!All && !Searching;
    /// <summary>Creates a child folder at the current location.</summary>
    public AsyncRelayCommand NewFolder {get;}
    private async Task CreateChild(){
        var location=Current; var name=ChildName;
        var reply=await host.Call(HostMethods.For<CreateFolder>(),new CreateFolder(location.Account,location.Path,name));
        if(!reply.IsOk()){ErrorMessage=HostOutcomeText.Display(reply);return;}
        if(Current!=location)return;
        if(ChildName==name)ChildName="";
        Reload();
    }
    public Location Current=>history[position];
    public Location AccountsRoot {get;}=new("","");
    public bool CanBrowse=>!All;
    public bool All=>Current.Account.Length==0;
    public bool Grid {get=>grid;private set=>SetProperty(ref grid,value);}
    public IReadOnlyList<FilesRow> Rows=>rows.Items;
    public string? SearchLabel=>All?null:DesktopText.Get("FilesSearch");
    public string Search {get=>search;set { if(SetProperty(ref search,value) && value.Length==0 && query.Length!=0) Find(); }}
    public bool Searching=>query.Length!=0;
    public string? SearchCaption=>Searching?DesktopText.Format("FilesResults",query):null;
    private string Label(Location l)=>l.Path.Length>0?l.Path.Split('/')[^1]:l.Account.Length>0?AccountName.Label(accounts.Names,l.Account):DesktopText.Get("AllAccounts");
    public IEnumerable<Crumb> Crumbs {get { if(All){yield return new(Label(Current),Current,true);yield break;}
        var loc=new Location(Current.Account,""); yield return new(Label(loc),loc,Current==loc); foreach(var part in Current.Path.Split('/',StringSplitOptions.RemoveEmptyEntries)) { loc=loc with {Path=PathNames.Child(loc.Path,part)}; yield return new(part,loc,loc==Current); } }}
    public string BackTip=>position>0?DesktopText.Format("FilesBackTo",Label(history[position-1])):DesktopText.Get("FilesBack");
    public string ForwardTip=>position+1<history.Count?DesktopText.Format("FilesForwardTo",Label(history[position+1])):DesktopText.Get("FilesForward");
    public AsyncRelayCommand Connect {get;} public AsyncRelayCommand Back {get;} public AsyncRelayCommand Forward {get;} public AsyncRelayCommand Go {get;}
    public AsyncRelayCommand ClearFilters {get;} public AsyncRelayCommand SubmitSearch {get;} public AsyncRelayCommand Retry {get;} public AsyncRelayCommand ToggleView {get;} public AsyncRelayCommand OpenOnline {get;}
    internal void Scope(string id) { scope=id;folderIds.Clear();history.Clear(); history.Add(new(id,""));position=0; Navigate(); }
    internal void Visit(Location loc) { if(Current!=loc) {history.RemoveRange(position+1,history.Count-position-1);history.Add(loc);position++;} Navigate(); }
    private void Step(int delta) { if(delta<0 && Searching){Search="";return;} position+=delta; Navigate(); }
    internal void Up() { if(Current.Path.Length>0) Visit(Current with {Path=PathNames.Parent(Current.Path)}); else if(scope.Length==0 && !All) Visit(new("","")); }
    internal void Open(FilesRow row) { if(row.Item.Deleted==true)return; if(row.Account!=null) Visit(new(row.Account,"")); else if(row.Item.IsFolder) {var loc=new Location(Current.Account,row.Path);folderIds[loc]=row.Item.Id;Visit(loc);} else Online(row); }
    private void Online(FilesRow row)=>external.OpenDropboxFolder(row.Item.IsFolder?DropboxFolderLink.Build(row.Path):DropboxFolderLink.File(row.Parent,row.Name));
    private void Find() { var text=Search.Trim(); if(text==query || All) return; query=text; Reset(); }
    private void Navigate() { ChildName="";query="";Search="";Reset(); }
    private void Reset() { cursor=null; complete=false; rows.Clear(); Publish(); Selection([]); ChangedLocation(); Reload(); }
    private void ChangedLocation(){RefreshActions(); foreach(var p in new[]{nameof(Current),nameof(All),nameof(CanBrowse),nameof(CanCreate),nameof(SearchLabel),nameof(NeedsConnection),nameof(Crumbs),nameof(Searching),nameof(FilterActive),nameof(SearchCaption),nameof(BackTip),nameof(ForwardTip)}) OnPropertyChanged(p); NewFolder.RaiseCanExecuteChanged(); Back.RaiseCanExecuteChanged(); Forward.RaiseCanExecuteChanged(); }
    public AsyncRelayCommand SortColumn {get;}
    public string NameHeading=>Heading(nameof(FilesRow.Name),"Name");
    public string ModifiedHeading=>Heading(nameof(FilesRow.Modified),"FilesModified");
    public string SizeHeading=>Heading(nameof(FilesRow.Size),"FilesSize");
    private string Heading(string key,string label)=>key!=SortKey?DesktopText.Get(label):DesktopText.Format(Descending?"FilesSortDown":"FilesSortUp",DesktopText.Get(label));
    public string SortKey {get=>rows.Sort;set {if(value!=null)SetOrder(value,Descending);}}
    public bool Descending {get=>rows.Descending;set=>SetOrder(SortKey,value);}
    public bool FilterActive=>ShowDeleted || Searching || SortKey!=nameof(FilesRow.Name) || Descending;
    private void SetOrder(string key,bool descending){if(key==SortKey && descending==Descending)return;rows.Order(key,descending);OnPropertyChanged(nameof(SortKey));OnPropertyChanged(nameof(Descending));OnPropertyChanged(nameof(NameHeading));OnPropertyChanged(nameof(ModifiedHeading));OnPropertyChanged(nameof(SizeHeading));OnPropertyChanged(nameof(FilterActive));Publish();}
    private void Publish(){OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(Empty));}
    public IReadOnlyList<FilesRow> Selected {get;private set;}=[];
    internal void Selection(IReadOnlyList<FilesRow> items){if(!Selected.SequenceEqual(items))ClearMedia();Selected=items;RefreshActions();OpenOnline.RaiseCanExecuteChanged();OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(Title));OnPropertyChanged(nameof(DetailFields));}
    public FilesViewModel? Detail=>Selected.Count==0?null:this;
    public string Title=>Selected.Count==1?Selected[0].Name:ClientText.Format(ClientKey.FilesSelected,Selected.Count);
    public IEnumerable<Field> DetailFields {get { if(Selected.Count==0) yield break;
        if(Selected.Count==1) { var r=Selected[0]; yield return new(DesktopText.Get("ActivityKind"),r.Kind); if(!All) {yield return new(DesktopText.Get("Account"),Label(new(Current.Account,""))); yield return new(DesktopText.Get("FilesLocation"),r.Parent.Length==0?Label(new(Current.Account,"")):r.Parent,Command(()=>Visit(Current with {Path=r.Parent}))); if(r.Modified.Length>0)yield return new(DesktopText.Get("FilesModified"),r.Modified);} }
        if(Selected.Any(r=>r.Item.Size.HasValue)) yield return new(DesktopText.Get("FilesSize"),ClientText.FormatSize(Selected.Aggregate(0UL,(sum,r)=>sum+(ulong)(r.Item.Size??0)))); }}
}
