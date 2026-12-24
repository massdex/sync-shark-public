using System;
using System.Collections.Generic;
using System.Linq;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private PairDef listedPair;
    private readonly HashSet<string> leaving = new(PathNames.Comparer); // Folders whose copy on the phone is being removed now.
    // The pair as the page's own list has it, which can be newer than the draft's.
    private PairDef Current => ui.Pairs.FirstOrDefault(p => p.Definition.Id == saved.Id)?.Definition ?? saved;
    internal void ObserveRules() {
        if (saved == null || Fresh) return;
        var watched = ui.Pairs.FirstOrDefault(p => p.Definition.Id == saved.Id)?.Definition;
        var current = watched != null && SavedAs(watched) ? saved : null;
        if (ReferenceEquals(listedPair,current)) return;
        listedPair=current; InvalidateFolders();
    }
    // The stored lists, not what the trees show: a removal that starts or ends changes what the folders hold, though it shows the same.
    private bool SavedAs(PairDef now) => saved.SameEndpoints(now) && saved.Rules.Exclusions.SequenceEqual(now.Rules.Exclusions) && saved.Rules.Removals.SequenceEqual(now.Rules.Removals);
    // A rule changed elsewhere since the row was drawn: the tap is staged over the rules the pair has now.
    private void UseCurrentRules() {
        if(ui.Pairs.FirstOrDefault(p=>p.Definition.Id==saved.Id)?.Definition is not {} now || !saved.SameEndpoints(now) || SavedAs(now)) return;
        saved=saved with {Rules=saved.Rules with {Exclusions=now.Rules.Exclusions,Removals=now.Rules.Removals}};
        LoadRules(); selection.Load(saved); ObserveRules();
    }
    private void LoadRules() { var index=FolderDraft.Index(saved.Rules.Shown); folders.Load(index.States,index.Below,saved.Rules.Removals); leaving.Clear(); leaving.UnionWith(saved.Rules.Removals.Where(r=>r.Started && r.Side==Side.Local).Select(r=>r.Path)); }
    /// <summary>A state that is chosen and not saved yet. A folder that stays on the phone also says where it goes, once its other copy was <paramref name="seen"/>.</summary>
    internal static string Planned(string state,bool seen) => state switch {
        FolderStateChange.Synced => ClientText.Get(ClientKey.WillSync), FolderStateChange.NotSynced => ClientText.Get(ClientKey.WillNotSync),
        FolderStateChange.PcOnly => seen ? ClientText.Format(ClientKey.StaysOnDevice,DeviceWords.Device)+"\n"+ClientText.Get(ClientKey.WillBeRemovedFromDropbox) : ClientText.Format(ClientKey.WillStayOnDevice,DeviceWords.Device),
        _ => FolderChangeText.StateName(state,DeviceWords.Device) };

    private FolderRow FolderModel(string side,string path,FolderChild child,Action refresh)
    {
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        var within=FolderSelection.Relative(side,Endpoint(draft,side),path);
        string Ruled()=>!projectUnchanged && SavedPath(side,path) is {Length:>0} own ? own : null; var rel=Ruled(); bool rule=rel!=null;
        var tick=rule?folders.Tick(rel,side,child.Appeared):selection.Tick(side,path);
        var opposite=Endpoint(draft,other);
        var state=rule?folders.Displayed(rel,child.Appeared):selection.Outcome(within,draft);
        bool both=child.NotSynced==true || within is {Length:>0} && opposite.Length!=0 && listings.ContainsFolder(other,FolderSelection.Child(other,opposite,PathNames.Parent(within)),PathNames.Name(within));
        bool broken=child.IsFolder && within is {Length:>0} && (rule?folders.Broken(rel,both):selection.Broken(within,draft,both));
        bool planned=!rule || folders.Staged.ContainsKey(rel) || folders.Outcome(rel)!=folders.CurrentState(rel);
        var detail=tick==null || state==null && within!=null && opposite.Length!=0 ? ui.GetString(Resource.String.editor_mixed_folders) : state==null?null
            : planned ? Planned(state,both) : leaving.Contains(rel) ? ClientText.Format(ClientKey.StillBeingRemoved,DeviceWords.Device) : FolderChangeText.StateName(state,DeviceWords.Device);
        var listed=listedPair;
        return new(detail,tick,broken,rule || child.IsFolder && PairDraft.AccountEditable(saved,Edited) ? Toggle : null);
        // The row can be older than the draft: what the tap changes is asked at the tap, its direction is the tick the user saw.
        void Toggle() {
            var now=Ruled(); bool locked=now==null && !(child.IsFolder && PairDraft.AccountEditable(saved,Edited));
            if(now!=null) {
                UseCurrentRules();
                bool observed=child.Appeared && FolderListings.SameRules(listed,saved);
                folders.Toggle(side,now,observed,tick); options[now]=Options(now) with {Appeared=observed};
            } else if(!locked) {selection.SetFolder(side,path,tick!=true); DeriveRoots();}
            refresh();
            if(locked) ui.Message(PairDraft.AccountTip(saved,false)); // After the refresh, which clears the message line.
        }
    }
}
