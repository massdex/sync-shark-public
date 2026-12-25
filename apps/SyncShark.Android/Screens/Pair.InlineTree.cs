using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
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
using Line = (string Path, SyncShark.Cli.Shared.Api.FolderChild? Child, int Depth, bool Opens, Android.Views.View? Own);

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
        private ViewGroup? outer;
        private ListView? list; // Only with a chosen folder, as its lines and the search field.
        private FolderLines? lines;
        private View? chooser,change;
        private TextView? reason;
        // The chosen folder is called by its own name; its place stands below.
        private readonly string title=root.Length==0 ? "" : side==OptionKeys.LocalValue ? root==FolderAccess.SharedRoot ? PairQuestions.PhonePlace(Ui,root) : System.IO.Path.GetFileName(root)
            : root==FolderPicker.Location ? PairQuestions.DropboxPlace(root) : PathNames.Name(root);
        private EditText? query;
        private readonly FolderQuery search = new(Ui);
        private string Selected=>pair.treeFocus.GetValueOrDefault(side,root);
        private NewFolderEdit? editing;
        private string editPath="",editParent=""; // Read only while editing.
        private (FolderChild Child,string Path)[]? matches;
        private View? feedback; // The line above the matches: the search is running, found nothing or failed.
        private readonly Dictionary<string,(View Line,bool Reading)> reads=new(); // The line under a folder that is being read or could not be read.
        private FolderListings? drawn; // The folder lists that the lines are from.
        internal ViewGroup Show() {
            if(outer==null)Build();
            // Android starts a list at its top when it comes into a page again.
            int first=list?.FirstVisiblePosition??0,top=list?.GetChildAt(0)?.Top??0;
            (outer.Parent as ViewGroup)?.RemoveView(outer);pair.form.Fields.AddView(outer);
            Paint();if(rename==null || rename.Parent!=list)list?.SetSelectionFromTop(first,top);return outer;
        }
        /// <summary>Dims what waits for a Save or Discard and says why.</summary>
        internal void Lock(bool editable) {
            if(reason!=null) reason.Visibility=editable?ViewStates.Gone:ViewStates.Visible;
            if(chooser!=null) chooser.TooltipText=PairDraft.AccountTip(pair.saved,editable);
            Allow(chooser,editable);Allow(change,editable && (Local || connection.Length!=0));
            static void Allow(View? view,bool can){if(view==null)return;view.Enabled=can;view.Alpha=can?1:Locked;}
        }
        internal bool Shows(string path)=>path==root && connection==(Local?"":pair.draft.ConnectionId);
        internal void Stop()=>search.Cancel();
        // The page can be between two layouts, so being attached to the window does not tell whether the tree is still the one in use.
        private bool Current=>pair.Alive && pair.inlineTrees.GetValueOrDefault(side)==this;
        [MemberNotNull(nameof(outer))]
        private void Build() {
            var card=pair.form.Card(Local?Ui.GetString(Resource.String.this_phone):ClientText.Get(ClientKey.Dropbox),out outer);var signs=outer.FindViewById<LinearLayout>(Resource.Id.card_actions)!;
            if(!Local)chooser=PairEditorView.Sign(Ui,signs,GlyphPaths.Person,connection.Length==0?ClientText.Get(ClientKey.Account):AccountName.Label(pair.accounts,connection),pair.ChooseAccount);
            reason=Ui.Label(PairDraft.AccountTip(pair.saved,false),card);reason.SetTextAppearance(Resource.Style.RowText);
            void Open(View? _){if(Local)pair.BrowsePhone(root);else pair.Browse(root);}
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
            list=new ListView(Ui);card.AddView(list,ViewGroup.LayoutParams.MatchParent,0); // Fit gives it its height.
            lines=new(list,FolderRow.Create,Bind);
            query=Local?FolderNavigation.Search(outer,"",()=>search.Start(Filter)):FolderNavigation.DropboxSearch(Ui,outer,"",_=>search.Start(Filter));
        }
        // Where the chosen folder is; the name of the folder itself stands above.
        private string? Place() {
            var parent=Local ? root==FolderAccess.SharedRoot ? null : System.IO.Path.GetDirectoryName(root) : PathNames.Parent(root.Trim('/')) is {Length:>0} above ? above : null;
            if(Local)return parent==null ? null : ClientText.Format(ClientKey.FolderIn,PairQuestions.PhonePlace(Ui,parent));
            var account=AccountName.Label(pair.accounts,connection);
            return root==FolderPicker.Location ? account : parent==null ? ClientText.Format(ClientKey.FolderInDropbox,account)
                : string.Join(Ui.GetString(Resource.String.row_separator),ClientText.Format(ClientKey.FolderIn,PathNames.Name(parent)),ClientText.Get(ClientKey.Dropbox),account);
        }
        private async Task Filter(CancellationToken token){
            var text=(query?.Text??"").Trim(); matches=null; feedback=null;
            if(text.Length!=0 && Local){
                matches=Below(root,new(title,true),0).Where(l=>l.Child is {IsFolder:true} && l.Child.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase)).Select(l=>(l.Child!,l.Path)).ToArray();
                Say(new(ApiResult.Ok),matches.Length);
            }else if(text.Length!=0){
                matches=[];feedback=InlineFolderLoad.Loading(Ui);Paint();var rows=new List<FolderChild>();ApiResult result;Exception? failure=null;
                try { result=await new ScreenHost(token).Request(ScreenHost.Method(nameof(ItemSearch)),FolderPicker.Search(pair.draft.ConnectionId,root,text),page=>{token.ThrowIfCancellationRequested();rows.AddRange(ScreenHost.Value<FolderChild[]>(page));return Task.CompletedTask;}); if(!result.IsOk() && result.Status!=ApiResult.Partial)throw InlineFolderLoad.Refused(result); }
                catch(Exception error) when(InlineFolderLoad.Expected(error)) { result=new(ApiResult.Failed);failure=error; }
                token.ThrowIfCancellationRequested();
                if(failure!=null)result=result with {Value=LogFiles.Report(nameof(ItemSearch),failure)};
                else if(!result.IsOk())LogFiles.Result(nameof(ItemSearch),result.Status,detail:result.Reason??"");
                matches=PairBrowser.Results(rows,"",text).Select(r=>(r.Child,FolderPicker.ChosenRoot(r.Path))).ToArray();
                Say(result,matches.Length);
            }
            Paint();
            void Say(ApiResult reply,int found) => feedback=PairBrowser.Line(Ui,found,reply) is {Length:>0} line ? new TextView(Ui){Text=line} : null;
        }
        internal void Mark(){if(list!=null)FolderRow.Mark(list);}
        /// <summary>Shows the draft on the rows that are there. The lines are made again only when the folder lists were dropped.</summary>
        internal void Refresh(){if(drawn==pair.listings)Mark();else Paint();}
        /// <summary>The page has a new height, or something on it has.</summary>
        internal void Fit()=>lines?.Fit(pair.form.Scroll.Height);
        private void Paint(){
            if(lines==null)return;
            if(drawn!=pair.listings){drawn=pair.listings;reads.Clear();}
            var next=(matches==null ? Below(root,new(title,true),0) : matches.Select(match=>At(match.Path,match.Child,0)).Prepend(Under("",feedback,0))).Where(line=>line.Child!=null || line.Own!=null).ToArray();
            lines.Update(next,rename); // Making the lines makes the name field.
        }
        // A folder, then what stands under it: its line while it is read, or what it holds.
        private IEnumerable<Line> Below(string path,FolderChild child,int depth){
            var line=At(path,child,depth);yield return line;
            if(!child.IsFolder || line.Own!=null)yield break;
            if(reads.TryGetValue(path,out var read))yield return Under(path,read.Line,depth+1);
            else if(pair.expanded.TryGetValue((side,path),out var children))
                foreach(var next in children)foreach(var item in Below(FolderSelection.Child(side,path,next.Name),next,depth+1))yield return item;
        }
        private Line At(string path,FolderChild child,int depth)=>Under(path,editing!=null && path==editPath ? rename??=RenameField(editing) : null,depth) with {Child=child,Opens=child.IsFolder};
        private Line Under(string path,View? own,int depth){if(own!=null)Indent(own,depth);return (path,null,depth,false,own);}
        private void Indent(View view,int depth)=>view.SetPaddingRelative(depth*Ui.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);
        private void Bind(View row,Line line){
            var (path,child)=(line.Path,line.Child!);
            Indent(row,line.Depth);Show();FolderRow.OnMark(row,Show);
            void Show(){
                var model=pair.FolderModel(side,path,child,pair.ShowTicks);
                if(path==root)model=model with {Detail=Place()};
                FolderRow.Bind(row,child.Name,model,Ui.GetDrawable(child.IsFolder?Resource.Drawable.ic_pairs:Resource.Drawable.ic_file),()=>Ui.Run(()=>Expand(path)),
                    pair.SavedPath(side,path) is {Length:>0} rel ? ()=>HistoryMenu.Show(row,()=>((PairActivity)Ui).History(pair.saved.Id,rel,child.IsFolder)) : null);
                row.Activated=path==Selected;row.Enabled=!Reading(path);
                // Only the chosen folder says whether it is open.
                bool says=path==root && matches==null;var arrow=row.FindViewById<ImageView>(Resource.Id.row_state)!;
                if(says)arrow.SetImageDrawable(ActivityIcon.Sign(Ui,pair.expanded.ContainsKey((side,path))?GlyphPaths.Up:GlyphPaths.Down));
                arrow.Visibility=says?ViewStates.Visible:ViewStates.Gone;
            }
        }
        private bool Reading(string path)=>reads.GetValueOrDefault(path).Reading;
        private async Task Expand(string path){
            if(Reading(path))return;pair.treeFocus[side]=path;
            if(matches!=null){Mark();return;}
            bool open=pair.expanded.Remove((side,path));Paint();if(open)return;
            var snapshot=pair.listings;
            await InlineFolderLoad.Show(Ui,()=>pair.BrowseChildren(side,path),children=>{if(snapshot==pair.listings && children.Length!=0)pair.expanded[(side,path)]=children;},(line,reading)=>{
                if(snapshot!=drawn)return; // The lists were dropped and the lines made again: this read belongs to neither.
                if(line==null)reads.Remove(path);else reads[path]=(line,reading);
                Paint();
            },()=>Ui.Run(()=>Expand(path)));
        }
    }
}
