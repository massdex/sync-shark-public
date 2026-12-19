using Android.App;
using Android.OS;
using Android.Views;
using Android.Views.Inspectors;
using Google.Android.Material.Tabs;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Host.Presentation;
using SyncShark.Dropbox;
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

    internal static async Task Editor(Instrumentation runner,Main main,TestHost fixture)
    {
        var editor = new Pair(main);
        using var disk = new TestStorage(main);
        using var create = new Bundle();
        const string name="draft pair",remote="/nested/root",label="fixture account";
        var account=Connections.CreateConnectionId(label);
        create.PutString("name",name); create.PutString("local",disk.Root); create.PutString("remote",remote); create.PutString("account",account);
        create.PutStringArray("local.picks",[disk.Root]); create.PutStringArray("remote.picks",[remote]);
        try {
            await OpenWithAccounts(runner,main,editor,fixture.Disk.State,create,label);
            runner.RunOnMainSync(()=>FirstSync(main,true));
            var probe=new FakeDropbox(TimeProvider.System);
            fixture.Accounts.Add(account,probe);
            string summary;
            try {
                probe.User.CreateFolder(remote);
                probe.Faults.Add(new(nameof(IRemoteReader.RootIdAsync),0,1,FaultKind.CursorReset));
                summary=await CancelSave(runner,main,editor);
                Check.Require(probe.Faults.PendingCount==1,"Cancel sent the create request to the host");
                await InvalidCreate(runner,main,editor);
                Check.Require(probe.Faults.PendingCount==1,"Invalid rules reached the provider");
            } finally { fixture.Accounts.Remove(account); }
            foreach (var value in new[]{main.GetString(Resource.String.pair_name),name,main.GetString(Resource.String.editor_phone_folder),disk.Root,
                main.GetString(Resource.String.editor_dropbox_folder),remote,ClientText.Get(ClientKey.Account),label,main.GetString(Resource.String.editor_first_sync),
                FirstSyncChoice.DiffersText(FirstSyncChoice.DefaultDiffers,DeviceWords.Device),FirstSyncChoice.OneSideText(FirstSyncChoice.DefaultOneSide)})
                Check.Require(summary.Contains(value,StringComparison.Ordinal),"Create summary missing " + value);
            using var after = new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            foreach(var key in new[]{"name","local","remote","account"}) Check.Require(after.GetString(key)==create.GetString(key),"Cancel lost " + key);
            var pairs=await main.Host.Rows<PairInfo>("pair.list",afterId=>new PageFrom(afterId,DefinitionOnly:true));
            Check.Require(pairs.Select(p=>p.Definition.Id).SequenceEqual(["pair"]),"Cancel changed the saved pairs");
            await DropboxPeerExit(runner,main,editor);
            await FolderPageTicks(runner,main,editor,disk.Root);
            var saved=ScreenHost.Value<PairInfo>(await main.Host.Call("pair.get",new PairId("pair"))).Definition;
            foreach(var rename in new[]{false,true}) {
                var existing=new Pair(main);await Open(runner,existing,null,saved.Id);
                await InlineTreeTests.OppositeTick(runner,main,existing,saved,rename);
            }
            await CancelExclusion(runner,main,editor);
            await ChangedPreview(runner,main,editor,fixture,saved);
            await RecreateFolderPage(runner,main);
            await FolderPickerTests.SavedPhone(runner,main,fixture,saved);
            await IgnoreEdits(runner,main,fixture,saved.Id);
        } finally { runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_settings;main.Navigation.SelectedItemId=Resource.Id.tab_pairs;}); }
    }

    private static async Task InvalidCreate(Instrumentation runner,Main main,Pair editor)
    {
        Task<bool> save=null!;
        runner.RunOnMainSync(()=>{
            main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select();
            main.FindViewById<EditText>(Resource.Id.editor_input)!.Text="FileName:bad/path";
            save=editor.Save();
        });
        await UiWait.Rendered(runner,main,()=>save.IsCompleted || WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<Button>(global::Android.Resource.Id.Button1)?.IsShown==true));
        if (!save.IsCompleted) runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
        Check.Require(!await StageLimit.Run("Invalid create",token=>save.WaitAsync(token)),"Invalid create succeeded");
        runner.RunOnMainSync(()=>{
            var field=main.FindViewById<EditText>(Resource.Id.editor_input)!;
            Check.Require(field.Text=="FileName:bad/path" && field.Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"Create lost the invalid rule or its refusal");
            field.Text=""; main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(0)!.Select();
        });
    }

    private static async Task IgnoreEdits(Instrumentation runner,Main main,TestHost fixture,string id)
    {
        var before=fixture.Definition(id).Rules.Ignores.ToArray();
        var a=new IgnoreRule(IgnoreRule.KindName.FileName,"a"); var c=a with {Value="c"};
        var editor=new Pair(main);
        EditText Field()=>main.FindViewById<EditText>(Resource.Id.editor_input)!;
        async Task<bool> Save(string text) {
            Task<bool> send=null!;
            runner.RunOnMainSync(()=>{ Field().Text=text; send=editor.Save(); });
            return await StageLimit.Run("Save ignore rules",token=>send.WaitAsync(token));
        }
        try {
            await fixture.Call("pair.update",new PairUpdate(id,[a]));
            await Open(runner,editor,null,id);
            runner.RunOnMainSync(()=>main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select());
            await fixture.Call("pair.update",new PairUpdate(id,[a,c]));
            const string bad="FileName:b;FileName:bad/path";
            Check.Require(!await Save(bad) && fixture.Definition(id).Rules.Ignores.SequenceEqual([a,c]),"Invalid draft saved a prefix");
            runner.RunOnMainSync(()=>Check.Require(Field().Enabled && Field().Text==bad && Field().Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"Missing editable ignore field refusal"));
            Check.Require(await Save("FileName:a;FileName:J\u030C") && PairDraft.IgnoreText(fixture.Definition(id).Rules.Ignores)=="FileName:a;FileName:c;FileName:j\u030C","Lost the independent edit or prepared the value twice");
            using var state=new Bundle(); runner.RunOnMainSync(()=>editor.Store(state));
            Check.Require(state.GetString("ignores")=="FileName:a;FileName:c;FileName:j\u030C","Editor did not adopt the saved spelling");
            Check.Require(await Save("FileName:a;FileName:c") && fixture.Definition(id).Rules.Ignores.SequenceEqual([a,c]),"Displayed rule was not removable");
            foreach(var sigma in new[]{"ΟΣ","Οσ"}) {
                Check.Require(await Save("FileName:"+sigma) && fixture.Definition(id).Rules.Ignores is [{Value:"οσ"}],"Wrong invariant sigma spelling");
            }
        } finally { await fixture.Call("pair.update",new PairUpdate(id,before)); }
    }

    private static async Task OpenWithAccounts(Instrumentation runner,Main main,Pair editor,string root,Bundle draft,string label)
    {
        var connections=new Connections();
        var readRoot=root;
        var current=draft.GetString("account")!;
        var other=Connections.CreateConnectionId("other account");
        try {
            connections.SetConnected(root,ref readRoot,other,true,"Other");
            connections.SetConnected(root,ref readRoot,current,true,label);
            await Open(runner,editor,draft,null);
            await InlineTreeTests.Run(runner,main,editor,draft.GetString("local")!,label);
        } finally {
            connections.SetConnected(root,ref readRoot,current,false);
            connections.SetConnected(root,ref readRoot,other,false);
        }
    }

    private static async Task DropboxPeerExit(Instrumentation runner,Main main,Pair editor)
    {
        using var opening=new Bundle(); runner.RunOnMainSync(()=>editor.Store(opening));
        runner.RunOnMainSync(()=>{
            Expand(main,Resource.String.expand_dropbox);
            using var page=new Bundle(); editor.Store(page);
            Check.Require(page.ContainsKey("browserPath"),"Dropbox expand did not open its folder page");
            Check.Require(main.FindViewById(Resource.Id.folder_cancel)!.PerformClick(),"Cannot cancel Dropbox explorer");
        });
        var root=opening.GetString("remote")!;
        using var live=new Bundle(opening); live.PutBundle("folderOpening",opening); live.PutString("browserPath",root);
        live.PutStringArray("remote.holes",[PathNames.Child(root,"unchecked")]);
        await Open(runner,editor,live,null);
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

    private static async Task FolderPageTicks(Instrumentation runner,Main main,Pair editor,string root)
    {
        const string name="popout-child"; var child=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        foreach(var action in new[]{Resource.Id.folder_cancel,global::Android.Resource.Id.Button1,Resource.Id.folder_save}) {
            runner.RunOnMainSync(()=>{
                Expand(main,Resource.String.expand_phone);
            });
            bool toggled=false;
            await StageLimit.Run("folder page lists "+name,async token=>{
                while(!toggled) {
                    token.ThrowIfCancellationRequested(); runner.WaitForIdleSync();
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
            });
            if(action==global::Android.Resource.Id.Button1) {
                runner.SendKeyDownUpSync(global::Android.Views.Keycode.Back); runner.WaitForIdleSync();
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(action));
                runner.WaitForIdleSync();
            }
            using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            Check.Require(after.GetStringArray("local.holes")!.Contains(child)==(action==Resource.Id.folder_save),"Folder action kept the wrong selection");
        }
    }

    internal static void Expand(ScreenActivity main,int expand)
    {
        var fields=main.FindViewById<LinearLayout>(Resource.Id.editor_fields)!;
        var views=UiWait.Tree(fields);
        var button=views.Single(v=>v.ContentDescription==main.GetString(expand));
        Check.Require(button.PerformClick(),"Explorer expand action missing");
    }

    internal static void FirstSync(ScreenActivity ui,bool visible) {
        var tabs=ui.FindViewById<TabLayout>(Resource.Id.editor_tabs)!;
        var tab=Enumerable.Range(0,tabs.TabCount).Select(tabs.GetTabAt).SingleOrDefault(t=>t?.Text==ClientText.Get(ClientKey.SettingsPage));
        Check.Require((tab!=null)==visible,"Wrong first-sync tab visibility");
        if(tab==null)return;
        tab.Select();
        Check.Require(UiWait.Tree(ui.Page).OfType<TextView>().Any(v=>v.IsShown && v.Text==ui.GetString(Resource.String.editor_first_sync)),"First-sync fields not rendered");
        tabs.GetTabAt(0)!.Select();
    }

    private static Task Open(Instrumentation runner,Pair editor,Bundle state,string? id)
    {
        Task work=Task.CompletedTask; runner.RunOnMainSync(()=>work=editor.Open(state,id,null));
        return StageLimit.Run("editor opens "+(id??"a new pair"),token=>work.WaitAsync(token));
    }

    private static async Task<string> CancelSave(Instrumentation runner,Main main,Pair editor)
    {
        bool left=false;
        runner.RunOnMainSync(()=>{ editor.Leave(()=>left=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
        TextView? Summary()=>WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)).LastOrDefault(t=>t?.IsShown==true && t.Text!=ClientText.Get("SaveRulesPrompt"));
        await UiWait.Rendered(runner,main,()=>Summary()!=null);
        string message=null!;
        runner.RunOnMainSync(()=>{ message=Summary()!.Text!; ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); });
        await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable));
        Check.Require(!left,"Cancelled Save left the editor");return message;
    }

    private static async Task RecreateFolderPage(Instrumentation runner,Main main)
    {
        const string side=SyncShark.Cli.Shared.OptionKeys.LocalValue, child="P/C";
        var ticks=new FolderDraft();
        ticks.Toggle(side,"A",false); ticks.Toggle(side,"P",false); ticks.Toggle(side,"A",false); ticks.Toggle(side,child,false);
        Check.Require(ticks.Staged.Count==2 && ticks.Staged["P"]==FolderStateChange.PcOnly && ticks.Staged[child]==FolderStateChange.Synced && ticks.Tick(child,side)==true,"Missing child exception in fixture");
        var first=new Pair(main); await Open(runner,first,new Bundle(),"pair");
        using var original=new Bundle(); runner.RunOnMainSync(()=>first.Store(original));
        // Persist child first, independent of the runtime dictionary's slot reuse.
        original.PutStringArray("paths",[child,"P"]);
        foreach(var (path,value) in ticks.Staged) { var row=new Bundle(); row.PutString("state",value); original.PutBundle("folder:"+path,row); }
        await Open(runner,first,original,"pair");
        using var opening=new Bundle(); runner.RunOnMainSync(()=>first.Store(opening));
        using var live=new Bundle(opening); live.PutBundle("folderOpening",opening); live.PutString("browserPath","P");
        live.PutStringArray("paths",[child,"P","A"]); var extra=new Bundle(); extra.PutString("state",FolderStateChange.DropboxOnly); live.PutBundle("folder:A",extra);
        var recreated=new Pair(main); await Open(runner,recreated,live,"pair");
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

    private static async Task OpenExclusion(Instrumentation runner, Pair editor, string id, string path, string state)
    {
        using var staged = new Bundle(); using var row = new Bundle();
        row.PutString("state", state); staged.PutStringArray("paths", [path]); staged.PutBundle("folder:" + path, row);
        await Open(runner, editor, staged, id);
    }

    private static async Task ChangedPreview(Instrumentation runner, Main main, Pair editor, TestHost fixture, PairDef saved)
    {
        const string path = "preview-item";
        await OpenExclusion(runner, editor, saved.Id, path, FolderStateChange.DropboxOnly);
        var banner = main.FindViewById<TextView>(Resource.Id.screen_message)!;
        var local = Path.Combine(saved.LocalRoot, path);
        void Save() => Check.Require(main.FindViewById(Resource.Id.save_pair)!.PerformClick(), nameof(Resource.Id.save_pair));
        Task Preview(string outcome) => UiWait.Rendered(runner, main, () => WindowInspector.GlobalWindowViews
            .Select(v => v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Any(v => v?.IsShown == true &&
                v.Text!.Contains(path) && v.Text.Contains(FolderChangeText.Explanation(outcome, DeviceWords.Device, DeviceWords.Bin))));
        bool Idle() => !main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable);
        async Task Unchanged() {
            var rules = fixture.Definition(saved.Id).Rules;
            Check.Require(rules.Exclusions.All(r => r.Path != path) && rules.Removals.All(r => r.Path != path) &&
                await File.ReadAllTextAsync(local) == path, "Unconfirmed preview changed the pair or the file");
        }
        try {
            // Switching straight between one-side rules is refused even before confirmation.
            await fixture.Store.Pairs.SetRulesAsync(saved.Id, rules => rules with { Exclusions = [new(path, Kept.Local)] }, default);
            runner.RunOnMainSync(Save);
            await UiWait.Rendered(runner, main, () => Idle() && banner.IsShown && banner.Text == ClientText.Get(ClientKey.SyncSharkDidNotComplete));
            Check.Require(fixture.Definition(saved.Id).Rules.Exclusions.Single().Kept == Kept.Local, "Failed preview changed the rule");
            await fixture.Store.Pairs.SetRulesAsync(saved.Id, _ => saved.Rules, default);
            runner.RunOnMainSync(Save);
            await Preview(FolderStateOutcome.None);
            // The paused pair observes a new file at the rule root: None is no longer the outcome the user can confirm.
            await File.WriteAllTextAsync(local, path);
            var facts = fixture.Disk.Files.Read(saved, path)!;
            await fixture.Store.Observed.ApplyLocalAsync(saved.Id, [new(path, facts)], null, default);
            var version = PendingRemoval.VersionOf(fixture.Store.Pairs.Find(saved.Id, PathNames.Key(path))!, Side.Local);
            runner.RunOnMainSync(() => ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner, main, () => Idle() && banner.IsShown && banner.Text == main.GetString(Resource.String.editor_preview_changed));
            await Unchanged();
            runner.RunOnMainSync(Save);
            await Preview(FolderStateOutcome.RemovePc);
            await Unchanged();
            runner.RunOnMainSync(() => {
                Check.Require(!banner.IsShown, "Stale warning underneath the replacement preview");
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
            });
            await UiWait.Rendered(runner, main, Idle);
            await Unchanged();
            Task<bool> submit = null!;
            runner.RunOnMainSync(() => { main.Message(nameof(ChangedPreview)); submit = editor.Save(); });
            await Preview(FolderStateOutcome.RemovePc);
            runner.RunOnMainSync(() => {
                Check.Require(banner.IsShown && banner.Text == nameof(ChangedPreview), "Preview cleared unrelated feedback");
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
            });
            Check.Require(await StageLimit.Run("confirm replacement preview", token => submit.WaitAsync(token)) &&
                version != null && fixture.Definition(saved.Id).Rules.Removals.Single(r => r.Path == path) ==
                    new PendingRemoval(path, Side.Local, facts.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture), version), "Wrong removal version");
        } finally {
            await fixture.Store.Pairs.SetRulesAsync(saved.Id, _ => saved.Rules, default);
            await fixture.Store.Observed.ApplyLocalAsync(saved.Id, [new(path, null)], null, default);
            File.Delete(local);
        }
    }

    private static async Task CancelExclusion(Instrumentation runner,Main main,Pair editor)
    {
        const string id="pair",path="staged-folder";
        await OpenExclusion(runner, editor, id, path, FolderStateChange.NotSynced);
        var preview=await CancelSave(runner,main,editor);
        Check.Require(preview.Contains(path) && preview.Contains(FolderChangeText.StateName(FolderStateChange.NotSynced,DeviceWords.Device)),"Wrong exclusion preview");
        var pair=ScreenHost.Value<PairInfo>(await main.Host.Call("pair.get",new PairId(id))).Definition;
        Check.Require(pair.Rules.Exclusions.All(r=>r.Path!=path),"Cancel saved the proposed exclusion");
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(after.GetStringArray("paths")!.Contains(path),"Cancel discarded staged changes");
    }
}
