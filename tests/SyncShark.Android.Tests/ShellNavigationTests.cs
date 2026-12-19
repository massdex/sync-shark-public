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
        Check.Require(ClientText.Get(ClientKey.PcNoun)=="phone" && ClientText.Get(ClientKey.RecycleBin)=="app-private bin", "Incorrect Android device words");
        Check.Require(Text.All[TextKey.InfoNewestRemoteWon]=="The newer Dropbox version was used. The previous phone version is in the app-private bin.", "Incorrect Android platform template");
        Check.Require(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,"{0}"),(TextArg.Message,"{1}"))=="Could not read {0} on this phone. {1}", "Argument braces were reinterpreted");
        Check.Require(Text.Get(TextKey.FailNameForbidden)=="Android cannot use this name. Rename it in Dropbox to sync it." &&
            Text.Get(TextKey.FailNameForbiddenRenamed,(TextArg.Path,"a/x:.txt"))=="Renamed in Dropbox to a/x:.txt, a name Android cannot use. The phone copy keeps its old name until the name is fixed in Dropbox.",
            "A name-refusal text did not name Android");
        runner.RunOnMainSync(() => FoundationTests.Rows(main));
        runner.RunOnMainSync(() => ActivityIconTests.Run(main));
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
    private static async Task TargetedFilters(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        var history=new HistoryPage(main,null);
        runner.RunOnMainSync(()=>{history.Target(nameof(TargetedFilters),nameof(SeedRun),true);history.Filters();});
        runner.WaitForIdleSync();
        try {
            Pick(runner,()=>Row(FilterViews(),ClientText.Get(ClientKey.ActivityPeriod)),ClientText.Get(ClientKey.Today));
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
        .Single(views=>Row(views,ClientText.Get(ClientKey.ActivityShow))!=null);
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
            main.Page.FindViewById<ImageButton>(Resource.Id.home_pair_picker)?.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.SelectedPairLabel),ClientText.Get(ClientKey.TrayAllPairs)) &&
            main.Page.FindViewById<ImageButton>(Resource.Id.home_period_picker)?.TooltipText==ClientText.Get(ClientKey.Today) &&
            UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Text==EventFile),"all-pairs upload count");
        runner.RunOnMainSync(()=>{
            var headings=UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.home_heading).Select(v=>v.Text);
            Check.Require(headings.SequenceEqual([main.GetString(Resource.String.home_sync_status),ClientText.Get(ClientKey.ActivityTab),ClientText.Get(ClientKey.HomeChanges),main.GetString(Resource.String.health_title)]),"Home card order");
            var toggle=main.Page.FindViewById(Resource.Id.home_health_toggle)!;
            var check=HealthChecks.Read(main).First().Text(main);
            var detail=UiWait.Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_detail && t.Text==check);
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
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && frame.IsLaidOut && !frame.IsLayoutRequested &&
            frame.GetChildAt(0) is NavigationPager { ScrollX: 0 });
        Swipe(runner,frame,FoundationTests.Neighbours);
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
    private static void Swipe(Instrumentation runner,View frame, Func<View,bool>? duringDrag = null)
    {
        // A non-fling must scroll past ViewPager's forward settle threshold (60% of a page).
        // Drag the available content width, excluding the system Back edges and the pager's edge slop.
        // Deliver each sample through the real view hierarchy before the next one: batched MOVE
        // events can otherwise leave the pager short of the settle threshold when UP arrives.
        runner.RunOnMainSync(()=>{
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
            bool neighbours=duringDrag?.Invoke(frame) ?? true;
            Send(MotionEventActions.Move,finish); Send(MotionEventActions.Up,finish);
            Check.Require(neighbours,nameof(FoundationTests.Neighbours));
        });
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
            var tabs=editor.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!;
            // Cancelling the picker rebuilds the pager; a swipe needs the new frame's measured bounds.
            var frame=editor.FindViewById(Resource.Id.editor_frame)!;
            await UiWait.Rendered(runner,editor,()=>editor.HasWindowFocus && frame.IsLaidOut && !frame.IsLayoutRequested);
            Swipe(runner,frame);
            await UiWait.Rendered(runner,editor,()=>tabs.SelectedTabPosition==1,"editor swipe to Exclusions");
            runner.RunOnMainSync(()=>tabs.GetTabAt(0)!.Select());
            runner.RunOnMainSync(()=>{
                Check.Require(editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(DirtyEditor));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button3));
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>{
                Check.Require(!editor.IsFinishing && editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(Resource.Id.editor_input));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            runner.WaitForIdleSync();runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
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
        Pick(runner,()=>Row(FilterViews(),ClientText.Get(ClientKey.ActivityShow)),ClientText.Get(ClientKey.ActivityRuns));
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick());
        View? Repair()=>Row(UiWait.Tree(main.Page),ClientText.Get(ClientKey.RunKindRepair));
        await UiWait.Rendered(runner,main,()=>Repair()!=null,"initial Runs list");
        runner.RunOnMainSync(()=>Check.Require(Repair()!.PerformClick(),nameof(RunBack)));
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>Check.Require(WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<Button>()
            .Single(b=>b.IsShown && b.Text==main.GetString(Resource.String.run_events)).PerformClick(),nameof(Resource.String.run_events)));
        await UiWait.Rendered(runner,main,()=>Row(UiWait.Tree(main.Page),EventFile)!=null && main.FindViewById(Resource.Id.activity_filter)==null,"selected run events");
        runner.RunOnMainSync(main.OnBackPressedDispatcher.OnBackPressed);
        await UiWait.Rendered(runner,main,()=>Repair()!=null && main.Navigation.SelectedItemId==Resource.Id.tab_activity && main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==main.GetString(Resource.String.filters_active),"Runs list after Back");
    }
    private static async Task Theme(Instrumentation runner,Main main)
    {
        var before=main.Appearance.Theme;
        var after=before==Appearance.Palette.Dark?Appearance.Palette.Light:Appearance.Palette.Dark;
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
                int pos=Array.IndexOf(Enum.GetValues<Appearance.Palette>(),after);
                Check.Require(list.PerformItemClick(list.GetChildAt(pos-list.FirstVisiblePosition),pos,list.GetItemIdAtPosition(pos)),nameof(Appearance.Theme));
            });
            var expectedNight = after == Appearance.Palette.Dark ? UiMode.NightYes : UiMode.NightNo;
            await UiWait.Rendered(runner,main,()=>{
                foreach (var root in WindowInspector.GlobalWindowViews) {
                    var shell = root.FindViewById(Resource.Id.screen_shell);
                    if (shell?.IsShown != true || OwningMain(shell) is not { } current || current == main ||
                        !current.Lifecycle.CurrentState.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed)) continue;
                    replacement = current;
                    var night = current.Resources!.Configuration!.UiMode & UiMode.NightMask;
                    if (current.IsSettings && current.Page?.IsShown == true && current.Appearance.Theme == after && night == expectedNight)
                        return true;
                }
                return false;
            },nameof(Theme));
        } finally { new Appearance(runner.TargetContext!).Select(before); if(replacement!=null)runner.RunOnMainSync(replacement.Finish); }
    }
    private static Main? OwningMain(View view)
    {
        // The inflated app view has the activity context, possibly wrapped by AppCompat.
        var context = view.Context;
        while (context is ContextWrapper wrapper && context is not Activity) context = wrapper.BaseContext;
        return context as Main;
    }
}
