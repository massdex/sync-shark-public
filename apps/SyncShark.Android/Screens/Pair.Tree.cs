using System;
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
    internal void ObserveRules() {
        if (saved == null || Fresh) return;
        var watched = ui.Pairs.FirstOrDefault(p => p.Definition.Id == saved.Id)?.Definition;
        var current = watched != null && saved.SameEndpoints(watched) && saved.Rules.Exclusions.SequenceEqual(watched.Rules.Exclusions) ? saved : null;
        if (ReferenceEquals(listedPair,current)) return;
        listedPair=current; InvalidateFolders();
    }
    internal static string Displayed(FolderDraft draft,string path,bool appeared) =>
        appeared && draft.HasRule(path) && !draft.Staged.ContainsKey(path) ? FolderStateChange.NotSynced : draft.Outcome(path);

    private FolderRow FolderModel(string side,string path,FolderChild child,Action refresh)
    {
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue;
        var within=FolderSelection.Relative(side,Endpoint(draft,side),path);
        var rel=SavedPath(side,path); bool rule=!projectUnchanged && rel is {Length:>0};
        var tick=rule?folders.Tick(rel,side,child.Appeared):selection.Tick(side,path);
        var opposite=Endpoint(draft,other);
        var state=rule?Displayed(folders,rel,child.Appeared):selection.Outcome(within,draft);
        var detail=tick==null || state==null && within!=null && opposite.Length!=0 ? ui.GetString(Resource.String.editor_mixed_folders) : state==null?null:FolderChangeText.StateName(state,DeviceWords.Device);
        bool both=child.NotSynced==true || within is {Length:>0} && opposite.Length!=0 && listings.ContainsFolder(other,FolderSelection.Child(other,opposite,PathNames.Parent(within)),PathNames.Name(within));
        bool broken=child.IsFolder && within is {Length:>0} && (rule?folders.Broken(rel,both):selection.Broken(within,draft,both));
        var listed=listedPair; var snapshot=listings;
        return new(detail,tick,broken,rule || child.IsFolder && PairDraft.AccountEditable(saved,Edited) ? Toggle : null);
        void Toggle() {
            if(rule) {
                if(snapshot!=listings) {refresh();return;}
                bool observed=child.Appeared && FolderListings.SameRules(listed,saved);
                folders.Toggle(side,rel,observed,tick); options[rel]=(differs,null,observed);
            } else {selection.SetFolder(side,path,tick!=true); DeriveRoots();}
            refresh();
        }
    }
}
