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
        Folders.NewListingSnapshot();
        loadingPair=pair; folderDraft.Load(new(PathNames.Comparer),new(PathNames.Comparer)); ExcludedPaths=[]; LoadingExclusions=rules?.Count>0;
        OnPropertyChanged(nameof(LoadingExclusions)); OnPropertyChanged(nameof(ExcludedPaths));
        return rowsLoad=Load();
        async Task Load() {
            if(pair==null || rules==null || rules.Count==0) { TicksChanged(); return; }
            var snapshot=await Task.Run(()=>{
                var index=FolderDraft.Index(rules);
                return (index.States,index.Below,Rows:index.Paths.Select(path=>new RuleRow(path,State(index.States[path]).Text,Command(()=>{ Stage(pair,path,Synced); TicksChanged(); }),true)).ToList());
            });
            if(!RulesLoaded(pair)) return;
            folderDraft.Load(snapshot.States,snapshot.Below,pair.Rules.Removals); ExcludedPaths=snapshot.Rows; LoadingExclusions=false; OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(LoadingExclusions)); TicksChanged();
        }
    }
    internal bool RulesLoaded(PairDef? pair) => loadingPair?.Id==pair?.Id && (pair==null || FolderListings.SameRules(loadingPair,pair));
    internal bool Broken(PairDef pair,string path) => Selected?.Definition.Id==pair.Id && folderDraft.Broken(path,true);
    internal bool? Tick(PairDef pair,string path,string side,bool observedBoth=false) =>
        pair.Id!=Selected?.Definition.Id || LoadingExclusions ? null : folderDraft.Tick(path,side,observedBoth);
    internal async Task Toggle(PairDef pair,string side,string path,Func<bool> appeared,bool? displayedTick) {
        try {
            path=PathNames.NormalizeCommandPath(path); await LoadExclusions(); if(moving!=null || Selected?.Definition is not {} current || current.Id!=pair.Id || !current.SameEndpoints(pair)) return;
            folderDraft.Toggle(side,path,appeared(),displayedTick);
            TicksChanged();
        } catch(Exception e) when(e is ArgumentException or InvalidDataException) { ErrorMessage=HostOutcomeText.ForPair(pair.Name,Report(e)); }
    }
    private void Stage(PairDef pair,string path,Option state) {
        if(pair.Id==Selected?.Definition.Id) folderDraft.Stage(path,state.Value);
    }
    /// <summary>Works out the ticks of the pair's own folders again, once the rules or the draft they come from changed.</summary>
    internal void TicksChanged() { Folders.ShowStates(); NotifyTicks(); }
    internal void NotifyTicks() { foreach(var root in Folders.LocalTree.Concat(Folders.RemoteTree).Concat(Folders.Browser?.Matches??[])) root.NotifyState(); EditsChanged(); }
    private void ClearFolderDraft() { folderDraft.Clear(); TicksChanged(); }
    private async Task<bool> SaveFolders(PairInfo pair) {
        if(folderDraft.Staged.Count==0) return true;
        var rows=(await folderDraft.Rows(pair.Definition,Folders.Listing)).Select(e=>new FolderChangeRow(e.Key,State(folderDraft.CurrentState(e.Key)),State(e.Value))).ToArray();
        if(rows.Length==0) { TicksChanged(); return true; } // Every tick is what the folders have already.
        var reply=await FolderSave.Confirm(host,dialogs,pair.Definition.Id,rows,mapping:pair.Definition,listings:Folders.Listings);
        if(reply==null || Selected?.Definition.Id!=pair.Definition.Id) return false;
        ErrorMessage=HostOutcomeText.Failure(pair.Definition.Name,reply);
        if(!reply.IsOk()) return false;
        foreach(var row in rows) folderDraft.Unstage(row.Path);
        if(ApiExchange.Optional<FolderStates>(reply)?.Rules is {} rules) selected=Selected with { Definition=Selected.Definition with { Rules=rules } };
        await LoadExclusions();
        // A loaded child keeps the status flag from its listing; relist the branches that hold a saved folder.
        var saved=rows.Select(r=>r.Path).ToHashSet(PathNames.Comparer);
        foreach(var branch in Loaded(Folders.LocalTree.Concat(Folders.RemoteTree)).Where(n=>n.Nodes.Any(c=>c!=null && saved.Contains(c.RelativePath))).ToArray()) await branch.Load.ExecuteAsync(this);
        TicksChanged(); return true;
    }
    private static IEnumerable<FolderNode> Loaded(IEnumerable<FolderNode?> nodes) => nodes.OfType<FolderNode>().SelectMany(n=>Loaded(n.Nodes).Prepend(n));
}
