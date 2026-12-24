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
        await Menu(runner,main);
        await PauseChoices(runner,main,fixture,other);
        await Countdown(runner,main);
        await AccountNames(runner,main,fixture);
        await CreateAcceptRemove(runner,main,fixture);
        runner.RunOnMainSync(()=>ActivityType(main));
    }
    private static async Task Discard(Instrumentation runner,Main main,string? id)
    {
        using var intent=new Intent(runner.TargetContext,typeof(PairActivity)).AddFlags(ActivityFlags.NewTask)!;
        if (id!=null) intent.PutExtra(nameof(PairId.Id),id);
        var editor=(PairActivity)runner.StartActivitySync(intent)!;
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
        runner.WaitForIdleSync();
        // A new pair without folders is only discarded; a changed pair can also be saved.
        runner.RunOnMainSync(()=>ScreensTests.ClickDialog(id==null ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2));
        await UiWait.Rendered(runner,main,()=>editor.IsFinishing || editor.IsDestroyed,"Discard closes the editor");
        var pairs=await main.Host.Rows<PairInfo>("pair.list",after=>new PageFrom(after));
        Check.Require(pairs.Single().Definition.Name!=nameof(Discard),"Discard persisted or removed a draft");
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
            foreach(bool accept in new[]{false,true}) {
                bool left=false; runner.RunOnMainSync(()=>{ editor.Leave(()=>left=true); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
                await Answer(main,accept);
                await UiWait.Rendered(runner,main,()=>!main.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable),"the Save ends");
                Check.Require(left==accept && (await Made()).Length==(accept ? 1 : 0) && editor.CanRemove==accept,accept ? "Create did not make one pair and take it over" : "Cancel created a pair or left the editor");
            }
            var made=(await Made()).Single(); id=made.Id;
            Check.Require(made.Name==name && made.LocalRoot==disk.Root && made.RemoteRoot==remote,"The pair was created with other values");
            await fixture.Store.Pairs.SetPausedAsync([id],true,default);
            // What a Create leaves behind when its answer is lost: the pair is there, and the draft still looks new.
            var unsure=new Pair(main); Task<bool> again=null!; runner.RunOnMainSync(()=>open=unsure.Open(draft,null,null)); await StageLimit.Run("editor opens the same draft",token=>open.WaitAsync(token));
            runner.RunOnMainSync(()=>again=unsure.Save());
            await UiWait.Rendered(runner,main,()=>again.IsCompleted || Asks(),"the second Save looks for the pair");
            Check.Require(again.IsCompleted && !await again && (await Made()).Single().Id==id,"The second Save offers to create the pair again");
            runner.RunOnMainSync(()=>Check.Require(main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} line && line.Text==main.GetString(Resource.String.editor_interrupted),"The second Save does not say why nothing is created"));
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
        string[] end=[history,Of(ClientKey.ConfirmKeepRoots),Of(ClientKey.ConfirmResetRoots),Of(ClientKey.RemovePairMenu)];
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
    /// <summary>The seconds of a wait go down on Home without a request, end with the wait, and stop when Home is left. A change of the tab is one line in the log, a tap on the open tab none.</summary>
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
        } finally { await FixturePairs(runner,main); }
    }
    // Shows these pairs in place of those of the fixture while the check runs.
    private static async Task Serve(Instrumentation runner,PairInfo[] rows,Action? asked,Func<Task> check)
    {
        using var served=new CancellationTokenSource(); Task observed=null!;
        async Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<System.Text.Json.JsonElement,Task> progress)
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
                await Pair.Accounts(main); runner.WaitForIdleSync();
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
        var list=new ListView(main);var rows=new ActivityRows(main,null,_=>{});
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
