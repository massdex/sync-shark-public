using System;
using System.Linq;
using System.Threading.Tasks;
using Android.Views.InputMethods;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private sealed partial class InlineTree
    {
        private async Task Create(){
            var parent=Selected;var account=pair.draft.ConnectionId;
            var children=await pair.BrowseChildren(side,parent);
            if(!body.IsAttachedToWindow)return;
            var made=await NewFolderEdit.Create(Local,account,parent,children.Select(c=>c.Name),
                (key,input,page)=>Ui.Host.Request(ScreenHost.Method(key),input,page),CreateFailure);
            if(!body.IsAttachedToWindow)return;
            editing=made;editParent=parent;editPath=FolderSelection.Child(side,parent,made.Name);
            if(matches!=null) matches=[(new FolderChild(made.Name,true),editPath)];
            await RefreshParent(parent);
        }
        private static string CreateFailure(ApiResult reply) {
            if(ScreenHost.DisplayRefusal(reply) is {} refusal) throw new System.ComponentModel.WarningException(refusal);
            return ScreenHost.Failure(reply);
        }
        private async Task RefreshParent(string parent){
            var snapshot=new FolderListings();var updated=await pair.BrowseChildren(side,parent,snapshot);
            if(!body.IsAttachedToWindow)return;
            pair.listings=snapshot;pair.expanded[(side,parent)]=updated;
            foreach(var tree in pair.inlineTrees.Values)tree.Paint();
        }
        private void RenameField(LinearLayout parent){
            var edit=editing;var directory=editParent;var field=EditorInput.Add(Ui,parent,Ui.GetString(Resource.String.picker_name),edit.Name);
            field.ImeOptions=ImeAction.Done;field.RequestFocus();field.SelectAll();
            field.EditorAction+=(_,e)=>{e.Handled=true;Ui.Run(async()=>{
                var leaf=field.Text;if(!PairBrowser.ValidName(leaf)){field.Error=Ui.GetString(Resource.String.picker_invalid);return;}
                if(!field.Enabled)return;field.Enabled=false;
                try {
                    if(leaf!=edit.Name)await edit.Rename(leaf);
                    if(!body.IsAttachedToWindow)return;
                    editing=null;if(query.Text.Length!=0)query.Text="";
                    await RefreshParent(directory);
                } finally {field.Enabled=true;}
            });};
        }
    }
}
