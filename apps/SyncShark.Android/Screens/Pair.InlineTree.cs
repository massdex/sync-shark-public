using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;
using Drawable=global::Android.Graphics.Drawables.Drawable;

namespace SyncShark.Android.Screens;

internal sealed partial class Pair
{
    private readonly Dictionary<string,string> treeFocus=new();
    private readonly Dictionary<string,InlineTree> inlineTrees=new();
    internal View ExplorerRoot(string side,string path,string title,string label,Drawable icon,int description,Action open,out View account) {
        var tree=inlineTrees[side]=new InlineTree(this,ui,side,path,title,icon);
        return tree.Show(label,description,open,out account);
    }

    /// <summary>One inline explorer; filters, pending reads and its rename field belong only to this view.</summary>
    private sealed partial class InlineTree(Pair pair,ScreenActivity Ui,string side,string root,string title,Drawable icon)
    {
        private bool Local=>side==OptionKeys.LocalValue;
        private LinearLayout body;
        private View selectedRow;
        private EditText query;
        private readonly FolderQuery search = new(Ui);
        private string Selected=>pair.treeFocus.GetValueOrDefault(side,root);
        private NewFolderEdit editing;
        private string editPath,editParent;
        private (FolderChild Child,string Path)[] matches;
        internal View Show(string label,int description,Action open,out View account) {
            var outer=new LinearLayout(Ui){Orientation=Orientation.Vertical};pair.form.Fields.AddView(outer);
            var header=new LinearLayout(Ui);header.SetGravity(GravityFlags.CenterVertical);outer.AddView(header);
            var heading=Ui.Label(label,header);heading.SetTextAppearance(Resource.Style.SectionTitle);heading.AccessibilityHeading=true;
            heading.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
            account=null;
            if(!Local){account=Button(header,Ui.GetDrawable(Resource.Drawable.ic_settings),pair.draft.ConnectionId.Length==0?ClientText.Get(ClientKey.Account):AccountName.Label(pair.accounts,pair.draft.ConnectionId),pair.ChooseAccount);if(pair.draft.ConnectionId.Length==0)return null;}
            var filter=Button(header,Ui.GetDrawable(Resource.Drawable.ic_filter),Ui.GetString(Resource.String.picker_search),null);filter.Id=Resource.Id.folder_search;
            var add=Button(header,Ui.GetDrawable(Resource.Drawable.ic_plus),Ui.GetString(Resource.String.picker_new),null);
            add.Click+=(_,_)=>Ui.Run(async()=>{if(!add.Enabled)return;add.Enabled=false;try{await Create();}finally{add.Enabled=true;}});
            var expand=Button(header,ActivityIcon.Draw(Ui,null,default,GlyphPaths.External,Resource.Dimension.shell_icon_size),Ui.GetString(description),open);
            Ui.LayoutInflater.Inflate(Resource.Layout.folder_query_box,outer,true);
            body=new LinearLayout(Ui){Orientation=Orientation.Vertical};outer.AddView(body);
            body.ViewDetachedFromWindow+=(_,_)=>search.Cancel();
            query=FolderNavigation.Search(outer,"",()=>search.Start(Filter));Paint();return expand;
        }
        private ImageButton Button(LinearLayout parent,Drawable image,string label,Action click){
            var button=(ImageButton)Ui.LayoutInflater.Inflate(Resource.Layout.explorer_expand,parent,false);
            button.SetImageDrawable(image);button.ContentDescription=button.TooltipText=label;
            if(click!=null)button.Click+=(_,_)=>click();parent.AddView(button);return button;
        }
        private async Task Filter(CancellationToken token){
            var text=query.Text.Trim(); matches=null;
            if(text.Length!=0 && Local){
                matches=Listed(root,new(title,true)).Where(r=>r.Child.Name.Contains(text,StringComparison.CurrentCultureIgnoreCase)).ToArray();
            }else if(text.Length!=0){
                matches=[];Paint();var rows=new List<FolderChild>();
                var result=await new ScreenHost(token).Request(ScreenHost.Method(nameof(ItemSearch)),FolderPicker.Search(pair.draft.ConnectionId,root,text),page=>{token.ThrowIfCancellationRequested();rows.AddRange(ScreenHost.Value<FolderChild[]>(page));return Task.CompletedTask;});
                token.ThrowIfCancellationRequested();
                matches=PairBrowser.Results(rows,"",text).Select(r=>(r.Child,FolderPicker.ChosenRoot(r.Path))).ToArray();
                if(!result.IsOk())Ui.Message(ScreenHost.Failure(result));
            }
            Paint();
        }
        private IEnumerable<(FolderChild Child,string Path)> Listed(string path,FolderChild child){
            yield return (child,path);
            if(pair.expanded.TryGetValue((side,path),out var children))
                foreach(var next in children.Where(c=>c.IsFolder)) foreach(var item in Listed(FolderSelection.Child(side,path,next.Name),next)) yield return item;
        }
        private void Paint(){
            if(body==null)return;
            body.RemoveAllViews();if(matches==null)Row(body,root,new(title,true),icon,true);
            else foreach(var match in matches)Row(body,match.Path,match.Child,null);
        }
        private void Row(LinearLayout parent,string path,FolderChild child,Drawable leading,bool rootRow=false){
            if(editing!=null && path==editPath){RenameField(parent);return;}
            var group=new LinearLayout(Ui){Orientation=Orientation.Vertical};View row=null;
            row=FolderRow.Create(parent,child.IsFolder?()=>Ui.Run(()=>Expand(row,group,path)):null);
            var model=pair.FolderModel(side,path,child,()=>{var y=pair.form.Scroll.ScrollY;pair.Render();pair.form.RestorePosition(y);});
            if(rootRow)model=model with {Detail=Pair.Endpoint(pair.draft,side) is {Length:>0} chosen ? chosen : Ui.GetString(Resource.String.editor_no_folder_selected)};
            FolderRow.Bind(row,child.Name,model,leading??Ui.GetDrawable(child.IsFolder?Resource.Drawable.ic_pairs:Resource.Drawable.ic_file));
            if(rootRow)PathLabel.Show(row.FindViewById<TextView>(Resource.Id.row_detail),model.Detail);
            parent.AddView(row);if(path==Selected){row.Activated=true;selectedRow=row;}
            if(pair.SavedPath(side,path) is {Length:>0} rel)row.LongClick+=(_,e)=>{e.Handled=true;HistoryMenu.Show(row,()=>((PairActivity)Ui).History(pair.saved.Id,rel,child.IsFolder));};
            if(!child.IsFolder || matches!=null)return;
            group.SetPaddingRelative(Ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap),0,0,0);parent.AddView(group);
            if(pair.expanded.TryGetValue((side,path),out var children))Children(group,path,children);
        }
        private void Children(LinearLayout group,string path,FolderChild[] children){
            group.RemoveAllViews();foreach(var child in children)Row(group,FolderSelection.Child(side,path,child.Name),child,null);
        }
        private async Task Expand(View row,LinearLayout group,string path){
            if(!row.Enabled)return;if(selectedRow!=null)selectedRow.Activated=false;row.Activated=true;selectedRow=row;pair.treeFocus[side]=path;
            if(matches!=null)return;
            if(pair.expanded.Remove((side,path))){group.RemoveAllViews();return;}
            var snapshot=pair.listings;
            await InlineFolderLoad.Show(row,group,()=>pair.BrowseChildren(side,path),children=>{
                if(snapshot!=pair.listings)return;if(children.Length!=0)pair.expanded[(side,path)]=children;Children(group,path,children);
            },()=>Ui.Run(()=>Expand(row,group,path)));
        }
    }
}
