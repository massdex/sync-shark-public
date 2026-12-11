using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Host.Presentation;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;
internal static class FolderSettingsTests
{
    internal static async Task InterruptedSave(TestHost world)
    {
        const string id = "pair", folder = "range", name = "range/item";
        byte[] bytes = [5, 2];
        Directory.CreateDirectory(Path.Combine(world.Parent, folder));
        File.WriteAllBytes(Path.Combine(world.Parent, name), bytes);
        await world.Open();
        await world.Add(id);
        CheckDraft(folder);
        CheckMapping(world.Definition(id));
        await CheckSecondCopy(world.Definition(id));
        await world.Start();
        await world.Settle();
        var cloud = world.Accounts[id];
        string remote = PathNames.RootedDropboxPath(world.Definition(id).RemoteRoot, name);
        Check.Require((await cloud.ReadOneAsync(remote, default)).Facts != null, "First sync never uploaded");
        await world.Call("pair.setPaused", new SetPaused(true, id));
        var pair = world.Definition(id);
        Check.Require(pair.Rules.FirstSynced && Pair.ShowFirstSyncChoices(pair, true) && !Pair.ShowFirstSyncChoices(pair, false),
            "Completed pairs need first-sync choices only when confirming roots");
        await world.Call("pair.setExclusion",new SetExclusion(id,[new(folder,FolderStateChange.DropboxOnly)],Preview:true));
        Check.Require(world.Definition(id).Rules.Exclusions.Count == 0 && File.Exists(Path.Combine(world.Parent,name)), "Preview applied a change without confirmation");
        await world.Save(id, folder, FolderStateChange.DropboxOnly);
        Check.Require(world.Definition(id).RemoteRoot == pair.RemoteRoot,"Exclusion moved the Dropbox root");
        Check.Require(world.Definition(id).Rules.Removals.Any(r => r.Path == folder), "Removal was not pending at restart");
        await world.Stop();
        await world.Open();
        await world.Start();
        await world.Call("pair.setPaused", new SetPaused(false, id));
        await world.Settle();
        Check.Require(!File.Exists(Path.Combine(world.Parent, name)) && world.Definition(id).Rules.Removals.Count == 0, "Pending removal not completed");
        Check.Require(Directory.EnumerateFiles(Path.Combine(world.Disk.State, ResourceNames.RootBinFolder), "item", SearchOption.AllDirectories)
            .Any(file => File.ReadAllBytes(file).SequenceEqual(bytes)), "Displaced bytes missing from bin");
        await world.Save(id, folder, FolderStateChange.Synced);
        await world.Settle();
        Check.Require(File.ReadAllBytes(Path.Combine(world.Parent, name)).SequenceEqual(bytes) && world.Definition(id).Rules.FirstSyncs.Count == 0, "Sync again did not restore version");
    }
    private static void CheckMapping(PairDef pair) {
        var choices=new FolderSelection();var mapped=pair with {RemoteRoot="/other"};
        choices.Replace(SetExclusion.Remote,mapped.RemoteRoot);
        Check.Require(choices.Outcome("",mapped with {LocalRoot=""})==null,nameof(mapped.LocalRoot));
        choices.Replace(SyncShark.Cli.Shared.OptionKeys.LocalValue,mapped.LocalRoot);
        Check.Require(choices.Outcome("",mapped with {RemoteRoot=""})==null,nameof(mapped.RemoteRoot));
        Check.Require(choices.Outcome("",mapped)==FolderStateChange.Synced,nameof(FolderStateChange.Synced));
    }
    private static async Task CheckSecondCopy(PairDef pair) {
        const string local=SyncShark.Cli.Shared.OptionKeys.LocalValue,remote=SetExclusion.Remote;
        var parent=nameof(CheckSecondCopy);var parentFolder=nameof(CheckDraft);
        var pc=FolderSelection.Child(local,pair.LocalRoot,parent);var dbx=FolderSelection.Child(remote,pair.RemoteRoot,parent);
        var draft=new FolderDraft();draft.Stage(parent,FolderStateChange.NotSynced);
        foreach(bool present in new[]{true,false}) {
            var cache=new FolderListings();
            await Pair.BrowseChildren(pair,local,pc,(side,path)=>cache.Get(side,path,()=>Task.FromResult<FolderChild[]>(side==local || present?[new(parentFolder,true)]:[])));
            Check.Require(draft.Broken(PathNames.Child(parent,parentFolder),cache.ContainsFolder(remote,dbx,parentFolder))==present,nameof(CheckSecondCopy));
        }
    }
    private static void CheckDraft(string path)
    {
        var draft = new FolderDraft(); var index=FolderDraft.Index([new Exclusion(path,Kept.Remote)]); draft.Load(index.States,index.Below);
        var child=PathNames.Child(path,"nested");
        Check.Require(Pair.Displayed(draft,path,true)==FolderStateChange.NotSynced &&
            Pair.Displayed(draft,child,false)==FolderStateChange.DropboxOnly,"Appeared or inherited saved outcome missing");
        draft.Stage(path,FolderStateChange.PcOnly);
        Check.Require(Pair.Displayed(draft,child,false)==FolderStateChange.PcOnly,"Child did not show the staged parent outcome");
        draft.Stage(path,FolderStateChange.Synced,true);
        Check.Require(Pair.Displayed(draft,path,true)==FolderStateChange.Synced && Pair.Displayed(draft,child,false)==FolderStateChange.Synced,"Staging did not override the stored outcome");
    }

    internal static async Task Editor(Instrumentation runner,Main main,CancellationToken ct)
    {
        var editor = new Pair(main);
        using var disk = new TestStorage(main);
        using var create = new Bundle();
        const string name="draft pair",remote="/nested/root",account="fixture account";
        create.PutString("name",name); create.PutString("local",disk.Root); create.PutString("remote",remote); create.PutString("account",account);
        create.PutStringArray("local.picks",[disk.Root]); create.PutStringArray("remote.picks",[remote]);
        try {
            await Open(runner,editor,create,null,ct);
            await InlineTreeTests.Run(runner,main,editor,disk.Root);
            runner.RunOnMainSync(()=>CheckRow(main));
            var summary=await CancelSave(runner,editor,ct);
            foreach (var value in new[]{main.GetString(Resource.String.pair_name),name,main.GetString(Resource.String.editor_phone_folder),disk.Root,
                main.GetString(Resource.String.editor_dropbox_folder),remote,ClientText.Get(ClientKey.Account),account,main.GetString(Resource.String.editor_first_sync),
                FirstSyncChoice.DiffersText(FirstSyncChoice.DefaultDiffers,DeviceWords.Device),FirstSyncChoice.OneSideText(FirstSyncChoice.DefaultOneSide)})
                Check.Require(summary.Contains(value,StringComparison.Ordinal),"Create summary missing " + value);
            using var after = new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            foreach(var key in new[]{"name","local","remote","account"}) Check.Require(after.GetString(key)==create.GetString(key),"Cancel lost " + key);
            var pairs=await main.Host.Rows<PairInfo>("pair.list",afterId=>new PageFrom(afterId,DefinitionOnly:true));
            Check.Require(pairs.Select(p=>p.Definition.Id).SequenceEqual(["pair"]),"Cancel changed the saved pairs");
            await DropboxPeerExit(runner,main,editor,ct);
            await FolderPageTicks(runner,main,editor,disk.Root,ct);
            var saved=ScreenHost.Value<PairInfo>(await main.Host.Call("pair.get",new PairId("pair"))).Definition;
            foreach(var rename in new[]{false,true}) {
                var existing=new Pair(main);await Open(runner,existing,null,saved.Id,ct);
                await InlineTreeTests.OppositeTick(runner,main,existing,saved,rename);
            }
            await CancelExclusion(runner,main,editor,ct);
            await RecreateFolderPage(runner,main,ct);
        } finally { runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_settings;main.Navigation.SelectedItemId=Resource.Id.tab_pairs;}); }
    }

    private static async Task DropboxPeerExit(Instrumentation runner,Main main,Pair editor,CancellationToken ct)
    {
        using var opening=new Bundle(); runner.RunOnMainSync(()=>editor.Store(opening));
        runner.RunOnMainSync(()=>{
            Expand(main,Resource.String.expand_dropbox,Resource.String.editor_dropbox_folder);
            using var page=new Bundle(); editor.Store(page);
            Check.Require(page.ContainsKey("browserPath"),"Dropbox expand did not open its folder page");
            Check.Require(main.FindViewById(Resource.Id.folder_cancel)!.PerformClick(),"Cannot cancel Dropbox explorer");
        });
        var root=opening.GetString("remote")!;
        using var live=new Bundle(opening); live.PutBundle("folderOpening",opening); live.PutString("browserPath",root);
        live.PutStringArray("remote.holes",[PathNames.Child(root,"unchecked")]);
        await Open(runner,editor,live,null,ct);
        bool leftPair=false;
        runner.RunOnMainSync(()=>{
            editor.Leave(()=>leftPair=true); // Same destination overload used by the peer tabs.
            var message=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Last(v=>v?.IsShown==true);
            Check.Require(message!.Text==main.GetString(Resource.String.picker_discard),"Peer tab offered to save the pair instead of resolving the open picker");
            ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
        });
        runner.WaitForIdleSync();
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(!leftPair && !after.ContainsKey("browserPath") && after.GetStringArray("remote.holes")!.Length==0 && after.GetString("name")==opening.GetString("name"),"Peer tab did not return to the original pair draft");
    }

    private static async Task FolderPageTicks(Instrumentation runner,Main main,Pair editor,string root,CancellationToken ct)
    {
        const string name="popout-child"; var child=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        foreach(var action in new[]{Resource.Id.folder_cancel,global::Android.Resource.Id.Button1,Resource.Id.folder_save}) {
            runner.RunOnMainSync(()=>{
                Expand(main,Resource.String.expand_phone,Resource.String.editor_phone_folder);
            });
            bool toggled=false;
            while(!toggled) {
                ct.ThrowIfCancellationRequested(); runner.WaitForIdleSync();
                runner.RunOnMainSync(()=>{
                    var list=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<LinearLayout>(Resource.Id.folder_children)).Last(v=>v?.IsShown==true)!;
                    var row=Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!).FirstOrDefault(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text==name);
                    if(row==null)return;
                    toggled=ListRow.Trailing(row).GetChildAt(0)!.PerformClick();
                    using var live=new Bundle(); editor.Store(live);
                    Check.Require(live.GetStringArray("local.holes")!.Contains(child),"Pop-out tick did not update the draft");
                    if(action!=global::Android.Resource.Id.Button1) Check.Require(list.RootView!.FindViewById(action)!.PerformClick(),"Folder action was unavailable");
                });
                if(!toggled)await Task.Yield();
            }
            if(action==global::Android.Resource.Id.Button1) {
                runner.SendKeyDownUpSync(global::Android.Views.Keycode.Back); runner.WaitForIdleSync();
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(action));
                runner.WaitForIdleSync();
            }
            using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            Check.Require(after.GetStringArray("local.holes")!.Contains(child)==(action==Resource.Id.folder_save),"Folder action kept the wrong selection");
        }
    }

    private static void Expand(Main main,int expand,int info)
    {
        var fields=main.FindViewById<LinearLayout>(Resource.Id.editor_fields)!;
        var views=ShellNavigationTests.Tree(fields);
        var title=views.OfType<TextView>().Single(v=>v.Id==Resource.Id.row_title && v.Text==main.GetString(info));
        var information=(global::Android.Views.View)title.Parent!.Parent!;
        Check.Require(!information.Clickable,"Folder information must not open the explorer");
        var button=views.Single(v=>v.ContentDescription==main.GetString(expand));
        Check.Require(button.PerformClick(),"Explorer expand action missing");
    }

    private static void CheckRow(Main main)
    {
        int opened=0,toggled=0;
        var parent=new LinearLayout(main);var row=FolderRow.Create(parent,()=>opened++);
        FolderRow.Bind(row,nameof(CheckRow),new FolderRow(main.GetString(Resource.String.editor_mixed_folders),null,false,()=>toggled++));
        var tick=(Google.Android.Material.CheckBox.MaterialCheckBox)ListRow.Trailing(row).GetChildAt(0)!;
        Check.Require(tick.CheckedState==Google.Android.Material.CheckBox.MaterialCheckBox.StateIndeterminate,nameof(tick.CheckedState));
        row.PerformClick();Check.Require(opened==1 && toggled==0,nameof(opened));
        tick.PerformClick();Check.Require(opened==1 && toggled==1,nameof(toggled));
    }

    private static Task Open(Instrumentation runner,Pair editor,Bundle state,string? id,CancellationToken ct)
    {
        Task work=Task.CompletedTask; runner.RunOnMainSync(()=>work=editor.Open(state,id,null)); return work.WaitAsync(ct);
    }

    private static async Task<string> CancelSave(Instrumentation runner,Pair editor,CancellationToken ct)
    {
        Task<bool>? save=null; string? message=null;
        runner.RunOnMainSync(()=>save=editor.Save());
        while(message==null) {
            ct.ThrowIfCancellationRequested();
            runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>{
                var text=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)).LastOrDefault(t=>t?.IsShown==true);
                if(text!=null) { message=text.Text; ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); }
            });
            if(message==null && save!.IsCompleted) throw new InvalidOperationException("Save finished before confirmation: " + await save);
            await Task.Yield();
        }
        Check.Require(!await save!.WaitAsync(ct),"Cancel reported Save completed"); return message;
    }

    private static async Task RecreateFolderPage(Instrumentation runner,Main main,CancellationToken ct)
    {
        const string side=SyncShark.Cli.Shared.OptionKeys.LocalValue, child="P/C";
        var ticks=new FolderDraft();
        ticks.Toggle(side,"A",false); ticks.Toggle(side,"P",false); ticks.Toggle(side,"A",false); ticks.Toggle(side,child,false);
        Check.Require(ticks.Staged.Count==2 && ticks.Staged["P"]==FolderStateChange.PcOnly && ticks.Staged[child]==FolderStateChange.Synced && ticks.Tick(child,side)==true,"Missing child exception in fixture");
        var first=new Pair(main); await Open(runner,first,new Bundle(),"pair",ct);
        using var original=new Bundle(); runner.RunOnMainSync(()=>first.Store(original));
        // Persist child first, independent of the runtime dictionary's slot reuse.
        original.PutStringArray("paths",[child,"P"]);
        foreach(var (path,value) in ticks.Staged) { var row=new Bundle(); row.PutString("state",value); original.PutBundle("folder:"+path,row); }
        await Open(runner,first,original,"pair",ct);
        using var opening=new Bundle(); runner.RunOnMainSync(()=>first.Store(opening));
        using var live=new Bundle(opening); live.PutBundle("folderOpening",opening); live.PutString("browserPath","P");
        live.PutStringArray("paths",[child,"P","A"]); var extra=new Bundle(); extra.PutString("state",FolderStateChange.DropboxOnly); live.PutBundle("folder:A",extra);
        var recreated=new Pair(main); await Open(runner,recreated,live,"pair",ct);
        runner.RunOnMainSync(()=>{
            void CheckState(params string[] paths) {
                using var state=new Bundle(); recreated.Store(state);
                Check.Require(state.GetStringArray("paths")!.ToHashSet().SetEquals(paths) && state.GetBundle("folder:"+child)?.GetString("state")==FolderStateChange.Synced && state.GetBundle("folder:P")?.GetString("state")==FolderStateChange.PcOnly,"Restoring the page lost its parent or child tick");
            }
            CheckState(child,"P","A");
            Check.Require(main.FindViewById(Resource.Id.folder_cancel)!.PerformClick(),"Cannot cancel the recreated picker");
            CheckState(child,"P");
        });
    }

    private static async Task CancelExclusion(Instrumentation runner,Main main,Pair editor,CancellationToken ct)
    {
        const string id="pair",path="staged-folder";
        using var staged=new Bundle(); using var row=new Bundle();
        row.PutString("state",FolderStateChange.NotSynced); staged.PutStringArray("paths",[path]); staged.PutBundle("folder:"+path,row);
        await Open(runner,editor,staged,id,ct);
        var preview=await CancelSave(runner,editor,ct);
        Check.Require(preview.Contains(path) && preview.Contains(FolderChangeText.StateName(FolderStateChange.NotSynced,DeviceWords.Device)),"Wrong exclusion preview");
        var pair=ScreenHost.Value<PairInfo>(await main.Host.Call("pair.get",new PairId(id))).Definition;
        Check.Require(pair.Rules.Exclusions.All(r=>r.Path!=path),"Cancel saved the proposed exclusion");
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(after.GetStringArray("paths")!.Contains(path),"Cancel discarded staged changes");
    }
}
