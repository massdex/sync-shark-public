using Massdex.SyncShark.Desktop.Host;

using PathNames = SyncShark.Core.Contracts.PathNames;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private FolderSelection selection=new();
    private FolderListings listings=new();
    internal void NewListingSnapshot()=>listings=new();
    private bool selectionError, seeded, projectUnchanged;
    private void LoadTrees(PairInfo? pair) {
        selection=new(); projectUnchanged=false; seeded=false; selectionError=false;
        var def=moving??pair?.Definition;
        if(def!=null) { selection.Replace("local",def.LocalRoot); selection.Replace(SetExclusion.Remote,def.RemoteRoot); }
        BuildTrees(def);
    }
    /// <summary>The Dropbox browser shared by the inline tree and its focused window.</summary>
    public FolderTreeBrowser? Browser { get; private set; }
    /// <summary>Browse or filter folders already listed on this computer.</summary>
    public FolderTreeBrowser? PcBrowser {get;private set;}
    private void BuildTrees(PairDef? def) {
        listings=new();
        LocalTree=def==null ? [] : DriveInfo.GetDrives().Select(d=>d.Name).Concat(def.LocalRoot.Length>0 && Path.GetPathRoot(def.LocalRoot) is {} volume ? [volume] : Array.Empty<string>()).Distinct(PathNames.Comparer).Select(volume=>new FolderNode(this,def,"local",volume,volume,true)).ToArray();
        RemoteTree=def is { ConnectionId.Length:>0 } ? [new(this,def,SetExclusion.Remote,FolderPicker.Location,FolderPicker.Location,true)] : [];
        PcBrowser?.Dispose(); PcBrowser=def==null?null:new(this,host,def,true); OnPropertyChanged(nameof(PcBrowser));
        Browser?.Dispose(); Browser=RemoteTree.Length==0 ? null : new(this,host,def!); OnPropertyChanged(nameof(Browser));
        OnPropertyChanged(nameof(LocalTree)); OnPropertyChanged(nameof(RemoteTree));
    }
    internal Action UndoFocusedTicks() {
        var wasSeeded=seeded; var owner=selection; var before=Editing!; var projected=projectUnchanged; var invalid=selectionError; var error=ErrorMessage;
        var undoChoices=selection.UndoPoint(); var staged=folderDraft.Staged.ToDictionary();
        return ()=>{
            if(!CurrentTree(owner) || CurrentAccount!=before.ConnectionId) return;
            undoChoices(); folderDraft.RestoreStaged(staged); Define(before); seeded=wasSeeded; projectUnchanged=projected; selectionError=invalid; ErrorMessage=error; NotifyTicks();
        };
    }
    private static string Endpoint(PairDef pair,string side) => side=="local" ? pair.LocalRoot : pair.RemoteRoot;
    internal string? SavedPath(string side,string address) => Selected?.Definition is {} pair && !PairDraft.IsUnsaved(pair) && moving==null ? FolderSelection.Relative(side,Endpoint(pair,side),address) : null;
    internal bool? ExplorerTick(string side,string address,bool appeared) => !projectUnchanged && SavedPath(side,address) is {Length:>0} path ? Tick(Selected!.Definition,path,side,appeared) : selection.Tick(side,address);
    internal bool CurrentTree(FolderSelection owner) => ReferenceEquals(owner,selection);
    internal FolderSelection Selection=>selection;
    internal PairDef? Chosen=>Editing;
    internal string? CurrentAccount=>Editing?.ConnectionId;
    private void SeedChoices() {
        if(seeded || Selected?.Definition is not {} pair || PairDraft.IsUnsaved(pair)) return;
        seeded=true;
        selection.Load(pair);
    }
    private void PickRoot(string side,string address) { if(Editing is not {} def || !PairDraft.AccountEditable(def,Edited)) return; SeedChoices(); selection.PickRoot(side,address); UpdateRoots(def); }
    private void UpdateRoots(PairDef def) {
        try { var local=selection.Root("local"); var remote=selection.Root(SetExclusion.Remote); selectionError=false; var next=def with {LocalRoot=local,RemoteRoot=remote}; Define(next);
            projectUnchanged=Selected?.Definition is {} saved && !PairDraft.IsUnsaved(saved) && saved.SameEndpoints(next) && selection.Differs(saved); }
        catch(InvalidDataException ex) { selectionError=true; ErrorMessage=ex.Message; }
        NotifyTicks();
    }
    internal async Task ExplorerToggle(string side,string address,bool file,bool? tick,Func<bool> appeared) {
        if(Editing is not {} pair || !Editable) return;
        if(!projectUnchanged && SavedPath(side,address) is {Length:>0} path) { await Toggle(pair,side,path,appeared,tick); return; }
        if(file || !PairDraft.AccountEditable(pair,Edited)) return;
        SeedChoices(); selection.SetFolder(side,address,tick!=true); UpdateRoots(pair);
    }
    internal Task<FolderChild[]> Listing(string side,string address) {
        var def=Editing!; var path=SavedPath(side,address);
        return listings.Get(side,address,()=>Children(path!=null || side=="local"
            ? new(path!=null ? def.Id : null,side,path??address,Paged:true,SingleSide:true)
            : new(null,null,address.Trim('/'),true,def.ConnectionId)));
    }
    private async Task<FolderChild[]> Children(FolderChildren request) {
        var children=new List<FolderChild>();
        void Add(FolderChild[] page) {
            if(page.Any(row=>row==null)) throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed)));
            children.AddRange(FolderPicker.Listable(page));
        }
        var reply=await host.Stream(request,Add,default);
        if(!reply.IsOk()) throw new InvalidDataException(HostOutcomeText.Display(reply));
        if(request.Account==null) Add(ApiExchange.Optional<FolderChild[]>(reply)??throw new InvalidDataException(HostOutcomeText.Display(new(ApiResult.Malformed))));
        return children.ToArray();
    }
    internal bool Both(string side,string address) {
        if(Editing is not {} def || FolderSelection.Relative(side,Endpoint(def,side),address) is not {Length:>0} path) return false;
        var other=side=="local" ? SetExclusion.Remote : "local"; var root=Endpoint(def,other);
        return root.Length!=0 && listings.ContainsFolder(side,FolderSelection.Child(side,Endpoint(def,side),PathNames.Parent(path)),PathNames.Name(path)) && listings.ContainsFolder(other,FolderSelection.Child(other,root,PathNames.Parent(path)),PathNames.Name(path));
    }
    internal bool DraftBroken(string side,string address) => Editing is {} def && FolderSelection.Relative(side,Endpoint(def,side),address) is {} path && selection.Broken(path,def,true);
    internal async Task Counterpart(string side,string address) {
        if(Editing is not {} def || FolderSelection.Relative(side,Endpoint(def,side),address) is not {} path) return;
        var other=side=="local" ? SetExclusion.Remote : "local"; var root=Endpoint(def,other); if(root.Length==0) return;
        await Listing(other,FolderSelection.Child(other,root,path)); NotifyTicks();
    }
}
