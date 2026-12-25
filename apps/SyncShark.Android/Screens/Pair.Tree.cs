using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly FolderSelection selection=new();
    private bool projectUnchanged;
    private static string Endpoint(PairDef p,string side)=>side==OptionKeys.LocalValue?p.LocalRoot:p.RemoteRoot;
    private PairDef? listedPair;
    private readonly HashSet<string> leaving = new(PathNames.Comparer); // Folders whose copy on the phone is being removed now.
    private void ChangeAccount(string account) { treeFocus.Remove(SetExclusion.Remote); projectUnchanged=false; selection.Replace(SetExclusion.Remote,""); draft=PairDraft.WithAccount(draft,account); InvalidateFolders(); }
    private void DeriveRoots() { draft=draft with { LocalRoot=selection.Root(OptionKeys.LocalValue),RemoteRoot=selection.Root(SetExclusion.Remote) }; projectUnchanged=!Fresh && !Moving && selection.Differs(saved); }
    private string? SavedPath(string side,string path)=> Fresh || Moving ? null : FolderSelection.Relative(side,Endpoint(saved,side),path);
    private void RestoreSelection(Bundle? state) {
        if(FromStates) return; // ShowStates makes them, once the rules are loaded.
        if(FolderSides.Any(side=>state?.GetStringArray(side+".picks")==null)) selection.Load(saved);
        foreach(var side in FolderSides) {
            if(state?.GetStringArray(side+".picks") is not {} picks) continue;
            selection.Replace(side,""); var holes=state.GetStringArray(side+".holes")??[];
            var included=picks.ToHashSet(PathNames.Comparer);
            foreach(var path in picks.Concat(holes).OrderBy(x=>x.Length)) selection.SetFolder(side,path,included.Contains(path));
        }
    }
    // A pair that keeps its folders has one draft, the states in folders; the ticks on the chosen folders are made from it. Ticks that change the folders, or are not staged yet, are the draft themselves.
    private bool FromStates => !Fresh && !Moving && !projectUnchanged;
    private IEnumerable<string> DraftPaths => saved.Rules.Shown.Select(r=>r.Path).Union(folders.Staged.Keys,PathNames.Comparer);
    private void ShowStates() {
        if(!FromStates) return;
        var rules=DraftPaths.SelectMany(path=>{ var state=folders.Outcome(path); return Enum.GetValues<Kept>().Select(kept=>new Exclusion(path,kept)).Where(rule=>FolderDraft.StoredState(rule)==state); });
        selection.Load(saved with {Rules=saved.Rules with {Exclusions=[..rules],Removals=[]}});
    }
    /// <summary>Makes the ticks of a pair that keeps its folders into states, before a list or a Save uses those.</summary>
    private async Task StageTicks() { if(!projectUnchanged) return; await selection.StageUnchanged(saved,folders,List); projectUnchanged=false; ShowStates(); }
    // The pair as the page's own list has it, which can be newer than the draft's.
    private PairDef Current => ui.Pairs.FirstOrDefault(p => p.Definition.Id == saved.Id)?.Definition ?? saved;
    internal void ObserveRules(bool changed = false) {
        if (saved == null || Fresh) return;
        var watched = ui.Pairs.FirstOrDefault(p => p.Definition.Id == saved.Id)?.Definition;
        var current = watched != null && SavedAs(watched) ? saved : null;
        if (!changed && ReferenceEquals(listedPair,current)) return;
        listedPair=current; InvalidateFolders();
    }
    // The stored lists, not what the trees show: a removal that starts or ends changes what the folders hold, though it shows the same.
    private bool SavedAs(PairDef now) => saved.SameEndpoints(now) && saved.Rules.Exclusions.SequenceEqual(now.Rules.Exclusions) && saved.Rules.Removals.SequenceEqual(now.Rules.Removals);
    // A rule changed elsewhere since the row was drawn: the tap is staged over the rules the pair has now.
    private void UseCurrentRules() {
        if(ui.Pairs.FirstOrDefault(p=>p.Definition.Id==saved.Id)?.Definition is not {} now || !saved.SameEndpoints(now) || SavedAs(now)) return;
        saved=saved with {Rules=saved.Rules with {Exclusions=now.Rules.Exclusions,Removals=now.Rules.Removals}};
        LoadRules(); ObserveRules();
    }
    private void LoadRules() { var index=FolderDraft.Index(saved.Rules.Shown); folders.Load(index.States,index.Below,saved.Rules.Removals); leaving.Clear(); leaving.UnionWith(saved.Rules.Removals.Where(r=>r.Started && r.Side==Side.Local).Select(r=>r.Path)); ShowStates(); }
    /// <summary>A state that is chosen and not saved yet. A folder that stays on the phone also says where it goes, once its other copy was <paramref name="seen"/>.</summary>
    internal static string Planned(string state,bool seen) => state switch {
        FolderStateChange.Synced => ClientText.Get(ClientKey.WillSync), FolderStateChange.NotSynced => ClientText.Get(ClientKey.WillNotSync),
        FolderStateChange.PcOnly => seen ? ClientText.Format(ClientKey.StaysOnDevice,DeviceWords.Device)+"\n"+ClientText.Get(ClientKey.WillBeRemovedFromDropbox) : ClientText.Format(ClientKey.WillStayOnDevice,DeviceWords.Device),
        _ => FolderChangeText.StateName(state,DeviceWords.Device) };

    private FolderRow FolderModel(string side,string path,FolderChild child,Action refresh)
    {
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        var within=FolderSelection.Relative(side,Endpoint(draft,side),path);
        string? Ruled()=>!projectUnchanged && SavedPath(side,path) is {Length:>0} own ? own : null; var rel=Ruled();
        var tick=rel!=null?folders.Tick(rel,side,child.Appeared):selection.Tick(side,path);
        var opposite=Endpoint(draft,other);
        var state=rel!=null?folders.Displayed(rel,child.Appeared,saved,listings):selection.Outcome(within,draft,listings);
        bool both=child.NotSynced==true || within is {Length:>0} && opposite.Length!=0 && listings.ContainsFolder(other,FolderSelection.Child(other,opposite,PathNames.Parent(within)),PathNames.Name(within));
        bool broken=child.IsFolder && within is {Length:>0} && (rel!=null?folders.Broken(rel,both):selection.Broken(within,draft,both));
        // A copy that appeared beside its rule shows another state than the rule, but no Save changes it: it does not count here.
        bool planned=rel==null || folders.Staged.ContainsKey(rel) || (child.Appeared?folders.Displayed(rel,false,saved,listings):state)!=folders.CurrentState(rel);
        var detail=tick==null || state==null && within!=null && opposite.Length!=0 ? ui.GetString(Resource.String.editor_mixed_folders) : state==null?null
            : planned ? Planned(state,both) : rel!=null && leaving.Contains(rel) ? ClientText.Format(ClientKey.StillBeingRemoved,DeviceWords.Device) : FolderChangeText.StateName(state,DeviceWords.Device);
        var listed=listedPair;
        return new(detail,tick,broken,rel!=null || child.IsFolder && PairDraft.AccountEditable(saved,Edited) ? Toggle : null);
        // The row can be older than the draft: what the tap changes is asked at the tap, its direction is the tick the user saw.
        void Toggle() {
            var now=Ruled(); bool locked=now==null && !(child.IsFolder && PairDraft.AccountEditable(saved,Edited));
            if(now!=null) {
                UseCurrentRules();
                bool observed=child.Appeared && FolderListings.SameRules(listed,saved);
                folders.Toggle(side,now,observed,tick); options[now]=Options(now) with {Appeared=observed}; ShowStates();
            } else if(!locked) {selection.SetFolder(side,path,tick!=true); DeriveRoots();}
            refresh();
            if(locked) ui.Message(PairDraft.AccountTip(saved,false)); // After the refresh, which clears the message line.
        }
    }
}
