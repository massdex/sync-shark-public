using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly Dictionary<string,string> treeFocus=new();
    private readonly Dictionary<string,InlineTree> inlineTrees=new();
    /// <summary>The card of one side: its signs, why it is locked, and the chosen folder with the folders in it.</summary>
    internal ViewGroup Explorer(string side,string root) {
        // A redraw of the page keeps the tree, and with it an open search and an open rename. Another folder or account gets its own.
        if(inlineTrees.GetValueOrDefault(side) is not {} tree || !tree.Shows(root)) {
            inlineTrees.GetValueOrDefault(side)?.Stop(); treeFocus.Remove(side); // A new folder goes into the tree that is shown.
            tree=inlineTrees[side]=new InlineTree(this,ui,side,root);
        }
        return tree.Show();
    }

    /// <summary>One inline explorer; filters, pending reads and its rename field belong only to this view.</summary>
    private sealed partial class InlineTree(Pair pair,ScreenActivity Ui,string side,string root)
    {
        private bool Local=>side==OptionKeys.LocalValue;
        private readonly string connection=side==OptionKeys.LocalValue?"":pair.draft.ConnectionId;
        private const float Locked=0.38f; // A sign that waits, as in the approved drawing.
        private ViewGroup outer;
        private LinearLayout body;
        private View chooser,change;
        private TextView reason;
        // The chosen folder is called by its own name; its place stands below.
        private readonly string title=root.Length==0 ? "" : side==OptionKeys.LocalValue ? root==FolderAccess.SharedRoot ? PairQuestions.PhonePlace(Ui,root) : System.IO.Path.GetFileName(root)
            : root==FolderPicker.Location ? PairQuestions.DropboxPlace(root) : PathNames.Name(root);
        private View selectedRow;
        private EditText query;
        private readonly FolderQuery search = new(Ui);
        private string Selected=>pair.treeFocus.GetValueOrDefault(side,root);
        private NewFolderEdit editing;
        private string editPath,editParent;
        private (FolderChild Child,string Path)[] matches;
        private View feedback; // The line above the matches: the search is running, found nothing or failed.
        internal ViewGroup Show() {
            if(outer==null)Build();
            (outer.Parent as ViewGroup)?.RemoveView(outer);pair.form.Fields.AddView(outer);
            Paint();return outer;
        }
        /// <summary>Dims what waits for a Save or Discard and says why.</summary>
        internal void Lock(bool editable) {
            reason.Visibility=editable?ViewStates.Gone:ViewStates.Visible;
            if(chooser!=null) chooser.TooltipText=PairDraft.AccountTip(pair.saved,editable);
            Allow(chooser,editable);Allow(change,editable && (Local || connection.Length!=0));
            static void Allow(View view,bool can){if(view==null)return;view.Enabled=can;view.Alpha=can?1:Locked;}
        }
        internal bool Shows(string path)=>path==root && connection==(Local?"":pair.draft.ConnectionId);
        internal void Stop()=>search.Cancel();
        // The page can be between two layouts, so being attached to the window does not tell whether the tree is still the one in use.
        private bool Current=>pair.Alive && pair.inlineTrees.GetValueOrDefault(side)==this;
        private void Build() {
            var card=pair.form.Card(Local?Ui.GetString(Resource.String.this_phone):ClientText.Get(ClientKey.Dropbox),out outer);var signs=outer.FindViewById<LinearLayout>(Resource.Id.card_actions);
            if(!Local)chooser=PairEditorView.Sign(Ui,signs,GlyphPaths.Person,connection.Length==0?ClientText.Get(ClientKey.Account):AccountName.Label(pair.accounts,connection),pair.ChooseAccount);
            reason=Ui.Label(PairDraft.AccountTip(pair.saved,false),card);reason.SetTextAppearance(Resource.Style.RowText);
            void Open(View _){if(Local)pair.BrowsePhone(root);else pair.Browse(root);}
            if(root.Length==0){
                Ui.Label(Ui.GetString(Resource.String.editor_no_folder_selected),card).SetTextAppearance(Resource.Style.RowText);
                var choose=DetailSheet.Styled(Ui,ClientText.Get(ClientKey.ChooseFolder),Resource.Attribute.materialButtonStyle);choose.Click+=(_,_)=>Open(null);card.AddView(change=choose);
                return;
            }
            var filter=PairEditorView.Sign(Ui,signs,GlyphPaths.Filter,Ui.GetString(Resource.String.picker_search),null);filter.Id=Resource.Id.folder_search;
            PairEditorView.Sign(Ui,signs,GlyphPaths.NewFolder,ClientText.Get(ClientKey.NewFolderAction),add=>Ui.Run(async()=>{if(!add.Enabled)return;add.Enabled=false;try{await Create();}finally{add.Enabled=true;}}));
            change=PairEditorView.Sign(Ui,signs,GlyphPaths.Edit,ClientText.Get(ClientKey.ChangeFolder),Open);
            change.ContentDescription=ClientText.Format(ClientKey.ChangeFolderSpoken,Local?DeviceWords.Device:ClientText.Get(ClientKey.Dropbox));
            Ui.LayoutInflater.Inflate(Resource.Layout.folder_query_box,card,true);
            body=new LinearLayout(Ui){Orientation=Orientation.Vertical};card.AddView(body);
            query=Local?FolderNavigation.Search(outer,"",()=>search.Start(Filter)):FolderNavigation.DropboxSearch(Ui,outer,"",_=>search.Start(Filter));
        }
        // Where the chosen folder is; the name of the folder itself stands above.
        private string Place() {
            var parent=Local ? root==FolderAccess.SharedRoot ? null : System.IO.Path.GetDirectoryName(root) : PathNames.Parent(root.Trim('/')) is {Length:>0} above ? above : null;
            if(Local)return parent==null ? null : ClientText.Format(ClientKey.FolderIn,PairQuestions.PhonePlace(Ui,parent));
            var account=AccountName.Label(pair.accounts,connection);
            return root==FolderPicker.Location ? account : parent==null ? ClientText.Format(ClientKey.FolderInDropbox,account)
                : string.Join(Ui.GetString(Resource.String.row_separator),ClientText.Format(ClientKey.FolderIn,PathNames.Name(parent)),ClientText.Get(ClientKey.Dropbox),account);
        }
        private async Task Filter(CancellationToken token){
            var text=query.Text.Trim(); matches=null; feedback=null;
            if(text.Length!=0 && Local){
                matches=Listed(root,new(title,true)).Where(r=>r.Child.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase)).ToArray();
                Say(new(ApiResult.Ok));
            }else if(text.Length!=0){
                matches=[];feedback=InlineFolderLoad.Loading(Ui);Paint();var rows=new List<FolderChild>();ApiResult result;Exception failure=null;
                try { result=await new ScreenHost(token).Request(ScreenHost.Method(nameof(ItemSearch)),FolderPicker.Search(pair.draft.ConnectionId,root,text),page=>{token.ThrowIfCancellationRequested();rows.AddRange(ScreenHost.Value<FolderChild[]>(page));return Task.CompletedTask;}); if(!result.IsOk() && result.Status!=ApiResult.Partial)throw InlineFolderLoad.Refused(result); }
                catch(Exception error) when(InlineFolderLoad.Expected(error)) { result=new(ApiResult.Failed);failure=error; }
                token.ThrowIfCancellationRequested();
                if(failure!=null)result=result with {Value=LogFiles.Report(nameof(ItemSearch),failure)};
                else if(!result.IsOk())LogFiles.Result(nameof(ItemSearch),result.Status,detail:result.Reason??"");
                matches=PairBrowser.Results(rows,"",text).Select(r=>(r.Child,FolderPicker.ChosenRoot(r.Path))).ToArray();
                Say(result);
            }
            Paint();
            void Say(ApiResult reply) => feedback=PairBrowser.Line(Ui,matches.Length,reply) is {Length:>0} line ? new TextView(Ui){Text=line} : null;
        }
        private IEnumerable<(FolderChild Child,string Path)> Listed(string path,FolderChild child){
            yield return (child,path);
            if(pair.expanded.TryGetValue((side,path),out var children))
                foreach(var next in children.Where(c=>c.IsFolder)) foreach(var item in Listed(FolderSelection.Child(side,path,next.Name),next)) yield return item;
        }
        internal void Mark(){if(body!=null)FolderRow.Mark(body);}
        /// <summary>Shows the draft on the rows that are there. Only rows of a dropped folder list are built again.</summary>
        internal void Refresh(){if(body!=null && !FolderRow.Mark(body))Paint();}
        private void Paint(){
            if(body==null)return;
            var typing=rename?.FindFocus();
            body.RemoveAllViews();if(feedback!=null)body.AddView(feedback);if(matches==null)Row(body,root,new(title,true));
            else foreach(var match in matches)Row(body,match.Path,match.Child);
            typing?.RequestFocus();
        }
        private void Row(LinearLayout parent,string path,FolderChild child){
            if(editing!=null && path==editPath){RenameField(parent);return;}
            var group=new LinearLayout(Ui){Orientation=Orientation.Vertical};View row=null;
            row=FolderRow.Create(parent,child.IsFolder?()=>Ui.Run(()=>Expand(row,group,path)):null);
            var drawn=pair.listings;
            bool Bind(){
                var model=pair.FolderModel(side,path,child,pair.ShowTicks);
                if(path==root)model=model with {Detail=Place()};
                FolderRow.Bind(row,child.Name,model,Ui.GetDrawable(child.IsFolder?Resource.Drawable.ic_pairs:Resource.Drawable.ic_file));
                return drawn==pair.listings;
            }
            row.SetPaddingRelative(0,0,0,0);Bind();FolderRow.OnMark(row,Bind);Arrow(row,path);
            parent.AddView(row);if(path==Selected){row.Activated=true;selectedRow=row;}
            if(pair.SavedPath(side,path) is {Length:>0} rel)row.LongClick+=(_,e)=>{e.Handled=true;HistoryMenu.Show(row,()=>((PairActivity)Ui).History(pair.saved.Id,rel,child.IsFolder));};
            if(!child.IsFolder || matches!=null)return;
            group.SetPaddingRelative(Ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);parent.AddView(group);
            if(pair.expanded.TryGetValue((side,path),out var children))Children(group,path,children);
        }
        private void Children(LinearLayout group,string path,FolderChild[] children){
            group.RemoveAllViews();foreach(var child in children)Row(group,FolderSelection.Child(side,path,child.Name),child);
        }
        // Only the chosen folder says whether it is open.
        private void Arrow(View row,string path){
            if(path!=root || matches!=null)return;
            var arrow=row.FindViewById<ImageView>(Resource.Id.row_state);arrow.SetImageDrawable(ActivityIcon.Sign(Ui,pair.expanded.ContainsKey((side,path))?GlyphPaths.Up:GlyphPaths.Down));arrow.Visibility=ViewStates.Visible;
        }
        private async Task Expand(View row,LinearLayout group,string path){
            if(!row.Enabled)return;if(selectedRow!=null)selectedRow.Activated=false;row.Activated=true;selectedRow=row;pair.treeFocus[side]=path;
            if(matches!=null)return;
            if(pair.expanded.Remove((side,path))){group.RemoveAllViews();Arrow(row,path);return;}
            var snapshot=pair.listings;
            await InlineFolderLoad.Show(row,group,()=>pair.BrowseChildren(side,path),children=>{
                if(snapshot!=pair.listings)return;if(children.Length!=0)pair.expanded[(side,path)]=children;Children(group,path,children);
            },()=>Ui.Run(()=>Expand(row,group,path)));
            Arrow(row,path);
        }
    }
}
