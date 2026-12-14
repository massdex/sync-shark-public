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
            var header=(ViewGroup)cells.Single(v=>v.ContentDescription==main.GetString(Resource.String.expand_dropbox)).Parent!;
            Check.Require(UiWait.Tree(header).OfType<ImageButton>().Single(v=>v.ContentDescription==accountLabel).PerformClick(),accountLabel);
        });
        ListView? choices=null;
        await UiWait.Rendered(runner,main,()=> (choices=WindowInspector.GlobalWindowViews
            .Where(root=>root!=main.Window!.DecorView).SelectMany(UiWait.Tree).OfType<ListView>()
            .LastOrDefault(v=>v.HasWindowFocus && v.IsShown && v.ChildCount>0))!=null);
        runner.RunOnMainSync(()=>{
            Check.Require(choices!.GetItemAtPosition(choices.Count-1)?.ToString()==main.GetString(Resource.String.editor_add_account),"Account footer missing");
            var selected=UiWait.Tree(choices).OfType<CompoundButton>().Single(v=>v.IsShown && v.Checked);
            Check.Require(choices.GetItemAtPosition(choices.GetPositionForView(selected))?.ToString()==accountLabel,"Wrong account checked");
        });
        runner.SendKeyDownUpSync(Keycode.Back);
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && !choices!.IsShown);
        using var before=new Bundle();using var after=new Bundle();Task connect=Task.CompletedTask;
        runner.RunOnMainSync(()=>{editor.Store(before);connect=editor.Connected(Task.FromResult(new ApiResult(ApiResult.Ok,new AccountId(nameof(InlineTreeTests)))));});
        await connect;runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(before.GetString("account")==after.GetString("account") && before.GetString("remote")==after.GetString("remote") && before.GetStringArray("remote.picks")!.SequenceEqual(after.GetStringArray("remote.picks")!),"Connecting switched the draft account or remote selection");
        await Edit(runner,main,editor,root);await Feedback(runner,main);
    }
    private static async Task Edit(Instrumentation runner,Main main,Pair editor,string root){
        ViewGroup tree=null!;string parent=Directory.CreateDirectory(Path.Combine(root,"parent")).FullName;
        Directory.CreateDirectory(Path.Combine(parent,"parent-child"));Directory.CreateDirectory(Path.Combine(parent,"other"));
        IEnumerable<View> Views()=>UiWait.Tree(tree);
        runner.RunOnMainSync(()=>{
            var open=editor.ExplorerRoot(OptionKeys.LocalValue,root,root,root,main.GetDrawable(Resource.Drawable.ic_phone),Resource.String.expand_phone,()=>{},out _);
            tree=(ViewGroup)open.Parent!.Parent!;var rootTitle=Views().OfType<TextView>().Single(v=>v.Id==Resource.Id.row_title && v.Text==root);
            ((View)rootTitle.Parent!.Parent!).PerformClick();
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
        runner.RunOnMainSync(()=>Views().Single(v=>v.ContentDescription==main.GetString(Resource.String.picker_new)).PerformClick());
        await UiWait.Rendered(runner,main,()=>Views().Any(v=>v.Id==Resource.Id.editor_input));
        runner.RunOnMainSync(()=>{
            var input=Views().OfType<EditText>().Single(v=>v.Id==Resource.Id.editor_input);
            Check.Require(Directory.Exists(Path.Combine(parent,input.Text!)),"Inline field did not edit the newly created child");input.Text="renamed";input.OnEditorAction(ImeAction.Done);
        });
        await UiWait.Rendered(runner,main,()=>Views().OfType<TextView>().Any(v=>v.Id==Resource.Id.row_title && v.Text=="renamed"));
        Check.Require(Directory.Exists(Path.Combine(parent,"renamed")),"Rename escaped parent");
        runner.RunOnMainSync(()=>((ViewGroup)tree.Parent!).RemoveView(tree));
    }
    internal static async Task OppositeTick(Instrumentation runner,Main main,Pair editor,PairDef saved,bool rename){
        var shared=FolderAccess.Create(FolderAccess.SharedRoot,Guid.NewGuid().ToString("N"));
        try {
            ViewGroup local=null!,remote=null!;const string folder="peer";
            runner.RunOnMainSync(()=>{
                ViewGroup Tree(string side,string path,int label)=>(ViewGroup)editor.ExplorerRoot(side,path,folder,folder,main.GetDrawable(Resource.Drawable.ic_pairs),label,()=>{},out _).Parent!.Parent!;
                local=Tree(OptionKeys.LocalValue,shared,Resource.String.expand_phone);
                remote=Tree(SetExclusion.Remote,FolderSelection.Child(SetExclusion.Remote,saved.RemoteRoot,folder),Resource.String.expand_dropbox);
                UiWait.Tree(local).Single(v=>v.ContentDescription==main.GetString(Resource.String.picker_new)).PerformClick();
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
    private static async Task Feedback(Instrumentation runner,Main main){
        var pending=new TaskCompletionSource<FolderChild[]>();Task load=null!;LinearLayout group=null!;Button row=null!;
        runner.RunOnMainSync(()=>{
            group=new(main);row=new(main);main.Page.AddView(row);main.Page.AddView(group);
            void Retry()=>load=InlineFolderLoad.Show(row,group,()=>Task.FromResult(Array.Empty<FolderChild>()),items=>Check.Require(items.Length==0,"Expected empty folder"),()=>{});
            load=InlineFolderLoad.Show(row,group,()=>pending.Task,_=>throw new InvalidOperationException(),Retry);
            Check.Require(UiWait.Tree(group).OfType<TextView>().Single().Text==ClientText.Get("LoadingRows") && UiWait.Tree(group).OfType<ImageView>().Single().Animation!=null,"Pending row has no loader");pending.SetException(new IOException(nameof(FolderChild)));
        });
        await load;
        runner.RunOnMainSync(()=>{
            var retry=UiWait.Tree(group).OfType<Button>().Single();Check.Require(retry.Text==ClientText.Get("Retry"),"Row cannot retry");retry.PerformClick();
            Check.Require(group.ChildCount==0 && row.Enabled,"Empty result left feedback or a loader");main.Page.RemoveView(row);main.Page.RemoveView(group);
        });
    }
}
