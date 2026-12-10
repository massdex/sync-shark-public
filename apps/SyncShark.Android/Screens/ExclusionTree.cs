using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.OS;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private void ShowExplorer() {
        Explorer(form.Fields,OptionKeys.LocalValue,FolderAccess.SharedRoot,Device);
        if(draft.ConnectionId.Length!=0) Explorer(form.Fields,SetExclusion.Remote,"/",FolderPicker.Location(null));
    }
    internal static string Displayed(FolderDraft draft,string path,bool appeared) =>
        appeared && draft.HasRule(path) && !draft.Staged.ContainsKey(path) ? FolderStateChange.NotSynced : draft.Outcome(path);
    private void Explorer(LinearLayout parent,string side,string path,string title,bool folder=true,bool appeared=false) {
        var line=new LinearLayout(ui) {Orientation=Orientation.Horizontal}; parent.AddView(line);
        var rel=SavedPath(side,path); var tick=!projectUnchanged && rel is {Length:>0}?folders.Tick(rel,side,appeared):selection.Tick(side,path);
        var check=new CheckBox(ui){ Checked=tick==true,Text=tick==null?string.Format(ui.GetString(Resource.String.editor_mixed),title):title,ContentDescription=rel is {Length:>0} ? string.Join(", ",title,FolderChangeText.StateName(Displayed(folders,rel,appeared),Device)) : title,Enabled=!projectUnchanged && rel is {Length:>0} || folder && PairDraft.AccountEditable(saved,Edited) }; line.AddView(check);
        var other=side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue; var otherRoot=Endpoint(draft,other);
        var within=FolderSelection.Relative(side,Endpoint(draft,side),path);
        if(folder && within is {Length:>0} && otherRoot.Length!=0 && listings.ContainsFolder(side,FolderSelection.Child(side,Endpoint(draft,side),PathNames.Parent(within)),PathNames.Name(within)) && listings.ContainsFolder(other,FolderSelection.Child(other,otherRoot,PathNames.Parent(within)),PathNames.Name(within)) && (rel!=null?folders.Broken(rel,true):selection.Broken(within,draft,true))) {
            var mark=new ImageView(ui){ContentDescription=ClientText.Get(ClientKey.FolderBroken)};mark.SetImageResource(Resource.Drawable.ic_broken_sync);line.AddView(mark);
        }
        if(rel is {Length:>0}) check.LongClick+=(_,e)=>{e.Handled=true;HistoryMenu.Show(check,()=>((PairActivity)ui).History(saved.Id,rel,true));};
        check.Click+=(_,_)=>{ if(!projectUnchanged && rel is {Length:>0}) {folders.Toggle(side,rel,appeared,tick); options[rel]=(differs,null,appeared);} else {selection.SetFolder(side,path,tick!=true); DeriveRoots();} Render(); };
        if(!folder) return;
        var open=expanded.TryGetValue((side,path),out var rows);
        var button=new Button(ui){Text=ui.GetString(open?Resource.String.editor_collapse:Resource.String.editor_expand),ContentDescription=title};line.AddView(button);
        button.Click+=(_,_)=>ui.Run(async()=>{if(!expanded.Remove((side,path))) { var snap=listings; button.Enabled=false;
            try { var children=await List(side,path); if(snap!=listings || !button.IsAttachedToWindow) return; expanded[(side,path)]=children; Render();
                if(within!=null && otherRoot.Length!=0 && children.Any(c=>c.IsFolder)) await List(other,FolderSelection.Child(other,otherRoot,within));
            } finally {button.Enabled=true;} } if(Alive) Render();});
        if(!open)return;
        var group=new LinearLayout(ui){Orientation=Orientation.Vertical}; group.SetPaddingRelative(ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);parent.AddView(group);
        foreach(var child in rows) Explorer(group,side,FolderSelection.Child(side,path,child.Name),child.Name,child.IsFolder,child.Appeared);
    }
}
