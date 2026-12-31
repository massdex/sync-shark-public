using Android.App;
using Android.OS;
using Android.Views;
using Android.Views.Inspectors;
using Google.Android.Material.CheckBox;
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
        Check.Require(draft.Displayed(path,true)==FolderStateChange.NotSynced &&
            draft.Displayed(child,false)==FolderStateChange.DropboxOnly,"Appeared or inherited saved outcome missing");
        draft.Stage(path,FolderStateChange.PcOnly);
        Check.Require(draft.Displayed(child,false)==FolderStateChange.PcOnly,"Child did not show the staged parent outcome");
        draft.Stage(path,FolderStateChange.Synced,true);
        Check.Require(draft.Displayed(path,true)==FolderStateChange.Synced && draft.Displayed(child,false)==FolderStateChange.Synced,"Staging did not override the stored outcome");
    }

    internal static async Task Editor(ConvergenceTests runner,Main main,TestHost fixture)
    {
        var editor = new Pair(main);
        using var disk = new TestStorage(main);
        using var create = new Bundle();
        const string name="draft pair",remote="/nested/root",label="fixture account";
        var account=Connections.CreateConnectionId(label);
        create.PutString("name",name); create.PutString("local",disk.Root); create.PutString("remote",remote); create.PutString("account",account);
        create.PutStringArray("local.picks",[disk.Root]); create.PutStringArray("remote.picks",[remote]);
        PairDef saved=null!;
        Task Clean()=>ScreensTests.CloseLeft(runner,main);
        Func<Task> Opposite(bool rename)=>async()=>{
            var existing=new Pair(main);await Open(runner,existing,null,saved.Id);
            await InlineTreeTests.OppositeTick(runner,main,existing,saved,rename);
        };
        try {
            string summary=""; var probe=new FakeDropbox(TimeProvider.System);
            try {
                await runner.Run("a new pair whose Save is cancelled",async()=>{
                    await OpenWithAccounts(runner,main,editor,fixture.Disk.State,create,label);
                    runner.RunOnMainSync(()=>FirstSync(main,true));
                    fixture.Accounts.Add(account,probe);
                    probe.User.CreateFolder(remote);
                    probe.Faults.Add(new(nameof(IRemoteReader.RootIdAsync),0,1,FaultKind.CursorReset));
                    summary=await CancelSave(runner,main,editor);
                    Check.Require(probe.Faults.PendingCount==1,"Cancel sent the create request to the host");
                },Clean,
                (nameof(InvalidCreate),async()=>{
                    await InvalidCreate(runner,main,editor);
                    Check.Require(probe.Faults.PendingCount==1,"Invalid rules reached the provider");
                }),
                ("the question and the draft of a new pair",async()=>{
                    fixture.Accounts.Remove(account);
                    foreach (var value in new[]{ClientText.Get(ClientKey.CreatePairTitle),name,ClientText.Get(ClientKey.WillSyncTitle),PairQuestions.PhonePlace(main,disk.Root),remote.Trim('/'),label,main.GetString(Resource.String.editor_first_sync),
                        FirstSyncChoice.DiffersText(FirstSyncChoice.DefaultDiffers,DeviceWords.Device),FirstSyncChoice.OneSideText(FirstSyncChoice.DefaultOneSide)})
                        Check.Require(summary.Contains(value,StringComparison.Ordinal),"Create summary missing " + value);
                    using var after = new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
                    foreach(var key in new[]{"name","local","remote","account"}) Check.Require(after.GetString(key)==create.GetString(key),"Cancel lost " + key);
                    var pairs=await StageLimit.Run("the list of pairs",token=>main.Host.Rows<PairInfo>("pair.list",afterId=>new PageFrom(afterId,DefinitionOnly:true)).WaitAsync(token));
                    Check.Require(pairs.Select(p=>p.Definition.Id).SequenceEqual(["pair"]),"Cancel changed the saved pairs");
                }),
                // These two go on with the page that is on the screen, so they come before another editor takes its place.
                (nameof(DropboxPeerExit),()=>DropboxPeerExit(runner,main,editor)),
                (nameof(FolderPageTicks),()=>FolderPageTicks(runner,main,editor,disk.Root)));
            } finally { fixture.Accounts.Remove(account); }
            await runner.Run("the saved pair of the editor",async()=>
                saved=ScreenHost.Value<PairInfo>(await StageLimit.Run("the saved pair",token=>main.Host.Call("pair.get",new PairId("pair")).WaitAsync(token))).Definition,Clean,
                (nameof(PageFrame),()=>PageFrame(runner,main,saved)),
                (nameof(WholeDropbox),()=>WholeDropbox(runner,main,saved)),
                (nameof(InlineTreeTests.OppositeTick),Opposite(rename:false)),
                (nameof(InlineTreeTests.OppositeTick)+" with a rename",Opposite(rename:true)),
                (nameof(NamedRemoval),()=>NamedRemoval(runner,main,create,saved)),
                (nameof(NoticeReset),()=>NoticeReset(runner,main,fixture)),
                (nameof(SyncAgain),()=>SyncAgain(runner,main,fixture,saved)),
                (nameof(NamedThenTicked),()=>NamedThenTicked(runner,main,saved)),
                (nameof(RulesChangedElsewhere),()=>RulesChangedElsewhere(runner,main,fixture,saved)),
                (nameof(FinishedRemoval),()=>FinishedRemoval(runner,main,fixture,saved)),
                (nameof(RunningRemoval),()=>RunningRemoval(runner,main,fixture,saved)),
                (nameof(SystemFolderLog),()=>SystemFolderLog(runner,main,saved)),
                (nameof(WaitingUntick),()=>WaitingUntick(runner,main,fixture,saved)),
                (nameof(PartlyTicked),()=>PartlyTicked(runner,main,fixture,saved)),
                (nameof(FileBesideTick),()=>FileBesideTick(runner,main,fixture,saved)),
                (nameof(EmptyFolderAsks),()=>EmptyFolderAsks(runner,main,fixture,saved)),
                (nameof(NothingLeftToSave),()=>NothingLeftToSave(runner,main,fixture,saved)),
                (nameof(MovedPairQuestion),()=>MovedPairQuestion(runner,main,fixture,saved)),
                (nameof(TickAfterCancel),()=>TickAfterCancel(runner,main,fixture,saved)),
                (nameof(LaterChoice),()=>LaterChoice(runner,main,fixture,saved)),
                (nameof(ChangedAbove),()=>ChangedAbove(runner,main,fixture,saved)),
                (nameof(AppearedChoice),()=>AppearedChoice(runner,main,fixture,saved)),
                (nameof(OneSideAgain),()=>OneSideAgain(runner,main,fixture,saved)),
                (nameof(TopRow),()=>TopRow(runner,main,fixture,saved)),
                (nameof(DiscardedThenKept),()=>DiscardedThenKept(runner,main,fixture,saved)),
                (nameof(InterruptedDraft),()=>InterruptedDraft(runner,main,create,saved)),
                (nameof(InlineTreeTests.KeptByTick),()=>InlineTreeTests.KeptByTick(runner,main,create)),
                (nameof(InlineTreeTests.ReservedFolder),()=>InlineTreeTests.ReservedFolder(runner,main,fixture,saved)),
                (nameof(InlineTreeTests.TwoTickedFolders),()=>InlineTreeTests.TwoTickedFolders(runner,main,fixture,saved)),
                (nameof(InlineTreeTests.OnlySeen),()=>InlineTreeTests.OnlySeen(runner,main,saved)),
                (nameof(InlineTreeTests.Failures),()=>InlineTreeTests.Failures(runner,main,fixture)),
                (nameof(EditPreview),()=>EditPreview(runner,main,saved)),
                (nameof(NestedPreview),()=>NestedPreview(runner,main,fixture,saved)),
                (nameof(RefusedPreview),()=>RefusedPreview(runner,main,fixture,saved)),
                (nameof(OutdatedPreview),()=>OutdatedPreview(runner,main,fixture,saved)),
                (nameof(CancelExclusion),()=>CancelExclusion(runner,main,editor)),
                (nameof(ChangedPreview),()=>ChangedPreview(runner,main,editor,fixture,saved)),
                (nameof(ChangedRoots),()=>ChangedRoots(runner,main,saved)),
                (nameof(RebuiltWhileRead),()=>RebuiltWhileRead(runner,main,saved)),
                (nameof(RebuiltMove),()=>RebuiltMove(runner,main,saved)),
                (nameof(ResetRefused),()=>ResetRefused(runner,main,saved)),
                (nameof(ResetAccepted),()=>ResetAccepted(runner,main,saved)),
                (nameof(MovedThenKept),()=>MovedThenKept(runner,main,fixture,saved)),
                (nameof(SavedThenKept),()=>SavedThenKept(runner,main,fixture,saved)),
                (nameof(RecreateFolderPage),()=>RecreateFolderPage(runner,main)),
                (nameof(StoredFolderPage),()=>StoredFolderPage(runner,main,fixture,saved)),
                (nameof(FolderPickerTests.SavedPhone),()=>FolderPickerTests.SavedPhone(runner,main,fixture,saved)),
                (nameof(IgnoreActivityTests),()=>IgnoreActivityTests.Run(runner,main,fixture,saved.Id)),
                (nameof(IgnoreEdits),()=>IgnoreEdits(runner,main,fixture,saved.Id)),
                (nameof(RuleWithSemicolon),()=>RuleWithSemicolon(runner,main,fixture,saved.Id)));
        } finally {
            runner.RunOnMainSync(()=>{
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                // These cases draw the editor where the list of pairs stood; in the app it has a screen of its own. Without its page, Pairs builds the list again.
                typeof(Main).GetField("pairsPage",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(main,null);
                main.Navigation.SelectedItemId=Resource.Id.tab_pairs;
            });
        }
    }

    /// <summary>A new and a moved pair whose first sync removes Dropbox-only items: the question names that removal and nothing in it denies it; Cancel sends nothing.</summary>
    private static async Task NamedRemoval(Instrumentation runner,Main main,Bundle fresh,PairDef saved)
    {
        var removal=FirstSyncChoice.Effect(FirstRunPolicy.LocalWins,FolderStateChange.Match,DeviceWords.Device);
        var moved=saved.RemoteRoot+"-moved"; var before=await Pairs(main);
        using var move=new Bundle();
        move.PutString("remote",moved); move.PutStringArray("local.picks",[saved.LocalRoot]); move.PutStringArray("remote.picks",[moved]);
        foreach(var (id,draft) in new (string?,Bundle)[]{(null,fresh),(saved.Id,move)}) {
            using var state=new Bundle(draft); state.PutInt("differs",(int)FirstRunPolicy.LocalWins); state.PutString("oneSide",FolderStateChange.Match);
            var editor=new Pair(main); await Open(runner,editor,state,id);
            var question=await CancelSave(runner,main,editor);
            Check.Require(question.Contains(removal,StringComparison.Ordinal),"The question does not name the removal: "+question);
            Check.Require(question.Contains(ClientText.Get(ClientKey.FoundOnlyInDropbox),StringComparison.Ordinal) && question.Contains(ClientText.Get(id==null ? ClientKey.CreateRemove : ClientKey.SaveAndRemove),StringComparison.Ordinal),"The button does not say that files go: "+question);
            Check.Require(!question.Contains("No files will be removed",StringComparison.OrdinalIgnoreCase),"The question denies the removal: "+question);
        }
        var after=await Pairs(main); Check.Require(before.SequenceEqual(after),"Cancel created or moved a pair");
    }
    private static async Task<(string,string)[]> Pairs(Main main) => (await StageLimit.Run("the list of pairs",token=>main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after,DefinitionOnly:true)).WaitAsync(token))).Select(p=>(p.Definition.Id,p.Definition.RemoteRoot)).ToArray();

    /// <summary>The present value of the choice with this name, in the open question or page.</summary>
    private static TextView? Choice(ScreenActivity ui,ClientKey label) => Choice(ui,ClientText.Get(label));
    private static TextView? Choice(ScreenActivity ui,string label) => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree)
        .LastOrDefault(v=>v.IsShown && v.Id==Resource.Id.choice_box && v.FindViewById<TextView>(Resource.Id.choice_label)!.Text==label)?.FindViewById<TextView>(Resource.Id.choice_input);

    /// <summary>Picks one entry of a choice.</summary>
    private static void Choose(ScreenActivity ui,ClientKey label,string value) => Choose(ui,ClientText.Get(label),value);
    private static void Choose(ScreenActivity ui,string label,string value) =>
        UiWait.Tree((View)Choice(ui,label)!.Parent!.Parent!.Parent!).OfType<CheckedTextView>().Single(v=>v.Text==value).PerformClick();

    /// <summary>Every text of the open question, its title and buttons included, or null without one. The names behind a tap count too.</summary>
    internal static string? Question() => WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(Resource.Id.sheet_title)?.IsShown==true && v.FindViewById(global::Android.Resource.Id.Button1)?.IsShown==true) is {} sheet
        ? string.Join("\n",UiWait.Tree(sheet).OfType<TextView>().Select(v=>v.Text)) : null;

    /// <summary>No question is open and the page can be tapped again.</summary>
    private static bool Settled(Main main) => Question()==null && !main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable);
    /// <summary>The line of this folder on the open Exclusions tab.</summary>
    private static View? Line(ScreenActivity ui,string path) => InlineTreeTests.Row((ViewGroup)ui.FindViewById(Resource.Id.editor_fields)!,path);
    private static void Section(ScreenActivity ui,int at) => ui.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(at)!.Select();

    /// <summary>The main action in the bar of the editor.</summary>
    internal static Button MainAction(ScreenActivity ui) => UiWait.Tree(ui.FindViewById(Resource.Id.page_buttons)!).OfType<Button>().Single();

    /// <summary>The box says that all of Dropbox syncs only while no folder is left out.</summary>
    private static async Task WholeDropbox(Instrumentation runner,Main main,PairDef saved)
    {
        var whole=saved with {RemoteRoot=FolderPicker.Location,Rules=saved.Rules with {Exclusions=[]}};
        foreach(var (pair,place) in new[]{(whole,"All of your Dropbox"),(whole with {Rules=whole.Rules with {Exclusions=[new("left",Kept.Remote)]}},"Top of your Dropbox")}) {
            Task<int> asked=null!; runner.RunOnMainSync(()=>asked=PairQuestions.Roots(main,pair,null!,null!,("create","create"),("remove","remove"),[]));
            await UiWait.Rendered(runner,main,()=>Question()?.Contains(place)==true,place);
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            Check.Require(await StageLimit.Run("the box closes",token=>asked.WaitAsync(token))==PairQuestions.Cancelled,"Cancel was taken for a yes");
        }
    }
    /// <summary>The main action works only when something can be saved, a side without a folder offers one in words, and a new pair that is not ready is only discarded.</summary>
    private static async Task PageFrame(Instrumentation runner,Main main,PairDef saved)
    {
        bool Unsaved()=>UiWait.Tree(main.FindViewById(Resource.Id.page_buttons)!).OfType<TextView>().Any(v=>v.Text==ClientText.Get(ClientKey.NotSavedYet));
        var fresh=new Pair(main); await Open(runner,fresh,new Bundle(),null); bool left=false;
        runner.RunOnMainSync(()=>{
            Check.Require(MainAction(main) is {Enabled:false} create && create.Text==ClientText.Get(ClientKey.CreatePair) && !Unsaved(),"A pair without folders can be created");
            foreach(var side in new[]{SyncShark.Cli.Shared.OptionKeys.LocalValue,SetExclusion.Remote})
                Check.Require(UiWait.Tree(Card(main,side)).OfType<Button>().Single().Text==ClientText.Get(ClientKey.ChooseFolder),"A side without a folder offers none: "+side);
            fresh.Leave(()=>left=true);
        });
        await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(ClientKey.DiscardNewPairTitle))==true,"the question before a new pair is left");
        runner.RunOnMainSync(()=>{ Check.Require(!Question()!.Contains(ClientText.Get(ClientKey.SaveRules)),"A pair that is not ready is offered to be saved"); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
        await UiWait.Rendered(runner,main,()=>left,"Discard leaves");
        await ScreensTests.RefreshPairs(runner,main); var editor=new Pair(main); await Open(runner,editor,null,saved.Id);
        runner.RunOnMainSync(()=>{
            var change=Pencil(main,SetExclusion.Remote);
            Check.Require(MainAction(main) is {Enabled:false} save && save.Text==ClientText.Get(ClientKey.Save) && !Unsaved() && change.Enabled,"An unchanged pair can be saved, or its folder is locked");
            main.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(PageFrame);
            Check.Require(MainAction(main).Enabled && Unsaved() && !change.Enabled,"A changed pair cannot be saved, or its folder is not locked");
            editor.Leave(()=>left=false);
        });
        await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(ClientKey.UnsavedRules))==true,"the question before changes are left has a title");
        runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
        await UiWait.Rendered(runner,main,()=>!left,"Discard Changes leaves");
    }

    /// <summary>A folder inside one whose copy is being removed cannot change yet: a question with that reason, and nothing is stored.</summary>
    private static async Task RunningRemoval(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string going="going";
        try {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=[new(going,Kept.Remote)],Removals=[new(going,Side.Local,"5")]},token));
            await ScreensTests.RefreshPairs(runner,main); var before=fixture.Definition(saved.Id).Rules;
            var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,going+"/inner",FolderStateChange.Synced);
            Task<bool> save=null!; runner.RunOnMainSync(()=>save=editor.Save());
            await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Format(ClientKey.StillBeingRemovedTitle,going))==true,"the reason names the folder that is being removed");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            Check.Require(!await StageLimit.Run("end of the refused save",token=>save.WaitAsync(token)) && fixture.Definition(saved.Id).Rules.Exclusions.SequenceEqual(before.Exclusions),"The refused change was stored");
        } finally { await RulesBack(runner,main,fixture,saved); }
    }

    /// <summary>Leaving the system's folder chooser without a choice is in the log once.</summary>
    private static async Task SystemFolderLog(Instrumentation runner,Main main,PairDef saved)
    {
        var page=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
        using var filter=new IntentFilter(Intent.ActionOpenDocumentTree);
        var monitor=runner.AddMonitor(filter,new Instrumentation.ActivityResult(Result.Canceled,null),true)!; var logged=UpdateCheckTests.Results(nameof(ClientKey.ChooseFolderTitle));
        try {
            await UiWait.Rendered(runner,page,()=>page.FindViewById(Resource.Id.editor_fields)?.IsShown==true);
            runner.RunOnMainSync(()=>Check.Require(page.OpenSystemPicker(),"The system's folder chooser did not open"));
            await UiWait.Rendered(runner,page,()=>logged().Length!=0,"the cancelled chooser is in the log");
            Check.Require(logged() is [var entry] && entry.StartsWith(LogLine.Stopped+"|",StringComparison.Ordinal),"The cancelled chooser is not in the log once: "+string.Join(", ",logged()));
        } finally { runner.RemoveMonitor(monitor); runner.RunOnMainSync(page.Finish); await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"back from the editor"); }
    }

    /// <summary>A new first sync started from a notice asks who wins and what happens to files on one side, and sends that answer; Cancel sends nothing. Both questions about changed folders have a title without dots.</summary>
    private static async Task NoticeReset(Instrumentation runner,Main main,TestHost fixture)
    {
        const string id="reset";
        await fixture.Add(id,"/Reset");
        await StageLimit.Run("the store takes the pause",token=>fixture.Store.Pairs.SetPausedAsync([id],true,token));
        await StageLimit.Run("the store takes the pair's error",token=>fixture.Store.Pairs.SetPairErrorAsync(id,nameof(TextKey.FailRootChanged),token));
        var sheet=new Notices(main); ListView List()=>sheet.overlay.FindViewById<ListView>(Resource.Id.notice_items)!;
        // The button that accepts carries the same words, so it does not count.
        bool Titled(ClientKey title)=>WindowInspector.GlobalWindowViews.Where(w=>w.FindViewById(global::Android.Resource.Id.Button1)?.IsShown==true)
            .SelectMany(UiWait.Tree).OfType<TextView>().Any(v=>v is not Button && v.IsShown && v.Text==ClientText.Get(title));
        try {
            await ScreensTests.RefreshPairs(runner,main);
            runner.RunOnMainSync(()=>{ sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id); main.Run(sheet.Show); });
            await UiWait.Rendered(runner,main,()=>sheet.overlay?.IsShowing==true && sheet.RowsReady && List().ChildCount!=0);
            var before=fixture.Definition(id).Rules.FirstSyncs.Single();
            Check.Require(before.OneSide==OneSidePolicy.RespectDeletes,"The fixture already keeps everything");
            ShellNavigationTests.Pick(runner,()=>List().GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),ClientText.Get(ClientKey.ConfirmKeepRootsTitle));
            await UiWait.Rendered(runner,main,()=>Titled(ClientKey.ConfirmKeepRootsTitle),"the question to keep the history with its title");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && !Titled(ClientKey.ConfirmKeepRootsTitle));
            foreach(bool send in new[]{false,true}) {
                ShellNavigationTests.Pick(runner,()=>List().GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),ClientText.Get(ClientKey.ConfirmResetRootsTitle));
                await UiWait.Rendered(runner,main,()=>Choice(main,ClientKey.FirstOneSide)!=null && Choice(main,ClientKey.FirstDiffers)!=null,"the notice asks for the first-sync choices");
                runner.RunOnMainSync(()=>{
                    Check.Require(Titled(ClientKey.ConfirmResetRootsTitle),"The question for a new first sync has another title");
                    Choose(main,ClientKey.FirstOneSide,FirstSyncChoice.OneSideText(FolderStateChange.Keep));
                    ScreensTests.ClickDialog(send ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2);
                });
                await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Choice(main,ClientKey.FirstOneSide)==null);
                var now=fixture.Definition(id).Rules.FirstSyncs.Single();
                Check.Require(send ? now.OneSide==OneSidePolicy.KeepEverything : now==before,"The notice sent "+now.OneSide+" after "+(send ? "accepting" : "cancelling"));
            }
        } finally {
            runner.RunOnMainSync(()=>sheet.overlay?.Dismiss());
            await StageLimit.Run("the store removes the pair",token=>fixture.Store.Pairs.RemoveAsync(id,token)); fixture.Accounts.Remove(id);
            await ScreensTests.RefreshPairs(runner,main);
        }
    }

    /// <summary>Saving a "Not synced" folder as Synced asks for the first-sync choices; Cancel restores the original answers and the accepted ones reach the pair.
    /// What becomes of deleted files stands once, under the choice that decides it.</summary>
    private static async Task SyncAgain(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string path="again";
        string keep=FirstSyncChoice.OneSideText(FolderStateChange.Keep);
        try {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=[new(path,Kept.Both)]},token));
            var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,path,FolderStateChange.Synced);
            foreach(bool send in new[]{false,true}) {
                Task<bool> save=null!; runner.RunOnMainSync(()=>save=editor.Save());
                await UiWait.Rendered(runner,main,()=>Choice(main,ClientKey.FirstDiffers)!=null && Choice(main,ClientKey.FirstOneSide)!=null,"the save question asks for the first-sync choices");
                runner.RunOnMainSync(()=>{
                    Check.Require(ShowsDefaults(main),"The draft took answers from a cancelled question");
                    Check.Require(Question()!.Split(ClientText.Get(ClientKey.RejoinDeleted)).Length==2,"The question does not say once what becomes of deleted files: "+Question());
                    Choose(main,ClientKey.FirstOneSide,keep);
                    ScreensTests.ClickDialog(send ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2);
                });
                Check.Require(await StageLimit.Run("save the folder again",token=>save.WaitAsync(token))==send,"Wrong end of the save question");
                await UiWait.Rendered(runner,main,()=>Choice(main,ClientKey.FirstOneSide)==null);
                var rules=fixture.Definition(saved.Id).Rules;
                Check.Require(send ? rules.Exclusions.Count==0 && rules.FirstSyncs.Single(r=>r.Path==path).OneSide==OneSidePolicy.KeepEverything
                    : rules.Exclusions.Single().Path==path,"Wrong rules after the save question");
            }
        } finally { await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token)); }
    }

    /// <summary>A folder outside the pair, ticked in a tree drawn before the name was typed: the pair keeps its folders and its new name, and the reason is shown.</summary>
    private static async Task NamedThenTicked(Instrumentation runner,Main main,PairDef saved)
    {
        var outside=Path.Combine(Android.Storage.FolderAccess.SharedRoot,nameof(NamedThenTicked)); var editor=new Pair(main);
        await Open(runner,editor,null,saved.Id);
        runner.RunOnMainSync(()=>{
            var tree=InlineTreeTests.Tree(editor,SyncShark.Cli.Shared.OptionKeys.LocalValue,outside);
            main.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(NamedThenTicked);
            Check.Require(UiWait.Tree(tree).OfType<CompoundButton>().Single().PerformClick(),"Cannot tap the folder outside the pair");
            using var state=new Bundle(); editor.Store(state);
            Check.Require(state.GetString("local")==saved.LocalRoot && state.GetString("name")==nameof(NamedThenTicked),"The tap made a draft that cannot be saved");
            var line=main.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(line.IsShown && line.Text==ClientText.Get(ClientKey.SaveOrDiscardFirst),"The refused tap gives no reason");
        });
    }

    /// <summary>The first tap after a rule was changed elsewhere is staged, over the changed rules. An untick that still waits is such a change.</summary>
    private static async Task RulesChangedElsewhere(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        await RulesChangedElsewhere(runner,main,fixture,saved,"tapped",rules=>rules with {Exclusions=[new("tapped",Kept.Remote)]});
        await RulesChangedElsewhere(runner,main,fixture,saved,"tapped-waiting",rules=>rules with {Removals=[new("tapped-waiting",Side.Local)]});
    }
    private static async Task RulesChangedElsewhere(Instrumentation runner,Main main,TestHost fixture,PairDef saved,string tapped,Func<PairRules,PairRules> change)
    {
        const string side=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,tapped)).FullName; var editor=new Pair(main);
        try {
            await ScreensTests.RefreshPairs(runner,main); await Open(runner,editor,null,saved.Id);
            var tree=await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,tapped);
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,change,token));
            await ScreensTests.RefreshPairs(runner,main);
            runner.RunOnMainSync(()=>{
                editor.ObserveRules(); // As the pair page does when the pairs change.
                Check.Require(InlineTreeTests.Tick(tree,tapped).PerformClick(),"Cannot tap after the change");
                using var state=new Bundle(); editor.Store(state);
                // Unticked on the phone, and the changed rule already excludes the other side. Over the old rules the same tap means something else.
                Check.Require(state.GetBundle("folder:"+tapped)?.GetString("state")==FolderStateChange.NotSynced,"The tap was dropped or staged over the old rules");
            });
        } finally { await PutBack(runner,main,fixture,saved,folder); }
    }

    /// <summary>The pair has these folder rules and no removal that waits, and the list of pairs shows it.</summary>
    private static async Task Rule(Instrumentation runner,Main main,TestHost fixture,PairDef saved,params Exclusion[] exclusions)
    {
        await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=exclusions,Removals=[]},token));
        await ScreensTests.RefreshPairs(runner,main);
    }

    /// <summary>The pair has the rules again that it had before the case, and the list of pairs shows it.</summary>
    private static async Task RulesBack(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
        await ScreensTests.RefreshPairs(runner,main);
    }

    // The pair as it was before a case that gave it one more phone folder, or one with content on both sides.
    private static async Task PutBack(Instrumentation runner,Main main,TestHost fixture,PairDef saved,string folder,string? address=null)
    {
        await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
        Directory.Delete(folder,recursive:address!=null); if(address!=null) fixture.Accounts[saved.ConnectionId].User.Delete(address);
        await ScreensTests.RefreshPairs(runner,main);
    }

    /// <summary>A removal that ends while the page is open drops the folder lists read before it: the folder that is gone leaves the tree.</summary>
    private static async Task FinishedRemoval(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string gone="gone", side=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,gone)).FullName; var editor=new Pair(main);
        try {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=[new(gone,Kept.Remote)],Removals=[new(gone,Side.Local,"5")]},token));
            await ScreensTests.RefreshPairs(runner,main); await Open(runner,editor,null,saved.Id);
            await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,gone);
            Directory.Delete(folder);
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Removals=[]},token));
            await ScreensTests.RefreshPairs(runner,main);
            runner.RunOnMainSync(()=>{
                editor.ObserveRules(); // As the pair page does when the pairs change.
                Check.Require(InlineTreeTests.Row(InlineTreeTests.Tree(editor,side,saved.LocalRoot),gone)==null,"The tree still shows the folder that was removed");
            });
        } finally {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            if(Directory.Exists(folder)) Directory.Delete(folder);
            await ScreensTests.RefreshPairs(runner,main);
        }
    }

    /// <summary>A folder unticked on one side that still has to sync: a page opened afterwards shows it as kept on that side only, in both trees
    /// and in the list of rules, and ticking it again takes the untick back.</summary>
    private static async Task WaitingUntick(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string name="waiting", local=SyncShark.Cli.Shared.OptionKeys.LocalValue, remote=SetExclusion.Remote;
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,name)).FullName;
        var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,name); cloud.CreateFolder(address);
        async Task<ViewGroup> Branch(Pair editor,string side) => await InlineTreeTests.Branch(runner,main,editor,side,side==local ? saved.LocalRoot : saved.RemoteRoot,name);
        async Task<Pair> Opened() { await ScreensTests.RefreshPairs(runner,main); var editor=new Pair(main); await Open(runner,editor,null,saved.Id); return editor; }
        try {
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(name,fixture.Disk.Files.Read(saved,name)!)],null,token)); // Recorded and not synced yet.
            foreach(var (side,other,state) in new[]{(local,remote,FolderStateChange.PcOnly),(remote,local,FolderStateChange.DropboxOnly)}) {
                var editor=await Opened(); var tree=await Branch(editor,side);
                runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(tree,name).PerformClick(),"Cannot untick the folder"));
                RequireSyncsFirst(await Answer(runner,main,editor,name,true));
                Check.Require(fixture.Definition(saved.Id).Rules is var waits && waits.Removals.Single() is {Started:false,Path:name} && waits.Exclusions.All(r=>r.Path!=name),state+": the untick does not wait");

                var words=FolderChangeText.StateName(state,DeviceWords.Device); editor=await Opened();
                runner.RunOnMainSync(()=>{
                    var tabs=main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!; tabs.GetTabAt(1)!.Select();
                    Check.Require(InlineTreeTests.Row((ViewGroup)main.FindViewById(Resource.Id.editor_fields)!,name) is {IsShown:true} rule && rule.FindViewById<TextView>(Resource.Id.row_detail)!.Text!.Contains(words),state+": the list of rules misses the folder");
                    tabs.GetTabAt(0)!.Select();
                });
                var opposite=await Branch(editor,other); var own=await Branch(editor,side);
                runner.RunOnMainSync(()=>{
                    foreach(var (shown,ticked) in new[]{(own,false),(opposite,true)})
                        Check.Require(InlineTreeTests.Tick(shown,name).Checked==ticked && InlineTreeTests.Row(shown,name)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text==words,state+": a tree does not show the folder as it will become");
                    Check.Require(InlineTreeTests.Tick(own,name).PerformClick(),"Cannot tick the folder again");
                });
                await Answer(runner,main,editor,name,true);
                Check.Require(fixture.Definition(saved.Id).Rules is {Removals.Count:0} back && back.Exclusions.All(r=>r.Path!=name) && Directory.Exists(folder),state+": ticking the folder again did not take the untick back");
            }
        } finally {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(name,null)],null,token));
            Directory.Delete(folder); cloud.Delete(address); await ScreensTests.RefreshPairs(runner,main);
        }
    }

    /// <summary>A folder is unticked on the phone and one folder in it ticked again: the page can be saved after the first tap alone, and the Save leaves out
    /// only the folder beside the ticked one. What only Dropbox has syncs, because nobody can untick it on the phone.</summary>
    private static async Task PartlyTicked(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="partly", inside="partly-inside", beside="partly-beside", cloudOnly="partly-dropbox", side=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Path.Combine(saved.LocalRoot,above); var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above);
        var editor=new Pair(main); ViewGroup tree=null!;
        string? Says(string name)=>InlineTreeTests.Row(tree,name)?.FindViewById<TextView>(Resource.Id.row_detail)!.Text;
        try {
            foreach(var name in new[]{inside,beside}) Directory.CreateDirectory(Path.Combine(folder,name));
            foreach(var name in new[]{inside,beside,cloudOnly}) cloud.CreateFolder(PathNames.Child(address,name));
            await Rule(runner,main,fixture,saved); await Open(runner,editor,null,saved.Id);
            tree=await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,above);
            runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,above)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,beside)!=null,"the folder lists what is in it");
            runner.RunOnMainSync(()=>{
                Check.Require(!MainAction(main).Enabled && InlineTreeTests.Tick(tree,above).PerformClick(),"An unchanged pair can be saved, or the folder cannot be unticked");
                Check.Require(MainAction(main).Enabled && !InlineTreeTests.Tick(tree,inside).Checked && !InlineTreeTests.Tick(tree,beside).Checked,"Unticking the folder above alone cannot be saved, or does not show in the folder");
            });
            // The line names both sides once the list of the same folder in Dropbox is there.
            await UiWait.Rendered(runner,main,()=>Says(inside)==Pair.Planned(FolderStateChange.PcOnly,true) && Says(beside)==Says(inside),"both folders say that they leave Dropbox");
            runner.RunOnMainSync(()=>{
                Check.Require(InlineTreeTests.Tick(tree,inside).PerformClick() && InlineTreeTests.Tick(tree,inside).Checked && !InlineTreeTests.Tick(tree,beside).Checked,"The folder inside cannot be ticked by itself");
                Check.Require(Says(above)==ClientText.Get(ClientKey.FolderPartlyTicked) && Says(inside)==Pair.Planned(FolderStateChange.Synced,true) && Says(beside)==Pair.Planned(FolderStateChange.PcOnly,true),"The page does not say what the Save will do: "+string.Join(" | ",Says(above),Says(inside),Says(beside)));
            });
            // What only Dropbox has stays in sync, and its line in the Dropbox tree says so.
            var dropbox=await InlineTreeTests.Branch(runner,main,editor,SetExclusion.Remote,saved.RemoteRoot,above);
            runner.RunOnMainSync(()=>InlineTreeTests.Row(dropbox,above)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(dropbox,cloudOnly)!=null,"the Dropbox folder lists what is in it");
            runner.RunOnMainSync(()=>{
                string? Line(string name)=>InlineTreeTests.Row(dropbox,name)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text;
                Check.Require(Line(cloudOnly)==FolderChangeText.StateName(FolderStateChange.Synced,DeviceWords.Device) && Line(beside)==Pair.Planned(FolderStateChange.PcOnly,true),
                    "The Dropbox tree does not say what the Save will do: "+string.Join(" | ",Line(cloudOnly),Line(beside)));
            });
            var left=PathNames.Child(above,beside); var question=(await Answer(runner,main,editor,left,true)).Split('\n');
            Check.Require(!question.Contains(above) && !question.Contains(PathNames.Child(above,inside)) && !question.Contains(PathNames.Child(above,cloudOnly)),"The question names more than the folder that is left out: "+string.Join(" | ",question));
            var shown=fixture.Definition(saved.Id).Rules.Shown;
            Check.Require(shown is [{Kept:Kept.Local} rule] && rule.Path==left,"The Save stored other rules than the page showed: "+string.Join(", ",shown.Select(r=>r.Path+"="+r.Kept)));
        } finally { await PutBack(runner,main,fixture,saved,folder,address); }
    }

    /// <summary>A folder is unticked in Dropbox and the folder in it ticked again, and the page is rebuilt before the Save. The phone has only a file in it, and only the
    /// phone tree is opened: the line of that file says that it syncs. Would notice a page that reads the other side only for a folder with folders in it.</summary>
    private static async Task FileBesideTick(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="files-only", inside="files-only-inside", phoneOnly="files-only-phone";
        var folder=Path.Combine(saved.LocalRoot,above); var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above);
        using var draft=new Bundle();
        async Task<ViewGroup> Opened(Pair editor,string side,string root,string child) {
            var tree=await InlineTreeTests.Branch(runner,main,editor,side,root,above);
            runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,above)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,child)!=null,"the folder lists what is in it"); return tree;
        }
        try {
            Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder,phoneOnly),[]); cloud.CreateFolder(PathNames.Child(address,inside));
            await Rule(runner,main,fixture,saved);
            var before=new Pair(main); await Open(runner,before,null,saved.Id);
            var dropbox=await Opened(before,SetExclusion.Remote,saved.RemoteRoot,inside);
            runner.RunOnMainSync(()=>{
                Check.Require(InlineTreeTests.Tick(dropbox,above).PerformClick() && InlineTreeTests.Tick(dropbox,inside).PerformClick(),"Cannot untick the folder and tick the one in it");
                before.Store(draft);
            });
            Check.Require(draft.GetStringArray("paths")!.Order().SequenceEqual([above,PathNames.Child(above,inside)]),"The page does not keep both ticks: "+string.Join(", ",draft.GetStringArray("paths")!));
            var rebuilt=new Pair(main); await Open(runner,rebuilt,draft,saved.Id);
            var phone=await Opened(rebuilt,SyncShark.Cli.Shared.OptionKeys.LocalValue,saved.LocalRoot,phoneOnly);
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(phone,phoneOnly)?.FindViewById<TextView>(Resource.Id.row_detail)!.Text==FolderChangeText.StateName(FolderStateChange.Synced,DeviceWords.Device),"the line of the file says that it syncs");
        } finally { await PutBack(runner,main,fixture,saved,folder,address); }
    }

    /// <summary>An opened folder asks for its own list, and for that of the same folder on the other side only when it has a row that could say something about it. A file is such a row.
    /// Would notice a request for the other side of an empty folder, and a folder with only a file in it whose other side is not asked for.</summary>
    private static async Task EmptyFolderAsks(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="asked", empty="asked-empty", filled="asked-filled", file="asked-file", local=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Path.Combine(saved.LocalRoot,above); var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above); var real=main.Host; var asked=new List<FolderChildren>();
        try {
            foreach(var name in new[]{empty,filled}) { Directory.CreateDirectory(Path.Combine(folder,name)); fixture.Accounts[saved.ConnectionId].User.CreateFolder(PathNames.Child(address,name)); }
            File.WriteAllBytes(Path.Combine(folder,filled,file),[]);
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{ if(input is FolderChildren read) asked.Add(read); return real.Request(method,input,progress); })));
            var editor=new Pair(main); await Open(runner,editor,null,saved.Id); var tree=await InlineTreeTests.Branch(runner,main,editor,local,saved.LocalRoot,above);
            runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,above)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,filled)!=null,"the folder lists the empty one and the one with a file");
            runner.RunOnMainSync(()=>{ asked.Clear(); InlineTreeTests.Row(tree,empty)!.PerformClick(); });
            await UiWait.Rendered(runner,main,()=>asked.Count!=0 && InlineTreeTests.Row(tree,empty)!.Enabled,"the read of the empty folder ends");
            runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,filled)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,file)!=null,"the folder lists its file");
            var requests=asked.Select(read=>read.Side+" "+read.Path).ToArray(); string At(string side,string name)=>side+" "+PathNames.Child(above,name);
            Check.Require(requests.SequenceEqual([At(local,empty),At(local,filled),At(SetExclusion.Remote,filled)]),"The folders asked for other lists: "+string.Join(", ",requests));
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await PutBack(runner,main,fixture,saved,folder,address); }
    }

    /// <summary>A folder is unticked on the phone and the only folder in it ticked again: nothing is left to change. The Save ends without a question,
    /// stores nothing, and the page that stays open shows the folder ticked and a grey Save. An empty question would keep the Save from ending;
    /// trees that are not marked again would still say that the folder is partly ticked.</summary>
    private static async Task NothingLeftToSave(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="refilled", inside="refilled-inside", side=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Path.Combine(saved.LocalRoot,above); var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above);
        var editor=new Pair(main); bool ended=false;
        try {
            Directory.CreateDirectory(Path.Combine(folder,inside)); cloud.CreateFolder(PathNames.Child(address,inside));
            await Rule(runner,main,fixture,saved); await Open(runner,editor,null,saved.Id); var before=fixture.Definition(saved.Id).Rules;
            var tree=await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,above);
            bool Partly()=>InlineTreeTests.Row(tree,above)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text==ClientText.Get(ClientKey.FolderPartlyTicked);
            runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,above)!.PerformClick());
            await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,inside)!=null,"the folder lists what is in it");
            runner.RunOnMainSync(()=>{
                Check.Require(InlineTreeTests.Tick(tree,above).PerformClick() && InlineTreeTests.Tick(tree,inside).PerformClick(),"Cannot untick the folder and tick the one in it");
                Check.Require(Partly() && MainAction(main).Enabled,"The folder does not say that it is partly ticked, or the change cannot be saved");
                editor.Leave(()=>ended=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); // Saves as the button does, and the page stays.
            });
            await UiWait.Rendered(runner,main,()=>ended && !main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"the Save ends without a question");
            runner.RunOnMainSync(()=>Check.Require(!Partly() && InlineTreeTests.Tick(tree,above).Checked && InlineTreeTests.Tick(tree,inside).Checked && !MainAction(main).Enabled,"The page does not show the present ticks, or Save is not grey"));
            var after=fixture.Definition(saved.Id).Rules;
            Check.Require(after.Exclusions.Count==0 && after.Removals.Count==0 && after.FirstSyncs.SequenceEqual(before.FirstSyncs),"A Save without a change stored something");
        } finally { await PutBack(runner,main,fixture,saved,folder,address); }
    }

    /// <summary>A pair that gets another phone folder with one folder unticked: its question says the same as that of a saved pair. A new pair asks
    /// with the same lines. Only the phone folder changes, because the test accounts list Dropbox for a saved pair only.</summary>
    private static async Task MovedPairQuestion(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string name="moved-untick", local=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var target=Path.Combine(fixture.Disk.Root,nameof(MovedPairQuestion)); // Beside the pair's folder, so it goes with the fixture whatever happens here.
        var cloud=fixture.Accounts[saved.ConnectionId]; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,name);
        try {
            Directory.CreateDirectory(Path.Combine(target,name)); cloud.User.CreateFolder(address); var editor=new Pair(main);
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {FirstSynced=true},token)); // Its folders stay free after the first sync.
            await ScreensTests.RefreshPairs(runner,main); await Open(runner,editor,null,saved.Id);
            await InlineTreeTests.Branch(runner,main,editor,SetExclusion.Remote,saved.RemoteRoot,name); // The Save reads this list again.
            runner.RunOnMainSync(()=>{
                foreach(var root in new[]{saved.LocalRoot,target})
                    Check.Require(InlineTreeTests.Tick(InlineTreeTests.Root(InlineTreeTests.Tree(editor,local,root))).PerformClick(),"Cannot choose another phone folder");
            });
            var tree=await InlineTreeTests.Branch(runner,main,editor,local,target,name);
            runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(tree,name).PerformClick(),"Cannot untick the folder"));
            var question=await Answer(runner,main,editor,name,false); RequireSyncsFirst(question);
            foreach(var part in new[]{ClientText.Get(ClientKey.NewFirstSyncTitle),ClientText.Get(ClientKey.SaveAndRemove),ClientText.Format(ClientKey.StayOnDeviceCount,DeviceWords.Device,1),ClientText.Format(ClientKey.RemovedFromDropboxCount,1),ClientText.Get(ClientKey.OldFolderKept)})
                Check.Require(question.Contains(part,StringComparison.Ordinal),"The question does not say "+part+": "+question);
            Check.Require(fixture.Definition(saved.Id).SameEndpoints(saved),"Cancel moved the pair");
        } finally {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            if(Directory.Exists(target)) Directory.Delete(target,true);
            if((await StageLimit.Run("the folder in Dropbox",token=>cloud.ReadOneAsync(address,token))).Facts!=null) cloud.User.Delete(address);
            await ScreensTests.RefreshPairs(runner,main);
        }
    }

    /// <summary>Saves, answers the question about this folder and gives its text; the Save has to end the way it was answered.</summary>
    private static async Task<string> Answer(Instrumentation runner,Main main,Pair editor,string path,bool accept)
    {
        Task<bool> save=null!; var text="";
        runner.RunOnMainSync(()=>save=editor.Save());
        await UiWait.Rendered(runner,main,()=>Question()?.Contains(path)==true,"the question about "+path);
        runner.RunOnMainSync(()=>{ text=Question()!; ScreensTests.ClickDialog(accept ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2); });
        Check.Require(await StageLimit.Run("save "+path,token=>save.WaitAsync(token))==accept,"Wrong end of the question about "+path);
        await UiWait.Rendered(runner,main,()=>Question()==null,"the question about "+path+" closes");
        return text;
    }
    internal static async Task Answer(Instrumentation runner,ScreenActivity main,ClientKey title,int button)
    {
        await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(title))==true,"the question "+title);
        runner.RunOnMainSync(()=>ScreensTests.ClickDialog(button));
    }
    private static void RequireSyncsFirst(string question)
    {
        foreach(var key in new[]{global::SyncShark.Core.Contracts.TextKey.FolderSyncsFirst,global::SyncShark.Core.Contracts.TextKey.FolderLeaveUnchanged})
            Check.Require(question.Contains(global::SyncShark.Core.Contracts.Text.Get(key),StringComparison.Ordinal),"The question does not say "+key+": "+question);
    }

    /// <summary>The whole pair is ticked again on the phone and the Save cancelled: unticking the excluded folder in the tree on screen leaves it out again.
    /// With a copy in Dropbox, which stayed unticked, that is its stored rule. Without one it was about to sync, and now stays on the phone only.</summary>
    private static async Task TickAfterCancel(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string excluded="excluded", side=SyncShark.Cli.Shared.OptionKeys.LocalValue;
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,excluded)).FullName;
        var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,excluded);
        try {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=[new(excluded,Kept.Both)]},token));
            await ScreensTests.RefreshPairs(runner,main);
            foreach(var (inDropbox,ticked,unticked) in new (bool,string,string?)[]{(true,FolderStateChange.DropboxOnly,null),(false,FolderStateChange.Synced,FolderStateChange.PcOnly)}) {
                var editor=new Pair(main); if(inDropbox) cloud.CreateFolder(address);
                string? Staged() { using var state=new Bundle(); editor.Store(state); return state.GetBundle("folder:"+excluded)?.GetString("state"); }
                try {
                    await Open(runner,editor,null,saved.Id);
                    var tree=await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,excluded);
                    runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(InlineTreeTests.Root(tree)).PerformClick(),"Cannot tick the pair's folder"));
                    tree=await InlineTreeTests.Branch(runner,main,editor,side,saved.LocalRoot,excluded);
                    var question=await CancelSave(runner,main,editor);
                    runner.RunOnMainSync(()=>{
                        Check.Require(question.Contains(excluded) && Staged()==ticked && InlineTreeTests.Tick(tree,excluded).Checked,"The cancelled Save did not hold the folder: "+Staged());
                        InlineTreeTests.Tick(tree,excluded).PerformClick();
                        Check.Require(Staged()==unticked && !InlineTreeTests.Tick(tree,excluded).Checked,"The tap after the cancelled Save was lost: the next Save makes the folder "+Staged());
                    });
                } finally { if(inDropbox) cloud.Delete(address); }
            }
        } finally { await PutBack(runner,main,fixture,saved,folder); }
    }

    /// <summary>The ticks on the chosen folders and the list on the Exclusions tab are one draft. The phone folder is ticked, then another state is chosen in the list: the list shows the tick first, the later choice counts,
    /// both trees show it and the Save sends it. The other way round the chosen folder can still be tapped, the choice stays, and a later tick on the folder itself counts.
    /// Would notice a Save that makes its rows from the ticks of before, a list that shows the stored rule beside another tick, and a chosen folder that keeps an old tick.</summary>
    private static async Task LaterChoice(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string excluded="later-choice", local=SyncShark.Cli.Shared.OptionKeys.LocalValue, remote=SetExclusion.Remote;
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,excluded)).FullName;
        var cloud=fixture.Accounts[saved.ConnectionId].User; var address=PathNames.RootedDropboxPath(saved.RemoteRoot,excluded); cloud.CreateFolder(address);
        var real=main.Host; var sent=new List<SetExclusion>(); Pair editor=null!; var states=main.GetString(Resource.String.folder_state);
        string? Staged() { using var state=new Bundle(); editor.Store(state); return state.GetBundle("folder:"+excluded)?.GetString("state"); }
        async Task Shown(string state) {
            runner.RunOnMainSync(()=>Section(main,1));
            await UiWait.Rendered(runner,main,()=>Line(main,excluded)?.FindViewById<TextView>(Resource.Id.row_detail)!.Text!.EndsWith(FolderChangeText.StateName(state,DeviceWords.Device),StringComparison.Ordinal)==true,"the list shows the folder as "+state);
        }
        async Task Pick(string state) {
            runner.RunOnMainSync(()=>Check.Require(Line(main,excluded)!.PerformClick(),"Cannot open the folder in the list"));
            await UiWait.Rendered(runner,main,()=>Choice(main,states)!=null,"the states of the folder");
            runner.RunOnMainSync(()=>{ Choose(main,states,FolderChangeText.StateName(state,DeviceWords.Device)); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
            await UiWait.Rendered(runner,main,()=>Choice(main,states)==null,"the states close");
            runner.RunOnMainSync(()=>{ Check.Require(Staged()==state,"The list did not take the choice: "+Staged()); Section(main,0); });
        }
        async Task Sends(string state) {
            sent.Clear(); var question=await CancelSave(runner,main,editor);
            Check.Require(question.Contains(excluded) && sent is [{Preview:true,Rows:[var row]}] && row.Path==excluded && row.State==state,"The Save does not send the later choice "+state);
            runner.RunOnMainSync(()=>Check.Require(Staged()==state,"The cancelled Save changed the draft: "+Staged()));
        }
        async Task Opened() { editor=new Pair(main); await Open(runner,editor,null,saved.Id); }
        try {
            await Rule(runner,main,fixture,saved,new Exclusion(excluded,Kept.Both));
            RecordPreviews(runner,main,real,sent);
            // A folder that stays on the phone only is unticked there, and keeps its tick in Dropbox.
            foreach(var (later,phone) in new[]{(FolderStateChange.PcOnly,MaterialCheckBox.StateIndeterminate),(FolderStateChange.Synced,MaterialCheckBox.StateChecked)}) {
                await Opened();
                runner.RunOnMainSync(()=>{
                    Check.Require(TopState(main,local)==MaterialCheckBox.StateIndeterminate && Top(main,local).PerformClick() && TopState(main,local)==MaterialCheckBox.StateChecked && TopState(main,remote)==MaterialCheckBox.StateIndeterminate,"Cannot tick the phone folder alone");
                });
                await Shown(FolderStateChange.DropboxOnly); await Pick(later);
                runner.RunOnMainSync(()=>Check.Require(TopState(main,local)==phone && TopState(main,remote)==MaterialCheckBox.StateChecked,"The chosen folders do not show the later choice "+later));
                await Sends(later);
            }
            await Opened(); await Shown(FolderStateChange.NotSynced); await Pick(FolderStateChange.PcOnly);
            var tree=await InlineTreeTests.Branch(runner,main,editor,local,saved.LocalRoot,excluded);
            runner.RunOnMainSync(()=>Check.Require(Top(main,local).Enabled && TopState(main,local)==MaterialCheckBox.StateIndeterminate && TopState(main,remote)==MaterialCheckBox.StateChecked && !InlineTreeTests.Tick(tree,excluded).Checked && Staged()==FolderStateChange.PcOnly,"The chosen folder is locked, or does not show the choice: "+Staged()));
            await Sends(FolderStateChange.PcOnly);
            // Without its last tick the folder is left out on both sides again, as its rule says.
            var dropbox=await InlineTreeTests.Branch(runner,main,editor,remote,saved.RemoteRoot,excluded);
            runner.RunOnMainSync(()=>{
                InlineTreeTests.Tick(dropbox,excluded).PerformClick();
                Check.Require(Staged()==null && TopState(main,local)==MaterialCheckBox.StateIndeterminate && TopState(main,remote)==MaterialCheckBox.StateIndeterminate && !MainAction(main).Enabled,"The later tick on the folder does not count: "+Staged());
            });
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); cloud.Delete(address); await PutBack(runner,main,fixture,saved,folder); }
    }

    /// <summary>A folder is ticked and unticked again on the phone, over a rule of a folder in it. The Save then keeps all of it on the phone only, and the tree and the list on the Exclusions tab both say so, for the folder in it too.
    /// An inherited state that cannot be chosen and a mixed state show their plan with no selection; accepting either changes nothing. Before the taps the list shows the saved rule.
    /// With one folder deeper ticked again, accepting it keeps that tick too, and the Save sends that folder as synced and nothing that leaves Dropbox. Another state that is chosen there counts.
    /// Would notice a list that shows the rule beside a tree that shows the change, a choice that starts with the rule or with the first state there is, and an accepted state that replaces the ticks in its folder.</summary>
    private static async Task ChangedAbove(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="changed-above", inside="changed-inside", deep="changed-deep", local=SyncShark.Cli.Shared.OptionKeys.LocalValue; var path=PathNames.Child(above,inside); var ticked=PathNames.Child(path,deep);
        var folder=Path.Combine(saved.LocalRoot,above); var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above); var states=main.GetString(Resource.String.folder_state);
        string Listed(int prefix,string state)=>string.Join(main.GetString(Resource.String.row_separator),main.GetString(prefix),FolderChangeText.StateName(state,DeviceWords.Device));
        string? Says(View? row)=>row?.FindViewById<TextView>(Resource.Id.row_detail)!.Text; var real=main.Host; var sent=new List<SetExclusion>();
        // Accepting a blank choice must not replace a tick deeper in the folder.
        async Task Apply(bool mixed,bool offered,string? chosen=null) {
            runner.RunOnMainSync(()=>{ Section(main,1); Check.Require(Line(main,path)!.PerformClick(),"Cannot open the folder in the list"); });
            await UiWait.Rendered(runner,main,()=>Choice(main,states)!=null,"the states of the folder with the rule");
            runner.RunOnMainSync(()=>{
                var phone=FolderChangeText.StateName(FolderStateChange.PcOnly,DeviceWords.Device);
                var input=Choice(main,states)!;
                Check.Require((mixed || !offered ? string.IsNullOrEmpty(input.Text) : input.Text==phone) &&
                    Question()!.Contains(ClientText.Get(ClientKey.FolderPartlyTicked))==mixed &&
                    UiWait.Tree(input.RootView!).OfType<TextView>().Any(v=>v.IsShown && v.Text==phone) &&
                    UiWait.Tree(input.RootView!).OfType<CheckedTextView>().Any(v=>v.Text==phone)==offered,"Wrong state, plan or offers: "+Question());
                if(chosen!=null) Choose(main,states,FolderChangeText.StateName(chosen,DeviceWords.Device));
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
            });
            await UiWait.Rendered(runner,main,()=>Choice(main,states)==null,"the states close");
        }
        try {
            Directory.CreateDirectory(Path.Combine(folder,inside,deep)); fixture.Accounts[saved.ConnectionId].User.CreateFolder(PathNames.Child(address,PathNames.Child(inside,deep)));
            RecordPreviews(runner,main,real,sent);
            foreach(var (kept,ruled) in new[]{(Kept.Both,FolderStateChange.NotSynced),(Kept.Remote,FolderStateChange.DropboxOnly)}) {
                await Rule(runner,main,fixture,saved,new Exclusion(path,kept));
                var editor=new Pair(main); await Open(runner,editor,null,saved.Id);
                string Staged() { using var state=new Bundle(); editor.Store(state); return string.Join(',',state.GetStringArray("paths")!); }
                runner.RunOnMainSync(()=>{ Section(main,1); Check.Require(Says(Line(main,path))==Listed(Resource.String.editor_saved_rule,ruled),"The list does not show the saved rule: "+Says(Line(main,path))); Section(main,0); });
                var tree=await InlineTreeTests.Branch(runner,main,editor,local,saved.LocalRoot,above);
                runner.RunOnMainSync(()=>InlineTreeTests.Row(tree,above)!.PerformClick());
                await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,inside)!=null,"the folder lists the one with the rule");
                runner.RunOnMainSync(()=>{
                    foreach(var staged in new[]{path,above}) Check.Require(InlineTreeTests.Tick(tree,above).PerformClick() && Staged()==staged,"The tap on the folder above did not change "+staged+" alone: "+Staged());
                });
                await UiWait.Rendered(runner,main,()=>new[]{above,inside}.All(name=>Says(InlineTreeTests.Row(tree,name))==Pair.Planned(FolderStateChange.PcOnly,true)),"the tree says that both folders stay on the phone only");
                runner.RunOnMainSync(()=>{
                    Section(main,1);
                    foreach(var name in new[]{above,path}) Check.Require(Says(Line(main,name))==Listed(Resource.String.editor_pending,FolderStateChange.PcOnly),"The list says something else than the tree: "+name+", "+Says(Line(main,name)));
                });
                await Apply(false,kept==Kept.Both);
                runner.RunOnMainSync(()=>{
                    Check.Require(Staged()==above,"Accepting the state it has changed the draft: "+Staged());
                    Section(main,0); Check.Require(InlineTreeTests.Row(tree,inside)!.PerformClick(),"Cannot open the folder with the rule in the tree");
                });
                await UiWait.Rendered(runner,main,()=>InlineTreeTests.Row(tree,deep)!=null,"the folder with the rule lists the one in it");
                string both=StagedState(above,FolderStateChange.PcOnly)+","+StagedState(ticked,FolderStateChange.Synced);
                runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(tree,deep).PerformClick() && StagedStates(editor)==both,"The tick deeper in the folder is not beside the untick above: "+StagedStates(editor)));
                await Apply(true,kept==Kept.Both);
                runner.RunOnMainSync(()=>{ Check.Require(StagedStates(editor)==both,"Accepting the state it has dropped the tick in the folder: "+StagedStates(editor)); Section(main,0); });
                sent.Clear(); var question=await CancelSave(runner,main,editor);
                Check.Require(question.Contains(ticked) && sent is [{Preview:true,Rows:[var row]}] && row.Path==ticked && row.State==FolderStateChange.Synced,
                    "The Save sends something else than the ticked folder: "+string.Join(", ",sent.SelectMany(save=>save.Rows).Select(change=>change.Path+"="+change.State)));
                runner.RunOnMainSync(()=>Check.Require(StagedStates(editor)==both,"Cancel expanded the ticks on the page"));
                await Apply(true,kept==Kept.Both,FolderStateChange.Synced);
                runner.RunOnMainSync(()=>Check.Require(StagedStates(editor)==StagedState(above,FolderStateChange.PcOnly)+","+StagedState(path,FolderStateChange.Synced),"Another state chosen in the list does not count: "+StagedStates(editor)));
            }
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await PutBack(runner,main,fixture,saved,folder,address); }
    }

    // The unsaved folder states of the page in the order of their paths.
    private static string StagedStates(Pair editor) { using var state=new Bundle(); editor.Store(state); return string.Join(',',state.GetStringArray("paths")!.Order(StringComparer.Ordinal).Select(path=>StagedState(path,state.GetBundle("folder:"+path)!.GetString("state")!))); }
    private static string StagedState(string path,string state)=>path+"="+state;

    /// <summary>A folder that stays in Dropbox only is back on the phone, and its notice opens the choice with Synced. The page does not have that state yet, so accepting it as it stands is a change.
    /// Neither the choice nor the question of the Save asks for first-sync choices: the question says once what happens to the files, and the pair gets the ordinary rules.
    /// Would notice an Apply that takes the state the choice starts with for the state the folder has, and a page that takes the folder for one left out on both sides.</summary>
    private static async Task AppearedChoice(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string name="appeared-choice"; var states=main.GetString(Resource.String.folder_state);
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,name)).FullName;
        try {
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(name,fixture.Disk.Files.Read(saved,name)!)],null,token));
            await Rule(runner,main,fixture,saved,new Exclusion(name,Kept.Remote));
            var editor=new Pair(main); Task open=null!; runner.RunOnMainSync(()=>open=editor.Open(null,saved.Id,name));
            await StageLimit.Run("the editor opens with the choice",token=>open.WaitAsync(token));
            await UiWait.Rendered(runner,main,()=>Choice(main,states)!=null,"the choice for the folder that is back");
            runner.RunOnMainSync(()=>{
                Check.Require(StagedStates(editor)=="" && Choice(main,states)!.Text==FolderChangeText.StateName(FolderStateChange.Synced,DeviceWords.Device),"The choice starts with another state, or counts before it is accepted: "+Choice(main,states)!.Text);
                Check.Require(Choice(main,ClientKey.FirstDiffers)==null && Choice(main,ClientKey.FirstOneSide)==null,"A folder kept on one side asks for first-sync choices");
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
            });
            await UiWait.Rendered(runner,main,()=>Choice(main,states)==null,"the choice closes");
            runner.RunOnMainSync(()=>Check.Require(StagedStates(editor)==StagedState(name,FolderStateChange.Synced) && MainAction(main).Enabled,"The accepted state is not in the draft: "+StagedStates(editor)));
            var question=await Answer(runner,main,editor,name,true);
            RequireBothCopies(question);
            var rules=fixture.Definition(saved.Id).Rules;
            Check.Require(rules.Exclusions.Count==0 && rules.FirstSyncs.Single(r=>r.Path==name) is {Differs:FirstRunPolicy.NewestWins,OneSide:OneSidePolicy.KeepEverything},"The pair did not get the ordinary rules for the folder");
        } finally {
            await PutBack(runner,main,fixture,saved,folder);
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(name,null)],null,token));
        }
    }

    /// <summary>A folder kept on one side syncs again while Sync Shark has no record of a copy on its other side. There can be one all the same, and the newest version wins,
    /// so the question says the same as with a copy that appeared. Would notice a question that goes by the records and denies that a version is replaced.</summary>
    private static async Task OneSideAgain(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string path="one-side-again";
        try {
            foreach(var (kept,outcome) in new[]{(Kept.Remote,FolderStateOutcome.CopyToPc),(Kept.Local,FolderStateOutcome.CopyToDropbox)}) {
                await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,rules=>rules with {Exclusions=[new(path,kept)]},token));
                var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,path,FolderStateChange.Synced);
                var question=await Answer(runner,main,editor,path,false);
                Check.Require(question.Contains(FolderChangeText.Explanation(outcome,path,DeviceWords.Device),StringComparison.Ordinal),"The question is not about "+outcome+": "+question);
                RequireBothCopies(question);
            }
        } finally { await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token)); }
    }
    // Both copies of a folder kept on one side come together: what happens to the files and where a replaced version is, once each, without a choice.
    private static void RequireBothCopies(string question)
    {
        foreach(var line in new[]{ClientText.Get(ClientKey.KeepEverythingEffect),ClientText.Get(ClientKey.FirstSyncNewestEffect),ClientText.Format(ClientKey.BinRecovery,DeviceWords.Device)})
            Check.Require(question.Split(line).Length==2,"The question does not say once: "+line+": "+question);
        foreach(var key in new[]{ClientKey.FirstDiffers,ClientKey.FirstOneSide,ClientKey.NoFilesRemoved})
            Check.Require(!question.Contains(ClientText.Get(key),StringComparison.Ordinal),"The question says "+key+": "+question);
    }

    /// <summary>The pair's own folder in a tree while ticks below it are not saved: its dash can be tapped, by itself, beside another edit and after the phone is turned.</summary>
    private static async Task TopRow(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string first="top-first", second="top-second"; string[] names=[first,second];
        var cloud=fixture.Accounts[saved.ConnectionId].User; string Address(string name)=>PathNames.RootedDropboxPath(saved.RemoteRoot,name);
        try {
            foreach(var name in names) { Directory.CreateDirectory(Path.Combine(saved.LocalRoot,name)); cloud.CreateFolder(Address(name)); }
            await Rule(runner,main,fixture,saved);
            await TopRowTapped(runner,main,saved,first,second);
            await Rule(runner,main,fixture,saved,new Exclusion(second,Kept.Local));
            await TopRowTurned(runner,main,saved,first);
        } finally {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            foreach(var name in names) { Directory.Delete(Path.Combine(saved.LocalRoot,name)); cloud.Delete(Address(name)); }
            await ScreensTests.RefreshPairs(runner,main);
        }
    }
    private static MaterialCheckBox Top(ScreenActivity ui,string side) => (MaterialCheckBox)InlineTreeTests.Tick(InlineTreeTests.Root(Card(ui,side)));
    private static int TopState(ScreenActivity ui,string side) => Top(ui,side).CheckedState;
    private static bool OffersFolder(ScreenActivity ui,string side) => UiWait.Tree(Card(ui,side)).OfType<Button>().Any(v=>v.Text==ClientText.Get(ClientKey.ChooseFolder));

    /// <summary>On either side the first tap on the dash ticks everything and leaves nothing to save, and the next one unticks everything. Beside a typed name or rule the tap is refused and the ticks stay. A page drawn beside a typed name shows the folder locked; with the old name back it is free at once.
    /// With ticks on both sides the tap leaves those of the other side, and the Save sends them alone.
    /// Would notice a folder that waits for a Save of its own ticks, a tick that outlives the tap, and a refusal that drops the ticks.</summary>
    private static async Task TopRowTapped(Instrumentation runner,Main main,PairDef saved,string first,string second)
    {
        const string local=SyncShark.Cli.Shared.OptionKeys.LocalValue, remote=SetExclusion.Remote; Pair editor=null!;
        string Root(string side)=>side==local ? saved.LocalRoot : saved.RemoteRoot;
        (string Paths,string? Folder) Draft(string side) { using var state=new Bundle(); editor.Store(state); return (string.Join(',',state.GetStringArray("paths")!),state.GetString(side)); }
        async Task Opened(Bundle? state=null) { editor=new Pair(main); await Open(runner,editor,state,saved.Id); }
        async Task<ViewGroup> Untick(string side,string name) {
            var tree=await InlineTreeTests.Branch(runner,main,editor,side,Root(side),name);
            runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(tree,name).PerformClick() && Top(main,side).CheckedState==MaterialCheckBox.StateIndeterminate,"The chosen folder has no dash after an untick in it: "+side));
            return tree;
        }
        foreach(var (side,other) in new[]{(local,remote),(remote,local)}) {
            await Opened(); var tree=await Untick(side,first);
            runner.RunOnMainSync(()=>{
                Check.Require(Top(main,side).Enabled && !Pencil(main,side).Enabled && Draft(side)==(first,Root(side)),"The dash cannot be tapped, or another folder can be chosen over unsaved ticks: "+Draft(side));
                Top(main,side).PerformClick();
                Check.Require(Top(main,side).CheckedState==MaterialCheckBox.StateChecked && InlineTreeTests.Tick(tree,first).Checked && Top(main,other).CheckedState==MaterialCheckBox.StateChecked,"The tap on the dash did not tick everything: "+side);
                Check.Require(Draft(side)==("",Root(side)) && !MainAction(main).Enabled && Pencil(main,side).Enabled,"The tap on the dash left something to save: "+Draft(side));
                Top(main,side).PerformClick();
                Check.Require(Draft(side)==("","") && Draft(other)==("",Root(other)) && OffersFolder(main,side),"The second tap did not untick everything on its side alone: "+Draft(side)+Draft(other));
            });
        }

        await Opened(); await Untick(local,first); using var ruled=new Bundle();
        runner.RunOnMainSync(()=>{
            editor.Store(ruled); ruled.PutString("typedRule","pending");
            main.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(TopRow); Top(main,local).PerformClick();
            var line=main.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(line.IsShown && line.Text==ClientText.Get(ClientKey.SaveOrDiscardFirst),"The refused tap beside a typed name gives no reason");
            Check.Require(Draft(local)==(first,saved.LocalRoot) && Top(main,local).CheckedState==MaterialCheckBox.StateIndeterminate,"The refused tap changed the ticks: "+Draft(local));
        });
        foreach(var ticks in new[]{first,""}) {
            if(ticks.Length==0) await Opened();
            runner.RunOnMainSync(()=>{
                EditText Name()=>main.FindViewById<EditText>(Resource.Id.editor_input)!;
                Name().Text=nameof(TopRow); Section(main,1); Section(main,0); var top=Top(main,local); int state=ticks.Length==0 ? MaterialCheckBox.StateChecked : MaterialCheckBox.StateIndeterminate;
                Check.Require(!top.Enabled && top.CheckedState==state,"The page drawn beside a typed name does not lock the chosen folder, or lost its ticks: "+Draft(local));
                Name().Text=saved.Name; // The same row, before anything draws it again.
                Check.Require(top.Enabled && top.CheckedState==state && Draft(local)==(ticks,saved.LocalRoot) && Pencil(main,local).Enabled==(ticks.Length==0),"With the old name back the chosen folder is still locked, or its ticks changed: "+Draft(local));
                if(ticks.Length!=0) Check.Require(top.PerformClick() && TopState(main,local)==MaterialCheckBox.StateChecked && Draft(local)==("",saved.LocalRoot),"The freed dash did not tick everything: "+Draft(local));
            });
        }
        await Opened(ruled);
        runner.RunOnMainSync(()=>Check.Require(!Top(main,local).Enabled && Top(main,local).CheckedState==MaterialCheckBox.StateIndeterminate && Draft(local)==(first,saved.LocalRoot),"The chosen folder is not locked beside a typed rule, or lost its dash: "+Draft(local)));

        var real=main.Host; var sent=new List<SetExclusion>();
        try {
            RecordPreviews(runner,main,real,sent);
            await Opened(); await Untick(local,first); await Untick(remote,second);
            runner.RunOnMainSync(()=>{
                Top(main,local).PerformClick();
                Check.Require(Top(main,local).CheckedState==MaterialCheckBox.StateChecked && Top(main,remote).CheckedState==MaterialCheckBox.StateIndeterminate,"The tap on one side changed the ticks of the other");
            });
            await CancelSave(runner,main,editor);
            Check.Require(sent is [{Preview:true,Rows:[var row]}] && row.Path==second && row.State==FolderStateChange.DropboxOnly,"The Save does not send the tick of the other side alone: "+string.Join(", ",sent.SelectMany(s=>s.Rows).Select(r=>r.Path+" "+r.State)));
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); }
    }

    /// <summary>The page of a pair with a folder left out on the phone is rebuilt before and after the tap on the dash: the dash can still be tapped, and what the tap ticked is still there to save.
    /// Would notice a rebuilt page that locks the folder again or brings back the ticks of before the tap.</summary>
    private static async Task TopRowTurned(Instrumentation runner,Main main,PairDef saved,string first)
    {
        const string side=SyncShark.Cli.Shared.OptionKeys.LocalValue; PairActivity page=null!;
        Task Ready(string step)=>UiWait.Rendered(runner,page,()=>page.FindViewById<EditText>(Resource.Id.editor_input)?.IsShown==true,step);
        async Task Turn(string step) { page=await UiWait.Opened<PairActivity>(runner,page.Recreate); await Ready(step); }
        try {
            page=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id)); await Ready("the pair with a folder left out");
            runner.RunOnMainSync(()=>InlineTreeTests.Root(Card(page,side)).PerformClick());
            await UiWait.Rendered(runner,page,()=>InlineTreeTests.Row(Card(page,side),first)!=null,"the chosen folder lists what is in it");
            runner.RunOnMainSync(()=>InlineTreeTests.Tick(Card(page,side),first).PerformClick());
            await Turn("the page turned with an unsaved tick");
            runner.RunOnMainSync(()=>{
                Check.Require(Top(page,side).Enabled && Top(page,side).CheckedState==MaterialCheckBox.StateIndeterminate,"The turned page locks the dash or lost it");
                Top(page,side).PerformClick();
                Check.Require(Top(page,side).CheckedState==MaterialCheckBox.StateChecked && MainAction(page).Enabled,"The tap did not tick the folder that was left out, or it cannot be saved");
            });
            await Turn("the page turned after the tap");
            runner.RunOnMainSync(()=>{
                Check.Require(Top(page,side).Enabled && Top(page,side).CheckedState==MaterialCheckBox.StateChecked && MainAction(page).Enabled,"The turned page lost the tap on the dash");
                Top(page,side).PerformClick(); Check.Require(OffersFolder(page,side),"The next tap did not untick everything");
            });
        } finally { if(page!=null) { runner.RunOnMainSync(page.Finish); await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"back from the editor"); } }
    }

    /// <summary>Remove asks about every kind of change: a tick on the chosen folder alone, a folder with its own first-sync choices, and a move. After Discard and a cancelled removal the page is as it was opened,
    /// and the next tick stages that folder alone, with the choices every folder starts with.
    /// Would notice a removal that does not ask about a tick on the chosen folder, and a tick, a folder or a choice that outlives Discard.</summary>
    private static async Task DiscardedThenKept(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string excluded="discarded", local=SyncShark.Cli.Shared.OptionKeys.LocalValue; var moved=saved.RemoteRoot+"-moved";
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,excluded)).FullName; Pair editor=null!;
        string Draft() {
            using var state=new Bundle(); editor.Store(state);
            return string.Join('|',new[]{"account","local","remote","name","typedRule"}.Select(key=>state.GetString(key))
                .Concat(TickLists.Prepend("paths").Select(key=>string.Join(',',(state.GetStringArray(key) ?? []).Order(StringComparer.Ordinal)))).Append(state.GetBoolean("scopeChanged").ToString()));
        }
        try {
            await Rule(runner,main,fixture,saved,new Exclusion(excluded,Kept.Both));
            using var chosen=new Bundle(); using var row=new Bundle(); chosen.PutStringArray("paths",[excluded]); chosen.PutBundle("folder:"+excluded,row);
            row.PutString("state",FolderStateChange.Synced); row.PutInt("winner",(int)FirstRunPolicy.LocalWins); row.PutString("single",FolderStateChange.Match);
            using var move=new Bundle(); move.PutString("remote",moved); move.PutStringArray("local.picks",[saved.LocalRoot]); move.PutStringArray("remote.picks",[moved]);
            foreach(var change in new Bundle?[]{null,chosen,move}) {
                var opened=""; editor=new Pair(main); await Open(runner,editor,null,saved.Id); runner.RunOnMainSync(()=>opened=Draft());
                if(change!=null) { editor=new Pair(main); await Open(runner,editor,change,saved.Id); }
                runner.RunOnMainSync(()=>{
                    if(change==null) InlineTreeTests.Tick(InlineTreeTests.Root(InlineTreeTests.Tree(editor,local,saved.LocalRoot))).PerformClick();
                    Check.Require(Draft()!=opened && MainAction(main).Enabled,"The page has no change to discard");
                    editor.Remove();
                });
                await Answer(runner,main,ClientKey.UnsavedRules,global::Android.Resource.Id.Button2); await Answer(runner,main,ClientKey.RemoveConfigTitle,global::Android.Resource.Id.Button2);
                await UiWait.Rendered(runner,main,()=>Settled(main),"the page after the cancelled removal");
                runner.RunOnMainSync(()=>Check.Require(Draft()==opened && !MainAction(main).Enabled,"Discard left something: "+Draft()+" instead of "+opened));
                var tree=await InlineTreeTests.Branch(runner,main,editor,local,saved.LocalRoot,excluded);
                runner.RunOnMainSync(()=>{
                    InlineTreeTests.Tick(tree,excluded).PerformClick();
                    using var state=new Bundle(); editor.Store(state); var staged=state.GetBundle("folder:"+excluded);
                    Check.Require(state.GetStringArray("paths")!.SequenceEqual([excluded]) && staged?.GetString("state")==FolderStateChange.DropboxOnly && staged.GetString("single")==FirstSyncChoice.DefaultOneSide &&
                        staged.GetInt("winner")==(int)FirstSyncChoice.DefaultDiffers,"The next tick brought back what was discarded: "+Draft());
                });
            }
        } finally { await PutBack(runner,main,fixture,saved,folder); }
    }

    /// <summary>A page rebuilt while a question is open keeps its draft: nothing was sent.
    /// A new pair that starts like another keeps the name it started with: would notice a page that stores the name only when it was typed.</summary>
    private static async Task InterruptedDraft(Instrumentation runner,Main main,Bundle fresh,PairDef saved)
    {
        PairActivity page=null!; EditText? Name()=>page.FindViewById<EditText>(Resource.Id.editor_input);
        bool Asks()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<Button>(global::Android.Resource.Id.Button3)?.IsShown==true);
        try {
            page=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
            await UiWait.Rendered(runner,page,()=>Name()?.IsShown==true);
            runner.RunOnMainSync(()=>{
                Name()!.Text=nameof(InterruptedDraft);
                Check.Require(page.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu!.PerformIdentifierAction(1,default),"Cannot ask to remove the pair");
            });
            await UiWait.Rendered(runner,page,Asks,"the question about the unsaved name");
            page=await UiWait.Opened<PairActivity>(runner,page.Recreate);
            await UiWait.Rendered(runner,page,()=>Name()?.IsShown==true,"the rebuilt page opens the pair again");
            runner.RunOnMainSync(()=>Check.Require(Name()!.Text==nameof(InterruptedDraft),"The rebuilt page dropped the draft"));
        } finally { if(page!=null)runner.RunOnMainSync(page.Finish); }
        var unsent=new Pair(main); await Open(runner,unsent,fresh,null); Check.Require(unsent.Editing,"A draft that was never sent was dropped");
        await InterruptedCopy(runner,main,saved);
        var copy=new Pair(main); await Open(runner,copy,null,null,saved.Id);
        using var stored=new Bundle(); runner.RunOnMainSync(()=>copy.Store(stored));
        var again=new Pair(main); await Open(runner,again,stored,null);
        using var kept=new Bundle(); runner.RunOnMainSync(()=>again.Store(kept));
        Check.Require(kept.GetString("name")==saved.Name && saved.Name!=ClientText.Get(ClientKey.NewPair),"The rebuilt page of a new pair lost the name it started with: "+kept.GetString("name"));
    }

    /// <summary>A new pair with the folders of a pair that is there, once with another name and once with a rule: its page is rebuilt while it asks before the pair is created. The draft is there again as it was typed,
    /// and the next Create ends with the answer of the host that the folders are paired: no second pair, and the draft stays.
    /// The page is stored and opened again as Android does when the phone is turned. Would notice a page that takes the pair it was started from for the one it was to create, and a pair that is created twice.</summary>
    private static async Task InterruptedCopy(Instrumentation runner,Main main,PairDef saved)
    {
        foreach(var (section,typed) in new[]{(0,"interrupted copy"),(1,"interrupted")}) {
            string[] expected=["",saved.LocalRoot,saved.RemoteRoot,saved.ConnectionId,section==0 ? typed : saved.Name,section==1 ? typed : ""];
            // The test's account cannot be connected, so the page does not get these from the pair itself, as the menu entry does.
            using var like=new Bundle(); like.PutString("local",saved.LocalRoot); like.PutString("remote",saved.RemoteRoot); like.PutString("account",saved.ConnectionId); like.PutString("name",saved.Name);
            like.PutStringArray("local.picks",[saved.LocalRoot]); like.PutStringArray("remote.picks",[saved.RemoteRoot]);
            var editor=new Pair(main); var before=await Pairs(main); EditText Field()=>main.FindViewById<EditText>(Resource.Id.editor_input)!;
            string?[] Draft() { using var state=new Bundle(); editor.Store(state); return new[]{"pair","local","remote","account","name","typedRule"}.Select(key=>state.GetString(key)).ToArray(); }
            async Task Create() {
                runner.RunOnMainSync(()=>{ main.Message(null); Check.Require(MainAction(main) is {Enabled:true} create && create.PerformClick(),"The new pair cannot be created"); });
                await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(ClientKey.CreatePairTitle))==true,"the question before the pair is created");
            }
            await Open(runner,editor,like,null); runner.RunOnMainSync(()=>{ Section(main,section); Field().Text=typed; });
            await Create();
            using var stored=new Bundle(); runner.RunOnMainSync(()=>{ editor.Store(stored); ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); });
            await UiWait.Rendered(runner,main,()=>Settled(main),"the question of the page of before closes");
            editor=new Pair(main); await Open(runner,editor,stored,null,saved.Id);
            Check.Require(editor.Editing,"The rebuilt page dropped the draft, because the folders have a pair already");
            runner.RunOnMainSync(()=>Check.Require(Field().Text==typed && Draft().SequenceEqual(expected),"The rebuilt page has another draft: "+string.Join(" | ",Draft())));
            await Create(); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,main,()=>Settled(main) && main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} said && said.Text==ClientText.AlreadyPaired,"the host says that the folders are paired");
            runner.RunOnMainSync(()=>Check.Require(Draft().SequenceEqual(expected) && MainAction(main).Enabled,"The refused Create changed the draft: "+string.Join(" | ",Draft())));
            var after=await Pairs(main); Check.Require(before.SequenceEqual(after),"A second pair was created for the same folders");
        }
    }

    private static async Task InvalidCreate(Instrumentation runner,Main main,Pair editor)
    {
        Task<bool> save=null!;
        runner.RunOnMainSync(()=>{
            main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select();
            Check.Require(!UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.IsShown && v.Text!.Contains("Create the pair first",StringComparison.OrdinalIgnoreCase)),"A new pair is told to start before its folders are chosen");
            main.FindViewById<EditText>(Resource.Id.editor_input)!.Text="bad/path";
            save=editor.Save();
        });
        await UiWait.Rendered(runner,main,()=>save.IsCompleted || WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<Button>(global::Android.Resource.Id.Button1)?.IsShown==true));
        if (!save.IsCompleted) runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
        Check.Require(!await StageLimit.Run("Invalid create",token=>save.WaitAsync(token)),"Invalid create succeeded");
        runner.RunOnMainSync(()=>{
            var field=main.FindViewById<EditText>(Resource.Id.editor_input)!;
            Check.Require(field.Text=="bad/path" && field.Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"Create lost the invalid rule or its refusal");
            field.Text=""; main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(0)!.Select();
        });
    }

    /// <summary>The name on the page: the one that was typed, which the page stores, or else the pair's own.</summary>
    private static string? NameOnPage(Pair editor,Bundle state) => state.GetString("name") ?? editor.Name;

    /// <summary>Picks the kind of the next rule on the open Exclusions tab. The box then has the name of the kind and its example.</summary>
    private static void PickKind(Instrumentation runner,Main main,IgnoreRule.KindName kind)
    {
        var label=ClientText.Get(kind.ToString());
        ShellNavigationTests.Pick(runner,()=>Line(main,ClientText.Get(ClientKey.RuleInputHint)),label);
        runner.RunOnMainSync(()=>CheckKind(main,kind));
    }
    private static void CheckKind(Main main,IgnoreRule.KindName kind)
    {
        var label=ClientText.Get(kind.ToString()); var row=Line(main,ClientText.Get(ClientKey.RuleInputHint))!;
        var box=UiWait.Tree(main.FindViewById(Resource.Id.editor_fields)!).OfType<Google.Android.Material.TextField.TextInputLayout>().Single();
        Check.Require(row.FindViewById<TextView>(Resource.Id.row_detail)!.Text==label && box.Hint==label && box.PlaceholderText==PairDraft.RuleExample(kind),"The page shows another kind or example: "+box.Hint+", "+box.PlaceholderText);
    }
    // The button that adds the typed name; the common rules have a sign for it.
    internal static void AddTyped(ScreenActivity ui) => Check.Require(UiWait.Tree(ui.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.Add)).PerformClick(),"The typed rule cannot be added");

    private static IEnumerable<View> RemoveSigns(ScreenActivity ui)
    {
        var separator=ui.GetString(Resource.String.row_separator);
        var remove=ClientText.Get(ClientKey.Remove)+separator;
        var pairOnly=ClientText.Get(ClientKey.RemoveFromPairOnly)+separator;
        return UiWait.Tree(ui.Page).Where(v=>v.ContentDescription is {} label &&
            (label.StartsWith(remove,StringComparison.Ordinal) || label.StartsWith(pairOnly,StringComparison.Ordinal)));
    }
    /// <summary>The rules of the pair on the open Exclusions tab, in the form in which the list is edited. Each of them can be removed, and the rule of every pair stands below them.</summary>
    internal static string RulesOnPage(ScreenActivity ui)
    {
        ReservedRuleLast(ui);
        return string.Join(';',RemoveSigns(ui).SkipLast(1).Select(sign=>{
            var row=(View)sign.Parent!.Parent!;
            var kind=row.FindViewById<TextView>(Resource.Id.row_detail)!.Text;
            var value=row.FindViewById<TextView>(Resource.Id.row_title)!.Text!;
            var picked=PairDraft.RuleKinds.Single(k=>k.Value==kind || ClientText.Format(ClientKey.AlsoInSettings,k.Value)==kind);
            var action=ClientText.Get(picked.Value==kind ? ClientKey.Remove : ClientKey.RemoveFromPairOnly);
            Check.Require(sign.ContentDescription==string.Join(ui.GetString(Resource.String.row_separator),action,value),"Remove names another rule or scope: "+value);
            return IgnoreRule.Format(new(picked.Key,value));
        }));
    }
    /// <summary>The open Exclusions tab shows the rule that holds in every pair once, as the last one and with its reason; its Remove is there and greyed out, and every other one can be tapped.</summary>
    internal static void ReservedRuleLast(ScreenActivity ui)
    {
        var rule=IgnoreRule.Reserved.Value; var remove=ClientText.Get(ClientKey.Remove)+ui.GetString(Resource.String.row_separator);
        var signs=RemoveSigns(ui).ToArray();
        Check.Require(signs.Length!=0 && signs[^1].ContentDescription==remove+rule && signs.Count(v=>v.ContentDescription==remove+rule)==1,"The reserved folder is not the last ignore rule: "+string.Join(" | ",signs.Select(v=>v.ContentDescription)));
        Check.Require(signs[^1] is {Enabled:false,Alpha:<1} && signs[..^1].All(v=>v.Enabled),"The Remove of the reserved folder can be tapped or does not look greyed out, or that of another rule cannot be tapped");
        Check.Require(InlineTreeTests.Row(ui.Page,rule) is {} row && SaysReserved(row) && row.FindViewById<TextView>(Resource.Id.row_detail)!.MaxLines>1,"The reserved folder is shown without its whole reason or its Remove, or with one line for the reason");
    }
    /// <summary>The row of the rule that holds in every pair shows its reason to the last word, and its own Remove, greyed out. No layout is needed.</summary>
    internal static bool SaysReserved(View row) =>
        row.FindViewById<TextView>(Resource.Id.row_detail) is {IsShown:true} reason && reason.Text==global::SyncShark.Core.Contracts.Text.Get(TextKey.ReservedFolderReason) &&
        row.FindViewById<ViewGroup>(Resource.Id.row_trailing)!.GetChildAt(0) is {IsShown:true,Enabled:false,Alpha:<1} sign &&
        sign.ContentDescription==string.Join(row.Context!.GetString(Resource.String.row_separator),ClientText.Get(ClientKey.Remove),IgnoreRule.Reserved.Value);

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
            const string bad="bad/path";
            runner.RunOnMainSync(()=>CheckKind(main,IgnoreRule.KindName.FolderName));
            PickKind(runner,main,IgnoreRule.KindName.FileName);
            runner.RunOnMainSync(()=>{ Field().Text="b"; AddTyped(main); });
            Check.Require(!await Save(bad) && fixture.Definition(id).Rules.Ignores.SequenceEqual([a,c]),"Invalid draft saved a prefix");
            runner.RunOnMainSync(()=>Check.Require(Field().Enabled && Field().Text==bad && Field().Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"Missing editable ignore field refusal"));
            Tap(ClientKey.Remove,"b");
            Check.Require(await Save("J\u030C") && Field().Text=="" && fixture.Definition(id).Rules.Ignores.SequenceEqual([a,c,a with {Value="j\u030C"}]),"Lost the independent edit or prepared the value twice");
            runner.RunOnMainSync(()=>Check.Require(RulesOnPage(main)=="FileName:a;FileName:c;FileName:j\u030C","Editor did not adopt the saved spelling"));
            void Tap(ClientKey action,string row) => runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(main.Page).Single(v=>v.ContentDescription==string.Join(main.GetString(Resource.String.row_separator),ClientText.Get(action),row)).PerformClick(),row));
            Tap(ClientKey.Remove,"j\u030C");
            var warning=await Answer(runner,main,editor,ClientText.Get(ClientKey.RemoveIgnoreRule),false);
            Check.Require(warning.Contains(fixture.Definition(id).Name) && warning.Contains(ClientText.Get(ClientKey.RemovePairRulesHint)) &&
                fixture.Definition(id).Rules.Ignores.Count==3,"Cancel removed the rule or the warning did not name the pair");
            await Answer(runner,main,editor,ClientText.Get(ClientKey.RemoveIgnoreRule),true);
            Check.Require(fixture.Definition(id).Rules.Ignores.SequenceEqual([a,c]),"Displayed rule was not removable");
            Tap(ClientKey.Add,ClientText.Get(ClientKey.TempRules));
            Check.Require(await Save("") && fixture.Definition(id).Rules.Ignores.Count==4,"The common rules were not added");
            foreach(var rule in fixture.Definition(id).Rules.Ignores) Tap(ClientKey.Remove,rule.Value);
            runner.RunOnMainSync(()=>ReservedRuleLast(main));
            await Answer(runner,main,editor,ClientText.Get(ClientKey.RemoveIgnoreRules),true);
            Check.Require(fixture.Definition(id).Rules.Ignores.Count==0,"A pair without rules of its own stored one");
            foreach(var sigma in new[]{"ΟΣ","Οσ"}) {
                Check.Require(await Save(sigma) && fixture.Definition(id).Rules.Ignores is [{Kind:IgnoreRule.KindName.FileName,Value:"οσ"}],"Wrong invariant sigma spelling");
            }
        } finally { await fixture.Call("pair.update",new PairUpdate(id,before)); }
    }

    /// <summary>A name with a semicolon is one rule: added, on the page that is made anew, saved, and opened again. The button empties the box and keeps the kind, also on the page made anew; a name typed and not added counts at Save with that kind.
    /// A name that the host would refuse stays in its box with the reason, and the list stays. A state that an older version stored opens with the list of the pair.</summary>
    private static async Task RuleWithSemicolon(Instrumentation runner,Main main,TestHost fixture,string id)
    {
        const IgnoreRule.KindName kind=IgnoreRule.KindName.FileNamePrefix;
        var before=fixture.Definition(id).Rules.Ignores.ToArray(); IgnoreRule added=new(kind,"a;b"), typed=new(kind,"c;d");
        EditText Field()=>main.FindViewById<EditText>(Resource.Id.editor_input)!;
        async Task<Pair> Opened(Bundle? state) {
            var editor=new Pair(main); await Open(runner,editor,state,id); runner.RunOnMainSync(()=>Section(main,1)); return editor;
        }
        void Shows(params IgnoreRule[] rules)=>runner.RunOnMainSync(()=>Check.Require(RulesOnPage(main)==string.Join(';',rules.Select(IgnoreRule.Format)),"The page shows other rules: "+RulesOnPage(main)));
        try {
            await fixture.Call("pair.update",new PairUpdate(id,[]));
            var editor=await Opened(null); PickKind(runner,main,kind);
            runner.RunOnMainSync(()=>{
                Field().Text=added.Value; AddTyped(main);
                Check.Require(Field().Text=="","The added name is still in the box"); CheckKind(main,kind);
                foreach(var refused in new[]{"","a:b"}) {
                    Field().Text=refused; AddTyped(main);
                    Check.Require(Field().Text==refused && Field().Error==global::SyncShark.Core.Contracts.Text.Get(TextKey.InvalidIgnoreValue),"A refused name has no reason or is gone: "+refused);
                }
                Field().Text=typed.Value;
            });
            Shows(added);
            using var stored=new Bundle(); runner.RunOnMainSync(()=>editor.Store(stored));
            editor=await Opened(stored); Shows(added);
            Task<bool> save=null!;
            runner.RunOnMainSync(()=>{ CheckKind(main,kind); Check.Require(Field().Text==typed.Value,"The page made anew lost the typed name"); save=editor.Save(); });
            Check.Require(await StageLimit.Run("save rules with a semicolon",token=>save.WaitAsync(token)) && fixture.Definition(id).Rules.Ignores.SequenceEqual([added,typed]),"The added rule or the typed one was not saved as it is");
            await Opened(null); Shows(added,typed);
            using var older=new Bundle(); older.PutString("ignores","FileName:old");
            await Opened(older); Shows(added,typed);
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
            Expand(main,SetExclusion.Remote);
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
        UiWait.Rest(runner);
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(!leftPair && !after.ContainsKey("browserPath") && after.GetStringArray("remote.holes")!.Length==0 && after.GetString("name")==opening.GetString("name"),"Peer tab did not return to the original pair draft");
    }

    /// <summary>The row with this name on the open folder page, or null while it is not there.</summary>
    private static View? PageRow(string name) => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<ListView>(Resource.Id.folder_children)).LastOrDefault(v=>v?.IsShown==true) is {} list
        ? Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!).FirstOrDefault(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text==name) : null;

    private static async Task FolderPageTicks(Instrumentation runner,Main main,Pair editor,string root)
    {
        const string name="popout-child"; var child=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        // The page of a pair hands the picker no command of its own for a new folder: would notice a picker without one.
        var made=Path.Combine(root,"popout-made"); EditText? Name()=>WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<EditText>(Resource.Id.picker_child_name)).LastOrDefault(v=>v?.IsShown==true);
        runner.RunOnMainSync(()=>{ Expand(main,SyncShark.Cli.Shared.OptionKeys.LocalValue); Check.Require(main.FindViewById(Resource.Id.folder_new)!.PerformClick(),"Cannot ask for a new folder"); });
        await UiWait.Rendered(runner,main,()=>Name()!=null,"the name of the new folder");
        runner.RunOnMainSync(()=>{ Name()!.Text=Path.GetFileName(made); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
        await UiWait.Rendered(runner,main,()=>Name()==null && Directory.Exists(made),"the new folder of the phone page");
        runner.RunOnMainSync(()=>Check.Require(main.FindViewById(Resource.Id.folder_cancel)!.PerformClick(),"Cannot leave the phone page")); Directory.Delete(made);
        foreach(var action in new[]{Resource.Id.folder_cancel,global::Android.Resource.Id.Button1,Resource.Id.folder_save}) {
            runner.RunOnMainSync(()=>{
                Expand(main,SyncShark.Cli.Shared.OptionKeys.LocalValue);
            });
            bool toggled=false;
            await StageLimit.Run("folder page lists "+name,async token=>{
                while(!toggled) {
                    token.ThrowIfCancellationRequested(); UiWait.Rest(runner);
                    runner.RunOnMainSync(()=>{
                        if(PageRow(name) is not {} row)return;
                        toggled=InlineTreeTests.Tick(row).PerformClick();
                        using var live=new Bundle(); editor.Store(live);
                        Check.Require(live.GetStringArray("local.holes")!.Contains(child),"Pop-out tick did not update the draft");
                        if(action!=global::Android.Resource.Id.Button1) Check.Require(row.RootView!.FindViewById(action)!.PerformClick(),"Folder action was unavailable");
                    });
                    if(!toggled)await Task.Yield();
                }
            });
            if(action==global::Android.Resource.Id.Button1) {
                runner.SendKeyDownUpSync(global::Android.Views.Keycode.Back); UiWait.Rest(runner);
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(action));
                UiWait.Rest(runner);
            }
            using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
            Check.Require(after.GetStringArray("local.holes")!.Contains(child)==(action==Resource.Id.folder_save),"Folder action kept the wrong selection");
        }
    }

    /// <summary>The card of one side in the editor; the side is a wire value. The page is laid out first: one that was just drawn has no form until then.</summary>
    internal static ViewGroup Card(ScreenActivity ui,string side) => (ViewGroup)UiWait.Tree(InlineTreeTests.Laid(ui.Page).Single(v=>v.Id==Resource.Id.editor_fields)).OfType<TextView>()
        .Single(v=>v.Id==Resource.Id.card_title && v.Text==(side==SetExclusion.Remote ? ClientText.Get(ClientKey.Dropbox) : ui.GetString(Resource.String.this_phone))).Parent!.Parent!.Parent!;
    /// <summary>What opens the full folder page of a side: the pencil, or the button in words while no folder is chosen.</summary>
    internal static View Pencil(ScreenActivity ui,string side) => UiWait.Tree(Card(ui,side)).Single(v=>v is Button {IsShown:true} words && words.Text==ClientText.Get(ClientKey.ChooseFolder) ||
        v.ContentDescription==ClientText.Format(ClientKey.ChangeFolderSpoken,side==SetExclusion.Remote ? ClientText.Get(ClientKey.Dropbox) : DeviceWords.Device));
    internal static void Expand(ScreenActivity ui,string side) => Check.Require(Pencil(ui,side).PerformClick(),"The folder page does not open: "+side);

    internal static void FirstSync(ScreenActivity ui,bool visible) {
        var tabs=ui.FindViewById<TabLayout>(Resource.Id.editor_tabs)!;
        var tab=Enumerable.Range(0,tabs.TabCount).Select(tabs.GetTabAt).SingleOrDefault(t=>t?.Text==ClientText.Get(ClientKey.SettingsPage));
        Check.Require((tab!=null)==visible,"Wrong first-sync tab visibility");
        if(tab==null)return;
        tab.Select();
        Check.Require(UiWait.Tree(ui.Page).OfType<TextView>().Any(v=>v.IsShown && v.Text==ui.GetString(Resource.String.editor_first_sync)),"First-sync fields not rendered");
        tabs.GetTabAt(0)!.Select();
    }

    private static Task Open(Instrumentation runner,Pair editor,Bundle? state,string? id,string? template=null)
    {
        Task work=Task.CompletedTask; runner.RunOnMainSync(()=>work=editor.Open(state,id,null,template));
        return StageLimit.Run("editor opens "+(id??"a new pair"),token=>work.WaitAsync(token));
    }

    private static async Task<string> CancelSave(Instrumentation runner,Main main,Pair editor)
    {
        bool left=false;
        runner.RunOnMainSync(()=>{ editor.Leave(()=>left=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
        await UiWait.Rendered(runner,main,()=>Question() is {} asked && !asked.Contains(ClientText.Get(ClientKey.UnsavedRules)));
        string message=null!; EditText Typed()=>main.FindViewById<EditText>(Resource.Id.editor_input)!; bool editable=false;
        runner.RunOnMainSync(()=>{ Check.Require(!Typed().Enabled,"The name can be typed over while its Save runs"); message=Question()!;
            Check.Require(!message.Contains(ClientText.Get(ClientKey.ConfirmResetRoots)),"The question is titled like the button that opens it"); Check.Require(!message.Contains("{0}",StringComparison.Ordinal),"The question shows a place without its word: "+message); ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); });
        await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable));
        using var after=new Bundle(); runner.RunOnMainSync(()=>{ editable=Typed().Enabled; editor.Store(after); });
        Check.Require(!left && (editable || after.GetString("remote")?.EndsWith("-moved",StringComparison.Ordinal)==true),"Cancelled Save left the editor or kept its name locked");return message;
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

    /// <summary>The phone page of a pair with two folder rules. Nothing that the page can make again is stored, for the page and for its state at the opening: no tick lists, and no word about a copy that appeared.
    /// Back asks only while something is changed, and Discard brings the ticks of the opening back. A tap on the chosen folder itself has no folder state yet: then the lists are stored, and a page rebuilt from them has the same ticks.
    /// Would notice a saved state that grows with the rules of the pair, a Back that asks for nothing, and a tap on the chosen folder that a turn of the phone takes back.</summary>
    private static async Task StoredFolderPage(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string own="page-ticked", local=SyncShark.Cli.Shared.OptionKeys.LocalValue; var top=Path.GetFileName(saved.LocalRoot);
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,own)).FullName; Pair editor=null!; Bundle state=null!;
        void Read()=>runner.RunOnMainSync(()=>{ state=new Bundle(); editor.Store(state); });
        bool Bare(Bundle page)=>!TickLists.Any(page.ContainsKey);
        string Ticks(Bundle page)=>string.Join('|',TickLists.Select(key=>string.Join(',',page.GetStringArray(key)!.Order(StringComparer.Ordinal))));
        Task Listed()=>UiWait.Rendered(runner,main,()=>PageRow(own)!=null,"the phone page lists its folders");
        async Task Page() { runner.RunOnMainSync(()=>Expand(main,local)); await Listed(); }
        async Task Tap(string name,bool ticked) {
            runner.RunOnMainSync(()=>Check.Require(InlineTreeTests.Tick(PageRow(name)!).PerformClick(),"Cannot tap "+name));
            await UiWait.Rendered(runner,main,()=>PageRow(name) is {} row && InlineTreeTests.Tick(row).Checked==ticked,"the tick of "+name+" after the tap"); Read();
        }
        // The page as it was opened: both chosen folders have a dash, and nothing is there to save.
        async Task Back(bool asks) {
            runner.RunOnMainSync(()=>editor.Leave(()=>throw new InvalidOperationException("Back left the pair instead of its folder page"))); Read();
            Check.Require(state.ContainsKey("phonePath")==asks,asks ? "The change was dropped without a question" : "Back asks though nothing changed");
            if(asks) { runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1)); UiWait.Rest(runner); Read(); }
            Check.Require(!state.ContainsKey("phonePath") && !state.ContainsKey("folderOpening") && Bare(state) && state.GetStringArray("paths")!.Length==0,"The closed folder page left something to store: "+string.Join(", ",state.KeySet()!));
            runner.RunOnMainSync(()=>Check.Require(new[]{local,SetExclusion.Remote}.All(side=>TopState(main,side)==MaterialCheckBox.StateIndeterminate) && !MainAction(main).Enabled,"The ticks of before the folder page are not back"));
        }
        try {
            await Rule(runner,main,fixture,saved,new Exclusion("page-both",Kept.Both),new("page-dropbox",Kept.Remote)); editor=new Pair(main); await Open(runner,editor,null,saved.Id);
            await Page(); await Back(asks:false);
            await Page(); await Tap(own,false); await Tap(own,true); await Back(asks:false);
            await Page(); await Tap(own,false);
            Check.Require(Bare(state) && state.GetBundle("folderOpening") is {} before && Bare(before) && before.GetStringArray("paths")!.Length==0,"The page stores ticks that it can make from the folder states");
            Check.Require(state.GetStringArray("paths")!.SequenceEqual([own]) && state.GetBundle("folder:"+own) is {} row && row.GetString("state")==FolderStateChange.PcOnly && !row.ContainsKey("appeared"),"The page does not store the one tick, or more than its choice");
            await Back(asks:true);
            await Page(); await Tap(top,true); var stored=state;
            Check.Require(TickLists.All(stored.ContainsKey) && Bare(stored.GetBundle("folderOpening")!) && Ticks(stored)==string.Join('|',saved.LocalRoot,"",saved.RemoteRoot,PathNames.Child(saved.RemoteRoot,"page-both")+","+PathNames.Child(saved.RemoteRoot,"page-dropbox")),"The ticks on the chosen folder are not stored: "+string.Join(", ",stored.KeySet()!));
            await Back(asks:true);
            editor=new Pair(main); await Open(runner,editor,stored,saved.Id); await Listed(); Read();
            Check.Require(TickLists.All(state.ContainsKey) && Ticks(state)==Ticks(stored),"The rebuilt page has other ticks");
            await Back(asks:true);
        } finally { await PutBack(runner,main,fixture,saved,folder); }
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
        void Save() => Check.Require(MainAction(main).PerformClick(), nameof(MainAction));
        // The item syncs first, whatever its outcome: the question says so and never promises that no file goes. It names the removal only when that is the outcome.
        async Task Preview(string outcome) {
            string removal = FolderChangeText.Explanation(FolderStateOutcome.RemovePc, path, DeviceWords.Device), question = "";
            await UiWait.Rendered(runner, main, () => (question = Question() ?? "").Contains(path) && question.Contains(removal) == (outcome == FolderStateOutcome.RemovePc) &&
                question.Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.FolderSyncsFirst)), "the question for the outcome " + outcome);
            RequireSyncsFirst(question);
            Check.Require(!question.Contains(ClientText.Get(ClientKey.NoFilesRemoved)), "The question denies a removal that comes after the sync: " + question);
        }
        bool Idle() => !main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable);
        async Task Unchanged() {
            var rules = fixture.Definition(saved.Id).Rules;
            Check.Require(rules.Exclusions.All(r => r.Path != path) && rules.Removals.All(r => r.Path != path) &&
                await File.ReadAllTextAsync(local) == path, "Unconfirmed preview changed the pair or the file");
        }
        try {
            // Switching straight between one-side rules is refused even before confirmation.
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id, rules => rules with { Exclusions = [new(path, Kept.Local)] }, token));
            // The lines of the app's log with the reason, whatever name they are under.
            const string reason = "Target";
            int Named() => Directory.EnumerateFiles(ResourceNames.LogDirectory(Android.Storage.FolderAccess.DataRoot(main)), ResourceNames.LogPattern).Sum(file => {
                using var text = new StreamReader(File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                return text.ReadToEnd().Split('\n').Count(line => line.Contains(reason, StringComparison.Ordinal));
            });
            // The host logs the reason; the page has only the general sentence.
            var logged = UpdateCheckTests.Results("HostDispatch"); int before = Named();
            runner.RunOnMainSync(Save);
            await UiWait.Rendered(runner, main, () => Idle() && banner.IsShown && banner.Text == global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed));
            Check.Require(logged() is [var entry] && entry.EndsWith(": " + reason, StringComparison.Ordinal) && Named() == before + 1,
                "The reason the page does not say is not in the log once: " + string.Join(", ", logged()) + " / " + (Named() - before));
            Check.Require(fixture.Definition(saved.Id).Rules.Exclusions.Single().Kept == Kept.Local, "Failed preview changed the rule");
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id, _ => saved.Rules, token));
            runner.RunOnMainSync(Save);
            // Nothing is recorded about the item, so there can be a copy on the phone: the question names its removal.
            await Preview(FolderStateOutcome.RemovePc);
            runner.RunOnMainSync(() => ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            await UiWait.Rendered(runner, main, Idle);
            // Known to be in Dropbox only: there is no copy whose removal the question could name.
            await StageLimit.Run("the store takes Dropbox's rows",token=>fixture.Store.Observed.ApplyRemoteAsync(saved.Id, [new(path, new RemoteFacts(false, path, "rev", null, 1, 1))], null, token));
            runner.RunOnMainSync(Save);
            await Preview(FolderStateOutcome.None);
            // The paused pair observes a new file at the rule root: None is no longer the outcome the user can confirm.
            await File.WriteAllTextAsync(local, path);
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id, [new(path, fixture.Disk.Files.Read(saved, path)!)], null, token));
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
            // The file has not synced and the pair is paused: only the untick is stored. The removal, with the copy it names, starts after the sync.
            Check.Require(await StageLimit.Run("confirm replacement preview", token => submit.WaitAsync(token)) &&
                fixture.Definition(saved.Id).Rules is var stored && stored.Removals.Single(r => r.Path == path) == new PendingRemoval(path, Side.Local) &&
                stored.Exclusions.All(r => r.Path != path) && await File.ReadAllTextAsync(local) == path, "The Save did not store an untick that waits, or the file went before it synced");
        } finally {
            await StageLimit.Run("the store takes the rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id, _ => saved.Rules, token));
            await StageLimit.Run("the store takes the phone's rows",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id, [new(path, null)], null, token));
            await StageLimit.Run("the store takes Dropbox's rows",token=>fixture.Store.Observed.ApplyRemoteAsync(saved.Id, [new(path, null)], null, token));
            File.Delete(local);
        }
    }

    /// <summary>The pair changed after the page read it, and the host refuses the page's request: the page shows the pair as it is now and says why, and its next request names the present folders.
    /// A Save keeps what was typed. Its ticks, before the question and after its yes, and a move stay only while the paths are the same. Keep takes the present name.
    /// A search in a folder tree ends, because its hits are folders of before: would notice a tree that is kept with them.</summary>
    private static async Task ChangedRoots(Instrumentation runner,Main main,PairDef saved)
    {
        const string path="kept-tick", name="kept name", typed="kept";
        var folder=Path.Combine(Android.Storage.FolderAccess.SharedRoot,nameof(ChangedRoots)); // Only named, never made.
        var renewed=saved with { Roots=saved.Roots! with { LocalRootFileId=nameof(ChangedRoots) } };
        var elsewhere=renewed with { Name="name from elsewhere", LocalRoot=folder, RemoteRoot=saved.RemoteRoot+"-elsewhere", Rules=saved.Rules with { Exclusions=[], Removals=[] } };
        var real=main.Host; var sent=new List<SetExclusion>(); var accepted=new List<AcceptRoots>(); bool confirmed=false, changed=false; PairDef opened=saved, present=renewed;
        void Click(int button)=>runner.RunOnMainSync(()=>ScreensTests.ClickDialog(button));
        // The request ends with the page free again, the reason on it and the folders of the pair as it is now.
        async Task<Bundle> Refused(Pair editor,string local,string remote) {
            await UiWait.Rendered(runner,main,()=>SaysChanged(main),"the page says why the request was refused");
            var state=new Bundle(); runner.RunOnMainSync(()=>editor.Store(state));
            Check.Require(state.GetString("local")==local && state.GetString("remote")==remote,"The page shows other folders: "+state.GetString("local")+", "+state.GetString("remote"));
            return state;
        }
        try {
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,async (method,input,_,progress)=>{
                if(input is AcceptRoots roots) { accepted.Add(roots); changed=true; return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest); }
                if(input is SetExclusion save) {
                    sent.Add(save);
                    if(save.Preview!=confirmed) { changed=true; return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest); }
                }
                var reply=await real.Request(method,input,progress);
                return input is PairId ? reply with { Value=ScreenHost.Value<PairInfo>(reply.Value) with { Definition=changed ? present : opened } } : reply;
            })));
            foreach(var late in new[]{false,true}) foreach(var now in new[]{renewed,elsewhere}) {
                using var draft=new Bundle(); using var row=new Bundle(); row.PutString("state",FolderStateChange.NotSynced);
                draft.PutStringArray("paths",[path]); draft.PutBundle("folder:"+path,row); draft.PutString("name",name); draft.PutString("typedRule",typed);
                var editor=new Pair(main); (confirmed,changed,present)=(late,false,now); await Open(runner,editor,draft,saved.Id);
                EditText Search()=>UiWait.Tree(Card(main,SyncShark.Cli.Shared.OptionKeys.LocalValue)).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
                async Task Save(PairDef named) {
                    sent.Clear(); runner.RunOnMainSync(()=>{ main.Message(null); Search().Text=path; Check.Require(MainAction(main).PerformClick(),"Cannot save"); });
                    if(late && !changed) {
                        await UiWait.Rendered(runner,main,()=>Question()?.Contains(path)==true,"the question before the folders change");
                        Click(global::Android.Resource.Id.Button1);
                    }
                    using var state=await Refused(editor,now.LocalRoot,now.RemoteRoot);
                    Check.Require(sent.Count!=0 && sent.All(s=>s.ExpectedRoots==named.Roots),"The Save did not name the folders on the page");
                    Check.Require(state.GetStringArray("paths")!.SequenceEqual(now==renewed ? [path] : []),"Ticks stay only while the pair has the same folders");
                    runner.RunOnMainSync(()=>Check.Require(state.GetString("name")==name && state.GetString("typedRule")==typed && MainAction(main).Enabled,"The refusal took what was typed"));
                    runner.RunOnMainSync(()=>Check.Require(Search().Text=="","The search in the folders of before is still open"));
                }
                await Save(saved);
                if(now==renewed) await Save(now); // The second refusal after a yes is the host's own: it has the folders of before.
            }
            var chosen=saved.RemoteRoot+"-moved";
            foreach(var now in new[]{renewed,elsewhere}) {
                using var move=new Bundle(); move.PutString("remote",chosen); move.PutStringArray("local.picks",[saved.LocalRoot]); move.PutStringArray("remote.picks",[chosen]);
                var editor=new Pair(main); (changed,present)=(false,now); await Open(runner,editor,move,saved.Id);
                async Task Move(PairDef named) {
                    accepted.Clear(); runner.RunOnMainSync(()=>{ main.Message(null); Check.Require(MainAction(main).PerformClick(),"Cannot save the move"); });
                    await UiWait.Rendered(runner,main,()=>Question()!=null,"the question about the move"); Click(global::Android.Resource.Id.Button1);
                    using var state=await Refused(editor,now.LocalRoot,now==renewed ? chosen : now.RemoteRoot);
                    Check.Require(accepted is [{Preview:false} one] && one.ExpectedRoots==named.Roots && one.Local==named.LocalRoot && one.Remote==chosen,"The move does not name the folders on the page");
                    runner.RunOnMainSync(()=>TicksOfMove(main,state,now.LocalRoot,now==renewed ? chosen : null));
                    Check.Require(NameOnPage(editor,state)==now.Name,"The page has a name of before");
                    runner.RunOnMainSync(()=>Check.Require(MainAction(main).Enabled==(now==renewed),"Only a move that stays can be saved again"));
                }
                await Move(saved);
                if(now==renewed) await Move(now); // Elsewhere the move is gone, so there is nothing to send.
            }
            var stopped=new Pair(main); opened=saved with { LastError=nameof(TextKey.FailRootChanged) }; (changed,present)=(false,elsewhere with { LastError=opened.LastError });
            await Open(runner,stopped,null,saved.Id);
            SettingsTab(runner,main);
            foreach(var roots in new[]{saved.Roots,elsewhere.Roots}) {
                accepted.Clear();
                runner.RunOnMainSync(()=>{ main.Message(null); Check.Require(UiWait.Tree(main.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ConfirmKeepRoots)).PerformClick(),"Cannot keep the history"); });
                await UiWait.Rendered(runner,main,()=>Question()!=null,"the question to keep the history"); Click(global::Android.Resource.Id.Button1);
                using var state=await Refused(stopped,folder,elsewhere.RemoteRoot);
                Check.Require(accepted is [var one] && one.ExpectedRoots==roots && NameOnPage(stopped,state)==elsewhere.Name,"Keep does not name the folders on the page, or the page has the old name");
            }
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); }
    }

    // The ticks that a page stores for itself: those of a new pair or a move, and those on the chosen folders that no folder state says yet.
    private static readonly string[] TickLists=["local.picks","local.holes","remote.picks","remote.holes"];
    /// <summary>The page has only the chosen folders ticked, whole. It stores the ticks of a move to <paramref name="remote"/>; those of a pair that keeps its folders (null) it makes from the pair again.</summary>
    private static void TicksOfMove(Main main,Bundle state,string local,string? remote)
    {
        string[]?[] expected=remote==null ? [null,null,null,null] : [[local],[],[remote],[]];
        foreach(var (key,ticks) in TickLists.Zip(expected))
            Check.Require(ticks==null ? !state.ContainsKey(key) : state.GetStringArray(key)?.SequenceEqual(ticks)==true,"The page stores other ticks: "+key+" "+string.Join(", ",state.GetStringArray(key) ?? []));
        Check.Require(new[]{SyncShark.Cli.Shared.OptionKeys.LocalValue,SetExclusion.Remote}.All(side=>TopState(main,side)==MaterialCheckBox.StateChecked),"A chosen folder is not ticked whole");
    }

    /// <summary>The refused request is over: the page is free again and says that the pair changed.</summary>
    private static bool SaysChanged(Main main) => !main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable) &&
        main.FindViewById<TextView>(Resource.Id.screen_message)! is {IsShown:true} said && said.Text==global::SyncShark.Core.Contracts.Text.Get(TextKey.PairChangedDuringRequest);

    /// <summary>The pair of the rebuilt page: as the page had read it, with a new identity, a new name and one more ignore rule from elsewhere, and the same with other folders.</summary>
    private static (PairDef Opened,PairDef Renewed,PairDef Elsewhere) Changed(PairDef saved)
    {
        IgnoreRule a=new(IgnoreRule.KindName.FileName,"a"), b=a with {Value="b"}, c=a with {Value="c"};
        var opened=saved with { Rules=saved.Rules with { Ignores=[a,b], Exclusions=[], Removals=[] } };
        var renewed=opened with { Name="name from elsewhere", Roots=saved.Roots! with { LocalRootFileId=nameof(Changed) }, Rules=opened.Rules with { Ignores=[a,b,c] } };
        return (opened,renewed,renewed with { LocalRoot=Path.Combine(Android.Storage.FolderAccess.SharedRoot,nameof(Changed)), RemoteRoot=saved.RemoteRoot+"-elsewhere" });
    }

    /// <summary>The page is rebuilt while it reads a changed pair again. Ticks stay only while the pair has the same folders; a name and an ignore list that were not edited are the present ones;
    /// an edited list replaces the present one, also a rule that was added elsewhere meanwhile: the page does not keep the list that the edit was made from.
    /// Would notice a rebuilt page that lays its old folders over the new ones, that takes an old list for an edit, or that keeps the list of before, and a page that stores a name nobody typed or loses a typed one.</summary>
    private static async Task RebuiltWhileRead(Instrumentation runner,Main main,PairDef saved)
    {
        const string path="rebuilt-tick", own="typed name"; IgnoreRule[] edited=[new(IgnoreRule.KindName.FileName,"b")]; var (opened,renewed,elsewhere)=Changed(saved);
        var real=main.Host; var present=opened; var edits=new List<PairUpdate>(); TaskCompletionSource? reading=null; var held=new TaskCompletionSource();
        try {
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,async (method,input,_,progress)=>{
                switch(input) {
                    case PairId:
                        if(reading?.TrySetResult()==true) await held.Task; // The read after the refusal; the rebuilt page reads freely.
                        return new(ApiResult.Ok,new PairInfo(present,false,null,null,null));
                    case PairUpdate edit when reading!.Task.IsCompleted: edits.Add(edit); return new(ApiResult.Ok,present);
                    case PairUpdate or SetExclusion: return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest);
                    default: return await real.Request(method,input,progress);
                }
            })));
            foreach(var (now,ticked,typed,named) in new[]{(renewed,true,false,false),(renewed,false,true,false),(elsewhere,true,true,false),(renewed,true,false,true)}) {
                using var draft=new Bundle(); using var row=new Bundle(); row.PutString("state",FolderStateChange.NotSynced);
                if(ticked) { draft.PutStringArray("paths",[path]); draft.PutBundle("folder:"+path,row); }
                if(typed) draft.PutString("ignoreRules",System.Text.Json.JsonSerializer.Serialize(edited));
                if(named) draft.PutString("name",own);
                present=opened; reading=null; edits.Clear();
                var editor=new Pair(main); await Open(runner,editor,draft,saved.Id);
                var begun=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                present=now; reading=begun; held=new(TaskCreationOptions.RunContinuationsAsynchronously);
                runner.RunOnMainSync(()=>{ main.Message(null); Check.Require(MainAction(main).PerformClick(),"Cannot save"); });
                if (typed) await Answer(runner,main,ClientKey.RemoveIgnoreRule,global::Android.Resource.Id.Button1);
                await StageLimit.Run("the page reads the pair again",token=>begun.Task.WaitAsync(token));
                using var stored=new Bundle(); runner.RunOnMainSync(()=>editor.Store(stored));
                Check.Require(stored.GetString("name")==(named ? own : null) && !stored.ContainsKey("savedName"),"The page stores a name that was not typed, or not the one that was: "+stored.GetString("name")+", "+stored.GetString("savedName"));
                var rebuilt=new Pair(main); await Open(runner,rebuilt,stored,saved.Id);
                using var state=new Bundle(); runner.RunOnMainSync(()=>rebuilt.Store(state));
                Check.Require(state.GetString("local")==now.LocalRoot && state.GetString("remote")==now.RemoteRoot,"The rebuilt page shows other folders: "+state.GetString("local")+", "+state.GetString("remote"));
                Check.Require(state.GetStringArray("paths")!.SequenceEqual(ticked && now==renewed ? [path] : []),"Ticks stay only while the pair has the same folders");
                runner.RunOnMainSync(()=>{
                    Check.Require(main.FindViewById<EditText>(Resource.Id.editor_input)!.Text==(named ? own : now.Name),"The rebuilt page shows an old name, or lost the typed one");
                    main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select();
                    Check.Require(RulesOnPage(main)==string.Join(';',(typed ? edited : now.Rules.Ignores).Select(IgnoreRule.Format)),"The rebuilt page has an old list, or lost the edited one: "+RulesOnPage(main));
                });
                if(typed) {
                    Task<bool> save=null!; runner.RunOnMainSync(()=>save=rebuilt.Save());
                    await Answer(runner,main,ClientKey.RemoveIgnoreRules,global::Android.Resource.Id.Button1);
                    Check.Require(await StageLimit.Run("save the edited list",token=>save.WaitAsync(token)) && edits is [{Ignores:{} sent,OriginalIgnores:{} list}] &&
                        sent.SequenceEqual(edited) && list.SequenceEqual(now.Rules.Ignores),"The edited list was not sent as a change to the present list");
                }
                held.SetResult(); // The page of before ends as well, before the next one opens.
                await UiWait.Rendered(runner,main,()=>SaysChanged(main),"the end of the refused request");
            }
        } finally { held.TrySetResult(); runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); }
    }

    /// <summary>The page with an unsaved move is rebuilt after the pair changed. With the same folders the move stays. With other folders it goes, and the folder page that was open does not come back.
    /// Each opening asks for the definition of the pair alone. Would notice a page that offers to move the pair back, a folder page whose Cancel restores the folders of before, and an opening that also asks for counts and history.</summary>
    private static async Task RebuiltMove(Instrumentation runner,Main main,PairDef saved)
    {
        var chosen=saved.RemoteRoot+"-moved"; var (opened,renewed,elsewhere)=Changed(saved); var real=main.Host; var present=opened; var reads=new List<PairId>();
        try {
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if(input is not PairId read) return real.Request(method,input,progress);
                reads.Add(read); return Task.FromResult(new ApiResult(ApiResult.Ok,new PairInfo(present,false,null,null,null)));
            })));
            foreach(var now in new[]{renewed,elsewhere}) {
                using var move=new Bundle(); move.PutString("remote",chosen); move.PutStringArray("local.picks",[saved.LocalRoot]); move.PutStringArray("remote.picks",[chosen]);
                present=opened; var editor=new Pair(main); await Open(runner,editor,move,saved.Id);
                using var stored=new Bundle(); runner.RunOnMainSync(()=>editor.Store(stored));
                using var before=new Bundle(stored); if(now==elsewhere) { stored.PutBundle("folderOpening",before); stored.PutString("browserPath",chosen); }
                present=now; var rebuilt=new Pair(main); await Open(runner,rebuilt,stored,saved.Id);
                using var state=new Bundle(); runner.RunOnMainSync(()=>rebuilt.Store(state)); var remote=now==renewed ? chosen : now.RemoteRoot;
                Check.Require(state.GetString("local")==now.LocalRoot && state.GetString("remote")==remote,"The rebuilt page shows other folders: "+state.GetString("local")+", "+state.GetString("remote"));
                Check.Require(!state.ContainsKey("browserPath") && !state.ContainsKey("folderOpening"),"The folder page of before is open again");
                runner.RunOnMainSync(()=>{ TicksOfMove(main,state,now.LocalRoot,now==renewed ? chosen : null); Check.Require(MainAction(main).Enabled==(now==renewed),"Only a move that stays can be saved"); });
            }
            Check.Require(reads.Count==4 && reads.All(read=>read.DefinitionOnly),"An opening asks for more than the definition, or more than once: "+string.Join(", ",reads));
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); }
    }

    private static void SettingsTab(Instrumentation runner,Main main) => runner.RunOnMainSync(()=>{
        var tabs=main.FindViewById<TabLayout>(Resource.Id.editor_tabs)!;
        Enumerable.Range(0,tabs.TabCount).Select(tabs.GetTabAt).Single(t=>t!.Text==ClientText.Get(ClientKey.SettingsPage))!.Select();
    });

    /// <summary>Opens the Settings tab of a pair that has stopped, over a host that gives this answer to a Reset. The caller puts the real host back.</summary>
    private static async Task<Pair> OpenStopped(Instrumentation runner,Main main,PairDef stopped,Func<AcceptRoots,ApiResult> reset)
    {
        var real=main.Host;
        runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>input switch {
            AcceptRoots roots=>Task.FromResult(reset(roots)),
            PairId=>Task.FromResult(new ApiResult(ApiResult.Ok,new PairInfo(stopped,false,null,null,null))),
            _=>real.Request(method,input,progress) })));
        var editor=new Pair(main); await Open(runner,editor,null,stopped.Id);
        SettingsTab(runner,main);
        return editor;
    }

    /// <summary>A refused Reset keeps the choices made in its question: the page shows them, and the next question offers and sends them.
    /// The page is drawn once for the refusal. Would notice a next Reset that goes back to the choices of before, and a page that is drawn before the pair is read again.</summary>
    private static async Task ResetRefused(Instrumentation runner,Main main,PairDef saved)
    {
        // The list of pairs does not hold this one. It would say that the pair's folder is back, and Reset would then stop before its request.
        var stopped=saved with { Id=nameof(ResetRefused), LastError=nameof(TextKey.FailRootChanged) };
        string winner=FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins,DeviceWords.Device), single=FirstSyncChoice.OneSideText(FolderStateChange.Keep);
        var real=main.Host; var accepted=new List<AcceptRoots>(); int drawn=0; ViewGroup? frame=null; void Drawn(object? sender,ViewGroup.ChildViewAddedEventArgs e)=>drawn++;
        bool Shown()=>Choice(main,ClientKey.FirstDiffers)?.Text==winner && Choice(main,ClientKey.FirstOneSide)?.Text==single;
        try {
            await OpenStopped(runner,main,stopped,roots=>{ accepted.Add(roots); return new(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest); });
            runner.RunOnMainSync(()=>{
                Check.Require(!Shown(),"The page starts with the choices that this test makes"); frame=(ViewGroup)main.Page.Parent!; frame.ChildViewAdded+=Drawn; // Each drawing puts one new page there.
            });
            foreach(var again in new[]{false,true}) {
                accepted.Clear(); drawn=0;
                runner.RunOnMainSync(()=>{ main.Message(null); Check.Require(UiWait.Tree(main.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ConfirmResetRoots)).PerformClick(),"Cannot reset"); });
                await UiWait.Rendered(runner,main,()=>Question()!=null,"the question about the new first sync");
                runner.RunOnMainSync(()=>{
                    if(again) Check.Require(Shown(),"The next question dropped the choices");
                    else { Choose(main,ClientKey.FirstDiffers,winner); Choose(main,ClientKey.FirstOneSide,single); }
                    ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
                });
                await UiWait.Rendered(runner,main,()=>SaysChanged(main),"the end of the refused Reset");
                runner.RunOnMainSync(()=>Check.Require(Shown() && drawn==1,"The page dropped the choices, or was drawn "+drawn+" times"));
                Check.Require(accepted is [{OneSide:FolderStateChange.Keep} sent] && sent.Differs==FirstSyncChoice.DiffersValue(FirstRunPolicy.LocalWins),"Reset sent other choices");
            }
        } finally { runner.RunOnMainSync(()=>{ if(frame!=null) frame.ChildViewAdded-=Drawn; ScreensTests.Reach(main,real); }); }
    }

    /// <summary>Cancel keeps the choices made in the question of a Reset, and an accepted Reset uses them up: a move of the pair after it asks with the choices every first sync starts with, and sends those. The page is drawn once for each.
    /// Would notice a move that takes over "Match exactly" from the Reset, a Cancel that drops the choices, and a page that is drawn twice.</summary>
    private static async Task ResetAccepted(Instrumentation runner,Main main,PairDef saved)
    {
        // As in ResetRefused, the list of pairs does not hold this one.
        var stopped=saved with { Id=nameof(ResetAccepted), LastError=nameof(TextKey.FailRootChanged), Rules=saved.Rules with { Exclusions=[], Removals=[], FirstSynced=true } };
        var target=Path.Combine(Android.Storage.FolderAccess.SharedRoot,nameof(ResetAccepted)); // Only named, never made.
        string winner=FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins,DeviceWords.Device), single=FirstSyncChoice.OneSideText(FolderStateChange.Match);
        var real=main.Host; var accepted=new List<AcceptRoots>(); int drawn=0; ViewGroup? frame=null; void Drawn(object? sender,ViewGroup.ChildViewAddedEventArgs e)=>drawn++;
        try {
            var editor=await OpenStopped(runner,main,stopped,roots=>{ accepted.Add(roots); return new(ApiResult.Ok,stopped with { LastError=null, LocalRoot=roots.Local ?? stopped.LocalRoot }); });
            runner.RunOnMainSync(()=>{ frame=(ViewGroup)main.Page.Parent!; frame.ChildViewAdded+=Drawn; }); // Each drawing puts one new page there.
            foreach(var send in new[]{false,true}) {
                drawn=0;
                runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(main.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ConfirmResetRoots)).PerformClick(),"Cannot reset"));
                await UiWait.Rendered(runner,main,()=>Question()!=null,"the question about the new first sync");
                runner.RunOnMainSync(()=>{
                    if(send) Check.Require(ShowsChoices(main,winner,single),"Cancel dropped the choices");
                    else { Choose(main,ClientKey.FirstDiffers,winner); Choose(main,ClientKey.FirstOneSide,single); }
                    ScreensTests.ClickDialog(send ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2);
                });
                await UiWait.Rendered(runner,main,()=>Settled(main),"the end of the question");
                Check.Require(drawn==1 && accepted.Count==(send ? 1 : 0),"The page was drawn "+drawn+" times, and "+accepted.Count+" requests were sent");
            }
            Check.Require(accepted[0].OneSide==FolderStateChange.Match && accepted[0].Differs==FirstSyncChoice.DiffersValue(FirstRunPolicy.LocalWins),"Reset sent other choices");
            await MovesWithDefaults(runner,main,editor,saved.LocalRoot,target,accepted);
        } finally { runner.RunOnMainSync(()=>{ if(frame!=null) frame.ChildViewAdded-=Drawn; ScreensTests.Reach(main,real); }); }
    }

    private static bool ShowsChoices(Main main,string differs,string one) => Choice(main,ClientKey.FirstDiffers)?.Text==differs && Choice(main,ClientKey.FirstOneSide)?.Text?.StartsWith(one,StringComparison.Ordinal)==true;
    private static bool ShowsDefaults(Main main) => ShowsChoices(main,FirstSyncChoice.DiffersText(FirstSyncChoice.DefaultDiffers,DeviceWords.Device),FirstSyncChoice.OneSideText(FirstSyncChoice.DefaultOneSide));

    /// <summary>The pair on the page gets another phone folder. Its question shows the choices every first sync starts with, whatever was chosen before, and the accepted move sends those.</summary>
    private static async Task MovesWithDefaults(Instrumentation runner,Main main,Pair editor,string from,string target,List<AcceptRoots> accepted)
    {
        accepted.Clear(); Task<bool> save=null!;
        runner.RunOnMainSync(()=>{
            foreach(var root in new[]{from,target})
                InlineTreeTests.Tick(InlineTreeTests.Root(InlineTreeTests.Tree(editor,SyncShark.Cli.Shared.OptionKeys.LocalValue,root))).PerformClick();
            save=editor.Save();
        });
        await UiWait.Rendered(runner,main,()=>Question()!=null,"the question about the move");
        runner.RunOnMainSync(()=>{
            Check.Require(ShowsDefaults(main),"The move takes over the choices of the request before it");
            ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
        });
        Check.Require(await StageLimit.Run("save the move",token=>save.WaitAsync(token)) && accepted is [{Preview:false} move] && move.Local==target &&
            move.OneSide==FirstSyncChoice.DefaultOneSide && move.Differs==FirstSyncChoice.DiffersValue(FirstSyncChoice.DefaultDiffers),"The move sent the choices of the request before it");
    }

    /// <summary>Remove asks about an unsaved move. The move is saved there with "Match exactly", and the pair is kept: the page shows the pair that the host gave back, with its folder, its rules and nothing to save,
    /// without reading it again, and the next move starts with the choices every first sync starts with.
    /// Would notice a page that stays locked as before the Save, a folder that still follows a rule of before the move, and a next move that takes over "Match exactly".</summary>
    private static async Task MovedThenKept(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string left="left-out", local=SyncShark.Cli.Shared.OptionKeys.LocalValue; var moved=saved.RemoteRoot+"-moved";
        var target=Path.Combine(Android.Storage.FolderAccess.SharedRoot,nameof(MovedThenKept)); // Only named, never made.
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,left)).FullName;
        var opened=saved with { Rules=saved.Rules with { Exclusions=[new(left,Kept.Both)], Removals=[], FirstSynced=true } };
        var real=main.Host; var accepted=new List<AcceptRoots>(); int reads=0;
        try {
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if(input is PairId) { reads++; return Task.FromResult(new ApiResult(ApiResult.Ok,new PairInfo(opened,false,null,null,null))); }
                if(input is not AcceptRoots roots) return real.Request(method,input,progress);
                accepted.Add(roots); // A pair that moves starts again without its folder rules, as the host does it.
                return Task.FromResult(new ApiResult(ApiResult.Ok,opened with { LocalRoot=roots.Local!, RemoteRoot=roots.Remote!, Rules=opened.Rules with { Exclusions=[], FirstSynced=false } }));
            })));
            using var move=new Bundle(); move.PutString("remote",moved); move.PutStringArray("local.picks",[saved.LocalRoot]); move.PutStringArray("remote.picks",[moved]);
            move.PutInt("differs",(int)FirstRunPolicy.LocalWins); move.PutString("oneSide",FolderStateChange.Match);
            var editor=new Pair(main); await Open(runner,editor,move,saved.Id); runner.RunOnMainSync(editor.Remove);
            foreach(var (title,button) in new[]{(ClientKey.UnsavedRules,global::Android.Resource.Id.Button1),(ClientKey.NewFirstSyncTitle,global::Android.Resource.Id.Button1),(ClientKey.RemoveConfigTitle,global::Android.Resource.Id.Button2)})
                await Answer(runner,main,title,button);
            await UiWait.Rendered(runner,main,()=>Settled(main),"the page after the saved move and the cancelled removal");
            Check.Require(accepted is [{Preview:false,OneSide:FolderStateChange.Match} sent] && sent.Remote==moved,"The move was not sent once, with its choices");
            runner.RunOnMainSync(()=>{
                using var state=new Bundle(); editor.Store(state);
                Check.Require(state.GetString("remote")==moved && state.GetStringArray("paths")!.Length==0,"The page does not have the folders of the moved pair: "+state.GetString("remote"));
                Check.Require(main.FindViewById<EditText>(Resource.Id.editor_input)!.Enabled && !MainAction(main).Enabled,"The page is still locked for the move, or offers to save it again");
            });
            var tree=await InlineTreeTests.Branch(runner,main,editor,local,saved.LocalRoot,left);
            runner.RunOnMainSync(()=>{
                Check.Require(InlineTreeTests.Tick(tree,left).Checked,"The folder still follows the rule of before the move");
                Section(main,1); Check.Require(Line(main,left)==null,"The list still has the rule of before the move");
            });
            SettingsTab(runner,main); runner.RunOnMainSync(()=>Check.Require(ShowsDefaults(main),"The page still has the choices of the saved move"));
            await MovesWithDefaults(runner,main,editor,saved.LocalRoot,target,accepted);
            Check.Require(reads==1,"The pair was read "+reads+" times");
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await PutBack(runner,main,fixture,saved,folder); }
    }

    /// <summary>Remove asks about a folder that is to sync again, with "Match exactly", and the pair is kept each time. A cancelled question and a Save that the host refuses keep the first-sync choices of the folder.
    /// The accepted Save uses them up: when the folder is to sync again after that, its choice starts as for every first sync.
    /// The answer to the accepted Save still has the folder left out, as when another device left it out again at once, so the same page can offer it again.
    /// Would notice a page that offers the choices of a Save that is done, and one that drops them before it is.</summary>
    private static async Task SavedThenKept(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string path="saved-then-kept"; const int yes=global::Android.Resource.Id.Button1, no=global::Android.Resource.Id.Button2; var states=main.GetString(Resource.String.folder_state);
        string winner=FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins,DeviceWords.Device), single=FirstSyncChoice.OneSideText(FolderStateChange.Match);
        var real=main.Host; var sent=new List<SetExclusion>(); ApiResult reply=null!;
        // Opens the folder in the list and chooses that it syncs.
        async Task Listed(Action chosen,int button) {
            runner.RunOnMainSync(()=>Check.Require(Line(main,path)!.PerformClick(),"Cannot open the folder in the list"));
            await UiWait.Rendered(runner,main,()=>Choice(main,states)!=null,"the states of the folder");
            runner.RunOnMainSync(()=>{ Choose(main,states,FolderChangeText.StateName(FolderStateChange.Synced,DeviceWords.Device)); chosen(); ScreensTests.ClickDialog(button); });
            await UiWait.Rendered(runner,main,()=>Choice(main,states)==null,"the states close");
        }
        try {
            await Rule(runner,main,fixture,saved,new Exclusion(path,Kept.Both)); var rules=fixture.Definition(saved.Id).Rules;
            // The host answers each preview itself. No Save reaches it, so the pair it has keeps the rule.
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if(input is not SetExclusion {Preview:false} save) return real.Request(method,input,progress);
                sent.Add(save); return Task.FromResult(reply);
            })));
            var editor=new Pair(main); await Open(runner,editor,null,saved.Id); runner.RunOnMainSync(()=>Section(main,1));
            await Listed(()=>{ Check.Require(ShowsDefaults(main),"The folder starts with other choices"); Choose(main,ClientKey.FirstDiffers,winner); Choose(main,ClientKey.FirstOneSide,single); },yes);
            ApiResult refused=new(ApiResult.Refused,Reason:ApiResult.Stale), stored=new(ApiResult.Ok,new FolderStates([],rules));
            foreach(var (step,answer,given,saves) in new[]{("a cancelled question",no,stored,0),("a refused Save",yes,refused,1),("an accepted Save",yes,stored,2)}) {
                reply=given; runner.RunOnMainSync(editor.Remove);
                await Answer(runner,main,ClientKey.UnsavedRules,yes); await Answer(runner,main,ClientKey.ConfirmFolders,answer);
                bool done=saves==2; if(done) await Answer(runner,main,ClientKey.RemoveConfigTitle,no);
                await UiWait.Rendered(runner,main,()=>Settled(main),"the page after "+step);
                runner.RunOnMainSync(()=>Check.Require(sent.Count==saves && StagedStates(editor)==(done ? "" : StagedState(path,FolderStateChange.Synced)),"After "+step+" "+sent.Count+" Saves were sent, and the draft has "+StagedStates(editor)));
                await Listed(()=>Check.Require(done ? ShowsDefaults(main) : ShowsChoices(main,winner,single),"The folder has the wrong first-sync choices after "+step+": "+Choice(main,ClientKey.FirstDiffers)?.Text+", "+Choice(main,ClientKey.FirstOneSide)?.Text),no);
            }
            Check.Require(sent.All(save=>save.Rows is [{OneSide:FolderStateChange.Match} row] && row.Path==path && row.Differs==FirstSyncChoice.DiffersValue(FirstRunPolicy.LocalWins)),"A Save went out without the choices made for it");
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await RulesBack(runner,main,fixture,saved); }
    }

    // A row owns its own picker. The same words occur in every row and in the effects below it.
    private static View? StateBox(string path)
    {
        var title=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>()
            .LastOrDefault(v=>v.IsShown && v.Id==global::Android.Resource.Id.Message && v.Text==path);
        if (title?.Parent is not ViewGroup body) return null;
        return UiWait.Tree(body).SkipWhile(v=>v!=title).Skip(1).TakeWhile(v=>v.Id!=global::Android.Resource.Id.Message)
            .FirstOrDefault(v=>v.Id==Resource.Id.choice_box);
    }
    private static void PickState(string path,string state)
    {
        var box=StateBox(path)!;
        box.FindViewById(Resource.Id.choice_head)!.PerformClick();
        Check.Require(UiWait.Tree(box).OfType<CheckedTextView>().Single(v=>v.Text==FolderChangeText.StateName(state,DeviceWords.Device)).PerformClick(),path);
    }
    private static Button? ConfirmButton() => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<Button>(global::Android.Resource.Id.Button1)).LastOrDefault(v=>v?.IsShown==true);

    private static void RecordPreviews(Instrumentation runner,Main main,ScreenHost real,List<SetExclusion> sent) =>
        runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
            if (input is SetExclusion request) sent.Add(request);
            return real.Request(method,input,progress);
        })));

    // The last edit can undo every change. The empty plan still needs a yes, and never sends a batch.
    private static async Task EditPreview(Instrumentation runner,Main main,PairDef saved)
    {
        const string path="edit-preview";
        var real=main.Host; var sent=new List<SetExclusion>(); var editor=new Pair(main);
        try {
            RecordPreviews(runner,main,real,sent);
            await OpenExclusion(runner,editor,saved.Id,path,FolderStateChange.NotSynced);
            foreach (bool accept in new[]{false,true}) {
                sent.Clear(); Task<bool> save=null!; runner.RunOnMainSync(()=>save=editor.Save());
                await UiWait.Rendered(runner,main,()=>StateBox(path)!=null,"the single folder has a picker");
                runner.RunOnMainSync(()=>{
                    PickState(path,FolderStateChange.NotSynced);
                    Check.Require(sent.Count==1 && StateBox(path)!=null,"Reselecting the same state asked again");
                    PickState(path,FolderStateChange.PcOnly);
                });
                await UiWait.Rendered(runner,main,()=>ConfirmButton()?.Text==ClientText.Get(ClientKey.RemoveFromDropbox),"the new removal button");
                runner.RunOnMainSync(()=>{ RequireSyncsFirst(Question()!); PickState(path,FolderStateChange.Synced); });
                await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(ClientKey.RunNoChanges))==true,"empty after editing");
                runner.RunOnMainSync(()=>{
                    Check.Require(ConfirmButton()?.Text==ClientText.Get(ClientKey.Save) && StateBox(path)==null && !Question()!.Contains(ClientText.Get(ClientKey.CanBeRemoved)),"The previous removal is still offered");
                    ScreensTests.ClickDialog(accept ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2);
                });
                Check.Require(await StageLimit.Run("close the empty plan",token=>save.WaitAsync(token))==accept && sent is [{Preview:true},{Preview:true,Rows:[{State:FolderStateChange.PcOnly}]}],"An empty plan sent a change");
                runner.RunOnMainSync(()=>Check.Require(StagedStates(editor)==(accept ? "" : StagedState(path,FolderStateChange.NotSynced)),"Empty plan changed the wrong ticks"));
            }
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); }
    }

    // A synced folder over its old exclusion has a different child. Ticking its dash again must include that child too.
    private static async Task NestedPreview(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string above="nested-preview", child=above+"/inside";
        var folder=Path.Combine(saved.LocalRoot,above); var address=PathNames.RootedDropboxPath(saved.RemoteRoot,above);
        var real=main.Host; var sent=new List<SetExclusion>();
        try {
            Directory.CreateDirectory(Path.Combine(folder,"inside")); fixture.Accounts[saved.ConnectionId].User.CreateFolder(PathNames.Child(address,"inside"));
            await Rule(runner,main,fixture,saved,new Exclusion(above,Kept.Both));
            RecordPreviews(runner,main,real,sent);
            var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,child,FolderStateChange.PcOnly);
            Task<bool> save=null!; runner.RunOnMainSync(()=>save=editor.Save());
            await UiWait.Rendered(runner,main,()=>StateBox(above)!=null && StateBox(child)!=null,"parent and child in the plan");
            runner.RunOnMainSync(()=>{
                Check.Require(string.IsNullOrEmpty(StateBox(above)!.FindViewById<TextView>(Resource.Id.choice_input)!.Text) &&
                    Question()!.Contains(ClientText.Get(ClientKey.FolderPartlyTicked)) && Question()!.Contains(ClientText.Get(ClientKey.WillSync)),"A dash needs a blank choice and the actual plan");
                PickState(child,FolderStateChange.NotSynced);
            });
            await UiWait.Rendered(runner,main,()=>Question()?.Contains(ClientText.Get(ClientKey.RunNoChanges))==true,"the last child follows the saved exclusion");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            Check.Require(!await StageLimit.Run("cancel changed child",token=>save.WaitAsync(token)) && sent is [{Preview:true}],"Cancelled child sent changes");
            runner.RunOnMainSync(()=>{ Check.Require(StagedStates(editor)==StagedState(child,FolderStateChange.PcOnly),"Cancel expanded the parent"); save=editor.Save(); });
            await UiWait.Rendered(runner,main,()=>StateBox(above)!=null,"the dash is offered again");
            runner.RunOnMainSync(()=>PickState(above,FolderStateChange.Synced));
            await UiWait.Rendered(runner,main,()=>StateBox(above)!=null && StateBox(child)==null && !Question()!.Contains(ClientText.Get(ClientKey.FolderPartlyTicked)),"whole folder now syncs");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            Check.Require(await StageLimit.Run("save the parent",token=>save.WaitAsync(token)) && sent is [{Preview:true},{Preview:true},{Preview:true,Rows:[{Path:above}]},{Preview:false,Rows:[{Path:above,State:FolderStateChange.Synced,Outcome:FolderStateOutcome.SyncAgain}]}] &&
                fixture.Definition(saved.Id).Rules.Exclusions.Count==0,"Save did not send exactly the refreshed parent");
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await PutBack(runner,main,fixture,saved,folder,address); }
    }

    // A refused or late change must not replace the last answer or its eligibility.
    private static async Task RefusedPreview(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string path="refused-preview", reason="The folder is busy", failed="Listing unavailable";
        bool failListing=true;
        var real=main.Host; var sent=new List<SetExclusion>(); var held=new TaskCompletionSource<ApiResult>();
        var folder=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,path)).FullName;
        var address=PathNames.RootedDropboxPath(saved.RemoteRoot,path);
        try {
            fixture.Accounts[saved.ConnectionId].User.CreateFolder(address);
            await Rule(runner,main,fixture,saved,new Exclusion(path,Kept.Both));
            runner.RunOnMainSync(()=>ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if (input is FolderChildren {Side:SetExclusion.Remote} && failListing) {
                    failListing=false;
                    return Task.FromResult(new ApiResult(ApiResult.Refused,Reason:failed));
                }
                if (input is SetExclusion request) {
                    sent.Add(request);
                    if (request.Rows is [{State:FolderStateChange.PcOnly}]) return Task.FromResult(new ApiResult(ApiResult.Refused,Reason:reason));
                    if (request.Rows is [{State:FolderStateChange.DropboxOnly}]) return held.Task;
                }
                return real.Request(method,input,progress);
            })));
            var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,path,FolderStateChange.Synced);
            Task<bool> save=null!; runner.RunOnMainSync(()=>save=editor.Save());
            await UiWait.Rendered(runner,main,()=>StateBox(path)!=null,"folder that syncs again");
            runner.RunOnMainSync(()=>PickState(path,FolderStateChange.PcOnly));
            await UiWait.Rendered(runner,main,()=>Question()?.Contains(failed)==true,"a failed list is not an empty folder");
            runner.RunOnMainSync(()=>{
                Check.Require(sent is [{Preview:true}] && ConfirmButton()?.Enabled==true && ShowsDefaults(main),"The listing failure replaced the good answer");
                Choose(main,ClientKey.FirstDiffers,FirstSyncChoice.DiffersText(FirstRunPolicy.LocalWins,DeviceWords.Device));
                Choose(main,ClientKey.FirstOneSide,FirstSyncChoice.OneSideText(FolderStateChange.Match));
                Choose(main,ClientKey.FirstDiffers,FirstSyncChoice.DiffersText(FirstRunPolicy.NewestWins,DeviceWords.Device));
                Check.Require(ConfirmButton()?.Enabled==false,"An impossible answer can be saved");
                PickState(path,FolderStateChange.PcOnly);
            });
            await UiWait.Rendered(runner,main,()=>Question()?.Contains(reason)==true,"the refusal next to the restored answer");
            runner.RunOnMainSync(()=>{
                Check.Require(ConfirmButton()?.Enabled==false && ShowsChoices(main,FirstSyncChoice.DiffersText(FirstRunPolicy.NewestWins,DeviceWords.Device),FirstSyncChoice.OneSideText(FolderStateChange.Match)),"Refusal lost or enabled an invalid answer");
                Choose(main,ClientKey.FirstOneSide,FirstSyncChoice.OneSideText(FolderStateChange.Keep));
                Check.Require(ConfirmButton()?.Enabled==true,"Correction did not restore Confirm");
                PickState(path,FolderStateChange.DropboxOnly);
            });
            await UiWait.Rendered(runner,main,()=>sent.Count==3 && ConfirmButton()==null,"no confirmation during a pending preview");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            Check.Require(!await StageLimit.Run("cancel before the reply",token=>save.WaitAsync(token)),"Cancel accepted the plan");
            Check.Require(sent.All(s=>s.Preview),"A change reached the host without a yes");
            var late=await StageLimit.Run("held preview",token=>real.Request(ScreenHost.Method(SyncShark.Cli.Shared.CommandKeys.PairsExclude),sent.Last()).WaitAsync(token));
            Check.Require(late.IsOk(),"The held preview did not give a usable reply");
            runner.RunOnMainSync(()=>held.SetResult(late)); UiWait.Rest(runner);
            runner.RunOnMainSync(()=>Check.Require(Question()==null && StagedStates(editor)==StagedState(path,FolderStateChange.Synced) && sent.All(s=>s.Preview),"The late reply reopened the sheet or changed the draft"));
        } finally { held.TrySetResult(new(ApiResult.Cancelled)); runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await PutBack(runner,main,fixture,saved,folder,address); }
    }

    // A rule from elsewhere while the question is open: a yes or a new choice sends nothing and the page says why, Cancel says nothing. The next Save asks with that rule.
    private static async Task OutdatedPreview(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string path="outdated-preview", inside=path+"/inside";
        var real=main.Host; var sent=new List<SetExclusion>(); var replaces=ClientText.Format(ClientKey.FolderReplaced,inside);
        try {
            RecordPreviews(runner,main,real,sent);
            foreach (var (tap,told) in new (Action,bool)[] {
                (()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2),false),
                (()=>PickState(path,FolderStateChange.NotSynced),true),
                (()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1),true) }) {
                await Rule(runner,main,fixture,saved);
                var editor=new Pair(main); await OpenExclusion(runner,editor,saved.Id,path,FolderStateChange.PcOnly);
                sent.Clear(); Task<bool> save=null!; runner.RunOnMainSync(()=>{ main.Message(null); save=editor.Save(); });
                await UiWait.Rendered(runner,main,()=>StateBox(path)!=null,"the question before the rule changes");
                await Rule(runner,main,fixture,saved,new Exclusion(inside,Kept.Remote));
                runner.RunOnMainSync(()=>{
                    Check.Require(!Question()!.Contains(replaces),"The open question already names the new rule");
                    editor.ObserveRules(); // As the pair page does when the pairs change.
                    tap();
                });
                Check.Require(!await StageLimit.Run("end of the outdated question",token=>save.WaitAsync(token)) && sent is [{Preview:true}],"An outdated plan was sent");
                runner.RunOnMainSync(()=>{
                    var line=main.FindViewById<TextView>(Resource.Id.screen_message)!;
                    Check.Require(told ? line.IsShown && line.Text==main.GetString(Resource.String.editor_preview_changed) : !line.IsShown,"Wrong words after the outdated question: "+line.Text);
                    Check.Require(StagedStates(editor)==StagedState(path,FolderStateChange.PcOnly),"The outdated question changed the ticks");
                });
                if (!told) continue;
                runner.RunOnMainSync(()=>save=editor.Save());
                await UiWait.Rendered(runner,main,()=>Question()?.Contains(replaces)==true,"the next question names the rule that it replaces");
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
                Check.Require(await StageLimit.Run("save the new plan",token=>save.WaitAsync(token)) &&
                    sent is [{Preview:true},{Preview:true},{Preview:false,Rows:[{Path:path,State:FolderStateChange.PcOnly}]}],"The next Save did not send the new plan");
            }
        } finally { runner.RunOnMainSync(()=>ScreensTests.Reach(main,real)); await RulesBack(runner,main,fixture,saved); }
    }

    private static async Task CancelExclusion(Instrumentation runner,Main main,Pair editor)
    {
        const string id="pair",path="staged-folder";
        await OpenExclusion(runner, editor, id, path, FolderStateChange.NotSynced);
        var preview=await CancelSave(runner,main,editor);
        Check.Require(preview.Contains(path) && preview.Contains(ClientText.Get(ClientKey.WillNotSync)),"Wrong exclusion preview");
        var pair=ScreenHost.Value<PairInfo>(await StageLimit.Run("the saved pair",token=>main.Host.Call("pair.get",new PairId(id)).WaitAsync(token))).Definition;
        Check.Require(pair.Rules.Exclusions.All(r=>r.Path!=path),"Cancel saved the proposed exclusion");
        using var after=new Bundle(); runner.RunOnMainSync(()=>editor.Store(after));
        Check.Require(after.GetStringArray("paths")!.Contains(path),"Cancel discarded staged changes");
    }
}
