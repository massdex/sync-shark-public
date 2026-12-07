using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Field=Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel.Field;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel : ViewModelBase
{
    public sealed record Location(string Account,string Path);
    public sealed record Crumb(string Title,Location Location,bool Current);
    private readonly List<Location> history=[new("","")]; private int position;
    private readonly FilesRows rows=new();
    private readonly IStructuredHost host; private readonly ConnectionsViewModel accounts; private readonly IExternalActions external;
    private string scope="",search="",query=""; private bool grid;
    public FilesViewModel(IStructuredHost host,ConnectionsViewModel accounts,IExternalActions external,Action connections) {
        this.host=host; this.accounts=accounts; this.external=external;
        Connect=Command(connections); Back=Command(()=>Step(-1),()=>position>0 || query.Length>0); Forward=Command(()=>Step(1),()=>position+1<history.Count);
        Go=Command<Location>(Visit); ClearFilters=Command(()=>{ Search=""; if(query.Length!=0) Find(); }); SubmitSearch=Command(Find);
        Retry=Command(async ()=>{if(All)await accounts.LoadAccounts();else Reload();}); ToggleView=Command(()=>{Grid=!Grid;}); OpenOnline=Command(()=>Online(Selected.Single()),()=>Selected.Count==1 && Current.Account.Length>0);
    }
    public Location Current=>history[position];
    public bool CanBrowse=>!All;
    public bool All=>Current.Account.Length==0;
    public bool Grid {get=>grid;private set=>SetProperty(ref grid,value);}
    public IReadOnlyList<FilesRow> Rows=>rows.Items;
    public string? SearchLabel=>All?null:DesktopText.Get("FilesSearch");
    public string Search {get=>search;set { if(SetProperty(ref search,value) && value.Length==0 && query.Length!=0) Find(); }}
    public bool Searching=>query.Length!=0;
    public string? SearchCaption=>Searching?DesktopText.Format("FilesResults",query):null;
    private string Label(Location l)=>l.Path.Length>0?l.Path.Split('/')[^1]:l.Account.Length>0?DesktopText.AccountLabel(accounts.Names,l.Account):DesktopText.Get("AllAccounts");
    public IEnumerable<Crumb> Crumbs {get { if(scope.Length==0) yield return new(Label(new("","")),new("",""),All); if(All) yield break;
        var loc=new Location(Current.Account,""); yield return new(Label(loc),loc,Current==loc); foreach(var part in Current.Path.Split('/',StringSplitOptions.RemoveEmptyEntries)) { loc=loc with {Path=FilesRow.Join(loc.Path,part)}; yield return new(part,loc,loc==Current); } }}
    public string BackTip=>position>0?DesktopText.Format("FilesBackTo",Label(history[position-1])):DesktopText.Get("FilesBack");
    public string ForwardTip=>position+1<history.Count?DesktopText.Format("FilesForwardTo",Label(history[position+1])):DesktopText.Get("FilesForward");
    public AsyncRelayCommand Connect {get;} public AsyncRelayCommand Back {get;} public AsyncRelayCommand Forward {get;} public AsyncRelayCommand Go {get;}
    public AsyncRelayCommand ClearFilters {get;} public AsyncRelayCommand SubmitSearch {get;} public AsyncRelayCommand Retry {get;} public AsyncRelayCommand ToggleView {get;} public AsyncRelayCommand OpenOnline {get;}
    internal void Scope(string id) { scope=id; history.Clear(); history.Add(new(id,""));position=0; Navigate(); }
    internal void Visit(Location loc) { if(Current!=loc) {history.RemoveRange(position+1,history.Count-position-1);history.Add(loc);position++;} Navigate(); }
    private void Step(int delta) { if(delta<0 && Searching){ClearFilters.Execute(null);return;} position+=delta; Navigate(); }
    internal void Up() { if(Current.Path.Length>0) Visit(Current with {Path=Parent(Current.Path)}); else if(scope.Length==0 && !All) Visit(new("","")); }
    private static string Parent(string path)=>global::SyncShark.Core.Contracts.PathNames.Parent(path);
    internal void Open(FilesRow row) { if(row.Account!=null) Visit(new(row.Account,"")); else if(row.Item.IsFolder) Visit(Current with {Path=row.Path}); else Online(row); }
    private void Online(FilesRow row)=>external.OpenDropboxFolder(row.Item.IsFolder?DropboxFolderLink.Build(row.Path):DropboxFolderLink.Build(row.Parent)+"?preview="+Uri.EscapeDataString(row.Name));
    private void Find() { var text=Search.Trim(); if(text==query || All) return; query=text; Reset(); }
    private void Navigate() { query="";Search="";Reset(); }
    private void Reset() { cursor=null; complete=false; rows.Clear(); Publish(); Selection([]); ChangedLocation(); Reload(); }
    private void ChangedLocation(){ foreach(var p in new[]{nameof(Current),nameof(All),nameof(CanBrowse),nameof(SearchLabel),nameof(NeedsConnection),nameof(Crumbs),nameof(Searching),nameof(SearchCaption),nameof(BackTip),nameof(ForwardTip)}) OnPropertyChanged(p); Back.RaiseCanExecuteChanged(); Forward.RaiseCanExecuteChanged(); }
    internal void SortBy(string key,bool? descending=null){rows.Order(key,descending??(rows.Sort==key && !rows.Descending)); Publish();}
    public string SortTip=>SortLabel(rows.Sort,rows.Descending);
    internal static string SortLabel(string key,bool descending)=>DesktopText.Format("FilesSortTip",DesktopText.Get(key switch {nameof(FilesRow.Size)=>"FilesSize",nameof(FilesRow.Modified)=>"FilesModified",_=>"Name"}),DesktopText.Get(descending?"FilesDescending":"FilesAscending"));
    private void Publish(){OnPropertyChanged(nameof(Rows)); OnPropertyChanged(nameof(SortTip)); OnPropertyChanged(nameof(Empty));}
    public IReadOnlyList<FilesRow> Selected {get;private set;}=[];
    internal void Selection(IReadOnlyList<FilesRow> items){Selected=items;OpenOnline.RaiseCanExecuteChanged();OnPropertyChanged(nameof(Detail));OnPropertyChanged(nameof(Title));OnPropertyChanged(nameof(DetailFields));}
    public FilesViewModel? Detail=>Selected.Count==0?null:this;
    public string Title=>Selected.Count==1?Selected[0].Name:DesktopText.Format("FilesSelected",Selected.Count);
    public IEnumerable<Field> DetailFields {get { if(Selected.Count==0) yield break;
        if(Selected.Count==1) { var r=Selected[0]; yield return new(DesktopText.Get("ActivityKind"),r.Kind); if(!All) {yield return new(DesktopText.Get("Account"),Label(new(Current.Account,""))); yield return new(DesktopText.Get("FilesLocation"),r.Parent.Length==0?Label(new(Current.Account,"")):r.Parent,Command(()=>Visit(Current with {Path=r.Parent}))); if(r.Modified.Length>0)yield return new(DesktopText.Get("FilesModified"),r.Modified);} }
        if(Selected.Any(r=>r.Item.Size.HasValue)) yield return new(DesktopText.Get("FilesSize"),DesktopText.FormatSize(Selected.Aggregate(0UL,(sum,r)=>sum+(ulong)(r.Item.Size??0)))); }}
}
