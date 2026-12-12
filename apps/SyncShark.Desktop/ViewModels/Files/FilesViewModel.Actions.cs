using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Text;
using SyncShark.Core.Contracts;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    /// <summary>Describes one selection action and the command that performs it.</summary>
    public sealed record ActionEntry(string Label,string Icon,AsyncRelayCommand Command);
    private readonly Dictionary<Location,string?> folderIds=new();
    private readonly IDialogService? dialogs;
    private (string Account,LiveItem[] Items,bool Copy)? pending;
    /// <summary>Describes the selection waiting for a move or copy destination.</summary>
    public string? PendingCaption=>pending is {} p?DesktopText.Format("FilesPending",p.Items.Length,Label(new(p.Account,""))):null;
    /// <summary>Actions currently available for the selection.</summary>
    public IReadOnlyList<ActionEntry> RowActions=>entries.Where(e=>e.Command.CanExecute(null)).ToArray();
    private ActionEntry[] entries=[];
    /// <summary>Prompts for a replacement name for the selected item.</summary>
    public AsyncRelayCommand RenameFile {get;private set;}=null!;
    /// <summary>Confirms deletion of the selected items.</summary>
    public AsyncRelayCommand DeleteFiles {get;private set;}=null!;
    /// <summary>Applies the pending move or copy to the current folder.</summary>
    public AsyncRelayCommand PasteHere {get;private set;}=null!;
    /// <summary>Chooses local files to upload.</summary>
    public AsyncRelayCommand UploadPicker {get;private set;}=null!;
    /// <summary>Chooses a local folder to upload.</summary>
    public AsyncRelayCommand UploadFolder {get;private set;}=null!;
    /// <summary>Discards the pending move or copy selection.</summary>
    public AsyncRelayCommand CancelPending {get;private set;}=null!;
    /// <summary>Opens or retries the preview for the selected file.</summary>
    public AsyncRelayCommand Preview {get;private set;}=null!;
    private bool Live=>!All && Selected.Count>0 && Selected.All(r=>r.Item.Deleted!=true && r.Account==null);
    private bool Bound=>Live && Selected.All(r=>!string.IsNullOrEmpty(r.Item.Id));
    private bool Deleted=>!All && Selected.Count>0 && Selected.All(r=>r.Item.Deleted==true);
    private LiveItem[] Operands()=>Selected.Select(r=>new LiveItem(r.Path,r.Item.Id!,r.Item.Rev)).ToArray();
    private bool Confirm(string title,string question,object what)=>dialogs?.Confirm(new(DesktopText.Get(title),DesktopText.Format(question,what,Label(new(Current.Account,""))),DesktopText.Get(title),DesktopText.Get("CancelSafe"),true))==true;
    private void SetUpActions(){
        Preview=Command(LoadPreview,()=>Live && Selected.Count==1 && FilePreview.Kind(Selected[0].Path)!=null);
        RenameFile=Command(Rename,()=>Bound && Selected.Count==1);
        DeleteFiles=Command(async()=>{if(Confirm("FilesDelete","FilesDeleteQuestion",Selected.Count))await RunAction(new ItemDelete(Current.Account,Operands()));},()=>Bound);
        UploadPicker=Command(()=>UploadPaths(dialogs?.PickFiles()??[],Current),()=>CanCreate);
        UploadFolder=Command(()=>UploadPaths(dialogs?.PickFolder(null) is {} path?[path]:[],Current),()=>CanCreate);
        CancelPending=Command(()=>{pending=null;RefreshActions();},()=>pending!=null);
        PasteHere=Command(Paste,()=>pending is {} p && CanCreate && Current.Account==p.Account);
        ActionEntry Entry(string label,string icon,AsyncRelayCommand command)=>new(DesktopText.Get(label),icon,command);
        entries=[Entry("FilesOnline","external",OpenOnline),Entry("FilesLink","copy",Command(()=>RunAction(new ItemLink(Current.Account,Selected.Select(x=>x.Path).ToArray())),()=>Bound)),
            Entry("FilesDownload","save",Command(()=>Download(null),()=>Live)),Entry("Rename","edit",RenameFile),
            Entry("FilesMove","move",Command(()=>PickDestination(false),()=>Bound)),Entry("Copy","copy",Command(()=>PickDestination(true),()=>Bound)),Entry("FilesDelete","delete",DeleteFiles),
            Entry("FilesRestore","history",Command(()=>Restore(null),()=>Deleted)),Entry("FilesVersions","history",Command(History,()=>!All && Selected.Count==1 && !Selected[0].Item.IsFolder)),
            Entry("FilesDeletedWebsite","external",Command(()=>external.OpenLink(DropboxFolderLink.Deleted),()=>Deleted)),
            Entry("FilesPreview","file",Preview)];
    }
    private void RefreshActions(){foreach(var entry in entries)entry.Command.RaiseCanExecuteChanged();PasteHere.RaiseCanExecuteChanged();CancelPending.RaiseCanExecuteChanged();UploadPicker.RaiseCanExecuteChanged();UploadFolder.RaiseCanExecuteChanged();OnPropertyChanged(nameof(RowActions));OnPropertyChanged(nameof(PendingCaption));OnPropertyChanged(nameof(PasteLabel));}
    /// <summary>Label for the pending copy or move command.</summary>
    public string PasteLabel=>DesktopText.Get(pending?.Copy==true?"FilesCopyHere":"FilesMoveHere");
    private void PickDestination(bool copy){pending=(Current.Account,Operands(),copy);RefreshActions();}
    private async Task<LiveItem?> Parent(Location loc){
        if(folderIds.TryGetValue(loc,out var id) && id!=null)return new(loc.Path,id);
        var reply=await host.Call(HostMethods.For<ItemStat>(),new ItemStat(loc.Account,Path:loc.Path));
        if(HostOutcomeText.Data<ItemMetadata>(reply) is not {IsFolder:true} folder){ErrorMessage=HostOutcomeText.Display(reply);return null;}
        return new(loc.Path,folder.Id);
    }
    private async Task Rename(){var row=Selected.Single();var account=Current.Account;var source=Operands()[0];var leaf=dialogs?.FileName(row.Name);
        if(string.IsNullOrWhiteSpace(leaf) || leaf==row.Name || !PathNames.IsSingleSegment(leaf))return;
        if(await Parent(new(account,row.Parent)) is {} parent)await RunAction(new ItemMove(account,[new(source,parent,leaf)]));}
    private async Task Paste(){if(pending is not {} p)return;var loc=Current;
        if(p.Items.Any(x=>PathNames.Same(x.Path,loc.Path)||PathNames.RelativeUnderDropboxRoot(x.Path,loc.Path)!=null))return;
        var moves=p.Items.Where(x=>!PathNames.Same(PathNames.Parent(x.Path),loc.Path)).ToArray();
        if(moves.Length<p.Items.Length)ErrorMessage=DesktopText.Format("FilesNoMove",p.Items.Length-moves.Length);
        if(moves.Length!=0 && await Parent(loc) is {} parent)await RunAction(new ItemMove(p.Account,moves.Select(x=>new MoveEntry(x,parent,PathNames.Name(x.Path))).ToArray(),p.Copy));
        pending=null;RefreshActions();}
    internal Task UploadPaths(string[] paths,Location loc)=>paths.Length==0 || loc.Account.Length==0 || Searching?Task.CompletedTask:
        RunAction(new ItemUpload(loc.Account,paths.Select(s=>new UploadEntry(s,PathNames.Child(loc.Path,Path.GetFileName(Path.TrimEndingDirectorySeparator(s))))).ToArray()));
    private Task Download(string? rev)=>dialogs?.PickFolder(null) is {} target?RunAction(new ItemDownload(Current.Account,Selected.Select(r=>new VersionItem(r.Path,rev)).ToArray(),target)):Task.CompletedTask;
    private Task Restore(string? rev)=>Confirm("FilesRestore","FilesRestoreQuestion",Selected.Count==1?Selected[0].Name:Selected.Count)?RunAction(new ItemRestore(Current.Account,Selected.Select(r=>new VersionItem(r.Path,rev)).ToArray())):Task.CompletedTask;
}
