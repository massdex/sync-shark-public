using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using SyncShark.Cli.Shared.Api;
using SyncShark.Android.Storage;
using Android.Views;
using Android.Views.InputMethods;
using View=global::Android.Views.View;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Exercises inline controls through the instrumented editor with a disposable phone tree.</summary>
internal static class InlineTreeTests
{
    internal static async Task Run(Instrumentation runner,Main main,Pair editor,string root,string accountLabel){
        await UiWait.Rendered(runner,main,()=>main.Page.IsLaidOut && !main.Page.IsLayoutRequested);
        runner.RunOnMainSync(()=>{
            var cells=UiWait.Tree(main.Page).ToArray();var queries=cells.OfType<EditText>().Where(t=>t.Id==Resource.Id.folder_query).ToArray();
            Check.Require(queries.Length==2 && queries.All(q=>!q.IsShown),"An inline search opened by default");
            var filter=cells.First(v=>v.Id==Resource.Id.folder_search);filter.PerformClick();
            Check.Require(queries[0].IsShown && !queries[1].IsShown,"Filter crossed tree headers");filter.PerformClick();
            Check.Require(UiWait.Tree(FolderSettingsTests.Card(main,SetExclusion.Remote)).OfType<ImageButton>().Single(v=>v.ContentDescription==accountLabel).PerformClick(),accountLabel);
        });
        ListView? choices=null;
        await UiWait.Rendered(runner,main,()=> (choices=WindowInspector.GlobalWindowViews
            .Where(root=>root!=main.Window!.DecorView).SelectMany(UiWait.Tree).OfType<ListView>()
            .LastOrDefault(v=>v.HasWindowFocus && v.IsShown && v.ChildCount>0))!=null);
        runner.RunOnMainSync(()=>{
            Check.Require(choices!.GetItemAtPosition(choices.Count-1)?.ToString()==ClientText.Get(ClientKey.AddAccount),"Account footer missing");
            var selected=UiWait.Tree(choices).OfType<CompoundButton>().Single(v=>v.IsShown && v.Checked);
            Check.Require(choices.GetItemAtPosition(choices.GetPositionForView(selected))?.ToString()==accountLabel,"Wrong account checked");
        });
        runner.SendKeyDownUpSync(Keycode.Back);
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && !choices!.IsShown);
        using var before=new Bundle();using var after=new Bundle();Task connect=Task.CompletedTask;
        runner.RunOnMainSync(()=>{editor.Store(before);connect=editor.Connected(Task.FromResult<ApiResult?>(new ApiResult(ApiResult.Ok,new AccountId(nameof(InlineTreeTests)))));});
        await StageLimit.Run("the account is connected",token=>connect.WaitAsync(token));runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(before.GetString("account")==after.GetString("account") && before.GetString("remote")==after.GetString("remote") && before.GetStringArray("remote.picks")!.SequenceEqual(after.GetStringArray("remote.picks")!),"Connecting switched the draft account or remote selection");
        await Edit(runner,main,editor,root);await Feedback(runner,main);MessageLine(runner,main);
    }
    private static async Task Edit(Instrumentation runner,Main main,Pair editor,string root){
        ViewGroup tree=null!;string parent=Directory.CreateDirectory(Path.Combine(root,"parent")).FullName;
        Directory.CreateDirectory(Path.Combine(parent,"parent-child"));Directory.CreateDirectory(Path.Combine(parent,"other"));
        IEnumerable<View> Views()=>Laid(tree);
        runner.RunOnMainSync(()=>{
            tree=editor.Explorer(OptionKeys.LocalValue,root);
            Check.Require(Row(tree,Path.GetFileName(root))==Root(tree),"The tree does not start at the chosen folder");Root(tree).PerformClick();
        });
        await UiWait.Rendered(runner,main,()=>Views().OfType<TextView>().Any(t=>t.Id==Resource.Id.row_title && t.Text=="parent"));
        runner.RunOnMainSync(()=>{
            var title=Views().OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text=="parent");((View)title.Parent!.Parent!).PerformClick();
        });
        await UiWait.Rendered(runner,main,()=>Views().Where(v=>v.Clickable).All(v=>v.Enabled || v is CompoundButton));
        runner.RunOnMainSync(()=>{
            Views().Single(v=>v.Id==Resource.Id.folder_search).PerformClick();var query=Views().OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
            query.Text="parent";Check.Require(Views().OfType<TextView>().Where(v=>v.Id==Resource.Id.row_title).Select(v=>v.Text).SequenceEqual(["parent","parent-child"]),"Filter leaked or duplicated nested rows");query.Text="";
        });
        runner.RunOnMainSync(()=>Views().Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick());
        await UiWait.Rendered(runner,main,()=>Views().Any(v=>v.Id==Resource.Id.editor_input));
        runner.RunOnMainSync(()=>{
            var input=Views().OfType<EditText>().Single(v=>v.Id==Resource.Id.editor_input);
            Check.Require(Directory.Exists(Path.Combine(parent,input.Text!)),"Inline field did not edit the newly created child");input.Text="other";input.OnEditorAction(ImeAction.Done);
        });
        // The name is taken: nothing is renamed, the field stays with the reason, and it can be used again.
        await UiWait.Rendered(runner,main,()=>Views().OfType<EditText>().SingleOrDefault(v=>v.Id==Resource.Id.editor_input) is {Enabled:true,Text:"other",Error.Length:>0},"a refused rename keeps its field and says why");
        runner.RunOnMainSync(()=>{
            var input=Views().OfType<EditText>().Single(v=>v.Id==Resource.Id.editor_input);
            Check.Require(input.Error!=main.GetString(Resource.String.storage_operation_failed),"The refused rename hides its reason");input.Text="renamed";input.OnEditorAction(ImeAction.Done);
        });
        await UiWait.Rendered(runner,main,()=>Views().OfType<TextView>().Any(v=>v.Id==Resource.Id.row_title && v.Text=="renamed"));
        Check.Require(Directory.Exists(Path.Combine(parent,"renamed")),"Rename escaped parent");
        runner.RunOnMainSync(()=>((ViewGroup)tree.Parent!).RemoveView(tree));
    }
    /// <summary>One inline tree of the editor that starts at the given folder.</summary>
    internal static ViewGroup Tree(Pair editor,string side,string root) { var tree=editor.Explorer(side,root); Laid(tree); return tree; }
    /// <summary>Every view of a page or card as it is after its next layout. A list builds its lines only then, so a test that looks in the same step as its tap lays the page out itself.</summary>
    internal static IEnumerable<View> Laid(View view) {
        var root=UiWait.Owner(view) is {} activity ? activity.Window!.DecorView : view.RootView!;
        // The second pass is for a list that the first one made higher or lower. Android runs it by itself, but only in its own layouts.
        for(int pass=0;pass<2 && root.IsLayoutRequested && root.Width!=0;pass++) {
            root.Measure(View.MeasureSpec.MakeMeasureSpec(root.Width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(root.Height,MeasureSpecMode.Exactly));
            root.Layout(root.Left,root.Top,root.Right,root.Bottom);
            foreach(var late in UiWait.Tree(root).Where(v=>v!=root && v.IsLayoutRequested && v.IsShown).ToArray()) late.Parent?.RequestLayout();
        }
        return UiWait.Tree(view);
    }
    /// <summary>The row of the folder a tree starts at.</summary>
    internal static View Root(ViewGroup tree) => Rows(tree)[0];
    /// <summary>The same, opened until the named child is listed.</summary>
    internal static async Task<ViewGroup> Branch(Instrumentation runner,Main main,Pair editor,string side,string root,string child) {
        ViewGroup tree=null!;
        runner.RunOnMainSync(()=>{ tree=Tree(editor,side,root); if(Row(tree,child)==null) Root(tree).PerformClick(); });
        await UiWait.Rendered(runner,main,()=>Row(tree,child)!=null); return tree;
    }
    internal static View? Row(ViewGroup tree,string title) =>
        Laid(tree).OfType<TextView>().SingleOrDefault(v=>v.Id==Resource.Id.row_title && v.Text==title) is {} text ? (View)text.Parent!.Parent! : null;
    internal static CompoundButton Tick(ViewGroup tree,string title) => Tick(Row(tree,title)!);
    internal static CompoundButton Tick(View row) => (CompoundButton)ListRow.Trailing(row).GetChildAt(0)!;
    private static View[] Rows(params ViewGroup[] trees) => trees.SelectMany(Laid).Where(v=>v.Id==Resource.Id.row_title).Select(v=>(View)v.Parent!.Parent!).ToArray();
    /// <summary>A tick builds no row in either tree: an open name field keeps its text and the keyboard, and an open search keeps its text and its hits.</summary>
    internal static async Task KeptByTick(Instrumentation runner,Main main,Bundle fresh) {
        const string typed="typed-name",child="ticked-child"; var editor=new Pair(main); Task open=null!; var root=fresh.GetString("local")!;
        Directory.CreateDirectory(Path.Combine(root,child));
        runner.RunOnMainSync(()=>open=editor.Open(fresh,null,null)); await StageLimit.Run("editor opens for a tick",token=>open.WaitAsync(token));
        ViewGroup Phone()=>FolderSettingsTests.Card(main,OptionKeys.LocalValue); ViewGroup Dropbox()=>FolderSettingsTests.Card(main,SetExclusion.Remote);
        EditText? Name()=>UiWait.Tree(Phone()).OfType<EditText>().SingleOrDefault(v=>v.Id==Resource.Id.editor_input);
        // Ticks the folder in the phone tree, and counts the rows that this builds in both.
        void Ticked() {
            var before=Rows(Phone(),Dropbox()); var box=Tick(Phone(),child); bool was=box.Checked;
            box.PerformClick(); var after=Rows(Phone(),Dropbox());
            Check.Require(before.Length>1 && after.Length==before.Length && after.Except(before).Count()==0 && box.Checked!=was,$"One tick built {after.Except(before).Count()} of {after.Length} rows again, or did not show");
        }
        var made="";
        try {
            runner.RunOnMainSync(()=>Root(Phone()).PerformClick());
            await UiWait.Rendered(runner,main,()=>Row(Phone(),child)!=null);
            runner.RunOnMainSync(()=>UiWait.Tree(Phone()).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick());
            await UiWait.Rendered(runner,main,()=>Name()!=null && Row(Phone(),child)!=null);
            runner.RunOnMainSync(()=>{
                made=Path.Combine(root,Name()!.Text!); Name()!.Text=typed;
                Ticked();
                Check.Require(Name() is {HasFocus:true},"A tick took the keyboard from the name being typed");
            });
            await UiWait.Rendered(runner,main,()=>Name() is {IsShown:true,HasFocus:true},"the name field after a tick");
            runner.RunOnMainSync(()=>{
                Check.Require(Name()!.Text==typed,"A tick threw away the name being typed");
                UiWait.Tree(Phone()).Single(v=>v.Id==Resource.Id.folder_search).PerformClick();
                UiWait.Tree(Phone()).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query).Text=child;
                Check.Require(Rows(Phone()).Length==1,"The search does not show its one hit");
                Ticked();
            });
            await UiWait.Rendered(runner,main,()=>UiWait.Tree(Phone()).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query) is {IsShown:true} query && query.Text==child,"the open search after a tick");
        } finally { if(made.Length!=0)Directory.Delete(made); Directory.Delete(Path.Combine(root,child)); }
    }
    private static ListView List(ViewGroup tree) => Laid(tree).OfType<ListView>().Single();
    /// <summary>The place of the folder or file with this name in a list of them, after the head that a folder page has; -1 for none. Only the lines on screen have a row, so a test scrolls there before it looks for one.</summary>
    internal static int Line(ListView list,string name) { var lines=(FolderLines)(list.Adapter is HeaderViewListAdapter whole ? whole.WrappedAdapter : list.Adapter)!; int line=Enumerable.Range(0,lines.Count).FirstOrDefault(at=>lines[at].Child?.Name==name,-1); return line<0 ? line : line+list.HeaderViewsCount; }
    private static View Reach(ViewGroup tree,string name) { var list=List(tree); return Reach(tree,name,Line(list,name)); }
    private static View Reach(ViewGroup tree,string name,int line) { List(tree).SetSelection(line); return Row(tree,name) ?? throw new InvalidDataException("Not in the list: "+name); }
    /// <summary>A folder with many files, and one with many folders, builds only the lines that fit on the page, also after scrolling through it; each line shows its own item and tick, and the last one can be ticked.
    /// The place stays after a tick, a listing, a redraw, New Folder and a rename; the open name field keeps its text and its cursor, also when it was scrolled away, and the keyboard while it is on the page.
    /// Would notice a row for each item, a used row that keeps the item or the tick of before, a list that starts at its top again, and a name field that is made anew or loses the keyboard.</summary>
    internal static async Task OnlySeen(Instrumentation runner,Main main,PairDef saved) {
        const int many=200,cursor=3; const string parent="many-lines",renamed="item-renamed"; static string Item(int at)=>$"item-{at:000}";
        string folder=Path.Combine(saved.LocalRoot,parent),first=Item(0),last=Item(many-1);
        var keyboard=(InputMethodManager)main.GetSystemService(global::Android.Content.Context.InputMethodService)!;
        ViewGroup Phone()=>FolderSettingsTests.Card(main,OptionKeys.LocalValue);
        EditText? Name()=>Laid(Phone()).OfType<EditText>().SingleOrDefault(v=>v.Id==Resource.Id.editor_input);
        // Reads each row against the line it stands for, and gives how many rows there are.
        int Built() {
            var list=List(Phone()); var lines=(FolderLines)list.Adapter!; var rows=Rows(Phone());
            foreach(var row in rows) {
                var title=row.FindViewById<TextView>(Resource.Id.row_title)!.Text; var line=lines[list.GetPositionForView(row)];
                Check.Require(title==line.Child!.Name,$"The row of {line.Child.Name} shows {title}");
            }
            int page=main.FindViewById(Resource.Id.editor_scroll)!.Height,fit=list.Height/rows.Min(row=>row.Height)+2; // One more can be cut at either end.
            Check.Require(lines.Count>=many+2 && list.Height<=page && rows.Length<=fit && fit<many,$"{rows.Length} rows were built for {lines.Count} lines; {fit} fit in {list.Height} of the {page} pixels of the page");
            return rows.Length;
        }
        foreach(bool files in new[]{true,false}) {
            Directory.CreateDirectory(folder); var editor=new Pair(main); Task open=null!;
            try {
                foreach(var name in Enumerable.Range(0,many).Select(Item)) if(files)File.WriteAllBytes(Path.Combine(folder,name),[]); else Directory.CreateDirectory(Path.Combine(folder,name));
                runner.RunOnMainSync(()=>open=editor.Open(null,saved.Id,null)); await StageLimit.Run("editor opens for many lines",token=>open.WaitAsync(token));
                await Branch(runner,main,editor,OptionKeys.LocalValue,saved.LocalRoot,parent);
                runner.RunOnMainSync(()=>Row(Phone(),parent)!.PerformClick());
                await UiWait.Rendered(runner,main,()=>List(Phone()).Count>many,"the folder lists its many lines");
                bool was=false; int place=0;
                async Task Redraw() {
                    Task drawn=null!; runner.RunOnMainSync(()=>drawn=editor.Connected(Task.FromResult<ApiResult?>(new ApiResult(ApiResult.Ok,new AccountId(nameof(OnlySeen))))));
                    await StageLimit.Run("the page is drawn again",token=>drawn.WaitAsync(token));
                }
                void Stays(string after)=>runner.RunOnMainSync(()=>{ Built(); Check.Require(List(Phone()).FirstVisiblePosition==place,$"The list went from line {place} to {List(Phone()).FirstVisiblePosition} after {after}"); });
                runner.RunOnMainSync(()=>{
                    global::Android.Util.Log.Info("SyncTests",$"{nameof(OnlySeen)}: {Built()} rows for {many} {(files ? "files" : "folders")}");
                    var used=Rows(Phone()).ToHashSet(); int seen=used.Count;
                    int top=Line(List(Phone()),first); foreach(int at in Enumerable.Range(0,many)) { Reach(Phone(),Item(at),top+at); Built(); used.UnionWith(Rows(Phone())); }
                    Check.Require(used.Count<many/2,$"Scrolling built {used.Count} rows where {seen} are seen at once");
                    var box=Tick(Reach(Phone(),last)); was=box.Checked; var before=Rows(Phone()); place=List(Phone()).FirstVisiblePosition;
                    Check.Require(box.PerformClick() && Tick(Phone(),last).Checked!=was && !Rows(Phone()).Except(before).Any(),"The last line cannot be ticked, or the tick built a row");
                    using var state=new Bundle(); editor.Store(state); Check.Require(state.GetStringArray("paths")!.SequenceEqual([PathNames.Child(parent,last)]),"The tick of the last line changed another item");
                });
                Stays("a tick");
                runner.RunOnMainSync(()=>{
                    Check.Require(Tick(Reach(Phone(),first)).Checked==was,"The first line shows the tick of the last one");
                    Check.Require(Tick(Reach(Phone(),last)).Checked!=was,"The last line lost its tick when it was scrolled away"); place=List(Phone()).FirstVisiblePosition;
                });
                await Redraw(); await UiWait.Rendered(runner,main,()=>Row(Phone(),last)!=null,"the last line after a redraw"); Stays("a redraw");
                if(files)continue;

                runner.RunOnMainSync(()=>Laid(Phone()).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick());
                await UiWait.Rendered(runner,main,()=>Name() is {IsShown:true,HasFocus:true},"the name field of a folder made far down the list");
                EditText field=null!; const string typed="typed-name";
                void Kept(string after)=>Check.Require(Name()==field && field.Text==typed && field.SelectionStart==cursor && field.HasFocus && keyboard.InvokeIsActive(field),$"The name field lost its text, its cursor or the keyboard after {after}: {Name()?.Text}, {Name()?.SelectionStart}, {Name()?.HasFocus}, {Name()!=null && keyboard.InvokeIsActive(Name())}");
                runner.RunOnMainSync(()=>{ field=Name()!; field.Text=typed; field.SetSelection(cursor); });
                await UiWait.Rendered(runner,main,()=>keyboard.InvokeIsActive(field),"the keyboard belongs to the name field");
                runner.RunOnMainSync(()=>{ place=List(Phone()).FirstVisiblePosition; var before=Rows(Phone()); Tick(Rows(Phone())[^1]).PerformClick(); Check.Require(!Rows(Phone()).Except(before).Any(),"A tick beside the name field built a row"); Kept("a tick"); });
                // The folder beside the name field holds one, so its line shows that the listing was asked for and has come. It is closed again before the place is compared.
                const string inside="listed-inside"; var beside="";
                runner.RunOnMainSync(()=>beside=Rows(Phone()).Select(row=>row.FindViewById<TextView>(Resource.Id.row_title)!.Text!).Last(name=>name.StartsWith("item-",StringComparison.Ordinal)));
                Directory.CreateDirectory(Path.Combine(folder,beside,inside));
                runner.RunOnMainSync(()=>Row(Phone(),beside)!.PerformClick());
                await UiWait.Rendered(runner,main,()=>Line(List(Phone()),inside)>=0 && Rows(Phone()).All(row=>row.Enabled),"the listing of the folder beside the name field ends");
                runner.RunOnMainSync(()=>{ Kept("a listing"); Row(Phone(),beside)!.PerformClick(); Check.Require(Line(List(Phone()),inside)<0,"The folder beside the name field cannot be closed"); });
                Stays("a listing");
                await Redraw(); await UiWait.Rendered(runner,main,()=>Name() is {HasFocus:true} && keyboard.InvokeIsActive(field),"the name field after a redraw");
                runner.RunOnMainSync(()=>Kept("a redraw")); Stays("a redraw with a name field");
                runner.RunOnMainSync(()=>{
                    Reach(Phone(),first); Check.Require(Name()==null,"The name field is still built when it is scrolled away");
                    List(Phone()).SetSelection(place); Check.Require(Name()==field && field.Text==typed && field.SelectionStart==cursor,"The name field lost its text or its cursor when it was scrolled away");
                    place=List(Phone()).FirstVisiblePosition; field.Text=renamed; field.OnEditorAction(ImeAction.Done);
                });
                await UiWait.Rendered(runner,main,()=>Name()==null && ((FolderLines)List(Phone()).Adapter!) is {} lines && Enumerable.Range(0,lines.Count).Any(at=>lines[at].Child?.Name==renamed),"the renamed folder is listed");
                Check.Require(Directory.Exists(Path.Combine(folder,renamed)),"The rename did not reach the folder"); Stays("a rename");
            } finally { Directory.Delete(folder,true); }
        }
    }
    /// <summary>On both sides the reserved folder below another folder of a saved pair opens, but its tick is off and its line says why. The folder around it, those whose name only begins the same, also with a backslash after it, and a file of that name keep their ticks.
    /// Would notice a tick that can be tapped, a folder that no longer opens, a line that says it syncs, and a lock that reaches further than that folder.</summary>
    internal static async Task ReservedFolder(Instrumentation runner,Main main,TestHost fixture,PairDef saved) {
        const string parent="reserved-parent",files="reserved-files",inside="reserved-inside"; string name=IgnoreRule.Reserved.Value,like=name+" 2",split=name+@"\notes"; // On the phone the last one is one folder.
        var cloud=fixture.Accounts[saved.ConnectionId].User; string Address(string path)=>PathNames.RootedDropboxPath(saved.RemoteRoot,path);
        string[] folders=[parent+"/"+name+"/"+inside,parent+"/"+like];
        try {
            foreach(var path in folders) { Directory.CreateDirectory(Path.Combine(saved.LocalRoot,path)); cloud.CreateFolder(Address(path)); }
            Directory.CreateDirectory(Path.Combine(saved.LocalRoot,files)); File.WriteAllBytes(Path.Combine(saved.LocalRoot,files,name),[]); Directory.CreateDirectory(Path.Combine(saved.LocalRoot,files,split));
            var editor=new Pair(main); Task open=null!;
            runner.RunOnMainSync(()=>open=editor.Open(null,saved.Id,null)); await StageLimit.Run("editor opens for the reserved folder",token=>open.WaitAsync(token));
            async Task<ViewGroup> Opened(string side,string folder,string child) {
                var tree=await Branch(runner,main,editor,side,side==OptionKeys.LocalValue ? saved.LocalRoot : saved.RemoteRoot,folder);
                runner.RunOnMainSync(()=>Row(tree,folder)!.PerformClick());
                await UiWait.Rendered(runner,main,()=>Row(tree,child)!=null,"the folder lists "+child); return tree;
            }
            foreach(var side in new[]{OptionKeys.LocalValue,SetExclusion.Remote}) {
                var tree=await Opened(side,parent,name);
                runner.RunOnMainSync(()=>{
                    Check.Require(!Tick(tree,name).Enabled && Tick(tree,like).Enabled && Tick(tree,parent).Enabled,"The tick of the reserved folder can change, or that of another folder cannot: "+side);
                    Check.Require(Row(tree,name)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text==global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason),"The reserved folder does not say why: "+side);
                    Row(tree,name)!.PerformClick();
                });
                await UiWait.Rendered(runner,main,()=>Row(tree,inside)!=null,"the reserved folder opens");
                runner.RunOnMainSync(()=>Row(tree,parent)!.PerformClick());
            }
            var phone=await Opened(OptionKeys.LocalValue,files,name);
            runner.RunOnMainSync(()=>Check.Require(Tick(phone,name).Enabled,"The tick of a file with the reserved name cannot change"));
            runner.RunOnMainSync(()=>Check.Require(Tick(phone,split).Enabled && Row(phone,split)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text!=global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason),"A folder with a backslash in its name is taken for the reserved folder"));
        } finally {
            foreach(var path in new[]{parent,files}) if(Directory.Exists(Path.Combine(saved.LocalRoot,path))) Directory.Delete(Path.Combine(saved.LocalRoot,path),true);
            cloud.Delete(Address(parent));
        }
    }
    /// <summary>On the phone only two folders in the pair's folder are ticked, and these ticks are not saved. A file beside them can be ticked by itself: while Dropbox cannot be listed the tap changes nothing and the page says why, and the next one ticks that file alone. A page rebuilt after that has the same ticks.
    /// Without the second folder the pair keeps its folder and leaves the other out. Would notice a file that is locked there, a failed list that takes ticks away, and a pair that moves to the folder that is left.</summary>
    internal static async Task TwoTickedFolders(Instrumentation runner,Main main,TestHost fixture,PairDef saved) {
        const string first="two-first",second="two-second",file="two-file",beside="two-beside",side=OptionKeys.LocalValue; string[] folders=[first,second],files=[file,beside];
        var cloud=fixture.Accounts[saved.ConnectionId].User; string Local(string name)=>Path.Combine(saved.LocalRoot,name); string Address(string name)=>PathNames.RootedDropboxPath(saved.RemoteRoot,name);
        var real=main.Host; bool refuse=true; Pair editor=null!; ViewGroup tree=null!; var made=new List<Action>(); // Takes each made item away again.
        using var ticks=new Bundle(); ticks.PutBoolean("scopeChanged",true); ticks.PutStringArray("local.picks",[Local(first),Local(second)]); ticks.PutStringArray("remote.picks",[saved.RemoteRoot]);
        async Task Opened(Bundle state) {
            Task open=null!; runner.RunOnMainSync(()=>{ editor=new Pair(main); open=editor.Open(state,saved.Id,null); });
            await StageLimit.Run("editor opens with two ticked folders",token=>open.WaitAsync(token)); tree=await Branch(runner,main,editor,side,saved.LocalRoot,file);
        }
        Bundle Stored() { var state=new Bundle(); editor.Store(state); return state; }
        TextView Said()=>main.FindViewById<TextView>(Resource.Id.screen_message)!;
        async Task Tap(string name) {
            runner.RunOnMainSync(()=>Check.Require(Tick(tree,name) is {Enabled:true} box && box.PerformClick(),"The tick cannot change: "+name));
            await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"the tap on "+name+" ends");
        }
        try {
            foreach(var name in folders) { Directory.CreateDirectory(Local(name)); made.Add(()=>Directory.Delete(Local(name))); cloud.CreateFolder(Address(name)); made.Add(()=>cloud.Delete(Address(name))); }
            foreach(var name in files) { File.WriteAllBytes(Local(name),[]); made.Add(()=>File.Delete(Local(name))); cloud.Create(Address(name),[]); made.Add(()=>cloud.Delete(Address(name))); }
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>refuse && input is FolderChildren {Side:SetExclusion.Remote}
                ? Task.FromResult(new ApiResult(ApiResult.Refused,Refusal:TextKey.AccountMissing)) : real.Request(method,input,progress))));

            await Opened(ticks); await Tap(file);
            runner.RunOnMainSync(()=>{
                using var state=Stored();
                Check.Require(Said().IsShown && !Tick(tree,file).Checked,"The page does not say that the list failed, or shows a tick that was not taken");
                Check.Require(state.GetBoolean("scopeChanged") && state.GetStringArray("paths")!.Length==0 && state.GetStringArray("local.picks")!.ToHashSet().SetEquals([Local(first),Local(second)]),"The failed list changed the ticks");
            });
            refuse=false; await Tap(file); using var staged=new Bundle();
            runner.RunOnMainSync(()=>{
                editor.Store(staged); var paths=staged.GetStringArray("paths")!;
                Check.Require(!Said().IsShown && Tick(tree,file).Checked && Tick(tree,first).Checked && Tick(tree,second).Checked && !Tick(tree,beside).Checked,"The tap did not tick the file alone");
                Check.Require(staged.GetString("local")==saved.LocalRoot && !paths.Intersect([first,second,file]).Any() && staged.GetBundle("folder:"+beside)?.GetString("state")==FolderStateChange.PcOnly,"The draft has other choices: "+string.Join(", ",paths));
            });
            await Opened(staged);
            runner.RunOnMainSync(()=>{ using var state=Stored(); Check.Require(Tick(tree,file).Checked && !Tick(tree,beside).Checked && state.GetStringArray("paths")!.ToHashSet().SetEquals(staged.GetStringArray("paths")!),"The rebuilt page has other ticks"); });

            await Opened(ticks); await Tap(second);
            runner.RunOnMainSync(()=>{
                using var state=Stored();
                Check.Require(state.GetString("local")==saved.LocalRoot,"The pair moved to the folder that is left: "+state.GetString("local"));
                Check.Require(Tick(tree,first).Checked && !Tick(tree,second).Checked && state.GetBundle("folder:"+second)?.GetString("state")==FolderStateChange.PcOnly,"The second folder is not left out alone");
            });
        } finally {
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,real));
            foreach(var takeAway in made) takeAway();
        }
    }
    internal static async Task OppositeTick(Instrumentation runner,Main main,Pair editor,PairDef saved,bool rename){
        var shared=FolderAccess.Create(Path.GetDirectoryName(saved.LocalRoot)!,nameof(OppositeTick)); // Beside the pair's folder, so it goes with the fixture whatever happens here.
        try {
            ViewGroup local=null!,remote=null!;const string folder="peer";
            runner.RunOnMainSync(()=>{
                local=Tree(editor,OptionKeys.LocalValue,shared);
                remote=Tree(editor,SetExclusion.Remote,FolderSelection.Child(SetExclusion.Remote,saved.RemoteRoot,folder));
                UiWait.Tree(local).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick();
            });
            await UiWait.Rendered(runner,main,()=>local.FindViewById(Resource.Id.editor_input)!=null);
            if(rename){
                runner.RunOnMainSync(()=>{var field=local.FindViewById<EditText>(Resource.Id.editor_input)!;field.Text=folder;field.OnEditorAction(ImeAction.Done);});
                await UiWait.Rendered(runner,main,()=>local.FindViewById(Resource.Id.editor_input)==null);
                Check.Require(Directory.Exists(Path.Combine(shared,folder)),"Shared-volume rename did not finish");
            }
            runner.RunOnMainSync(()=>{
                UiWait.Tree(remote).OfType<CompoundButton>().Single().PerformClick();using var state=new Bundle();editor.Store(state);
                Check.Require(state.GetStringArray("paths")!.Contains(folder),"First opposite tick did not enter the saved pair draft");
            });
        } finally {Directory.Delete(shared,true);}
    }
    /// <summary>A folder that cannot be read says why in its row, in our own words or the general ones, with Retry; the exact reason is in the log, once. A taken name does the same on the message line. A cancelled search says and logs nothing.</summary>
    internal static async Task Failures(Instrumentation runner,Main main,TestHost fixture) {
        const string label="failing account",remote="/Failing",child="listed-child";
        string general=global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed),denied=global::SyncShark.Core.Contracts.Text.Get(TextKey.RootLocalAccessDenied);
        var id=Connections.CreateConnectionId(label); var connections=new Connections(); string root=fixture.Disk.State,readRoot=root;
        bool Says(ViewGroup tree,string line)=>Laid(tree).OfType<TextView>().Any(v=>v is not Button && v.IsShown && v.Text==line);
        Button? Retry(ViewGroup tree)=>Laid(tree).OfType<Button>().SingleOrDefault(v=>v.IsShown && v.Text==ClientText.Get("Retry"));
        async Task<Pair> Opened(string? pair) {
            var editor=new Pair(main); Task open=null!; runner.RunOnMainSync(()=>open=editor.Open(null,pair,null));
            await StageLimit.Run("editor opens for a failed read",token=>open.WaitAsync(token)); return editor;
        }
        async Task<ViewGroup> Fails(Pair editor,string side,string path,string line,string type,string exact) {
            ViewGroup tree=null!; var logged=UpdateCheckTests.Results(nameof(FolderChildren));
            runner.RunOnMainSync(()=>{ tree=Tree(editor,side,path); Root(tree).PerformClick(); });
            await UiWait.Rendered(runner,main,()=>Retry(tree)!=null,"the folder that cannot be read offers Retry");
            runner.RunOnMainSync(()=>Check.Require(Says(tree,line) && !Says(tree,exact),"The row does not say: "+line));
            Check.Require(logged() is [var entry] && entry.StartsWith(type+"|",StringComparison.Ordinal) && entry.Contains(exact,StringComparison.Ordinal),"The exact reason is not in the log once: "+string.Join(", ",logged()));
            return tree;
        }
        try {
            var fresh=await Opened(null);
            await Fails(fresh,OptionKeys.LocalValue,root,denied,nameof(UnauthorizedAccessException),nameof(UnauthorizedAccessException));
            await Fails(fresh,OptionKeys.LocalValue,root+"\0",general,nameof(IOException),nameof(IOException)+": "); // Android cannot resolve a path with this character.

            await fixture.Add(id,remote); await StageLimit.Run("the store takes the pause",token=>fixture.Store.Pairs.SetPausedAsync([id],true,token));
            connections.SetConnected(root,ref readRoot,id,true,label);
            var cloud=fixture.Accounts[id]; cloud.User.CreateFolder(remote+"/"+child);
            var saved=await Opened(id);
            cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,1,FaultKind.ListingFailed));
            var tree=await Fails(saved,SetExclusion.Remote,remote,general,nameof(System.ComponentModel.WarningException),nameof(InventoryIncompleteException));
            runner.RunOnMainSync(()=>Retry(tree)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>Row(tree,child)!=null && Retry(tree)==null && !Says(tree,general),"Retry lists the folder");

            // The name is taken after the folder was listed, so the create itself meets it.
            cloud.User.Create(remote+"/"+ClientText.Get(ClientKey.NewFolder),[1]); var taken=UpdateCheckTests.Results(nameof(NewFolderEdit));
            runner.RunOnMainSync(()=>UiWait.Tree(tree).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick());
            await UiWait.Rendered(runner,main,()=>main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} line && line.Text==main.GetString(Resource.String.picker_conflict),"a taken name is named");
            Check.Require(taken() is [var clash] && clash.StartsWith(ApiResult.Conflict+"|",StringComparison.Ordinal) && clash.Length>ApiResult.Conflict.Length+1,"The taken name is not in the log once: "+string.Join(", ",taken()));

            var searched=UpdateCheckTests.Results(nameof(ItemSearch)); int refused=0;
            runner.RunOnMainSync(()=>{
                var box=UiWait.Tree(tree).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
                box.Text="cancelled"; box.OnEditorAction(ImeAction.Search);
                // The account can have refused already. Then this search failed before it was cancelled: the tree says so, and the log rightly has it.
                refused=Says(tree,general) ? 1 : 0; Check.Require(searched().Length==refused,"The log and the tree differ about the first search: "+string.Join(", ",searched()));
                box.Text="";
                Check.Require(!Says(tree,general) && Row(tree,PathNames.Name(remote))!=null,"A cancelled search is reported");
                box.Text="failed"; box.OnEditorAction(ImeAction.Search); // The test account has no search.
            });
            await UiWait.Rendered(runner,main,()=>Says(tree,general),"the failed search says so");
            Check.Require(searched().Length==refused+1,"A failed search is not in the log, or a cancelled one is: "+string.Join(", ",searched()));
        } finally {
            connections.SetConnected(root,ref readRoot,id,false);
            if(fixture.Accounts.ContainsKey(id)) { await StageLimit.Run("the store removes the pair",token=>fixture.Store.Pairs.RemoveAsync(id,token)); fixture.Accounts.Remove(id); }
            await ScreensTests.RefreshPairs(runner,main);
        }
    }
    /// <summary>A failure that reaches the screen's message line says our words, never the system's, and the host's own sentence as it stands; either is in the log once. One of a stopped read says and logs nothing.</summary>
    private static void MessageLine(Instrumentation runner,Main main) => runner.RunOnMainSync(()=>{
        const string raw="raw system text"; var stopped=UpdateCheckTests.Results(main.GetType().Name); var line=main.FindViewById<TextView>(Resource.Id.screen_message)!;
        static Task Device()=>Task.FromException(new IOException(raw));
        static Task Host()=>new ScreenHost(default,(_,_,_,_)=>Task.FromResult(new ApiResult(ApiResult.Failed,Reason:raw))).Call(ScreenHost.Method(nameof(AccountList)),new AccountList());
        main.Message(null); main.Run(Device,new CancellationToken(true));
        Check.Require(!line.IsShown && stopped().Length==0,"A stopped read is reported");
        foreach(var (fault,said) in new (Func<Task>,string)[]{(Device,global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)),(Host,raw)}) {
            var logged=UpdateCheckTests.Results(main.GetType().Name); main.Message(null); main.Run(fault);
            Check.Require(line.IsShown && line.Text==said,"The message line does not say "+said+": "+line.Text);
            Check.Require(logged() is [var entry] && entry.Contains(raw,StringComparison.Ordinal),"The exact reason is not in the log once: "+string.Join(", ",logged()));
        }
        main.Message(null);
    });
    private static async Task Feedback(Instrumentation runner,Main main){
        var pending=new TaskCompletionSource();Task load=null!;LinearLayout group=null!;bool busy=false;int delivered=0;
        runner.RunOnMainSync(()=>{
            group=new(main);main.Page.AddView(group);
            void Under(View? line,bool reading){group.RemoveAllViews();if(line!=null)group.AddView(line);busy=reading;}
            void Retry()=>load=InlineFolderLoad.Show(main,()=>Task.FromResult(Array.Empty<FolderChild>()),items=>{ Check.Require(items.Length==0,"Expected empty folder");delivered++; },Under,()=>{});
            load=InlineFolderLoad.Show(main,async()=>{await pending.Task;throw new System.ComponentModel.WarningException(nameof(FolderChild));},_=>throw new InvalidOperationException(),Under,Retry);
            Check.Require(busy && UiWait.Tree(group).OfType<TextView>().Single().Text==ClientText.Get("LoadingRows") && UiWait.Tree(group).OfType<ImageView>().Single().Animation!=null,"Pending row has no loader");pending.SetResult();
        });
        await StageLimit.Run("the failed row is shown",token=>load.WaitAsync(token));
        runner.RunOnMainSync(()=>{
            Check.Require(UiWait.Tree(group).OfType<TextView>().Any(v=>v is not Button && v.Text==nameof(FolderChild)),"The failed row hides its reason");
            var retry=UiWait.Tree(group).OfType<Button>().Single();Check.Require(retry.Text==ClientText.Get("Retry"),"Row cannot retry");retry.PerformClick();
            Check.Require(delivered==1,"Retry delivered its rows "+delivered+" times");
            Check.Require(group.ChildCount==0 && !busy,"Empty result left feedback or a loader");main.Page.RemoveView(group);
        });
    }
}
