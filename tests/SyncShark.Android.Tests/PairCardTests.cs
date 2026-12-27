using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Drives the editor actions and the pair switch against the service fixture.</summary>
internal static class PairCardTests
{
    internal static async Task Run(Instrumentation runner, Main main, TestHost fixture)
    {
        const string first="pair", other="second";
        await Discard(runner,main,first); await Discard(runner,main,null);
        await fixture.Add(other,"/Second");
        runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_pairs;Runtime.SyncService.Status.Refresh();});
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count==2);
        CompoundButton? Toggle(string name)=>UiWait.Tree(main.Page).OfType<CompoundButton>().FirstOrDefault(v=>v.IsShown &&
            v.Id==Resource.Id.pair_switch && ((ViewGroup)v.Parent!).FindViewById<TextView>(Resource.Id.pair_name_text)?.Text==name);
        foreach(bool enabled in new[]{false,true}) {
            await UiWait.Rendered(runner,main,()=>Toggle(other)?.Checked==!enabled);
            runner.RunOnMainSync(()=>Check.Require(Toggle(other)!.PerformClick(),other));
            await UiWait.Rendered(runner,main,()=>Toggle(other)?.Checked==enabled);
            Check.Require(fixture.Definition(first).Rules.Paused && fixture.Definition(other).Rules is {} rules && rules.Paused!=enabled && rules.ResumeAt==null,"Only the targeted saved pair changes");
        }
        await Refused(runner,main,fixture,other);
        runner.RunOnMainSync(()=>OneWord(main));
        await MixedRemovals(runner,main);
        await StoppedSet(runner,main);
        await Menu(runner,main);
        await NewFromPair(runner,main,fixture);
        await PauseChoices(runner,main,fixture,other);
        await Countdown(runner,main);
        await FirstSyncNote(runner,main,fixture);
        await UnreadWork(runner,main);
        await LateReason(runner,main);
        await FullPhone(runner,main);
        await AccountNames(runner,main,fixture);
        await CreateAcceptRemove(runner,main,fixture);
        runner.RunOnMainSync(()=>ActivityType(main));
    }
    private static async Task Discard(Instrumentation runner,Main main,string? id)
    {
        using var intent=new Intent(runner.TargetContext!,typeof(PairActivity)).AddFlags(ActivityFlags.NewTask)!;
        if (id!=null) intent.PutExtra(nameof(PairId.Id),id);
        var editor=UiWait.Start<PairActivity>(runner,intent);
        await UiWait.Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_input)?.IsShown==true);
        Button Action()=>UiWait.Tree(editor.FindViewById(Resource.Id.page_buttons)!).OfType<Button>().Single();
        bool ActionsVisible()=>editor.FindViewById(Resource.Id.page_actions)?.IsShown==true;
        await UiWait.Rendered(runner,editor,ActionsVisible);
        runner.RunOnMainSync(()=>FolderSettingsTests.Expand(editor,id==null ? OptionKeys.LocalValue : SetExclusion.Remote));
        runner.RunOnMainSync(()=>{
            var cancel=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById(Resource.Id.folder_cancel)).Single(v=>v?.IsShown==true)!;
            Check.Require(cancel.PerformClick(),nameof(Resource.Id.folder_cancel));
        });
        await UiWait.Rendered(runner,editor,ActionsVisible);
        runner.RunOnMainSync(()=>{
            Check.Require(!Action().Enabled && Action().Text==ClientText.Get(id==null ? ClientKey.CreatePair : ClientKey.Save),"The main action of an unchanged editor");
            editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(Discard);
            editor.LeaveTask();
        });
        UiWait.Rest(runner);
        // A new pair without folders is only discarded; a changed pair can also be saved.
        runner.RunOnMainSync(()=>ScreensTests.ClickDialog(id==null ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2));
        await UiWait.Rendered(runner,main,()=>editor.IsFinishing || editor.IsDestroyed,"Discard closes the editor");
        var pairs=await main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after));
        Check.Require(pairs.Single().Definition.Name!=nameof(Discard),"Discard persisted or removed a draft");
    }
    /// <summary>One Save with a removal and folders that sync again and match exactly: the lines beside the buttons are the same in both orders of the rows,
    /// each stands once, and "nothing from this phone" only when no row takes a file from it and no folder kept on one side syncs again, which can replace a version there. Only a row that syncs again asks, whatever state it had until the Save.
    /// A row that syncs before the other copy goes does not say that no files are removed.
    /// Notices a summary made row by row.</summary>
    private static async Task MixedRemovals(Instrumentation runner,Main main)
    {
        string can=ClientText.Get(ClientKey.CanBeRemoved),copies=ClientText.Format(ClientKey.DeviceCopies,main.GetString(Resource.String.phone)),dropbox=ClientText.Get(ClientKey.DropboxCopies),
            nothing=ClientText.Format(ClientKey.NothingFromDevice,DeviceWords.Device),match=ClientText.Get(ClientKey.RemovedWithoutCopying),
            onPhone=ClientText.Format(ClientKey.FoundOnlyOnDevice,DeviceWords.Device),inDropbox=ClientText.Get(ClientKey.FoundOnlyInDropbox),noFiles=ClientText.Get(ClientKey.NoFilesRemoved);
        string[] known=[can,copies,dropbox,nothing,match,onPhone,inDropbox,noFiles];
        FolderStateOutcome Row(string path,string from,string to,string outcome)=>new(path,from,from,false,to,outcome,null,null,FolderStateOutcome.NotKnown,[to],[]);
        var fromDropbox=Row("a",FolderStateChange.Synced,FolderStateChange.PcOnly,FolderStateOutcome.RemoveDropbox);
        var fromPhone=Row("b",FolderStateChange.Synced,FolderStateChange.DropboxOnly,FolderStateOutcome.RemovePc);
        FolderStateOutcome Again(FirstRunPolicy winner)=>Row(winner.ToString(),FolderStateChange.NotSynced,FolderStateChange.Synced,FolderStateOutcome.SyncAgain);
        FolderStateOutcome phoneWins=Again(FirstRunPolicy.LocalWins),dropboxWins=Again(FirstRunPolicy.DropboxWins);
        var toPhone=Row("c",FolderStateChange.DropboxOnly,FolderStateChange.Synced,FolderStateOutcome.CopyToPc);
        var toDropbox=Row("d",FolderStateChange.PcOnly,FolderStateChange.Synced,FolderStateOutcome.CopyToDropbox);
        foreach(var (rows,lines) in new (FolderStateOutcome[],string[])[]{
            ([fromDropbox,dropboxWins],[can,dropbox,match,onPhone]),
            ([fromDropbox,phoneWins],[can,nothing,dropbox,match,inDropbox]),
            ([fromPhone,dropboxWins],[can,copies,match,onPhone]),
            ([fromPhone,phoneWins],[can,copies,match,inDropbox]),
            ([phoneWins,dropboxWins],[match,onPhone,inDropbox]),
            ([phoneWins with {Stored=FolderStateChange.DropboxOnly,Displayed=FolderStateChange.DropboxOnly},dropboxWins with {Outcome=FolderStateOutcome.None}],[match,nothing,inDropbox]),
            ([fromDropbox,toPhone],[can,dropbox]),
            ([phoneWins,toDropbox],[match,inDropbox]),
            ([fromDropbox with {Outcome=FolderStateOutcome.None}],[])})
        foreach(var order in new[]{rows,Enumerable.Reverse(rows).ToArray()}) {
            Task<int> asked=null!;
            runner.RunOnMainSync(()=>asked=PairQuestions.Folders(main,main.Pairs[0].Definition,order,path=>(Enum.Parse<FirstRunPolicy>(path),FolderStateChange.Match),(_,_,_)=>{}));
            string step=string.Join(" + ",order.Select(r=>r.Path)); View? Sheet()=>WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(global::Android.Resource.Id.Button1)?.IsShown==true);
            await UiWait.Rendered(runner,main,()=>Sheet()!=null,"the question about "+step);
            string[] said=[]; runner.RunOnMainSync(()=>{ said=UiWait.Tree(Sheet()!).OfType<TextView>().Select(v=>v.Text!).Where(text=>known.Contains(text)).ToArray(); ScreensTests.ClickDialog(global::Android.Resource.Id.Button2); });
            Check.Require(await StageLimit.Run("the question about "+step+" closes",token=>asked.WaitAsync(token))==PairQuestions.Cancelled,"Cancel was taken for a yes");
            Check.Require(said.SequenceEqual(lines),$"The question about {step} says: {string.Join(" / ",said)}");
        }
    }
    /// <summary>One yes for three pairs, and the service ends at the second: the sheet tells what was done for the first with the reason, the third is not sent, and the log has one summary.
    /// Notices a failure that hides what was done, a Save without progress, and one that goes on after a failure.</summary>
    private static async Task StoppedSet(Instrumentation runner,Main main)
    {
        const string gone="service ended"; string[] ids=["one","two","three"];
        var real=main.Host; var sheet=new Notices(main); var sent=new List<string>(); string during="";
        var logged=UpdateCheckTests.Results(nameof(ClientKey.NoticeStateDone)); var done=ClientText.Format(ClientKey.NoticeStateDone,1);
        string Feedback()=>sheet.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!;
        var targets=ids.Select(id=>new NoticeRows.Target(main.Pairs[0] with {Definition=main.Pairs[0].Definition with {Id=id,Name=id}},new("",nameof(TextKey.FailLocalInUse),Actions:[NoticeOffer.Exclude],Count:1))).ToArray();
        try {
            await ScreensTests.OnScreen(runner,sheet.Show,"the sheet for the stopped set");
            runner.RunOnMainSync(()=>{
                ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                    if(input is not SetExclusion save) return real.Request(method,input,progress);
                    if(save.Preview) return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<FolderStateOutcome>([new(save.Id,FolderStateChange.Synced,FolderStateChange.Synced,false,
                        FolderStateChange.NotSynced,FolderStateOutcome.StopSync,null,null,FolderStateOutcome.NotKnown,[],[])],null)));
                    sent.Add(save.Id);
                    if(save.Id==ids[0]) return Task.FromResult(new ApiResult(ApiResult.Ok,NoticeActionResult.Of([NoticeActionResult.Done])));
                    during=Feedback(); throw new System.ComponentModel.WarningException(gone);
                }));
                new Screens.NoticeActions(main,sheet).Start(targets,true,NoticeAction.Exclude);
            });
            await UiWait.Rendered(runner,main,()=>!sheet.working && WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById(global::Android.Resource.Id.Button1)?.IsShown==true),"one question for three pairs");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && sent.Count!=0,"the stopped set ends");
            runner.RunOnMainSync(()=>Check.Require(Feedback()==ClientText.Format(ClientKey.HomeDetailPair,done,gone),"After the failure the sheet says: "+Feedback()));
            Check.Require(sent.SequenceEqual(ids.Take(2)),"Sent after one yes: "+string.Join(", ",sent));
            Check.Require(during==ClientText.Format(ClientKey.HomeDetailPair,ClientText.Format(ClientKey.NoticeApplying,ClientText.Get(NoticeAction.Exclude.Label)),done),"The progress before the second pair: "+during);
            Check.Require(logged()[0].StartsWith(LogLine.InProgressOutcome+"|",StringComparison.Ordinal) && logged().Count(line=>!line.StartsWith(LogLine.InProgressOutcome,StringComparison.Ordinal))==1 &&
                logged()[^1]==LogLine.Stopped+"|"+LogLine.OperationCounts(1,0,0,0),"The log of the stopped set: "+string.Join(", ",logged()));
        } finally { runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,real); sheet.overlay?.Dismiss(); }); }
    }
    /// <summary>A pair's whole life through the editor's own controls: created once, its folders accepted in both ways, removed. Cancel changes nothing at each step.</summary>
    private static async Task CreateAcceptRemove(Instrumentation runner,Main main,TestHost fixture)
    {
        const string name="journey",remote="/Journey"; string root=fixture.Disk.State,readRoot=root; string? id=null;
        var account=Connections.CreateConnectionId(name); var connections=new Connections(); using var disk=new TestStorage(main);
        async Task<PairDef[]> Made() => (await main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after,DefinitionOnly:true))).Select(p=>p.Definition).Where(d=>d.ConnectionId==account).ToArray();
        // One open question of ours at a time: answering waits until its sheet has gone.
        bool Asks() => WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message) is {IsShown:true} text && text.Text!.Contains(PairQuestions.DropboxPlace(remote),StringComparison.Ordinal));
        async Task Answer(Activity ui,bool accept) {
            await UiWait.Rendered(runner,ui,Asks,"the question names the pair's folders");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(accept ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2));
            await UiWait.Rendered(runner,main,()=>!Asks(),"the question closes");
        }
        try {
            fixture.Accounts.Add(account,new FakeDropbox(TimeProvider.System)); fixture.Accounts[account].User.CreateFolder(remote);
            connections.SetConnected(root,ref readRoot,account,true,name);
            using var draft=new Bundle(); draft.PutString("name",name); draft.PutString("account",account); draft.PutString("local",disk.Root); draft.PutString("remote",remote);
            draft.PutStringArray("local.picks",[disk.Root]); draft.PutStringArray("remote.picks",[remote]);
            var editor=new Pair(main); Task open=null!; runner.RunOnMainSync(()=>open=editor.Open(draft,null,null)); await StageLimit.Run("editor opens the new pair",token=>open.WaitAsync(token));
            CompoundButton Tick()=>InlineTreeTests.Tick(InlineTreeTests.Root(FolderSettingsTests.Card(main,OptionKeys.LocalValue)));
            // A key goes to the view with the focus, and a switch device is offered what is important for accessibility: a tick is neither while a Save runs.
            async Task Reached(bool can) {
                await UiWait.Rendered(runner,main,()=>Tick() is {IsLaidOut:true,IsLayoutRequested:false},"the tick of the phone's folder");
                try { runner.RunOnMainSync(()=>{
                    bool key=Tick().RequestFocusFromTouch(),offered=Tick().IsImportantForAccessibility;
                    Check.Require(key==can && offered==can,$"Tick with a Save {(can ? "ended" : "running")}: keyboard {key}, switch device {offered}");
                }); } finally { runner.SetInTouchMode(true); }
            }
            await Reached(true);
            foreach(bool accept in new[]{false,true}) {
                bool left=false; runner.RunOnMainSync(()=>{ editor.Leave(()=>left=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
                await UiWait.Rendered(runner,main,Asks,"the Save asks about the pair's folders");
                await Reached(false);
                await Answer(main,accept);
                await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"the Save ends");
                if(!accept) await Reached(true);
                Check.Require(left==accept && (await Made()).Length==(accept ? 1 : 0) && editor.CanRemove==accept,accept ? "Create did not make one pair and take it over" : "Cancel created a pair or left the editor");
            }
            var made=(await Made()).Single(); id=made.Id;
            Check.Require(made.Name==name && made.LocalRoot==disk.Root && made.RemoteRoot==remote,"The pair was created with other values");
            await fixture.Store.Pairs.SetPausedAsync([id],true,default);
            // What a Create leaves behind when its answer is lost: the pair is there, and the draft still looks new. The host refuses the second one.
            var unsure=new Pair(main); bool gone=false; runner.RunOnMainSync(()=>open=unsure.Open(draft,null,null)); await StageLimit.Run("editor opens the same draft",token=>open.WaitAsync(token));
            runner.RunOnMainSync(()=>{ unsure.Leave(()=>gone=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
            await Answer(main,true);
            await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"the second Save ends");
            Check.Require(!gone && !unsure.CanRemove && (await Made()).Single().Id==id,"The second Save created the pair again, took it over or left the editor");
            runner.RunOnMainSync(()=>Check.Require(main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} line && line.Text==ClientText.AlreadyPaired,"The second Save does not say why nothing is created"));
            foreach(var (label,accept) in new[]{(ClientKey.ConfirmKeepRoots,false),(ClientKey.ConfirmKeepRoots,true),(ClientKey.ConfirmResetRoots,false),(ClientKey.ConfirmResetRoots,true)}) {
                await fixture.Store.Pairs.SetPairErrorAsync(id,nameof(TextKey.FailRootChanged),default); var before=fixture.Definition(id).Rules.FirstSyncs.ToArray();
                await Page(async page=>{
                    runner.RunOnMainSync(()=>{
                        page.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(2)!.Select();
                        Check.Require(UiWait.Tree(page.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(label)).PerformClick(),label.ToString());
                    });
                    await Answer(page,accept);
                    await UiWait.Rendered(runner,page,()=>!page.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"accepting ends");
                });
                var now=fixture.Definition(id); bool reset=label==ClientKey.ConfirmResetRoots && accept;
                Check.Require((now.LastError==null)==accept && (reset ? now.Rules.FirstSyncs.Any(r=>r.Path.Length==0) : now.Rules.FirstSyncs.SequenceEqual(before)),$"{label} answered {accept}: wrong pair afterwards");
            }
            await Page(async page=>{
                foreach(bool accept in new[]{false,true}) {
                    runner.RunOnMainSync(()=>Check.Require(page.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu!.PerformIdentifierAction(1,default),"Remove"));
                    await Answer(page,accept);
                    if(accept) await UiWait.Rendered(runner,main,()=>page.IsFinishing || page.IsDestroyed,"Remove closes the editor");
                    else await UiWait.Rendered(runner,page,()=>!page.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"Cancel ends");
                    Check.Require((await Made()).Length==(accept ? 0 : 1),accept ? "Remove left the pair" : "Cancel removed the pair");
                }
            });
            Check.Require(Directory.Exists(disk.Root) && (await fixture.Accounts[account].ReadOneAsync(remote,default)).Facts!=null,"Removing the pair removed its folders");
        } finally {
            foreach(var left in await Made()) await fixture.Store.Pairs.RemoveAsync(left.Id,default);
            connections.SetConnected(root,ref readRoot,account,false); fixture.Accounts.Remove(account);
            runner.RunOnMainSync(()=>{ main.Navigation.SelectedItemId=Resource.Id.tab_settings; main.Navigation.SelectedItemId=Resource.Id.tab_pairs; });
            await ScreensTests.RefreshPairs(runner,main);
        }
        async Task Page(Func<PairActivity,Task> use) {
            var page=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,id));
            try { await UiWait.Rendered(runner,page,()=>page.FindViewById(Resource.Id.editor_fields)?.IsShown==true); await use(page); }
            finally { runner.RunOnMainSync(()=>{ if(!page.IsFinishing) page.Finish(); }); }
        }
    }
    /// <summary>The Pairs page says one word about a pair, not its operation, and its folders without the part that every pair has.</summary>
    private static void OneWord(Main main)
    {
        var definition=main.Pairs[0].Definition; var rows=new PairRows(main); var parent=new ListView(main);
        var working=new PairInfo(definition with {Rules=definition.Rules with {Paused=false},LastError=null},true,null,0,null,CurrentLog:"run",
            Activity:new(PairActivityKind.Upload,Side.Local,Side.Remote,"source","target",2));
        var paused=working with {Definition=working.Definition with {Rules=working.Definition.Rules with {Paused=true}},Activity=null};
        foreach(var (pair,word) in new[]{(working,"Working"),(working with {Activity=new(PairActivityKind.Idle),Notices=1},"Notices"),(working with {Running=false,Activity=null},"Off"),(paused,"Paused")}) {
            rows.Update([pair]); var shown=rows.GetView(0,null,parent).FindViewById<TextView>(Resource.Id.pair_state)!.Text;
            Check.Require(shown==word,$"The pair's row says {shown}, not {word}");
        }
        Check.Require(PairRows.Place("/shared/Pictures/Photos","/shared","Top")=="Pictures / Photos" && PairRows.Place("/shared","/shared","Top")=="Top" &&
            PairRows.Place("/sharedOther/Photos","/shared","Top")=="sharedOther / Photos" && PairRows.Place("/Home/Recipes","","Top")=="Home / Recipes" && PairRows.Place("/","","Top")=="Top",nameof(PairRows.Place));
    }
    /// <summary>The menu names its pair. Repair is grey while the pair is paused, and a running Repair offers its end.</summary>
    private static async Task Menu(Instrumentation runner,Main main)
    {
        string Of(ClientKey key)=>ClientText.Get(key);
        string edit=main.GetString(Resource.String.pair_edit_action),timed=main.GetString(Resource.String.home_pause),history=main.GetString(Resource.String.show_history);
        string[] end=[history,ClientText.Format(ClientKey.CopyLocalPath,DeviceWords.Device),Of(ClientKey.OpenRemoteFolder),Of(ClientKey.CopyRemoteLink),Of(ClientKey.ConfirmKeepRoots),Of(ClientKey.ConfirmResetRoots),Of(ClientKey.DuplicatePairFields),Of(ClientKey.RemovePairMenu)];
        FrameLayout holder=null!; PairRows rows=null!; ListView list=null!; PairInfo live=null!;
        runner.RunOnMainSync(()=>{
            live=main.Pairs[0]; holder=main.FindViewById<FrameLayout>(global::Android.Resource.Id.Content)!;
            rows=new(main); list=new(main){Adapter=rows}; holder.AddView(list);
        });
        try {
            foreach(var (paused,repairs) in new[]{(false,false),(true,false),(false,true)}) {
                var pair=live with {Definition=live.Definition with {Rules=live.Definition.Rules with {Paused=paused}},Phase=null,Activity=null,CanCancelRepair=repairs};
                runner.RunOnMainSync(()=>rows.Update([pair]));
                await UiWait.Rendered(runner,main,()=>list.GetChildAt(0) is {IsLaidOut:true} && !list.IsLayoutRequested,"the row of the menu");
                runner.RunOnMainSync(()=>Check.Require(list.GetChildAt(0)!.FindViewById(Resource.Id.pair_menu)!.PerformClick(),"pair menu"));
                await UiWait.Rendered(runner,main,()=>!main.HasWindowFocus,"the pair menu opens");
                runner.RunOnMainSync(()=>{
                    var menu=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().Last(v=>v.IsShown);
                    var labels=Enumerable.Range(0,menu.Count).Select(i=>menu.GetItemAtPosition(i)!.ToString()!).ToArray();
                    string[] expected=[pair.Definition.Name,edit,Of(repairs?ClientKey.CancelRepair:ClientKey.RepairNow),..(paused?new[]{Of(ClientKey.ResumeSync)}:new[]{Of(ClientKey.PauseSync),timed}),..end];
                    Check.Require(labels.SequenceEqual(expected),"The pair menu holds "+string.Join(" | ",labels));
                    Check.Require(global::Android.Runtime.Extensions.JavaCast<IMenuItem>(menu.GetItemAtPosition(2))!.IsEnabled!=paused,"A paused pair cannot start a Repair");
                });
                runner.SendKeyDownUpSync(Keycode.Back);
                await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"the pair menu closes");
            }
        } finally { runner.RunOnMainSync(()=>holder.RemoveView(list)); }
    }
    /// <summary>The menu entry opens a new pair with the name, the folders and the account of its pair, also when another account comes first, and without its rules. Nothing is saved before Save.
    /// Would notice an entry that opens another pair or the pair itself, a page that loses a folder or takes the first account, rules that come along, and an entry that already creates the pair.</summary>
    private static async Task NewFromPair(Instrumentation runner,Main main,TestHost fixture)
    {
        const string rule="FileName:copied-rule",left="left-out"; string root=fixture.Disk.State,readRoot=root; var connections=new Connections();
        string[] accounts=[Connections.CreateConnectionId("one"),Connections.CreateConnectionId("two")]; var id=accounts[0];
        try {
            foreach(var account in accounts) connections.SetConnected(root,ref readRoot,account,true,account);
            id=(await StageLimit.Run("the accounts",token=>Pair.Accounts(main).WaitAsync(token))).Keys.Last();
            await fixture.Add(id,"/Copied");
            await fixture.Store.Pairs.SetRulesAsync(id,rules=>rules with {Paused=true,Exclusions=[new(left,Kept.Both)],Ignores=IgnoreRule.Parse(rule)},default);
            var from=fixture.Definition(id); var row=string.Format(main.GetString(Resource.String.pair_action),from.Name,main.GetString(Resource.String.row_options));
            View? Dots()=>UiWait.Tree(main.Page).FirstOrDefault(v=>v.IsShown && v.Id==Resource.Id.pair_menu && v.ContentDescription==row);
            runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_pairs;Runtime.SyncService.Status.Refresh();});
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Dots()!=null,"the row of the pair to copy");
            var page=await UiWait.Opened<PairActivity>(runner,openAsync:()=>{ ShellNavigationTests.Pick(runner,Dots,ClientText.Get(ClientKey.DuplicatePairFields)); return Task.CompletedTask; });
            try {
                await UiWait.Rendered(runner,page,()=>page.FindViewById(Resource.Id.editor_input)?.IsShown==true,"the fields of the new pair");
                runner.RunOnMainSync(()=>{
                    using var state=new Bundle(); runner.CallActivityOnSaveInstanceState(page,state);
                    var fields=new[]{"pair","name","account","local","remote"}.Select(key=>state.GetString(key)).ToArray();
                    Check.Require(fields.SequenceEqual(["",from.Name,id,from.LocalRoot,from.RemoteRoot]),"The new pair starts with "+string.Join(" | ",fields));
                    Check.Require(new[]{"paths","local.holes","remote.holes"}.All(key=>state.GetStringArray(key)!.Length==0) &&
                        new[]{OptionKeys.LocalValue,SetExclusion.Remote}.All(side=>InlineTreeTests.Tick(InlineTreeTests.Root(FolderSettingsTests.Card(page,side))).Checked),"The left-out folder came along, or a chosen folder has no tick");
                    var create=UiWait.Tree(page.FindViewById(Resource.Id.page_buttons)!).OfType<Button>().Single();
                    Check.Require(create.Enabled && create.Text==ClientText.Get(ClientKey.CreatePair),"The page does not offer to create the pair: "+create.Text);
                    page.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!.GetTabAt(1)!.Select();
                    var words=UiWait.Tree(page.Page).OfType<TextView>().Select(v=>v.Text).ToArray();
                    Check.Require(IgnoreRule.Defaults.All(own=>words.Contains(IgnoreRule.Format(own))) && !words.Contains(rule),"The default ignore rules are missing, or those of the other pair came along");
                    FolderSettingsTests.ReservedRuleLast(page);
                });
                var pairs=await StageLimit.Run("the pairs before Save",token=>main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after,DefinitionOnly:true)).WaitAsync(token));
                Check.Require(pairs.Select(p=>p.Definition.Id).ToHashSet().SetEquals(["pair","second",id]) && pairs.Count==3,"The entry saved a pair before Save");
            } finally { runner.RunOnMainSync(()=>{ if(!page.IsFinishing) page.Finish(); }); }
        } finally {
            if(fixture.Store.Pairs.Find(id)!=null) await fixture.Store.Pairs.RemoveAsync(id,default);
            fixture.Accounts.Remove(id);
            foreach(var account in accounts) connections.SetConnected(root,ref readRoot,account,false);
            await FixturePairs(runner,main);
        }
    }
    /// <summary>The question before a pause names the pair, and each choice says when it ends. Cancel sends nothing.</summary>
    private static async Task PauseChoices(Instrumentation runner,Main main,TestHost fixture,string other)
    {
        var pair=main.Pairs.Single(p=>p.Definition.Id==other);
        runner.RunOnMainSync(()=>main.Command(pair,false));
        await UiWait.Rendered(runner,main,()=>!main.HasWindowFocus,"the pause question opens");
        runner.RunOnMainSync(()=>{
            var words=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<TextView>().Where(v=>v.IsShown).Select(v=>v.Text!).ToArray();
            Check.Require(words.Contains(ClientText.Format(ClientKey.PauseQuestion,pair.Definition.Name)) && words.Contains(ClientText.Get(ClientKey.PauseChanges)) &&
                words.Any(w=>w.StartsWith("For 30 minutes, until ",StringComparison.Ordinal)) && words.Contains("Until tomorrow, "+DateTime.Today.ToShortTimeString()) && words.Contains("Until I resume"),string.Join(" | ",words));
            ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
        });
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"the pause question closes");
        Check.Require(!fixture.Definition(other).Rules.Paused,"Cancel paused the pair");
    }
    /// <summary>The seconds of a wait go down on Home without a request, end with the wait, and stop when Home is left or its text is scrolled away; a wait that ended out of sight shows no seconds afterwards. A change of the tab is one line in the log, a tap on the open tab none.</summary>
    private static async Task Countdown(Instrumentation runner,Main main)
    {
        var live=main.Pairs[0]; int requests=0;
        PairInfo Waiting(TimeSpan left)=>live with {Definition=live.Definition with {Rules=live.Definition.Rules with {Paused=false},LastError=null},Running=true,Phase=null,Notices=0,ProblemText=null,
            CurrentLog="run",Activity=new(PairActivityKind.WaitForRetry,RetryAtUtc:DateTimeOffset.UtcNow+left)};
        TextView? Fact()=>main.Page.FindViewById<TextView>(Resource.Id.home_fact);
        bool Counts()=>Fact() is {IsShown:true} fact && fact.Text!.Contains("Retry in ",StringComparison.Ordinal);
        var lines=UpdateCheckTests.Results(LogFiles.Navigate);
        try {
            runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_home;main.SelectPeer(Resource.Id.tab_home);});
            Check.Require(lines().Length==1,"One change of the tab wrote "+lines().Length+" lines");
            await Serve(runner,[Waiting(TimeSpan.FromMinutes(1))],()=>requests++,async()=>{
                await UiWait.Rendered(runner,main,Counts,"Home counts the wait");
                string first=""; int before=0; TextView left=null!;
                runner.RunOnMainSync(()=>{first=Fact()!.Text!;before=requests;});
                await UiWait.Rendered(runner,main,()=>Counts() && Fact()!.Text!=first,"the seconds go down");
                Check.Require(requests==before,"The countdown asked the host");
                runner.RunOnMainSync(()=>{left=Fact()!;main.Navigation.SelectedItemId=Resource.Id.tab_pairs;first=left.Text!;});
                var later=DateTimeOffset.UtcNow.AddSeconds(2);
                await UiWait.Rendered(runner,main,()=>DateTimeOffset.UtcNow>later,"two seconds pass on another page");
                Check.Require(left.Text==first,"The countdown went on after Home was left");
                runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
            });
            await Serve(runner,[Waiting(TimeSpan.FromSeconds(2))],()=>requests++,async()=>{
                await UiWait.Rendered(runner,main,Counts,"Home counts a short wait");
                await UiWait.Rendered(runner,main,()=>!Counts(),"no seconds are left after the wait");
            });
            var ending=Waiting(TimeSpan.FromSeconds(5));
            await Serve(runner,[ending],()=>requests++,async()=>{
                await UiWait.Rendered(runner,main,Counts,"Home counts a wait that ends out of sight");
                ScrollView scroll=null!; string last=""; using var seen=new global::Android.Graphics.Rect();
                // Room below the cards, so that the text can leave the screen at every size.
                runner.RunOnMainSync(()=>{scroll=(ScrollView)main.Page.Parent!;main.Page.SetMinimumHeight(main.Page.Height+scroll.Height);});
                await UiWait.Rendered(runner,main,()=>!main.Page.IsLayoutRequested && main.Page.Height==main.Page.MinimumHeight,"room to scroll");
                runner.RunOnMainSync(()=>{scroll.ScrollTo(0,scroll.Height);Check.Require(!Fact()!.GetGlobalVisibleRect(seen) && Counts(),"The seconds are still on the screen or the wait has ended");last=Fact()!.Text!;});
                await UiWait.Rendered(runner,main,()=>DateTimeOffset.UtcNow>ending.Activity!.RetryAtUtc,"the wait ends out of sight");
                runner.RunOnMainSync(()=>{Check.Require(Fact()!.Text==last,"The countdown went on out of sight");scroll.ScrollTo(0,0);});
                await UiWait.Rendered(runner,main,()=>!Counts(),"no old seconds come back");
                runner.RunOnMainSync(()=>main.Page.SetMinimumHeight(0));
            });
        } finally { await FixturePairs(runner,main); }
    }
    /// <summary>The note of an empty list follows the pair's present status, also when no row and no number changes.</summary>
    private static async Task FirstSyncNote(Instrumentation runner,Main main,TestHost fixture)
    {
        const string id="empty";
        await fixture.Add(id,"/Empty");
        try {
            await fixture.Store.Pairs.SetPausedAsync([id],true,default);
            var definition=fixture.Definition(id); definition=definition with {Rules=definition.Rules with {Paused=false}};
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
            foreach(var (kind,note) in new[]{(PairActivityKind.Compare,ClientKey.HomeFirstSyncRunning),(PairActivityKind.Idle,ClientKey.EmptyFileChangesToday)})
                await Serve(runner,[new(definition,true,null,0,null,HistoryReadable:true,Activity:new(kind))],null,()=>UiWait.Rendered(runner,main,
                    ()=>main.Page.FindViewById<TextView>(Resource.Id.empty_text) is {IsShown:true} text && text.Text==ClientText.Get(note),"the note of an empty list while the pair is at "+kind));
        } finally {
            await fixture.Store.Pairs.RemoveAsync(id,default);
            fixture.Accounts.Remove(id);
            await FixturePairs(runner,main);
        }
    }
    /// <summary>That the running files cannot be read stays said when new rows and a new status come, and ends when the pair no longer works.</summary>
    private static async Task UnreadWork(Instrumentation runner,Main main)
    {
        var live=main.Pairs[0];
        // The host refuses to read the running files of a pair with a blank ID.
        PairInfo[] Rows(string name,PairActivityKind kind)=>[live with {Definition=live.Definition with {Id=" ",Name=name,Rules=live.Definition.Rules with {Paused=false},LastError=null},
            Running=true,Phase=null,Notices=0,ProblemText=null,HistoryReadable=true,CurrentLog="run",Activity=new(kind)},main.Pairs[1]];
        bool Unread()=>main.Page.FindViewById<TextView>(Resource.Id.empty_text) is {IsShown:true} text && text.Text==ClientText.Get(ClientKey.ActivityUnreadable);
        bool Named(string name)=>main.Pairs.Any(p=>p.Definition.Name==name);
        var working=Rows("unread work",PairActivityKind.Compare); var renamed=Rows("renamed work",PairActivityKind.Compare); var idle=Rows("idle",PairActivityKind.Idle);
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
            await Serve(runner,working,null,async()=>{
                await UiWait.Rendered(runner,main,()=>Named("unread work") && main.Page.FindViewById(Resource.Id.home_pair_picker)?.IsShown==true,"Home has the pair at work");
                ShellNavigationTests.Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),"unread work");
                await UiWait.Rendered(runner,main,Unread,"the running files cannot be read");
                // Another name makes Home read the pair's history again, and its rows are shown anew.
                await Serve(runner,renamed,null,async()=>{
                    await UiWait.Rendered(runner,main,()=>Named("renamed work"),"a new status");
                    runner.RunOnMainSync(()=>Check.Require(Unread(),"A new status painted over the running files that cannot be read"));
                });
                await Serve(runner,idle,null,()=>UiWait.Rendered(runner,main,()=>Named("idle") && !Unread(),"no running files are left to read"));
            });
        } finally { await FixturePairs(runner,main); }
    }
    /// <summary>Home shows the reason of a chosen pair's only notice from its newest question: after a change to another pair and back, a late answer to the first question changes nothing. Leaving Home ends the question: the next visit asks again, although the number is the same.</summary>
    private static async Task LateReason(Instrumentation runner,Main main)
    {
        PairInfo[] rows=[..main.Pairs.Select(p=>p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=false},LastError=null},Running=true,Phase=null,Notices=1,ProblemText=null,Activity=new(PairActivityKind.Idle)})];
        var questions=new List<(string? Pair,TaskCompletionSource<ApiResult> Answer)>(); var host=main.Host;
        var held=new ScreenHost(main.Token,(method,input,_,progress)=>{
            if(input is not ItemList list) return host.Request(method,input,progress);
            questions.Add((list.Pair,new())); return questions[^1].Answer.Task;
        });
        void Answer(int question,params ItemInfo[] notices)=>questions[question].Answer.TrySetResult(new(ApiResult.Ok,new Page<ItemInfo>(notices,null)));
        void Says(string? text,string step)=>runner.RunOnMainSync(()=>{
            var fact=main.Page.FindViewById<TextView>(Resource.Id.home_fact)!.Text;
            Check.Require(fact==text,step+": "+fact);
        });
        try {
            runner.RunOnMainSync(()=>{ScreensTests.Reach(main,held);main.Navigation.SelectedItemId=Resource.Id.tab_home;});
            await Serve(runner,rows,null,async()=>{
                await UiWait.Rendered(runner,main,()=>main.Pairs.Count==2 && main.Pairs.All(p=>p.Notices==1) && main.Page.FindViewById(Resource.Id.home_pair_picker)?.IsShown==true,"Home has two pairs with one notice each");
                foreach(var pair in new[]{rows[0],rows[1],rows[0]}) ShellNavigationTests.Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),pair.Definition.Name);
                Says(ClientText.OpenNotices(1),"Before the answer the number stands alone");
                runner.RunOnMainSync(()=>Answer(2,new ItemInfo("new.txt",nameof(TextKey.InfoNewestRemoteWon)))); UiWait.Rest(runner);
                Says(ClientText.Get(ClientKey.HomeNoticeDropboxKept),"The newest question has its answer");
                runner.RunOnMainSync(()=>Answer(0,new ItemInfo("old.txt",nameof(TextKey.RecycleFailed)))); UiWait.Rest(runner);
                Says(ClientText.Get(ClientKey.HomeNoticeDropboxKept),"A late answer to the first question");
                var asked=questions.Select(q=>q.Pair).ToArray();
                Check.Require(asked.SequenceEqual([rows[0].Definition.Id,rows[1].Definition.Id,rows[0].Definition.Id]),"Home asked for "+string.Join(", ",asked));
                void Return()=>runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_pairs;main.Navigation.SelectedItemId=Resource.Id.tab_home;});
                Return();
                Says(ClientText.OpenNotices(1),"The reason of an earlier visit is gone");
                Return();
                Check.Require(questions.Count==5,"Two visits asked "+(questions.Count-3)+" times");
                runner.RunOnMainSync(()=>Answer(3,new ItemInfo("old.txt",nameof(TextKey.InfoNewestRemoteWon)))); UiWait.Rest(runner);
                Says(ClientText.OpenNotices(1),"An answer to the question of an earlier visit");
                runner.RunOnMainSync(()=>Answer(4,new ItemInfo("other.txt",nameof(TextKey.RecycleFailed)))); UiWait.Rest(runner);
                Says(ClientText.Get(ClientKey.HomeNoticeBin),"Another notice with the same number");
                Return();
                runner.RunOnMainSync(()=>Answer(5,new ItemInfo("folder",nameof(TextKey.FailLocalUnreadable),Actions:[NoticeOffer.Retry]))); UiWait.Rest(runner);
                Says("1 notice: could not sync an item","A folder that can be retried");
            });
        } finally {
            runner.RunOnMainSync(()=>{ScreensTests.Reach(main,host);for(int i=0;i<questions.Count;i++)Answer(i);});
            await FixturePairs(runner,main);
        }
    }
    /// <summary>A tap on the line about a full phone opens the phone's storage settings, and the app's log says so.</summary>
    private static async Task FullPhone(Instrumentation runner,Main main)
    {
        var live=main.Pairs[0];
        var message=ClientText.Format(ClientKey.HomeDiskFull,DeviceWords.Device);
        using var monitor=new HealthScreenTests.Capture(); runner.AddMonitor(monitor);
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
            foreach(var paused in new[]{false,true}) {
                var full=live with {Definition=live.Definition with {Rules=live.Definition.Rules with {Paused=paused},LastError=null},Running=!paused,Phase=nameof(PairPhase.DiskFull),Notices=0,ProblemText=null,Activity=null};
                await Serve(runner,[full],null,async()=>{
                    await UiWait.Rendered(runner,main,()=>main.Pairs.Count==1 && main.Pairs[0].Running==!paused && main.Pairs[0].Definition.Rules.Paused==paused &&
                        main.Page.FindViewById<TextView>(Resource.Id.home_fact) is {IsShown:true} fact && fact.Text==message &&
                        main.Page.FindViewById(Resource.Id.home_pair) is {IsShown:true,Clickable:true},$"Home says that the phone is full, paused: {paused}");
                    monitor.Opened=null;
                    var opened=UpdateCheckTests.Results(nameof(Storage.FolderAccess.OpenSettings));
                    runner.RunOnMainSync(()=>Check.Require(main.Page.FindViewById(Resource.Id.home_pair)!.PerformClick(),"the line about the full phone"));
                    Check.Require(monitor.Opened?.Action==global::Android.Provider.Settings.ActionInternalStorageSettings && opened().SequenceEqual([LogFiles.Requested+"|"]),"The storage settings: "+monitor.Opened?.Action+", "+string.Join(" / ",opened()));
                });
            }
        } finally { runner.RemoveMonitor(monitor); await FixturePairs(runner,main); }
    }
    // Shows these pairs in place of those of the fixture while the check runs.
    private static async Task Serve(Instrumentation runner,PairInfo[] rows,Action? asked,Func<Task> check)
    {
        using var served=new CancellationTokenSource(); Task observed=null!;
        async Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<System.Text.Json.JsonElement,Task>? progress)
        {
            asked?.Invoke();
            if(input is Watch) await Task.Delay(Timeout.Infinite,token);
            return new(ApiResult.Ok,(input is PageFrom) ? new Page<PairInfo>(rows,null) : new HostInfo(nameof(Serve),ApiWire.Version,[],HostInfo.Ready,null,1));
        }
        runner.RunOnMainSync(()=>{Runtime.SyncService.Status.Stop();observed=Runtime.SyncService.Status.Observe(new ScreenHost(served.Token,Reply),served.Token);});
        try { await check(); } finally { served.Cancel(); await observed; }
    }
    private static async Task FixturePairs(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>{main.Navigation.SelectedItemId=Resource.Id.tab_pairs;Runtime.SyncService.Status.Refresh();});
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count==2,"the pairs of the fixture are back");
    }
    /// <summary>The name of the account stands behind the Dropbox path while the pairs have two accounts. It is read again only when these accounts change, and an account without a name leaves the path alone.</summary>
    private static async Task AccountNames(Instrumentation runner,Main main,TestHost fixture)
    {
        string root=fixture.Disk.State,readRoot=root; var connections=new Connections(); var live=main.Pairs[0];
        string home=Connections.CreateConnectionId("home"),work=Connections.CreateConnectionId("work"),gone=Connections.CreateConnectionId("gone");
        string?[] Paths()=>UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.IsShown && v.Id==Resource.Id.pair_remote_root).Select(v=>v.Text).ToArray();
        async Task Shows(string step,params (string Account,string? Name)[] pairs)
        {
            var rows=pairs.Select((pair,i)=>live with {Definition=live.Definition with {Id=pair.Account+i,Name=i.ToString(),ConnectionId=pair.Account,RemoteRoot="/Home/Recipes"}}).ToArray();
            var expected=pairs.Select(pair=>pair.Name==null ? "Home / Recipes" : "Home / Recipes · "+pair.Name).ToArray();
            await Serve(runner,rows,null,async()=>{
                await UiWait.Rendered(runner,main,()=>Paths().SequenceEqual(expected),step);
                // A read that the page should not have made would be answered by now.
                await Pair.Accounts(main); UiWait.Rest(runner);
                runner.RunOnMainSync(()=>Check.Require(Paths().SequenceEqual(expected),step+": "+string.Join(" | ",Paths())));
            });
        }
        try {
            connections.SetConnected(root,ref readRoot,home,true,"Family"); connections.SetConnected(root,ref readRoot,work,true,"Office");
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
            await Shows("two accounts have their names",(home,"Family"),(work,"Office"));
            connections.SetConnected(root,ref readRoot,home,true,"Relatives");
            await Shows("the same accounts are not read again",(work,"Office"),(home,"Family"));
            await Shows("one account has no name",(home,null),(home,null));
            await Shows("other accounts are read",(home,"Relatives"),(gone,null));
        } finally {
            foreach(var id in new[]{home,work}) connections.SetConnected(root,ref readRoot,id,false);
            await FixturePairs(runner,main);
        }
    }
    private static async Task Refused(Instrumentation runner,Main main,TestHost fixture,string other)
    {
        runner.RunOnMainSync(()=>{
            var rows=new PairRows(main);var parent=new ListView(main);var live=main.Pairs.Single(p=>p.Definition.Id==other);
            rows.Update([live]);var row=rows.GetView(0,null,parent);
            rows.Update([live with {Definition=live.Definition with {Id=""}}]);rows.GetView(0,row,parent);
            var toggle=row.FindViewById<CompoundButton>(Resource.Id.pair_switch)!;
            Check.Require(!toggle.Enabled,"Unsaved pairs must not send a command");
            rows.Update([live with {Definition=live.Definition with {Id=nameof(Refused)}}]);rows.GetView(0,row,parent);
            main.Message(""); Check.Require(toggle.PerformClick() && toggle.Checked,"Unconfirmed pause shown as applied");
        });
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.screen_message)?.IsShown==true);
        Check.Require(!fixture.Definition(other).Rules.Paused && fixture.Definition("pair").Rules.Paused,"A refused request changed another pair");
    }
    private static void ActivityType(Main main)
    {
        var list=new ListView(main);var rows=new ActivityRows(main,null!,_=>{});
        var line=new RunLine(0,"pair",nameof(ActivityType),DateTimeOffset.Now,new(RunEventKind.Effect,nameof(Op.DeleteRemote),"file.txt","",nameof(Side.Remote)));
        rows.Update(list,[new(line,null,"pair")]);var row=rows.GetView(0,null,list);
        int width=(int)(360*main.Resources!.DisplayMetrics!.Density);
        row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        row.Layout(0,0,width,row.MeasuredHeight);var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!;
        Check.Require(detail.Text==ClientText.Get(ClientKey.EffectDeleteRemote) && detail.MaxLines>1 &&
            Enumerable.Range(0,detail.LineCount).All(i=>detail.Layout!.GetEllipsisCount(i)==0),nameof(ActivityType));
        var work=line with {At=null,Event=line.Event with {What=nameof(Op.Upload),Outcome=LogLine.InProgressOutcome,Size=2200000},BytesDone=1200000};
        rows.Update(list,[new(work,null,"pair")]);
        row=rows.GetView(0,row,list);
        var bar=row.FindViewById<ProgressBar>(Resource.Id.row_progress)!;
        Check.Require(!bar.Indeterminate && bar.Visibility==ViewStates.Visible && row.FindViewById<TextView>(Resource.Id.row_size)!.Text==RunLineText.Size(work)
            && row.FindViewById(Resource.Id.activity_menu)!.Visibility==ViewStates.Gone && row.FindViewById(Resource.Id.row_working)!.Visibility==ViewStates.Visible,nameof(ActivityType));
        var indicator=row.FindViewById<ImageView>(Resource.Id.row_working)!;
        using var sync=ActivityIcon.Sign(main,GlyphPaths.For(TrayState.Working));
        var glyph=indicator.Drawable;
        Check.Require(glyph is global::Android.Graphics.Drawables.BitmapDrawable image && sync.Bitmap!.SameAs(image.Bitmap),"working row uses Sync");
        ActivityRows.Metadata(((ViewGroup)row).GetChildAt(0)!,new(work with {BytesDone=work.BytesDone+1},null,"pair"));
        Check.Require(indicator.Drawable==glyph,"byte progress reuses the working icon");
        rows.Update(list,[new(line,null,"pair")]);
        row=rows.GetView(0,row,list);
        Check.Require(indicator.Visibility==ViewStates.Gone && bar.Visibility==ViewStates.Gone && row.FindViewById(Resource.Id.row_completed)!.Visibility==ViewStates.Visible &&
            row.FindViewById(Resource.Id.activity_menu)!.Visibility==ViewStates.Visible,nameof(ActivityType));
    }
}
