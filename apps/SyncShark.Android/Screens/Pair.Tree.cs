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
        var detail=tick==null || state==null && within!=null && opposite.Length!=0 ? ui.GetString(Resource.String.editor_mixed_folders) : state==null?null:FolderChangeText.StateName(state,Device);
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
    private global::Android.Views.View ExplorerRoot(string side,string path,string title,string label,global::Android.Graphics.Drawables.Drawable icon,int description,Action open) {
        var heading=ui.Label(label,form.Fields); heading.SetTextAppearance(Resource.Style.SectionTitle); heading.AccessibilityHeading=true;
        var root=(LinearLayout)Explorer(form.Fields,side,path,title,icon:icon);
        var button=(ImageButton)ui.LayoutInflater.Inflate(Resource.Layout.explorer_expand,root,false);
        button.SetImageDrawable(ActivityIcon.Draw(ui,null,default,GlyphPaths.External,Resource.Dimension.shell_icon_size));
        button.ContentDescription=button.TooltipText=ui.GetString(description);
        button.Click+=(_,_)=>open(); root.AddView(button); return button;
    }
    private global::Android.Views.View Explorer(LinearLayout parent,string side,string path,string title,FolderChild child=null,global::Android.Graphics.Drawables.Drawable icon=null) {
        child??=new(title,true);
        var open=expanded.TryGetValue((side,path),out var rows);
        global::Android.Views.View row=null;
        row=FolderRow.Create(parent,child.IsFolder?Expand:null);
        FolderRow.Bind(row,title,FolderModel(side,path,child,RefreshTree),icon ?? ui.GetDrawable(child.IsFolder?Resource.Drawable.ic_pairs:Resource.Drawable.ic_file));
        parent.AddView(row);
        if(SavedPath(side,path) is {Length:>0} rel) row.LongClick+=(_,e)=>{e.Handled=true;HistoryMenu.Show(row,()=>((PairActivity)ui).History(saved.Id,rel,child.IsFolder));};
        void RefreshTree() { var position=form.Scroll.ScrollY; Render();form.RestorePosition(position); }
        void Expand()=>ui.Run(async()=>{
            if(!expanded.Remove((side,path))) {
                var snap=listings;row.Enabled=false;
                try { var children=await BrowseChildren(side,path);if(snap!=listings || !row.IsAttachedToWindow)return;expanded[(side,path)]=children; }
                finally {row.Enabled=true;}
            }
            if(Alive)RefreshTree();
        });
        if(!open)return row;
        var group=new LinearLayout(ui){Orientation=Orientation.Vertical}; group.SetPaddingRelative(ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);parent.AddView(group);
        foreach(var entry in rows) Explorer(group,side,FolderSelection.Child(side,path,entry.Name),entry.Name,entry);
        return row;
    }
}
