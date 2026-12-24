using Android.App;
using Android.Content.Res;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Connections = SyncShark.Dropbox.Connections;
using Orientation = Android.Widget.Orientation;

namespace SyncShark.Android.Tests;

/// <summary>Drives the visible shell against the service fixture; no product navigation hooks.</summary>
internal static class ShellNavigationTests
{
    private const string EventFile = "example.txt";
    internal static void SeedRun(TestHost host,string pair)
    {
        var files=new LogFiles(); var id=ResourceNames.NewId();
        var path=files.Resolve(host.Disk.State,pair,id)!;
        var run=new RunHistory(RunHistory.Repair,LogLine.Requested,DateTimeOffset.UtcNow,RunHistory.Completed);
        using (var log=new RunLog(files,path,SettingsParser.Load().LogBufferCharacters)) {
            log.Line(LogLine.Of(nameof(RunEventKind.Effect),nameof(Op.Upload),EventFile,"","")); log.Line(run.Line());
        }
        // A closed file can have a coarser timestamp than the run it contains.
        File.SetLastWriteTimeUtc(path,DateTimeOffset.FromUnixTimeSeconds(run.Start.ToUnixTimeSeconds()).UtcDateTime);
    }
    internal static async Task Run(Instrumentation runner,Main main)
    {
        Check.Require(ClientText.Get(ClientKey.LocalDeviceNoun)=="phone" && ClientText.Get(ClientKey.LocalRecoveryBin)=="bin", "Incorrect Android device words");
        Check.Require(Text.All[TextKey.InfoNewestRemoteWon]=="The newer Dropbox version was used. The previous phone version is in the bin.", "Incorrect Android platform template");
        Check.Require(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,"{0}"),(TextArg.Message,"{1}"))=="Could not read {0} on this phone. {1}", "Argument braces were reinterpreted");
        Check.Require(Text.Get(TextKey.FailNameForbidden)=="Android cannot use this name. Rename it in Dropbox to sync it." &&
            Text.Get(TextKey.FailNameForbiddenRenamed,(TextArg.Path,"a/x:.txt"))=="Renamed in Dropbox to a/x:.txt, a name Android cannot use. The phone copy keeps its old name until the name is fixed in Dropbox.",
            "A name-refusal text did not name Android");
        runner.RunOnMainSync(() => FoundationTests.Rows(main));
        runner.RunOnMainSync(() => ActivityIconTests.Run(main));
        runner.RunOnMainSync(() => { RowFacts(main); PageFrame(main); OneChoice(main); ManyChoices(main); QuestionButtons(main); MenuEntries(main); NothingToShow(main); });
        await Undo(runner,main);
        Check.Require(ScreenHost.DisplayRefusal(new(ApiResult.Failed,Reason:EventFile))==EventFile && ScreenHost.DisplayRefusal(new(ApiResult.Partial,Reason:EventFile))==null &&
            ScreenHost.DisplayRefusal(new(ApiResult.NotReady,Reason:EventFile))==null &&
            ScreenHost.DisplayRefusal(new(ApiResult.Failed,Reason:RepairPair.MemberEnded))==null,nameof(ScreenHost.DisplayRefusal));
        await FoundationTests.RemovedAnchor(runner,main);
        await TargetedFilters(runner,main);
        LeavingActivityReleasesSearch(runner,main);
        EnteringPairsClearsMessage(runner,main);
        await HomeChangesLink(runner,main);
        await HomeScopeLink(runner,main);
        await ZeroNotices(runner,main);
        await DirtyEditor(runner,main);
        await RunBack(runner,main);
        await Theme(runner,main);
    }
    private static void RowFacts(Main main)
    {
        var row=ListRow.Create(main.Page);ListRow.Bind(row,null,EventFile,"detail");
        View Part(int id)=>row.FindViewById(id)!;
        ListRow.Facts(row,"pair","10:24",null);
        Check.Require(((LinearLayout.LayoutParams)Part(Resource.Id.row_facts).LayoutParameters!).Gravity==GravityFlags.CenterVertical &&
            Part(Resource.Id.row_size).Visibility==ViewStates.Gone && Part(Resource.Id.row_state).Visibility==ViewStates.Gone,"A time without a size stands in the middle");
        ListRow.Facts(row,"pair","10:24","1 KB");
        var separator=main.GetString(Resource.String.row_separator);
        Check.Require(row.ContentDescription==string.Join(separator,EventFile,"detail","pair","10:24","1 KB"),"A row says each fact once: "+row.ContentDescription);
        ListRow.Progress(row,.5); var bar=(ProgressBar)Part(Resource.Id.row_progress);
        Check.Require(bar.Visibility==ViewStates.Visible && bar.Progress==bar.Max/2,nameof(ListRow.Progress));
        ListRow.Progress(row,null); Check.Require(bar.Visibility==ViewStates.Gone,nameof(ListRow.Progress));
        var config=new Configuration(main.Resources!.Configuration){FontScale=1.3f};
        using var context=new ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        row=ListRow.Create(new LinearLayout(context));ListRow.Bind(row,null,EventFile,"detail");
        // A recycled row is bound more than once.
        foreach(var _ in new int[2]) ListRow.Facts(row,"pair","10:24","1 KB");
        Check.Require(Part(Resource.Id.row_facts).Parent==Part(Resource.Id.row_last) && row.FindViewById<TextView>(Resource.Id.row_time)!.Text==string.Join(separator,"10:24","1 KB") &&
            Part(Resource.Id.row_size).Visibility==ViewStates.Gone,"At large text the time and the size stand on the last line");
    }
    private static void MenuEntries(Main main)
    {
        int taps=0; var menu=ChoiceMenu.Popup(main.Navigation,EventFile);
        ChoiceMenu.Add(menu,"signed",GlyphPaths.Pause,()=>taps++); ChoiceMenu.Add(menu,"plain",null,()=>{},"hint"); ChoiceMenu.Add(menu,"off",GlyphPaths.Stop,()=>{},enabled:false);
        var items=Enumerable.Range(0,menu.Menu!.Size()).Select(i=>menu.Menu.GetItem(i)!).ToArray();
        Check.Require(items.Select(i=>i.ToString()).SequenceEqual([EventFile,"signed","plain","hint","off"]) && items.Select(i=>i.IsEnabled).SequenceEqual([false,true,true,false,false]),"The name and the hint of a menu cannot be chosen");
        Check.Require(items[1].Icon!.IntrinsicWidth==items[2].Icon!.IntrinsicWidth && menu.Menu.PerformIdentifierAction(items[1].ItemId,default) && taps==1,"Labels start at one line, and an entry does its action");
    }
    private static void NothingToShow(Main main)
    {
        int taps=0; var page=new FrameLayout(main);
        var view=EmptyState.Show(page,"nothing",action:"go",act:()=>taps++);
        Check.Require(view.Parent==page && view.FindViewById<TextView>(Resource.Id.empty_text)!.Text=="nothing" && view.FindViewById(Resource.Id.empty_hint)!.Visibility==ViewStates.Gone &&
            view.FindViewById(Resource.Id.empty_action)!.PerformClick() && taps==1,nameof(EmptyState));
    }
    private static async Task Undo(Instrumentation runner,Main main)
    {
        int taps=0; runner.RunOnMainSync(()=>main.Say(EventFile,nameof(Undo),()=>taps++));
        Button? action=null;
        await UiWait.Rendered(runner,main,()=>(action=UiWait.Tree(main.Window!.DecorView).OfType<Button>().FirstOrDefault(b=>b.IsShown && b.Text==nameof(Undo)))!=null,nameof(main.Say));
        runner.RunOnMainSync(()=>Check.Require(action!.PerformClick() && taps==1,nameof(Undo)));
    }
    private static void OneChoice(Main main)
    {
        int changes=0; var form=new LinearLayout(main){Orientation=Orientation.Vertical};
        var choice=new EditorChoice(main,form,"kind",["First","Second"],1); choice.Changed+=()=>changes++;
        var value=form.FindViewById<TextView>(Resource.Id.choice_input)!; var options=(ViewGroup)form.FindViewById(Resource.Id.choice_options)!;
        Check.Require(choice.Index==1 && value.Text=="Second" && options.Visibility==ViewStates.Gone,"A choice starts closed with its present value");
        form.FindViewById(Resource.Id.choice_head)!.PerformClick(); Check.Require(options.Visibility==ViewStates.Visible && ((CheckedTextView)options.GetChildAt(1)!).Checked,"A choice opens in place");
        options.GetChildAt(0)!.PerformClick(); Check.Require(choice.Index==0 && value.Text=="First" && changes==1 && options.Visibility==ViewStates.Gone,"A tap chooses and closes");
    }
    private static void PageFrame(Main main)
    {
        int taps=0; var bar=main.FindViewById(Resource.Id.page_actions)!;
        main.Subtitle=nameof(PageFrame); main.Actions((ClientText.Get(ClientKey.Cancel),()=>taps++,false,true),(ClientText.Get(ClientKey.Save),()=>taps++,true,false));
        var buttons=UiWait.Tree(bar).OfType<Button>().ToArray();
        Check.Require(bar.Visibility==ViewStates.Visible && buttons.Length==2 && !buttons[1].Enabled && buttons[0].PerformClick() && taps==1,nameof(main.Actions));
        main.Actions(); main.Subtitle=null;
        Check.Require(bar.Visibility==ViewStates.Gone && !UiWait.Tree(bar).OfType<Button>().Any(),"An empty bar stays");
    }
    private static void ManyChoices(Main main)
    {
        var form=new LinearLayout(main){Orientation=Orientation.Vertical};
        var chosen=EditorChoice.Many(main,form,"kinds",[("a","First"),("b","Second")],new HashSet<string>());
        var value=form.FindViewById<TextView>(Resource.Id.choice_input)!; var options=(ViewGroup)form.FindViewById(Resource.Id.choice_options)!;
        Check.Require(value.Text==main.GetString(Resource.String.all_choices) && options.Visibility==ViewStates.Gone,"An empty set means all");
        form.FindViewById(Resource.Id.choice_head)!.PerformClick(); options.GetChildAt(1)!.PerformClick();
        Check.Require(options.Visibility==ViewStates.Visible && value.Text=="Second" && chosen().SetEquals(["b"]),"A choice gives its ID");
        options.GetChildAt(1)!.PerformClick(); Check.Require(chosen().Count==0,"A second tap takes the choice back");
    }
    private static void QuestionButtons(Main main)
    {
        var sheet=DetailSheet.Confirmation(main).SetNegativeButton("no",(_,_)=>{}).SetPositiveButton("yes",(_,_)=>{},danger:true).Dialog;
        var actions=(ViewGroup)sheet.FindViewById(Resource.Id.sheet_actions)!; var action=(Google.Android.Material.Button.MaterialButton)actions.GetChildAt(0)!;
        Check.Require(action.Text=="yes" && action.Icon!=null && action.CurrentTextColor==Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorError,nameof(QuestionButtons)) &&
            global::Android.Graphics.Color.GetAlphaComponent(action.BackgroundTintList?.DefaultColor ?? 0)==0,"A button that removes a copy has red words, the bin sign and no fill, and stands on top");
        Check.Require(sheet.FindViewById<ImageView>(Resource.Id.sheet_sign)!.ImageTintList?.DefaultColor==action.CurrentTextColor,"The title of such a question has the red bin");
        sheet.Dispose();
    }
    private static async Task TargetedFilters(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        var history=new HistoryPage(main,null);
        runner.RunOnMainSync(()=>{history.Target(nameof(TargetedFilters),nameof(SeedRun),true);history.Filters();});
        runner.WaitForIdleSync();
        try {
            Choose(runner,ClientKey.ActivityPeriod,ClientText.Get(ClientKey.Today));
            runner.RunOnMainSync(()=>{
                var fields=FilterViews().ToArray();
                fields.OfType<EditText>().Single().Text=EventFile;
                fields.OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick();
                Check.Require(history.PairId==nameof(TargetedFilters) && history.Period==ActivityFilter.Today && history.Search==EventFile &&
                    history.Scope?.Matches(nameof(SeedRun)+"/"+EventFile)==true && !history.Scope.Matches(EventFile),nameof(TargetedFilters));
            });
        } finally {runner.RunOnMainSync(history.Stop);}
    }
    // Opens a choice trigger and selects one label from the anchored menu it shows.
    internal static void Pick(Instrumentation runner,Func<View?> trigger,string label)
    {
        runner.RunOnMainSync(()=>Check.Require(trigger()!.PerformClick(),label));runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var list=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().Last(v=>v.IsShown);
            int position=Enumerable.Range(0,list.Count).Single(i=>list.GetItemAtPosition(i)?.ToString()==label);
            Check.Require(list.PerformItemClick(list.GetChildAt(position-list.FirstVisiblePosition),position,list.GetItemIdAtPosition(position)),label);
        });
        runner.WaitForIdleSync();
    }
    private static void LeavingActivityReleasesSearch(Instrumentation runner,Main main)
    {
        runner.SetInTouchMode(true);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            Check.Require(!UiWait.Tree(main.Page).OfType<EditText>().Any(),nameof(ClientKey.ActivitySearch));
            main.FindViewById(Resource.Id.activity_filter)!.PerformClick();
        });
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var search=FilterViews().OfType<EditText>().Single();
            Check.Require(search.RequestFocus() && search.HasFocus,nameof(EditText.RequestFocus));
            FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick();
            main.Navigation.SelectedItemId=Resource.Id.tab_home;
            Check.Require(main.CurrentFocus!=search,nameof(LeavingActivityReleasesSearch));
        });
    }
    private static IEnumerable<View> FilterViews()=>WindowInspector.GlobalWindowViews.Where(root=>root.IsShown).Select(UiWait.Tree)
        .Single(views=>views.Any(v=>Names(v,ClientKey.ActivityShow)));
    private static bool Names(View view,ClientKey choice)=>view.Id==Resource.Id.choice_box && view.FindViewById<TextView>(Resource.Id.choice_label)!.Text==ClientText.Get(choice);
    private static void Choose(Instrumentation runner,ClientKey choice,string value)=>runner.RunOnMainSync(()=>Check.Require(
        UiWait.Tree(FilterViews().Single(v=>Names(v,choice))).OfType<CheckedTextView>().Single(v=>v.Text==value).PerformClick(),value));
    private static void EnteringPairsClearsMessage(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>{
            main.Message(nameof(EnteringPairsClearsMessage));
            var strip=main.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(strip.Visibility==ViewStates.Visible,nameof(Resource.Id.screen_message));
            main.Navigation.SelectedItemId=Resource.Id.tab_pairs;
            Check.Require(strip.Visibility==ViewStates.Gone && string.IsNullOrEmpty(strip.Text),nameof(EnteringPairsClearsMessage));
        });
    }
    private static async Task HomeChangesLink(Instrumentation runner, Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        View? Uploads()=>main.Page.FindViewById(Resource.Id.home_uploads_row);
        await UiWait.Rendered(runner,main,()=>Uploads() is {} row && ListRow.Trailing(row).GetChildAt(0) is TextView { Text: "1" } &&
            main.Page.FindViewById<TextView>(Resource.Id.home_pair_picker)?.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.Pair),main.Pairs.Single().Definition.Name) &&
            main.Page.FindViewById<TextView>(Resource.Id.home_period_picker)?.TooltipText==ClientText.Get(ClientKey.Today) &&
            UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Text==EventFile),"all-pairs upload count");
        runner.RunOnMainSync(()=>{
            var headings=UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.card_title).Select(v=>v.Text);
            Check.Require(headings.SequenceEqual([main.GetString(Resource.String.home_sync_status),ClientText.Get(ClientKey.ActivityTab),ClientText.Get(ClientKey.HomeChangesToday),main.GetString(Resource.String.health_title)]),"Home card order");
            var toggle=main.Page.FindViewById(Resource.Id.home_health_toggle)!;
            var check=HealthChecks.Summary(main,HealthChecks.Read(main)).Fine;
            var detail=UiWait.Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text==check);
            Check.Require(detail.IsShown && toggle.PerformClick() && !detail.IsShown && toggle.PerformClick() && detail.IsShown,"Health collapse and restore");
            Check.Require(Uploads()!.PerformClick(),"upload row click");
        });
        runner.RunOnMainSync(()=>{
            using var state=new global::Android.OS.Bundle(); runner.CallActivityOnSaveInstanceState(main,state);
            var route=state.GetBundle("history")!;
            Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && route.GetString(nameof(HistoryPage.PairId))==null &&
                route.GetString(nameof(HistoryPage.Period))==ActivityFilter.Today &&
                route.GetStringArray(nameof(HistoryPage.Operations))!.SequenceEqual([nameof(ClientKey.FilterUpload)]),"all pairs, today, uploads only");
        });
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
        var frame=main.FindViewById<FrameLayout>(Resource.Id.peer_frame)!;
        await Swipe(runner,main,Resource.Id.peer_frame,FoundationTests.Neighbours);
        await UiWait.Rendered(runner,main,()=>main.Navigation.SelectedItemId==Resource.Id.tab_pairs &&
            frame.GetChildAt(0) is NavigationPager pager && pager.ScrollX==pager.Width,"Home to Pairs swipe");
    }
    private static async Task HomeScopeLink(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count>0 && main.Page.FindViewById(Resource.Id.home_pair_picker)!=null);
        var pair=main.Pairs[0].Definition;
        Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),pair.Name);
        Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_period_picker),ClientText.Get(ClientKey.ActivityWeek));
        runner.RunOnMainSync(()=>{
            Check.Require(main.Page.FindViewById(Resource.Id.home_pair_picker)!.TooltipText==pair.Name &&
                main.Page.FindViewById(Resource.Id.home_period_picker)!.TooltipText==ClientText.Get(ClientKey.ActivityWeek) &&
                main.Page.FindViewById(Resource.Id.home_period_picker)!.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.ActivityPeriod),ClientText.Get(ClientKey.ActivityWeek)),"selected Home filters");
            main.Page.FindViewById(Resource.Id.home_open_recent)!.PerformClick();
            using var saved=new global::Android.OS.Bundle();runner.CallActivityOnSaveInstanceState(main,saved);
            Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && saved.GetBundle("history")!.GetString(nameof(HistoryPage.PairId))==pair.Id,"recent history keeps pair scope");
        });
    }
    /// <summary>Drags the pager that is on the screen to its next page. Red at once when the drag moves nothing.</summary>
    private static async Task Swipe(Instrumentation runner,Activity activity,int frameId,Func<View,bool>? duringDrag = null)
    {
        // A page can be built anew at any time. So its frame is found, seen at rest and dragged in one step on the main thread.
        bool moved=false, held=false;
        await UiWait.Rendered(runner,activity,()=>{
            if (!activity.HasWindowFocus || activity.FindViewById<FrameLayout>(frameId) is not { IsLaidOut: true, IsLayoutRequested: false } frame ||
                frame.GetChildAt(0) is not NavigationPager { IsLaidOut: true } pager || pager.ScrollX!=pager.CurrentItem*pager.Width) return false;
            int rest=pager.ScrollX;
            Drag(frame,()=>{ moved=pager.ScrollX!=rest; held=duringDrag?.Invoke(frame) ?? true; });
            return true;
        },"a page at rest to swipe");
        Check.Require(moved,"The swipe did not move the page");
        Check.Require(held,nameof(FoundationTests.Neighbours));
    }
    private static void Drag(View frame,Action halfway)
    {
        // A non-fling must scroll past ViewPager's forward settle threshold (60% of a page).
        // Drag the available content width, excluding the system Back edges and the pager's edge slop.
        // Deliver each sample through the real view hierarchy before the next one: batched MOVE
        // events can otherwise leave the pager short of the settle threshold when UP arrives.
        int[] origin=new int[2]; frame.GetLocationInWindow(origin);
        var edges=frame.RootWindowInsets?.SystemGestureInsets;
        var slop=ViewConfiguration.Get(frame.Context)!.ScaledEdgeSlop;
        float start=origin[0]+frame.Width-Math.Max(slop,edges?.Right ?? 0)-1;
        float finish=origin[0]+Math.Max(slop,edges?.Left ?? 0)+1;
        float middle=(start+finish)/2, y=origin[1]+frame.Height*.60f;
        var down=global::Android.OS.SystemClock.UptimeMillis();
        void Send(MotionEventActions action,float x) {
            using var motion=MotionEvent.Obtain(down,global::Android.OS.SystemClock.UptimeMillis(),action,x,y,0)!;
            frame.RootView!.DispatchTouchEvent(motion);
        }
        Send(MotionEventActions.Down,start);
        Send(MotionEventActions.Move,(start+middle)/2);
        Send(MotionEventActions.Move,middle);
        halfway();
        Send(MotionEventActions.Move,finish); Send(MotionEventActions.Up,finish);
    }
    private static async Task ZeroNotices(Instrumentation runner,Main main)
    {
        await main.Host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored("pair","blocked",true));
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count!=0 && main.Pairs.All(p=>p.Notices==0));
        runner.RunOnMainSync(()=>{
            var bell=main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu.FindItem(Resource.Id.notices_action)!.ActionView!;
            Check.Require(bell.IsShown && bell.FindViewById(Resource.Id.notice_count)!.Visibility==ViewStates.Gone && bell.PerformClick(),nameof(Resource.Id.notice_count));
        });
        runner.WaitForIdleSync(); runner.RunOnMainSync(()=>{
            var close=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById(Resource.Id.notice_close)).Last(v=>v?.IsShown==true);
            Check.Require(close!.PerformClick(),nameof(Resource.Id.notice_close));
        });
    }
    private static async Task DirtyEditor(Instrumentation runner,Main main)
    {
        // A user reaches Add pair only from the Pairs tab; PerformClick alone would also fire a hidden button.
        var editor=await UiWait.Opened<PairActivity>(runner,()=>{
            main.Navigation.SelectedItemId=Resource.Id.tab_pairs;
            var add=main.FindViewById(Resource.Id.add_pair_fab)!;
            Check.Require(add.IsShown && add.PerformClick(),nameof(Resource.Id.add_pair_fab));
        });
        try {
            await UiWait.Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_input)?.IsShown==true);
            await FolderPickerTests.RefusedSystemTree(runner,editor);
            runner.RunOnMainSync(()=>editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(DirtyEditor));
            Google.Android.Material.Tabs.TabLayout Tabs()=>editor.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!;
            await Swipe(runner,editor,Resource.Id.editor_frame);
            await UiWait.Rendered(runner,editor,()=>Tabs().SelectedTabPosition==1,"editor swipe to Exclusions");
            runner.RunOnMainSync(()=>Tabs().GetTabAt(0)!.Select());
            runner.RunOnMainSync(()=>{
                Check.Require(editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(DirtyEditor));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>{
                Check.Require(!editor.IsFinishing && editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(Resource.Id.editor_input));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,main,()=>main.IsSettings);
            var found=ScreenHost.Value<Page<PairInfo>>(await main.Host.Call(ScreenHost.Method(CommandKeys.PairsList),new PageFrom()));
            Check.Require(found.Items.Single().Definition.Id=="pair",nameof(PairDef.Id));
        } finally { runner.RunOnMainSync(()=>{if(!editor.IsFinishing && !editor.IsDestroyed)editor.Finish();}); }
    }
    private static async Task StartAt(Instrumentation runner,Main main,int tab)
    {
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.IsShown==true);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick());
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==ClientText.Get(ClientKey.ActivityFilters));
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=tab);
    }
    private static View? Row(IEnumerable<View> views,string label)=>views.FirstOrDefault(v=>v.IsShown && v.Clickable &&
        (v.ContentDescription==label || v.ContentDescription?.StartsWith(label+v.Context!.GetString(Resource.String.row_separator),StringComparison.Ordinal)==true));
    private static async Task RunBack(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        Choose(runner,ClientKey.ActivityShow,ClientText.Get(ClientKey.ActivityRuns));
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick());
        View? Repair()=>Row(UiWait.Tree(main.Page),ClientText.Get(ClientKey.RunKindRepair));
        await UiWait.Rendered(runner,main,()=>Repair()!=null,"initial Runs list");
        runner.RunOnMainSync(()=>Check.Require(Repair()!.PerformClick(),nameof(RunBack)));
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>Check.Require(WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<Button>()
            .Single(b=>b.IsShown && b.Text==ClientText.Get(ClientKey.RunEvents)).PerformClick(),nameof(ClientKey.RunEvents)));
        await UiWait.Rendered(runner,main,()=>Row(UiWait.Tree(main.Page),EventFile)!=null && main.FindViewById(Resource.Id.activity_filter)==null,"selected run events");
        runner.RunOnMainSync(main.OnBackPressedDispatcher.OnBackPressed);
        await UiWait.Rendered(runner,main,()=>Repair()!=null && main.Navigation.SelectedItemId==Resource.Id.tab_activity && main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==main.GetString(Resource.String.filters_active),"Runs list after Back");
    }
    /// <summary>Disconnecting an account asks first, in the short words of Windows. Cancel sends nothing and keeps the account; the action sends the request once.</summary>
    internal static async Task Disconnect(Instrumentation runner,TestHost fixture)
    {
        const string name="Example account";
        var id=Connections.CreateConnectionId(name); var connections=new Connections(); string root=fixture.Disk.State,readRoot=root;
        connections.SetConnected(root,ref readRoot,id,true,name);
        using var intent=new Intent(runner.TargetContext,typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main=(Main)runner.StartActivitySync(intent)!;
        View? Dots()=>main.Page.FindViewById(Resource.Id.account_menu);
        async Task Answer(int button) {
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Dots()?.IsShown==true,"the connected account");
            Pick(runner,Dots,string.Format(main.GetString(Resource.String.disconnect_account),name));
            View? sheet=null;
            await UiWait.Rendered(runner,main,()=>(sheet=WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(global::Android.Resource.Id.Message)?.IsShown==true))!=null,"the question before the account is disconnected");
            runner.RunOnMainSync(()=>{
                var words=new[]{Resource.Id.sheet_title,global::Android.Resource.Id.Message,global::Android.Resource.Id.Button1,global::Android.Resource.Id.Button2}.Select(part=>sheet!.FindViewById<TextView>(part)!.Text);
                var action=ClientText.Get(ClientKey.DisconnectAction);
                Check.Require(words.SequenceEqual([action,name,action,ClientText.Get(ClientKey.Cancel)]),"The question is not the short one: "+string.Join("|",words));
                Check.Require(sheet!.FindViewById(button)!.PerformClick(),"answer");
            });
        }
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_settings);
            var requests=UpdateCheckTests.Results("AccountDisconnect");
            await Answer(global::Android.Resource.Id.Button2);
            // The account is asked about again: Cancel has left it on the page.
            await Answer(global::Android.Resource.Id.Button1);
            await UiWait.Rendered(runner,main,()=>UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Text==main.GetString(Resource.String.no_accounts)),"the page without the account");
            Check.Require(!connections.Read(root).Contains(id) && requests().Length==1,"Cancel and Disconnect together did not send one request: "+string.Join(" / ",requests()));
        } finally {
            runner.RunOnMainSync(main.Finish);
            connections.SetConnected(root,ref readRoot,id,false);
        }
    }
    private static async Task Theme(Instrumentation runner,Main main)
    {
        var before=main.Appearance.Theme;
        var after=before==ThemeMode.Dark?ThemeMode.Light:ThemeMode.Dark;
        Main? replacement=null;
        try {
            runner.RunOnMainSync(()=>{
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                var title=UiWait.Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text==ClientText.Get(ClientKey.ThemeChoice));
                var row=(View)title.Parent!; while(!row.Clickable)row=(View)row.Parent!; row.PerformClick();
            });
            runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>{
                var list=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().Last(v=>v.IsShown);
                int pos=Array.IndexOf(Appearance.Themes,after);
                Check.Require(list.PerformItemClick(list.GetChildAt(pos-list.FirstVisiblePosition),pos,list.GetItemIdAtPosition(pos)),nameof(Appearance.Theme));
            });
            await ThemedMain(runner, main, after, current => {
                replacement = current;
                return current.IsSettings && current.Page?.IsShown == true;
            });
        } finally { new Appearance(runner.TargetContext!).Select(before); if(replacement!=null)runner.RunOnMainSync(replacement.Finish); }
    }
    internal static Task ThemedMain(Instrumentation runner, Main previous, ThemeMode palette, Func<Main, bool> ready)
    {
        var expectedNight = palette == ThemeMode.Dark ? UiMode.NightYes : UiMode.NightNo;
        return UiWait.Rendered(runner, previous, () => {
            foreach (var root in WindowInspector.GlobalWindowViews) {
                var shell = root.FindViewById(Resource.Id.screen_shell);
                if (shell?.IsShown != true || OwningMain(shell) is not { } current || current == previous ||
                    !current.Lifecycle.CurrentState.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed)) continue;
                // Give cleanup the resumed owner even if the expected theme never appears.
                if (ready(current) && current.Appearance.Theme == palette &&
                    (current.Resources!.Configuration!.UiMode & UiMode.NightMask) == expectedNight) return true;
            }
            return false;
        }, nameof(Theme));
    }
    private static Main? OwningMain(View view)
    {
        // The inflated app view has the activity context, possibly wrapped by AppCompat.
        var context = view.Context;
        while (context is ContextWrapper wrapper && context is not Activity) context = wrapper.BaseContext;
        return context as Main;
    }
}
