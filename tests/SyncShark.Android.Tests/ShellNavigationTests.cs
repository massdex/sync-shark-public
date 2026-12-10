using Android.App;
using Android.Content.Res;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using Google.Android.Material.Button;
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
        runner.RunOnMainSync(() => FoundationTests.Rows(main));
        await FoundationTests.RemovedAnchor(runner,main);
        TargetedFilters(runner,main);
        LeavingActivityReleasesSearch(runner,main);
        EnteringPairsClearsMessage(runner,main);
        await HomeChangesLink(runner,main);
        await ZeroNotices(runner,main);
        await DirtyEditor(runner,main);
        await RunBack(runner,main);
        await Theme(runner,main);
    }
    private static void TargetedFilters(Instrumentation runner,Main main)
    {
        var history=new HistoryPage(main,null);
        runner.RunOnMainSync(()=>{history.Target(nameof(TargetedFilters),nameof(SeedRun),true);history.Filters();});
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var fields=FilterViews().ToArray();
            var period=fields.OfType<Spinner>().Single(s=>s.ContentDescription==ClientText.Get(ClientKey.ActivityPeriod));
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
    private static IEnumerable<View> FilterViews()=>Tree(WindowInspector.GlobalWindowViews.Single(root=>root.IsShown &&
        Tree(root).OfType<Spinner>().Any(s=>s.IsShown && s.ContentDescription==ClientText.Get(ClientKey.ActivityShow))));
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
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
        View? Uploads()=>Tree(main.Page).FirstOrDefault(v=>v.IsShown && v.Id==Resource.Id.row_trailing &&
            v is ViewGroup slot && slot.GetChildAt(0) is TextView value && value.Text==1.ToString() &&
            v.Parent is View row && row.FindViewById<TextView>(Resource.Id.row_title)?.Text==ClientText.Get(ClientKey.HomeUploads))?.Parent as View;
        await Rendered(runner,main,()=>Uploads()!=null && Tree(main.Page).OfType<Spinner>().Any(s=>s.SelectedView is TextView label && label.Text==ClientText.Get(ClientKey.TrayAllPairs)),"all-pairs upload count");
        runner.RunOnMainSync(()=>Check.Require(Uploads()!.PerformClick(),"upload row click"));
        runner.RunOnMainSync(()=>{
            using var state=new global::Android.OS.Bundle(); runner.CallActivityOnSaveInstanceState(main,state);
            var route=state.GetBundle("history")!;
            Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && route.GetString(nameof(HistoryPage.PairId))==null &&
                route.GetString(nameof(HistoryPage.Period))==ActivityFilter.Today &&
                route.GetStringArray(nameof(HistoryPage.Operations))!.SequenceEqual([nameof(ClientKey.FilterUpload)]),"all pairs, today, uploads only");
        });
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
        Swipe(runner,main.FindViewById(Resource.Id.peer_frame)!, FoundationTests.Neighbours);
        await Rendered(runner,main,()=>main.Navigation.SelectedItemId==Resource.Id.tab_pairs,"Home to Pairs swipe");
    }
    private static void Swipe(Instrumentation runner,View frame, Action<View>? duringDrag = null)
    {
        // Start and finish inside the content, outside system Back edges.
        const float start=.75f,finish=.25f,height=.60f;
        int[] xy=new int[2]; runner.RunOnMainSync(()=>frame.GetLocationOnScreen(xy));
        var down=global::Android.OS.SystemClock.UptimeMillis();
        void Send(MotionEventActions action,float x) {
            using var motion=MotionEvent.Obtain(down,global::Android.OS.SystemClock.UptimeMillis(),action,xy[0]+frame.Width*x,xy[1]+frame.Height*height,0)!;
            runner.SendPointerSync(motion);
        }
        Send(MotionEventActions.Down,start); Send(MotionEventActions.Move,(start+finish)/2); Send(MotionEventActions.Move,finish);
        if (duringDrag != null) runner.RunOnMainSync(() => duringDrag(frame));
        Send(MotionEventActions.Up,finish);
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
    private static async Task RunBack(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        await Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.IsShown==true);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick());
        await Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==ClientText.Get(ClientKey.ActivityFilters));
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var modes=FilterViews().OfType<Spinner>().Single(s=>s.ContentDescription==ClientText.Get(ClientKey.ActivityShow));
            modes.SetSelection(Enumerable.Range(0,modes.Count).Single(i=>modes.GetItemAtPosition(i)?.ToString()==ClientText.Get(ClientKey.ActivityRuns)));
            FilterViews().OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick();
        });
        var label=ClientText.Get(ClientKey.RunKindRepair);
        TextView? Title(string text)=>Tree(main.Page).OfType<TextView>().FirstOrDefault(v=>v.Id==Resource.Id.row_title && v.Text==text);
        await Rendered(runner,main,()=>Title(label)!=null,"initial Runs list");
        runner.RunOnMainSync(()=>{
            View row=Title(label)!;while(!row.Clickable)row=(View)row.Parent!;
            Check.Require(row.PerformClick(),nameof(RunBack));
        });
        runner.WaitForIdleSync();runner.RunOnMainSync(()=>{
            var events=WindowInspector.GlobalWindowViews.SelectMany(Tree).OfType<Button>().Last(b=>b.Text==main.GetString(Resource.String.run_events)&&b.IsShown);
            Check.Require(events.PerformClick(),nameof(Resource.String.run_events));
        });
        await Rendered(runner,main,()=>Title(EventFile)!=null && main.FindViewById(Resource.Id.activity_filter)==null,"selected run events");
        runner.RunOnMainSync(main.OnBackPressedDispatcher.OnBackPressed);
        await Rendered(runner,main,()=>Title(label)!=null,"Runs list after Back");
        runner.RunOnMainSync(()=>Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==main.GetString(Resource.String.filters_active),nameof(Resource.String.filters_active)));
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
    private static IEnumerable<View> Tree(View view)
    {
        yield return view;
        if(view is ViewGroup group)for(int i=0;i<group.ChildCount;i++)foreach(var child in Tree(group.GetChildAt(i)!))yield return child;
    }
    private static async Task<T> Opened<T>(Instrumentation runner,Action open) where T:Activity
    {
        var monitor=runner.AddMonitor(Java.Lang.Class.FromType(typeof(T)).Name!,null,false)!;
        try {
            runner.RunOnMainSync(open);
            var next=await Task.Run(()=>runner.WaitForMonitorWithTimeout(monitor,(long)TimeSpan.FromSeconds(EngineSettings.QuietSeconds).TotalMilliseconds));
            return next as T ?? throw new InvalidDataException(nameof(Opened)+": "+typeof(T).Name);
        } finally { runner.RemoveMonitor(monitor); }
    }
    private static async Task Rendered(Instrumentation runner,Activity activity,Func<bool> ready,string? step=null)
    {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var root=activity.Window!.DecorView;
        void Layout(object? sender,EventArgs args){if(ready())done.TrySetResult();}
        runner.RunOnMainSync(()=>{root.ViewTreeObserver!.GlobalLayout+=Layout;Layout(null,EventArgs.Empty);});
        try { await done.Task.WaitAsync(limit.Token); }
        catch (OperationCanceledException) when (step != null && limit.IsCancellationRequested) {
            runner.RunOnMainSync(()=>global::Android.Util.Log.Info("SyncTests",step+": "+string.Join(" | ",Tree(root).OfType<TextView>().Where(v=>v.IsShown).Select(v=>v.Text))));
            throw new TimeoutException(step);
        } finally {runner.RunOnMainSync(()=>root.ViewTreeObserver!.GlobalLayout-=Layout);}
    }
}
