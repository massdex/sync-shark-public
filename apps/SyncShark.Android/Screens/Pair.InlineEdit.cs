using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Android.Views;
using Android.Views.InputMethods;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private sealed partial class InlineTree
    {
        private View rename; // The open name field, kept with its text when the rows around it are drawn again.
        private async Task Create(){
            var parent=Selected;var account=pair.draft.ConnectionId;
            var children=await pair.BrowseChildren(side,parent);
            if(!Current)return;
            NewFolderEdit made=null;
            try {
                made=await NewFolderEdit.Create(Local,account,parent,children.Select(c=>c.Name),
                    (key,input,page)=>Ui.Host.Request(ScreenHost.Method(key),input,page),CreateFailure);
            } catch(Exception error) when(InlineFolderLoad.Expected(error)) { var said=Said(error);if(Current)Ui.Message(said); }
            if(!Current)return;
            if(made!=null){
                editing=made;rename=null;editParent=parent;editPath=FolderSelection.Child(side,parent,made.Name);
                if(matches!=null) {matches=[(new FolderChild(made.Name,true),editPath)];feedback=null;}
            }
            // Without a clear answer the folder may exist all the same: its parent's own list settles that, and nothing is sent again.
            await Relist(parent);
            if(Current)PaintTrees();
        }
        // The phone's folder commands answer with a sentence for the user and have logged the exact failure. Dropbox's reason is technical: it goes to the log here.
        private string CreateFailure(ApiResult reply) {
            if(Local) return ScreenHost.Failure(reply);
            LogFiles.Result(nameof(NewFolderEdit),reply.Status,detail:reply.Reason??"");
            return reply.Status==ApiResult.Conflict ? Ui.GetString(Resource.String.picker_conflict) : ScreenHost.Failure(reply);
        }
        // NewFolderEdit throws the words above, which are logged there, and the host's own words for a rename, as an IOException.
        private static string Said(Exception error) => error is IOException ? error.Message : LogFiles.Report(nameof(NewFolderEdit),error);
        /// <summary>Reads one folder again. What was listed before is dropped first, so a failed read never leaves the old list as the current one.</summary>
        private async Task<FolderChild[]> Relist(string parent){
            pair.listings=new();pair.expanded.Remove((side,parent));
            return pair.expanded[(side,parent)]=await pair.BrowseChildren(side,parent);
        }
        private void PaintTrees(){foreach(var tree in pair.inlineTrees.Values)tree.Paint();}
        private void RenameField(LinearLayout parent){
            if(rename!=null){(rename.Parent as ViewGroup)?.RemoveView(rename);parent.AddView(rename);return;}
            var edit=editing;var directory=editParent;var field=EditorInput.Add(Ui,parent,ClientText.Get(ClientKey.FolderName),edit.Name);
            rename=parent.GetChildAt(parent.ChildCount-1);
            field.ImeOptions=ImeAction.Done;field.RequestFocus();field.SelectAll();
            field.EditorAction+=(_,e)=>{e.Handled=true;Ui.Run(async()=>{
                var leaf=field.Text;if(!PairBrowser.ValidName(leaf)){field.Error=Ui.GetString(Resource.String.picker_invalid);return;}
                if(!field.Enabled)return;field.Enabled=false;
                try {
                    string failed=null;
                    if(leaf!=edit.Name)try { await edit.Rename(leaf); } catch(Exception error) when(InlineFolderLoad.Expected(error)) { failed=Said(error); }
                    if(!Current)return;
                    field.Error=failed;
                    var rows=await Relist(directory);
                    if(!Current)return;
                    // A lost answer is settled by the folder's own list: the rename took effect when only the new name is there.
                    if(failed!=null && (rows.Any(c=>c.Name==edit.Name) || rows.All(c=>c.Name!=leaf)))return;
                    editing=null;rename=null;if(query.Text.Length!=0)query.Text="";
                    PaintTrees();
                } finally {field.Enabled=true;}
            });};
        }
    }
}
