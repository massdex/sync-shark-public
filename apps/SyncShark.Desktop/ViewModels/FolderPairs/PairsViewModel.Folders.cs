using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private readonly FolderDraft folderDraft=new();
    private IReadOnlyList<global::SyncShark.Core.Contracts.Exclusion>? loadingRules;
    private string? loadingPair;
    private Task rowsLoad=Task.CompletedTask;
    public IReadOnlyList<RuleRow> ExcludedPaths { get; private set; }=[];
    public bool LoadingExclusions { get; private set; }
    internal Task LoadExclusions() {
        var pair=Selected?.Definition; var rules=pair?.Rules.Exclusions;
        if(loadingPair==pair?.Id && ReferenceEquals(loadingRules,rules)) return rowsLoad;
        NewListingSnapshot();
        loadingPair=pair?.Id; loadingRules=rules; folderDraft.Load(new(PathNames.Comparer),new(PathNames.Comparer)); ExcludedPaths=[]; LoadingExclusions=rules?.Count>0;
        OnPropertyChanged(nameof(LoadingExclusions)); OnPropertyChanged(nameof(ExcludedPaths));
        return rowsLoad=Load();
        async Task Load() {
            if(pair==null || rules==null || rules.Count==0) return;
            var snapshot=await Task.Run(()=>{
                var index=FolderDraft.Index(rules);
                return (index.States,index.Below,Rows:index.Paths.Select(path=>new RuleRow(path,State(index.States[path]).Text,Command(()=>{ Stage(pair,path,Synced); NotifyTicks(); }),true)).ToList());
            });
            if(loadingPair!=pair.Id || !ReferenceEquals(loadingRules,rules)) return;
            folderDraft.Load(snapshot.States,snapshot.Below); ExcludedPaths=snapshot.Rows; LoadingExclusions=false; OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(LoadingExclusions)); NotifyTicks();
        }
    }
    internal bool Broken(PairDef pair,string path,bool listedNotSynced) => Selected?.Definition.Id==pair.Id && folderDraft.Broken(path,listedNotSynced);
    internal bool? Tick(PairDef pair,string path,string side,bool observedBoth=false) =>
        pair.Id!=Selected?.Definition.Id || LoadingExclusions ? null : folderDraft.Tick(path,side,observedBoth);
    internal Task Toggle(PairDef pair,string side,string path,Func<bool> appeared,bool? displayedTick) =>
        EditTick(pair,path,p=>folderDraft.Toggle(side,p,appeared(),displayedTick));
    internal Task SetIncluded(PairDef pair,string side,string path,bool included,bool observedBoth=false) =>
        EditTick(pair,path,p=>folderDraft.SetIncluded(side,p,included,observedBoth));
    private async Task EditTick(PairDef pair,string path,Action<string> edit) {
        try {
            path=PathNames.NormalizeCommandPath(path); await LoadExclusions(); if(moving!=null || Selected?.Definition is not {} current || current.Id!=pair.Id || !current.SameEndpoints(pair)) return;
            edit(path);
            NotifyTicks();
        } catch(Exception e) when(e is ArgumentException or InvalidDataException) { ErrorMessage=HostOutcomeText.ForPair(pair.Name,e.Message); }
    }
    private void Stage(PairDef pair,string path,Option state) {
        if(pair.Id==Selected?.Definition.Id) folderDraft.Stage(path,state.Value);
    }
    private void NotifyTicks() { foreach(var root in LocalTree.Concat(RemoteTree).Concat(Browser?.Matches??[])) root.NotifyState(); EditsChanged(); }
    private void ClearFolderDraft() { folderDraft.Clear(); NotifyTicks(); }
    private async Task<bool> SaveFolders(PairInfo pair) {
        if(folderDraft.Staged.Count==0) return true;
        var rows=folderDraft.Staged.Select(e=>new FolderChangeRow(e.Key,State(folderDraft.CurrentState(e.Key)),State(e.Value))).ToArray();
        var reply=await FolderSave.Confirm(host,dialogs,pair.Definition.Id,rows,mapping:pair.Definition,listings:listings);
        if(reply==null || Selected?.Definition.Id!=pair.Definition.Id) return false;
        ErrorMessage=HostOutcomeText.Failure(pair.Definition.Name,reply);
        if(!reply.IsOk()) return false;
        foreach(var row in rows) folderDraft.Unstage(row.Path);
        if(HostOutcomeText.Data<FolderStates>(reply)?.Rules is {} rules) selected=Selected with { Definition=Selected.Definition with { Rules=rules } };
        await LoadExclusions();
        // A loaded child keeps the status flag from its listing; relist the branches that hold a saved folder.
        var saved=rows.Select(r=>r.Path).ToHashSet(PathNames.Comparer);
        foreach(var branch in Loaded(LocalTree.Concat(RemoteTree)).Where(n=>n.Nodes.Any(c=>c!=null && saved.Contains(c.RelativePath))).ToArray()) await branch.Load.ExecuteAsync();
        NotifyTicks(); return true;
    }
    private static IEnumerable<FolderNode> Loaded(IEnumerable<FolderNode?> nodes) => nodes.OfType<FolderNode>().SelectMany(n=>Loaded(n.Nodes).Prepend(n));
}
