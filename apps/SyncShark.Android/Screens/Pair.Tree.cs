using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using SyncShark.Cli.Shared;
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
    private void ShowStates() { if(FromStates) selection.Load(saved,saved.Rules.Shown.Select(r=>r.Path),folders); }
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

    // Whether the draft changes a folder that it gives this state: by a state of its own, or by that of a folder above it.
    private bool Changes(string path,string? state) => folders.Staged.ContainsKey(path) || state!=folders.CurrentState(path);
    private FolderRow FolderModel(string side,string path,FolderChild child,Action refresh)
    {
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        var within=FolderSelection.Relative(side,Endpoint(draft,side),path);
        // The folder that no pair syncs: inside the saved pair it opens and says why, but its tick cannot change. A backslash can be part of a name here, so the name is asked as it is stored.
        var inside=SavedPath(side,path); bool reserved=child.IsFolder && inside is {Length:>0} && IgnoreRule.IsIgnored(RelativePaths.StoredPath(PathNames.Name(inside)),true,[IgnoreRule.Reserved]);
        var rel=!projectUnchanged && inside is {Length:>0} ? inside : null;
        var tick=rel!=null?folders.Tick(rel,side,child.Appeared):selection.Tick(side,path);
        var opposite=Endpoint(draft,other);
        var state=rel!=null?folders.Displayed(rel,child.Appeared,saved,listings):selection.Outcome(within,draft,listings);
        bool both=child.NotSynced==true || within is {Length:>0} && opposite.Length!=0 && listings.ContainsFolder(other,FolderSelection.Child(other,opposite,PathNames.Parent(within)),PathNames.Name(within));
        bool broken=child.IsFolder && within is {Length:>0} && (rel!=null?folders.Broken(rel,both):selection.Broken(within,draft,both));
        // A copy that appeared beside its rule shows another state than the rule, but no Save changes it: it does not count here.
        bool planned=rel==null || Changes(rel,child.Appeared?folders.Displayed(rel,false,saved,listings):state);
        var detail=reserved ? global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason) : tick==null || state==null && within!=null && opposite.Length!=0 ? ClientText.Get(ClientKey.FolderPartlyTicked) : state==null?null
            : planned ? Planned(state,both) : rel!=null && leaving.Contains(rel) ? ClientText.Format(ClientKey.StillBeingRemoved,DeviceWords.Device) : FolderChangeText.StateName(state,DeviceWords.Device);
        var listed=listedPair;
        // The unsaved ticks in the pair's own folder are in the selection that a tap on it changes, so they do not lock it as other edits do.
        bool Movable(string? own)=>child.IsFolder && PairDraft.AccountEditable(saved,own!=null ? Edits(0) : Edited);
        return new(detail,tick,broken,!reserved && (inside is {Length:>0} || Movable(inside)) ? Toggle : null);
        // The row can be older than the draft: what the tap changes is asked at the tap, its direction is the tick the user saw.
        void Toggle() {
            var current=SavedPath(side,path);
            if(current is {Length:>0} item) {
                // Ticks that are not states yet become states first, which can need a list. When that fails they stay, and the row shows the tick of before again.
                if(projectUnchanged) Start(async()=>{ try { UseCurrentRules(); await StageTicks(); if(Alive) Stage(item); } finally { if(Alive) refresh(); } });
                else { UseCurrentRules(); Stage(item); refresh(); }
                return;
            }
            bool locked=!Movable(current);
            if(!locked) {folders.Clear(); selection.SetFolder(side,path,tick!=true); DeriveRoots();}
            refresh();
            if(locked) ui.Message(PairDraft.AccountTip(saved,false)); // After the refresh, which clears the message line.
        }
        void Stage(string item) {
            // A row drawn from ticks that were not states yet did not show a copy that appeared.
            bool observed=rel!=null && child.Appeared && FolderListings.SameRules(listed,saved);
            folders.Toggle(side,item,observed,tick); ShowStates();
        }
    }
}
