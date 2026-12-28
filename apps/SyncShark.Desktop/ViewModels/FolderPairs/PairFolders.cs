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
    /// <summary>The root of the pair's Dropbox account, or nothing without an account.</summary>
    public FolderNode[] RemoteTree { get; private set; } = [];
    internal FolderSelection Selection { get; private set; }=new();
    internal FolderListings Listings { get; private set; }=new();
    /// <summary>Whether the picked folders share no folder that could be the pair's own.</summary>
    internal bool SelectionError { get; private set; }
    /// <summary>Whether the pair keeps its folders, but one only as the folder around its ticks. The next folder edit or Save lists the rest. All other ticks of a pair that keeps its folders are in its draft.</summary>
    internal bool ProjectUnchanged { get; set; }
    internal void NewListingSnapshot()=>Listings=new();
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
    internal void BuildTrees(PairDef? def) {
        NewListingSnapshot();
        LocalTree=def==null ? [] : DriveInfo.GetDrives().Select(d=>d.Name).Concat(def.LocalRoot.Length>0 && Path.GetPathRoot(def.LocalRoot) is {} volume ? [volume] : Array.Empty<string>()).Distinct(PathNames.Comparer).Select(volume=>new FolderNode(page,def,OptionKeys.LocalValue,volume,volume,true)).ToArray();
        RemoteTree=def is { ConnectionId.Length:>0 } ? [new(page,def,SetExclusion.Remote,FolderPicker.Location,FolderPicker.Location,true)] : [];
        PcBrowser?.Dispose(); PcBrowser=def==null?null:new(page,host,def,true); OnPropertyChanged(nameof(PcBrowser));
        Browser?.Dispose(); Browser=RemoteTree.Length==0 ? null : new(page,host,def!); OnPropertyChanged(nameof(Browser));
        OnPropertyChanged(nameof(LocalTree)); OnPropertyChanged(nameof(RemoteTree));
    }
    internal Action UndoFocusedTicks() {
        var owner=Selection; var before=page.Editing!; var projected=ProjectUnchanged; var invalid=SelectionError; var error=page.ErrorMessage;
        var undoChoices=Selection.UndoPoint(); var staged=draft.Staged.ToDictionary();
        return ()=>{
            if(!CurrentTree(owner) || page.Account!=before.ConnectionId) return;
            if(!page.Editable) NewListingSnapshot();
            undoChoices(); draft.RestoreStaged(staged); page.Define(before); ProjectUnchanged=projected; SelectionError=invalid; page.ErrorMessage=error; page.TicksChanged();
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
            : new(null,null,address.Trim('/'),true,def.ConnectionId);
        var children=new List<FolderChild>();
        void Add(FolderChild[] page) {
            if(page.Any(row=>row==null)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
            children.AddRange(FolderPicker.Listable(page));
        }
        var reply=await host.Stream(request,Add,default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        if(request.Account==null) Add(ApiExchange.Optional<FolderChild[]>(reply)??throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed))));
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
