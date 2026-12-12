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
        runner.RunOnMainSync(()=>{
            var fields=FilterViews().ToArray();
            var period=(Spinner)Row(fields,ClientText.Get(ClientKey.ActivityPeriod))!;
            period.SetSelection(Enumerable.Range(0,period.Count).Single(i=>period.GetItemAtPosition(i)?.ToString()==ClientText.Get(ClientKey.Today)));
            fields.OfType<EditText>().Single().Text=EventFile;
            try {
                fields.OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick();
                Check.Require(history.PairId==nameof(TargetedFilters) && history.Period==ActivityFilter.Today && history.Search==EventFile &&
                    history.Scope?.Matches(nameof(SeedRun)+"/"+EventFile)==true && !history.Scope.Matches(EventFile),nameof(TargetedFilters));
            } finally {history.Stop();}
        });
    }
    private static void LeavingActivityReleasesSearch(Instrumentation runner,Main main)
    {
        runner.SetInTouchMode(true);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            Check.Require(!Tree(main.Page).OfType<EditText>().Any(),nameof(ClientKey.ActivitySearch));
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
    private static IEnumerable<View> FilterViews()=>WindowInspector.GlobalWindowViews.Where(root=>root.IsShown).Select(Tree)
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
        await Rendered(runner,main,()=>Uploads() is {} row && ListRow.Trailing(row).GetChildAt(0) is TextView { Text: "1" } &&
            main.Page.FindViewById<ImageButton>(Resource.Id.home_pair_picker)?.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.SelectedPairLabel),ClientText.Get(ClientKey.TrayAllPairs)) &&
            main.Page.FindViewById<ImageButton>(Resource.Id.home_period_picker)?.TooltipText==ClientText.Get(ClientKey.Today) &&
            Tree(main.Page).OfType<TextView>().Any(v=>v.Text==EventFile),"all-pairs upload count");
        runner.RunOnMainSync(()=>{
            var headings=Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.home_heading).Select(v=>v.Text);
            Check.Require(headings.SequenceEqual([main.GetString(Resource.String.home_sync_status),ClientText.Get(ClientKey.RecentActivityHeading),ClientText.Get(ClientKey.HomeChanges)]),"Home card order");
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
        Swipe(runner,main.FindViewById(Resource.Id.peer_frame)!, FoundationTests.Neighbours);
        await Rendered(runner,main,()=>main.Navigation.SelectedItemId==Resource.Id.tab_pairs &&
            main.FindViewById<FrameLayout>(Resource.Id.peer_frame)!.GetChildAt(0) is NavigationPager pager && pager.ScrollX==pager.Width,"Home to Pairs swipe");
    }
    private static async Task HomeScopeLink(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        await Rendered(runner,main,()=>main.Pairs.Count>0 && main.Page.FindViewById(Resource.Id.home_pair_picker)!=null);
        var pair=main.Pairs[0].Definition;
        void Choose(int id,int position){runner.RunOnMainSync(()=>main.Page.FindViewById(id)!.PerformClick());runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>{var list=WindowInspector.GlobalWindowViews.SelectMany(Tree).OfType<ListView>().Last(v=>v.IsShown);
                Check.Require(list.PerformItemClick(list.GetChildAt(position-list.FirstVisiblePosition),position,list.GetItemIdAtPosition(position)),"Home menu selection");});}
        Choose(Resource.Id.home_pair_picker,1);Choose(Resource.Id.home_period_picker,1);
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
        await Rendered(runner,main,()=>main.Pairs.Count!=0 && main.Pairs.All(p=>p.Notices==0));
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
        var editor=await Opened<PairActivity>(runner,()=>main.FindViewById(Resource.Id.add_pair_fab)!.PerformClick());
        try {
            await Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_input)?.IsShown==true);
            await FolderPickerTests.RefusedSystemTree(runner,editor);
            runner.RunOnMainSync(()=>editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(DirtyEditor));
            var tabs=editor.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!;
            Swipe(runner,editor.FindViewById(Resource.Id.editor_frame)!);
            await Rendered(runner,editor,()=>tabs.SelectedTabPosition==1,"editor swipe to Exclusions");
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
            await Rendered(runner,main,()=>main.IsSettings);
            var found=ScreenHost.Value<Page<PairInfo>>(await main.Host.Call(ScreenHost.Method(CommandKeys.PairsList),new PageFrom()));
            Check.Require(found.Items.Single().Definition.Id=="pair",nameof(PairDef.Id));
        } finally { runner.RunOnMainSync(()=>{if(!editor.IsFinishing && !editor.IsDestroyed)editor.Finish();}); }
    }
    private static async Task StartAt(Instrumentation runner,Main main,int tab)
    {
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        await Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.IsShown==true);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick());
        await Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==ClientText.Get(ClientKey.ActivityFilters));
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=tab);
    }
    private static View? Row(IEnumerable<View> views,string label)=>views.FirstOrDefault(v=>v.IsShown && v.Clickable &&
        (v.ContentDescription==label || v.ContentDescription?.StartsWith(label+v.Context!.GetString(Resource.String.row_separator),StringComparison.Ordinal)==true));
    private static async Task RunBack(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var modes=(Spinner)Row(FilterViews(),ClientText.Get(ClientKey.ActivityShow))!;
            modes.SetSelection(Enumerable.Range(0,modes.Count).Single(i=>modes.GetItemAtPosition(i)?.ToString()==ClientText.Get(ClientKey.ActivityRuns)));
            FilterViews().OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick();
        });
        View? Repair()=>Row(Tree(main.Page),ClientText.Get(ClientKey.RunKindRepair));
        await Rendered(runner,main,()=>Repair()!=null,"initial Runs list");
        runner.RunOnMainSync(()=>Check.Require(Repair()!.PerformClick(),nameof(RunBack)));
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>Check.Require(WindowInspector.GlobalWindowViews.SelectMany(Tree).OfType<Button>()
            .Single(b=>b.IsShown && b.Text==main.GetString(Resource.String.run_events)).PerformClick(),nameof(Resource.String.run_events)));
        await Rendered(runner,main,()=>Row(Tree(main.Page),EventFile)!=null && main.FindViewById(Resource.Id.activity_filter)==null,"selected run events");
        runner.RunOnMainSync(main.OnBackPressedDispatcher.OnBackPressed);
        await Rendered(runner,main,()=>Repair()!=null && main.Navigation.SelectedItemId==Resource.Id.tab_activity && main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==main.GetString(Resource.String.filters_active),"Runs list after Back");
    }
    private static async Task Theme(Instrumentation runner,Main main)
    {
        var before=main.Appearance.Theme;
        var after=before==Appearance.Palette.Dark?Appearance.Palette.Light:Appearance.Palette.Dark;
        Main? replacement=null;
        try {
            runner.RunOnMainSync(()=>{
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                var title=Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text==ClientText.Get(ClientKey.ThemeChoice));
                var row=(View)title.Parent!; while(!row.Clickable)row=(View)row.Parent!; row.PerformClick();
            });
            runner.WaitForIdleSync();
            replacement=await Opened<Main>(runner,()=>{
                var list=WindowInspector.GlobalWindowViews.SelectMany(Tree).OfType<ListView>().Last(v=>v.IsShown);
                int pos=Array.IndexOf(Enum.GetValues<Appearance.Palette>(),after);
                Check.Require(list.PerformItemClick(list.GetChildAt(pos-list.FirstVisiblePosition),pos,list.GetItemIdAtPosition(pos)),nameof(Appearance.Theme));
            });
            runner.RunOnMainSync(()=>{
                var night=replacement.Resources!.Configuration!.UiMode & UiMode.NightMask;
                Check.Require(replacement!=main && replacement.IsSettings && replacement.Appearance.Theme==after && night==(after==Appearance.Palette.Dark?UiMode.NightYes:UiMode.NightNo),nameof(Theme));
            });
        } finally { new Appearance(runner.TargetContext!).Select(before); if(replacement!=null)runner.RunOnMainSync(replacement.Finish); }
    }
    internal static IEnumerable<View> Tree(View view)
    {
        yield return view;
        if(view is ViewGroup group)for(int i=0;i<group.ChildCount;i++)foreach(var child in Tree(group.GetChildAt(i)!))yield return child;
    }
    internal static async Task<T> Opened<T>(Instrumentation runner,Action open) where T:Activity
    {
        var monitor=runner.AddMonitor(Java.Lang.Class.FromType(typeof(T)).Name!,null,false)!;
        try {
            runner.RunOnMainSync(open);
            var next=await Task.Run(()=>runner.WaitForMonitorWithTimeout(monitor,(long)TimeSpan.FromSeconds(EngineSettings.QuietSeconds).TotalMilliseconds));
            return next as T ?? throw new InvalidDataException(nameof(Opened)+": "+typeof(T).Name);
        } finally { runner.RemoveMonitor(monitor); }
    }
    internal static async Task Rendered(Instrumentation runner,Activity activity,Func<bool> ready,[System.Runtime.CompilerServices.CallerArgumentExpression(nameof(ready))] string step="")
    {
        var root=activity.Window!.DecorView;
        Java.Lang.Runnable? callback=null;
        try {
            await StageLimit.Run(step,token=>{
                var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // Text and other view state can change without a global layout callback.
                Java.Lang.Runnable probe=null!;
                callback=probe=new(()=>{
                    if (token.IsCancellationRequested) return;
                    if (ready()) done.TrySetResult();
                    else root.PostOnAnimation(probe);
                });
                runner.RunOnMainSync(callback.Run);
                return done.Task.WaitAsync(token);
            });
        } catch (TimeoutException) {
            runner.RunOnMainSync(()=>global::Android.Util.Log.Info("SyncTests",step+": "+string.Join(" | ",Tree(root).OfType<TextView>().Where(v=>v.IsShown).Select(v=>v.Text))));
            throw;
        } finally {
            if (callback!=null) { runner.RunOnMainSync(()=>root.RemoveCallbacks(callback)); callback.Dispose(); }
        }
    }
}
