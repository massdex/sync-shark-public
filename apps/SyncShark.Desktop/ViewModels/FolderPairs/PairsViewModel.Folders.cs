using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private readonly FolderDraft folderDraft=new();
    private PairDef? loadingPair;
    private Task rowsLoad=Task.CompletedTask;
    public IReadOnlyList<RuleRow> ExcludedPaths { get; private set; }=[];
    public bool LoadingExclusions { get; private set; }
    internal Task LoadExclusions() {
        var pair=Selected?.Definition; if(RulesLoaded(pair)) return rowsLoad;
        var rules=pair?.Rules.Shown;
        Folders.NewListingSnapshot(); folderDraft.Returned=new(PathNames.Comparer);
        loadingPair=pair; folderDraft.Load(new(PathNames.Comparer),new(PathNames.Comparer)); ExcludedPaths=[]; LoadingExclusions=rules?.Count>0;
        OnPropertyChanged(nameof(LoadingExclusions)); OnPropertyChanged(nameof(ExcludedPaths));
        return rowsLoad=Load();
        async Task Load() {
            if(pair==null || rules==null || rules.Count==0) { TicksChanged(); return; }
            var snapshot=await Task.Run(()=>{
                var index=FolderDraft.Index(rules);
                var service=ClientText.Service(pair);
                return (index.States,index.Below,Rows:index.Paths.Select(path=>new RuleRow(path,State(index.States[path],service).Text,
                    Command(()=>EditsAllowed && RulesLoaded(pair) ? SaveOnce(()=>folderDraft.Stage(path,Synced.Value)) : Task.CompletedTask),true)).ToList());
            });
            if(!RulesLoaded(pair)) return;
            folderDraft.Load(snapshot.States,snapshot.Below,pair.Rules.Removals); ExcludedPaths=snapshot.Rows; LoadingExclusions=false; OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(LoadingExclusions)); TicksChanged();
        }
    }
    internal bool RulesLoaded(PairDef? pair) => SamePairAsLoaded(loadingPair,pair);
    private static bool SamePairAsLoaded(PairDef? loaded,PairDef? pair) => loaded?.Id==pair?.Id && (pair==null || loaded!.SameEndpoints(pair) && loaded.Roots==pair.Roots && FolderListings.SameRules(loaded,pair));
    internal bool Appeared(string path) => folderDraft.Returned.Contains(path);
    internal bool Broken(PairDef pair,string path) => Selected?.Definition.Id==pair.Id && folderDraft.Broken(path,true);
    internal bool? Tick(PairDef pair,string path,string side,bool observedBoth=false) =>
        pair.Id!=Selected?.Definition.Id || LoadingExclusions ? null : folderDraft.Tick(path,side,observedBoth);
    internal async Task Toggle(PairDef pair,string side,string path,bool appeared,bool? displayedTick) {
        try {
            path=PathNames.NormalizeCommandPath(path);
            await SaveOnce(()=>folderDraft.Toggle(side,path,appeared,displayedTick));
        } catch(Exception e) when(e is ArgumentException or InvalidDataException) { ErrorMessage=HostOutcomeText.ForPair(pair.Name,Report(e)); }
    }
    // A cancelled window or a refresh can replace the listings while the pair still looks the same.
    private async Task<bool> StageTicks(PairDef pair,Action? edit) {
        var tree=Folders.Selection; var load=LoadExclusions(); var listings=Folders.Listings;
        bool Current() => Folders.CurrentTree(tree) && Folders.Listings==listings && moving==null &&
            Selected?.Definition is {} open && SamePairAsLoaded(pair,open);
        await load;
        if(!Current()) return false;
        if(Folders.ProjectUnchanged) {
            var staged=folderDraft.Copy();
            await tree.StageUnchanged(pair,staged,Folders.Listing);
            if(!Current()) return false;
            folderDraft.RestoreStaged(staged.Staged); Folders.ProjectUnchanged=false;
        }
        edit?.Invoke(); TicksChanged();
        return true;
    }
    /// <summary>Works out the ticks of the pair's own folders again, once the rules or the draft they come from changed.</summary>
    internal void TicksChanged() { Folders.ShowStates(); NotifyTicks(); }
    internal void NotifyTicks() { foreach(var root in Folders.LocalTree.Concat(Folders.RemoteTree).Concat(Folders.Browser?.Matches??[])) root.NotifyState(); EditsChanged(); }
    private void ClearFolderDraft() { folderDraft.Clear(); TicksChanged(); }
    private async Task<bool> SaveFolders(PairInfo pair) {
        if(folderDraft.Staged.Count==0) return true;
        var tree=Folders.Selection; var mapping=pair.Definition;
        bool Current() => Folders.CurrentTree(tree) && Editing is {} open && open.Id==mapping.Id && open.SameEndpoints(mapping) && open.Roots==mapping.Roots;
        var reply=await FolderSave.Confirm(host,dialogs,mapping.Id,[],mapping:mapping,folders:Folders,draft:folderDraft,current:Current);
        if(reply==null || !Current() || Selected is not {} editor) return false;
        ErrorMessage=HostOutcomeText.Failure(mapping.Name,reply);
        if(!reply.IsOk()) return false;
        // No proposed rows: Confirm did not call the host.
        if(ReferenceEquals(reply,ApiResult.Success)) { ClearFolderDraft(); return true; }
        if(ApiExchange.Optional<FolderStates>(reply) is not { Rules: not null, Rows.Count: > 0 } result) throw FolderChangeText.Unusable(ApiResult.Faults.Malformed);
        folderDraft.Clear();
        selected=editor with { Definition=editor.Definition with { Rules=result.Rules } };
        await LoadExclusions();
        if(!Current()) return false;
        // Refresh return observations for the branches that hold a saved folder.
        var saved=result.Rows.Select(r=>r.Path).ToHashSet(PathNames.Comparer);
        foreach(var branch in Loaded(Folders.LocalTree.Concat(Folders.RemoteTree)).Where(n=>n.Nodes.Any(c=>c!=null && saved.Contains(c.RelativePath))).ToArray()) await branch.Load.ExecuteAsync(this);
        if(!Current()) return false;
        TicksChanged(); return true;
    }
    private static IEnumerable<FolderNode> Loaded(IEnumerable<FolderNode?> nodes) => nodes.OfType<FolderNode>().SelectMany(n=>Loaded(n.Nodes).Prepend(n));
}
