using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using OptionKeys = SyncShark.Cli.Shared.OptionKeys;
using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

/// <summary>The open pair's two folder trees: what they list, and which folders are picked or ticked in them.</summary>
public sealed class PairFolders : ObservableObject
{
    private readonly PairsViewModel page;
    private readonly IStructuredHost host;
    private readonly FolderDraft draft;
    internal PairFolders(PairsViewModel page,IStructuredHost host,FolderDraft draft) { this.page=page; this.host=host; this.draft=draft; }
    /// <summary>The drives of this PC, or nothing while no pair is open.</summary>
    public FolderNode[] LocalTree { get; private set; } = [];
    /// <summary>The root of the pair's Dropbox account, or its chosen Google Drive folder; nothing without either.</summary>
    public FolderNode[] RemoteTree { get; private set; } = [];
    internal FolderSelection Selection { get; private set; }=new();
    internal FolderListings Listings { get; private set; }=new();
    /// <summary>Whether the picked folders share no folder that could be the pair's own.</summary>
    internal bool SelectionError { get; private set; }
    /// <summary>Whether the pair keeps its folders, but one only as the folder around its ticks. The next folder edit or Save lists the rest. All other ticks of a pair that keeps its folders are in its draft.</summary>
    internal bool ProjectUnchanged { get; set; }
    internal void NewListingSnapshot()=>Listings=new();
    internal (string Id,string Name)? Chosen { get; set; }
    /// <summary>The pair's cloud folder as shown: its Dropbox path, or the name of its Google Drive folder once it was chosen here or Google told it.</summary>
    internal string RemoteName(PairDef pair) =>
        pair.RemoteRootId is not {} id ? pair.RemoteRoot
        : Chosen is {} folder && folder.Id==id ? folder.Name
        : ClientText.Get(ClientKey.GoogleDrive);
    // Questions identify both the folder and the account, even when their names are not unique.
    internal static PairDef Named(PairDef pair,IReadOnlyDictionary<string,string>? names,PairFolders? folders=null) =>
        pair.RemoteRootId==null ? pair : pair with {RemoteRoot=Cloud(pair,names,folders)};
    internal static string Cloud(PairDef pair,IReadOnlyDictionary<string,string>? names,PairFolders? folders=null) =>
        string.Join(Environment.NewLine,pair.RemoteRootId is {} id
            ? ClientText.Format(ClientKey.DeviceDetail,folders?.RemoteName(pair) ?? ClientText.Get(ClientKey.GoogleDrive),id)
            : pair.RemoteRoot,AccountName.Full(names,pair));
    /// <summary>The service of the account in the editor.</summary>
    private ClientKey Service => page.Editing is {} pair ? ClientText.Service(pair) : ClientKey.Dropbox;
    /// <summary>Whether the pair can have online-only files, which is all that the storage tab is about; a Google Drive pair cannot.</summary>
    public bool OnlineOnly => Service!=ClientKey.GoogleDrive;
    /// <summary>The heading of the cloud tree.</summary>
    public string Heading => ClientText.Get(Service);
    /// <summary>The heading of the larger window of the cloud tree.</summary>
    public string BrowserTitle => ClientText.Get(Service==ClientKey.GoogleDrive ? ClientKey.ChooseDriveFolder : ClientKey.DropboxFolderBrowserTitle);
    /// <summary>What the cloud tree and the button of its larger window are for.</summary>
    public string BrowserLabel => ClientText.Get(Service==ClientKey.GoogleDrive ? ClientKey.ChooseDriveFolder : ClientKey.DropboxFolderBrowser);
    /// <summary>Takes a folder of the open pair's Google Drive account as its cloud folder. False, with nothing changed, when that account is no longer the chosen one or the folders cannot change now.</summary>
    internal bool ChooseDriveFolder(string account,string id,string name) {
        if(page.Editing is not {} def || !page.Editable || def.ConnectionId!=account || Service!=ClientKey.GoogleDrive || !RootsEditable(def,page.Edited)) return false;
        Chosen=(id,name);
        SeedChoices();
        var next=PairDraft.WithDriveFolder(def,id);
        page.Define(next);
        if(def.RemoteRootId==id) BuildTrees(next); // The same folder again: only its name can be new.
        page.TicksChanged();
        return true;
    }
    internal void LoadTrees(PairDef? def) {
        Selection=new(); ProjectUnchanged=false; SelectionError=false;
        if(def!=null) { Selection.Replace(OptionKeys.LocalValue,def.LocalRoot); Selection.Replace(SetExclusion.Remote,def.RemoteRoot); }
        if(ReferenceEquals(def,page.Selected?.Definition)) ShowStates();
        BuildTrees(def);
    }
    /// <summary>The Dropbox browser shared by the inline tree and its focused window.</summary>
    public FolderTreeBrowser? Browser { get; private set; }
    /// <summary>Browse or filter folders already listed on this computer.</summary>
    public FolderTreeBrowser? PcBrowser {get;private set;}
    /// <summary>The account chooser replaces the tree until a folder is chosen or the user cancels.</summary>
    public Connections.DriveFolderPicker? Picker { get; private set; }
    /// <summary>Only one of the tree and the chooser is shown.</summary>
    public bool Choosing => Picker != null;
    internal void ClosePicker()
    {
        if (Picker == null) return;
        Picker.Cancel();
        Picker = null;
        OnPropertyChanged(nameof(Picker));
        OnPropertyChanged(nameof(Choosing));
    }
    internal void BrowseDrive()
    {
        if (Choosing || page.Editing is not { ConnectionId.Length: > 0 } pair || !RootsEditable(pair, page.Edited)) return;
        Picker = new(host, pair.ConnectionId, ClosePicker, ChooseDriveFolder);
        OnPropertyChanged(nameof(Picker));
        OnPropertyChanged(nameof(Choosing));
        _ = Picker.Load(ClientKey.ChooseDriveFolder);
    }
    internal void BuildTrees(PairDef? def) {
        ClosePicker();
        NewListingSnapshot();
        LocalTree=def==null ? [] : DriveInfo.GetDrives().Select(d=>d.Name).Concat(def.LocalRoot.Length>0 && Path.GetPathRoot(def.LocalRoot) is {} volume ? [volume] : Array.Empty<string>()).Distinct(PathNames.Comparer).Select(volume=>new FolderNode(page,def,OptionKeys.LocalValue,volume,volume,true)).ToArray();
        foreach(var name in new[] {nameof(OnlineOnly),nameof(Heading),nameof(BrowserTitle),nameof(BrowserLabel)}) OnPropertyChanged(name);
        var drive=Service==ClientKey.GoogleDrive;
        RemoteTree=def is not { ConnectionId.Length:>0 } || drive && def.RemoteRootId==null ? [] : [new(page,def,SetExclusion.Remote,FolderPicker.Location,drive ? RemoteName(def) : FolderPicker.Location,true)];
        PcBrowser?.Dispose(); PcBrowser=def==null?null:new(page,host,def,true); OnPropertyChanged(nameof(PcBrowser));
        Browser?.Dispose(); Browser=RemoteTree.Length==0 ? null : new(page,host,def!); OnPropertyChanged(nameof(Browser));
        OnPropertyChanged(nameof(LocalTree));
        OnPropertyChanged(nameof(RemoteTree));
        if (drive && def?.RemoteRootId == null) BrowseDrive();
        else if (drive && Browser != null && !PairDraft.IsUnsaved(def!) && Chosen?.Id != def!.RemoteRootId) _ = Browser.ReadName();
    }
    internal Action UndoFocusedTicks() {
        var owner=Selection; var before=page.Editing!; var projected=ProjectUnchanged; var invalid=SelectionError; var error=page.ErrorMessage;
        var undoChoices=Selection.UndoPoint(); var staged=draft.Staged.ToDictionary();
        var choices=page.EditorChoices;
        return ()=>{
            if(!CurrentTree(owner) || page.Account!=before.ConnectionId) return;
            if(!page.Editable) NewListingSnapshot();
            undoChoices();
            draft.RestoreStaged(staged);
            page.Define(before,choices);
            ProjectUnchanged=projected; SelectionError=invalid; page.ErrorMessage=error; page.TicksChanged();
        };
    }
    private static string Endpoint(PairDef pair,string side) => side==OptionKeys.LocalValue ? pair.LocalRoot : pair.RemoteRoot;
    private static (string Side,string Root) Opposite(PairDef pair,string side) { var other=side==OptionKeys.LocalValue ? SetExclusion.Remote : OptionKeys.LocalValue; return (other,Endpoint(pair,other)); }
    // Inside the pair as saved; while its folders are being changed, no address is.
    internal string? SavedPath(string side,string address) => SavedPair is {} pair ? FolderSelection.Relative(side,Endpoint(pair,side),address) : null;
    private PairDef? SavedPair => page.Selected?.Definition is {} pair && !PairDraft.IsUnsaved(pair) && ReferenceEquals(page.Editing,pair) ? pair : null;
    // A pair that keeps its folders has one draft, their states: the ticks that the top row shows, and that a click on it changes, are made from it.
    private PairDef? FromStates => ProjectUnchanged || SelectionError ? null : SavedPair;
    internal bool? ExplorerTick(string side,string address,bool appeared) => !ProjectUnchanged && SavedPath(side,address) is {Length:>0} path ? page.Tick(page.Selected!.Definition,path,side,appeared) : Selection.Tick(side,address);
    internal bool CurrentTree(FolderSelection owner) => ReferenceEquals(owner,Selection);
    private bool Loaded(PairDef pair) => !page.LoadingExclusions && page.RulesLoaded(pair);
    // After a change of the states: the stored rules or the draft over them.
    internal void ShowStates() { if(FromStates is {} pair && Loaded(pair)) Selection.Load(pair,page.ExcludedPaths.Select(rule=>rule.Title),draft); }
    // Before a change of the folders while the page still reads the pair's rules: straight from those.
    internal void SeedChoices() { if(FromStates is {} pair && !Loaded(pair)) Selection.Load(pair); }
    internal void PickRoot(string side,string address) { if(page.Editing is not {} def || !RootsEditable(def,page.Edited)) return; SeedChoices(); Selection.PickRoot(side,address); UpdateRoots(def); }
    // Whether the pair's folders can change now; the reason is shown when they cannot.
    private bool RootsEditable(PairDef pair,bool edited) {
        if(PairDraft.AccountEditable(pair,edited)) return true;
        page.ErrorMessage=PairDraft.AccountTip(pair,false); return false;
    }
    private void UpdateRoots(PairDef def) {
        try { var local=Selection.Root(OptionKeys.LocalValue); var remote=Selection.Root(SetExclusion.Remote); SelectionError=false; var next=def with {LocalRoot=local,RemoteRoot=remote}; page.Define(next);
            var kept=page.Selected?.Definition is {} saved && !PairDraft.IsUnsaved(saved) && saved.SameEndpoints(next) ? saved : null;
            ProjectUnchanged=kept!=null && (Loaded(kept) ? !Selection.StageTicked(kept,draft) : Selection.Differs(kept));
            if(kept==null || ProjectUnchanged) draft.Clear(); } // These ticks are in the selection alone.
        catch(InvalidDataException ex) { SelectionError=true; page.ErrorMessage=ex.Message; }
        page.NotifyTicks();
    }
    internal async Task ExplorerToggle(string side,string address,bool? tick,Func<bool> appeared) {
        if(page.Editing is not {} pair || !page.Editable) return;
        var saved=SavedPath(side,address);
        if(saved is {Length:>0}) { await page.Toggle(pair,side,saved,appeared(),tick); return; }
        if(FromStates!=null) {
            var open=Selection; await page.LoadExclusions();
            if(!CurrentTree(open) || page.Editing is not {} now || now.Id!=pair.Id || !now.SameEndpoints(pair) || !page.Editable) return;
            pair=now;
        }
        // The unsaved ticks in the pair's own folder are in the selection that a click on it changes, so they do not lock it as other edits do.
        if(!RootsEditable(pair,saved!=null ? page.Edits(0) : page.Edited)) return;
        Selection.SetFolder(side,address,tick!=true); UpdateRoots(pair);
    }
    internal Task<FolderChild[]> Listing(string side,string address) => Listings.Get(side,address,()=>Children(side,address));
    private async Task<FolderChild[]> Children(string side,string address) {
        var def=page.Editing!; var parent=SavedPath(side,address); var returned=draft.Returned; var listings=Listings;
        FolderChildren request=parent!=null || side==OptionKeys.LocalValue
            ? new(parent!=null ? def.Id : null,side,parent??address,Paged:true,SingleSide:true)
            : def.RemoteRootId!=null ? new(null,side,address.Trim('/'),Paged:true,Account:def.ConnectionId,SingleSide:true,ParentId:def.RemoteRootId)
            : new(null,null,address.Trim('/'),true,def.ConnectionId);
        var children=new List<FolderChild>();
        void Add(FolderChild[] page) {
            if(page.Any(row=>row==null)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
            children.AddRange(FolderPicker.Listable(page));
        }
        var reply=await host.Stream(request,Add,default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        if(request.Side!=null) Add(ApiExchange.Optional<FolderChild[]>(reply)??throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed))));
        // Publish only a complete pair listing, against the rules it started under.
        HashSet<string>? removing=null;
        if(parent!=null && ReferenceEquals(Listings,listings)) foreach(var row in children) if(row.IsFolder) {
            var path=PathNames.Child(parent,row.Name);
            if(row.Appeared && !(removing??=def.Rules.Removals.Select(r=>r.Path).ToHashSet(PathNames.Comparer)).Contains(path)) returned.Add(path); else returned.Remove(path);
        }
        return children.ToArray();
    }
    internal bool Both(string side,string address) {
        if(page.Editing is not {} def || FolderSelection.Relative(side,Endpoint(def,side),address) is not {Length:>0} path) return false;
        var (other,root)=Opposite(def,side);
        return root.Length!=0 && Listings.ContainsFolder(side,FolderSelection.Child(side,Endpoint(def,side),PathNames.Parent(path)),PathNames.Name(path)) && Listings.ContainsFolder(other,FolderSelection.Child(other,root,PathNames.Parent(path)),PathNames.Name(path));
    }
    internal bool DraftBroken(string side,string address) => page.Editing is {} def && FolderSelection.Relative(side,Endpoint(def,side),address) is {} path && Selection.Broken(path,def,true);
    internal async Task Counterpart(string side,string address) {
        if(page.Editing is not {} def || FolderSelection.Relative(side,Endpoint(def,side),address) is not {} path) return;
        var (other,root)=Opposite(def,side); if(root.Length==0) return;
        try { await Listing(other,FolderSelection.Child(other,root,path)); }
        // The other side reports its own errors; redraw even if only the first listing succeeded.
        catch(Exception e) when(e is not OutOfMemoryException) { page.Report(e); }
        page.NotifyTicks();
    }
}
