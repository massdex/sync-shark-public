using Massdex.SyncShark.Desktop.Text;
using PathNames = SyncShark.Core.Contracts.PathNames;
using static Massdex.SyncShark.Desktop.ViewModels.FolderPairs.FolderChangeRow;

namespace Massdex.SyncShark.Desktop.ViewModels.FolderPairs;

public sealed partial class PairsViewModel
{
    private readonly Dictionary<string,Option> folderDraft=new(PathNames.Comparer);
    private Dictionary<string,Option> stored=new(PathNames.Comparer);
    private Dictionary<string,int> below=new(PathNames.Comparer);
    private IReadOnlyList<global::SyncShark.Core.Contracts.Exclusion>? loadingRules;
    private string? loadingPair;
    private Task rowsLoad=Task.CompletedTask;
    public IReadOnlyList<RuleRow> ExcludedPaths { get; private set; }=[];
    public bool LoadingExclusions { get; private set; }
    internal Task LoadExclusions() {
        var pair=Selected?.Definition; var rules=pair?.Rules.Exclusions;
        if(loadingPair==pair?.Id && ReferenceEquals(loadingRules,rules)) return rowsLoad;
        loadingPair=pair?.Id; loadingRules=rules; stored=new(PathNames.Comparer); below=new(PathNames.Comparer); ExcludedPaths=[]; LoadingExclusions=rules?.Count>0;
        OnPropertyChanged(nameof(LoadingExclusions)); OnPropertyChanged(nameof(ExcludedPaths));
        return rowsLoad=Load();
        async Task Load() {
            if(pair==null || rules==null || rules.Count==0) return;
            var snapshot=await Task.Run(()=>{
                var states=new Dictionary<string,Option>(PathNames.Comparer); var descendants=new Dictionary<string,int>(PathNames.Comparer); var rows=new List<RuleRow>();
                foreach(var rule in rules) {
                    var state=Stored(rule); if(!states.TryAdd(rule.Path,state)) continue;
                    foreach(var parent in PathNames.Ancestors(rule.Path)) descendants[parent]=descendants.GetValueOrDefault(parent)+1;
                    rows.Add(new(rule.Path,state.Text,Command(()=>{ Stage(pair,rule.Path,Synced); NotifyTicks(); }),true));
                }
                descendants[""]=states.Count; return (states,descendants,rows);
            });
            if(loadingPair!=pair.Id || !ReferenceEquals(loadingRules,rules)) return;
            stored=snapshot.states; below=snapshot.descendants; ExcludedPaths=snapshot.rows; LoadingExclusions=false; OnPropertyChanged(nameof(ExcludedPaths)); OnPropertyChanged(nameof(LoadingExclusions)); NotifyTicks();
        }
    }
    private static Option Stored(global::SyncShark.Core.Contracts.Exclusion rule) => rule.Kept switch { global::SyncShark.Core.Contracts.Kept.Remote=>Dropbox, global::SyncShark.Core.Contracts.Kept.Local=>Pc, _=>Both };
    internal bool HasRule(PairDef pair,string path) => Selected?.Definition.Id==pair.Id && stored.ContainsKey(path);
    private Option CurrentState(string path) {
        foreach(var parent in PathNames.Ancestors(path).Prepend(path)) if(stored.TryGetValue(parent,out var state)) return state;
        return Synced;
    }
    private Option BeforeDraft(string path) {
        if(stored.TryGetValue(path,out var own)) return own;
        foreach(var parent in PathNames.Ancestors(path)) {
            if(folderDraft.TryGetValue(parent,out var proposed)) return proposed;
            if(stored.TryGetValue(parent,out var inherited)) return inherited;
        }
        return Synced;
    }
    private static bool SideTick(Option state,Option side)=>state!=Both && state!=side;
    internal bool? Tick(PairDef pair,string path,string side,bool observedBoth=false) {
        if(pair.Id!=Selected?.Definition.Id || LoadingExclusions) return null;
        var key=PathNames.Key(path); var descendants=below.GetValueOrDefault(path);
        foreach(var (child,target) in folderDraft) if(path.Length==0 || PathNames.IsUnderKey(PathNames.Key(child),key)) {
            if(target==Synced && stored.ContainsKey(child)) descendants--;
            else if(target!=Synced || CurrentState(child)!=Synced) descendants++;
        }
        foreach(var parent in PathNames.Ancestors(path).Prepend(path)) {
            if(folderDraft.TryGetValue(parent,out var target)) {
                if(target!=Synced) return SideTick(target,side=="local"?Pc:Dropbox);
                return descendants>0 ? null : true;
            }
            if(stored.TryGetValue(parent,out var saved)) return folderDraft.Keys.Any(p=>PathNames.IsUnderKey(PathNames.Key(p),key)) ? null :
                !observedBoth && SideTick(saved,side=="local"?Pc:Dropbox);
        }
        return descendants>0 ? null : true;
    }
    internal async Task SetIncluded(PairDef pair,string side,string path,bool included,bool observedBoth=false) {
        try {
            path=PathNames.NormalizeCommandPath(path); await LoadExclusions(); if(Selected?.Definition.Id!=pair.Id) return;
            var kept=side=="local"?Pc:Dropbox; var other=kept==Pc?Dropbox:Pc;
            var from=folderDraft.GetValueOrDefault(path);
            if(included && from==null && BeforeDraft(path)==Synced) {
                var key=PathNames.Key(path);
                foreach(var child in stored.Keys.Concat(folderDraft.Keys).Distinct(PathNames.Comparer).Where(p=>PathNames.IsUnderKey(PathNames.Key(p),key)).ToArray()) Stage(pair,child,Synced);
            } else {
                // A child without its own rule rejoins its excluded parent range. An explicit rule edits the two ticks.
                var prior=from ?? (observedBoth ? Both : stored.GetValueOrDefault(path)) ?? Synced;
                bool otherTick=SideTick(prior,other);
                Stage(pair,path,included ? otherTick ? Synced : other : otherTick ? kept : Both,observedBoth);
            }
            NotifyTicks();
        } catch(Exception e) when(e is ArgumentException or InvalidDataException) { Output=HostOutcomeText.ForPair(pair.Name,e.Message); }
    }
    private void Stage(PairDef pair,string path,Option state,bool observedBoth=false) {
        if(pair.Id!=Selected?.Definition.Id || path.Length==0) return;
        if(state==Pc || state==Dropbox) {
            var key=PathNames.Key(path);
            foreach(var child in folderDraft.Keys.Where(p=>PathNames.IsUnderKey(PathNames.Key(p),key)).ToArray()) folderDraft.Remove(child);
        }
        if((observedBoth ? Both : BeforeDraft(path))==state) folderDraft.Remove(path); else folderDraft[path]=state;
    }
    private void NotifyTicks() { foreach(var root in LocalTree.Concat(RemoteTree)) root.NotifyState(); }
    private void ClearFolderDraft() { folderDraft.Clear(); NotifyTicks(); }
    private async Task<bool> SaveFolders(PairInfo pair) {
        if(folderDraft.Count==0) return true;
        var rows=folderDraft.Select(e=>new FolderChangeRow(e.Key,CurrentState(e.Key),e.Value)).ToArray();
        var reply=await FolderSave.Confirm(host,dialogs,pair.Definition.Id,rows);
        if(reply==null || Selected?.Definition.Id!=pair.Definition.Id) return false;
        Output=HostOutcomeText.ForPair(pair.Definition.Name,reply);
        if(!reply.IsOk()) return false;
        foreach(var row in rows) folderDraft.Remove(row.Path);
        if(HostOutcomeText.Data<FolderStates>(reply)?.Rules is {} rules) selected=Selected with { Definition=Selected.Definition with { Rules=rules } };
        await LoadExclusions();
        // A loaded child keeps the status flag from its listing; relist the branches that hold a saved folder.
        var saved=rows.Select(r=>r.Path).ToHashSet(PathNames.Comparer);
        foreach(var branch in Loaded(LocalTree.Concat(RemoteTree)).Where(n=>n.Nodes.Any(c=>c!=null && saved.Contains(c.RelativePath))).ToArray()) await branch.Load.ExecuteAsync();
        NotifyTicks(); return true;
    }
    private static IEnumerable<FolderNode> Loaded(IEnumerable<FolderNode?> nodes) => nodes.OfType<FolderNode>().SelectMany(n=>Loaded(n.Nodes).Prepend(n));
}
