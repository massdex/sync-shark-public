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
        runner.RunOnMainSync(()=>{editor.Store(before);connect=editor.Connected(Task.FromResult(new ApiResult(ApiResult.Ok,new AccountId(nameof(InlineTreeTests)))));});
        await connect;runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(before.GetString("account")==after.GetString("account") && before.GetString("remote")==after.GetString("remote") && before.GetStringArray("remote.picks")!.SequenceEqual(after.GetStringArray("remote.picks")!),"Connecting switched the draft account or remote selection");
        await Edit(runner,main,editor,root);await Feedback(runner,main);MessageLine(runner,main);
    }
    private static async Task Edit(Instrumentation runner,Main main,Pair editor,string root){
        ViewGroup tree=null!;string parent=Directory.CreateDirectory(Path.Combine(root,"parent")).FullName;
        Directory.CreateDirectory(Path.Combine(parent,"parent-child"));Directory.CreateDirectory(Path.Combine(parent,"other"));
        IEnumerable<View> Views()=>UiWait.Tree(tree);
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
    internal static ViewGroup Tree(Pair editor,string side,string root) => editor.Explorer(side,root);
    /// <summary>The row of the folder a tree starts at.</summary>
    internal static View Root(ViewGroup tree) => Rows(tree)[0];
    /// <summary>The same, opened until the named child is listed.</summary>
    internal static async Task<ViewGroup> Branch(Instrumentation runner,Main main,Pair editor,string side,string root,string child) {
        ViewGroup tree=null!;
        runner.RunOnMainSync(()=>{ tree=Tree(editor,side,root); if(Row(tree,child)==null) Root(tree).PerformClick(); });
        await UiWait.Rendered(runner,main,()=>Row(tree,child)!=null); return tree;
    }
    internal static View? Row(ViewGroup tree,string title) =>
        UiWait.Tree(tree).OfType<TextView>().SingleOrDefault(v=>v.Id==Resource.Id.row_title && v.Text==title) is {} text ? (View)text.Parent!.Parent! : null;
    internal static CompoundButton Tick(ViewGroup tree,string title) => Tick(Row(tree,title)!);
    internal static CompoundButton Tick(View row) => (CompoundButton)ListRow.Trailing(row).GetChildAt(0)!;
    private static View[] Rows(params ViewGroup[] trees) => trees.SelectMany(UiWait.Tree).Where(v=>v.Id==Resource.Id.row_title).Select(v=>(View)v.Parent!.Parent!).ToArray();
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
    internal static async Task OppositeTick(Instrumentation runner,Main main,Pair editor,PairDef saved,bool rename){
        var shared=FolderAccess.Create(FolderAccess.SharedRoot,Guid.NewGuid().ToString("N"));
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
        bool Says(ViewGroup tree,string line)=>UiWait.Tree(tree).OfType<TextView>().Any(v=>v is not Button && v.IsShown && v.Text==line);
        Button? Retry(ViewGroup tree)=>UiWait.Tree(tree).OfType<Button>().SingleOrDefault(v=>v.IsShown && v.Text==ClientText.Get("Retry"));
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

            await fixture.Add(id,remote); await fixture.Store.Pairs.SetPausedAsync([id],true,default);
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

            var searched=UpdateCheckTests.Results(nameof(ItemSearch));
            runner.RunOnMainSync(()=>{
                var box=UiWait.Tree(tree).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
                box.Text="cancelled"; box.OnEditorAction(ImeAction.Search); box.Text="";
                Check.Require(!Says(tree,general) && Row(tree,PathNames.Name(remote))!=null,"A cancelled search is reported");
                box.Text="failed"; box.OnEditorAction(ImeAction.Search); // The test account has no search.
            });
            await UiWait.Rendered(runner,main,()=>Says(tree,general),"the failed search says so");
            Check.Require(searched().Length==1,"A failed search is not in the log, or a cancelled one is: "+string.Join(", ",searched()));
        } finally {
            connections.SetConnected(root,ref readRoot,id,false);
            if(fixture.Accounts.ContainsKey(id)) { await fixture.Store.Pairs.RemoveAsync(id,default); fixture.Accounts.Remove(id); }
            await ScreensTests.RefreshPairs(runner,main);
        }
    }
    /// <summary>A failure that reaches the screen's message line says our words, never the system's, and the host's own sentence as it stands; either is in the log once. One of a stopped read says and logs nothing.</summary>
    private static void MessageLine(Instrumentation runner,Main main) => runner.RunOnMainSync(()=>{
        const string raw="raw system text"; var stopped=UpdateCheckTests.Results(main.GetType().Name); var line=main.FindViewById<TextView>(Resource.Id.screen_message)!;
        static Task Device()=>Task.FromException(new Java.IO.IOException(raw));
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
        var pending=new TaskCompletionSource();Task load=null!;LinearLayout group=null!;Button row=null!;
        runner.RunOnMainSync(()=>{
            group=new(main);row=new(main);main.Page.AddView(row);main.Page.AddView(group);
            void Retry()=>load=InlineFolderLoad.Show(row,group,()=>Task.FromResult(Array.Empty<FolderChild>()),items=>Check.Require(items.Length==0,"Expected empty folder"),()=>{});
            load=InlineFolderLoad.Show(row,group,async()=>{await pending.Task;throw new System.ComponentModel.WarningException(nameof(FolderChild));},_=>throw new InvalidOperationException(),Retry);
            Check.Require(UiWait.Tree(group).OfType<TextView>().Single().Text==ClientText.Get("LoadingRows") && UiWait.Tree(group).OfType<ImageView>().Single().Animation!=null,"Pending row has no loader");pending.SetResult();
        });
        await load;
        runner.RunOnMainSync(()=>{
            Check.Require(UiWait.Tree(group).OfType<TextView>().Any(v=>v is not Button && v.Text==nameof(FolderChild)),"The failed row hides its reason");
            var retry=UiWait.Tree(group).OfType<Button>().Single();Check.Require(retry.Text==ClientText.Get("Retry"),"Row cannot retry");retry.PerformClick();
            Check.Require(group.ChildCount==0 && row.Enabled,"Empty result left feedback or a loader");main.Page.RemoveView(row);main.Page.RemoveView(group);
        });
    }
}
