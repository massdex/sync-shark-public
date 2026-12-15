using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

internal static class ScreensTests
{
    internal static void Picker(Instrumentation runner, Activity activity) => FolderPickerTests.Run(runner,activity);

    internal static void ClickDialog(int id)
    {
        var button = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<Button>(id)).Last(b => b?.IsShown == true);
        Check.Require(button!.PerformClick(), nameof(Button.PerformClick));
    }

    internal static async Task Backend(Context context)
    {
        const string id = "pair", leaf = "blocked";
        await using var host = new TestHost(context);
        await host.Open(); await host.Add(id);
        await Archive(context,host);
        await host.Store.Pairs.SetPausedAsync([id], true, default);
        await host.Start();
        var status = ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status), new Empty()));
        var pairs = ScreenHost.Value<Page<PairInfo>>(await host.Call(ScreenHost.Method(CommandKeys.PairsList), new PageFrom()));
        Check.Require(status.State == HostInfo.Ready && pairs.Items.Single().Notices == 0, nameof(HostInfo.Ready));
        await host.Call("pair.update", new PairUpdate(id, Name: leaf));
        Check.Require(ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Definition.Name == leaf, nameof(PairUpdate));
        Check.Require(ScreenHost.Value<AccountInfo[]>(await host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList())).Length == 0, nameof(AccountList));
        var runs = ScreenHost.Value<Page<RunInfo>>(await host.Call(ScreenHost.Method(nameof(RunList)), new RunList(id)));
        Check.Require(runs.Items.Count == 0, nameof(RunList));
        await HistoryFeedTests.Windows(host, id, SeedActivity(host, id));
        await RecordNotice(host, id, leaf);
        var info = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id)));
        var method = ScreenHost.Method(nameof(ItemList));
        var visible = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, false, null, null)));
        Check.Require(info.Notices == 1 && visible.Items.Single().Path == leaf, nameof(ItemList.Notices));
        await host.Call(ScreenHost.Method(CommandKeys.Ignore), new SetIgnored(id, leaf, true));
        var hidden = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, true, null, null)));
        Check.Require(hidden.Items.Single().Path == leaf && ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Notices == 0, nameof(ItemList.Ignored));
    }
    private static async Task Archive(Context context,TestHost host)
    {
        var root=host.Disk.Root; var cache=host.Disk.State;
        var log=Directory.CreateDirectory(ResourceNames.LogDirectory(root));
        var database=ResourceNames.DatabasePath(root); Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        StoreBackup.CopyTo(Path.Combine(cache,"fixture.db"),database);
        const string logName="fixture.log";
        File.WriteAllText(Path.Combine(log.FullName,logName),logName);
        File.WriteAllText(Path.Combine(log.FullName,"credentials.json"),nameof(Archive));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(database)!,ResourceNames.SettingsFile),nameof(Archive));
        var path=await DiagnosticArchive.Build(root,cache,DiagnosticsProvider.ExportDirectory(context,cache),nameof(Archive),nameof(HealthChecks),default);
        using var zip=System.IO.Compression.ZipFile.OpenRead(path);
        var expected=new HashSet<string>{"version.txt","health-check.txt",ResourceNames.LogsFolder+"/"+logName,ResourceNames.EngineFolder+"/"+ResourceNames.DatabaseFile};
        Check.Require(zip.Entries.Count==expected.Count && expected.SetEquals(zip.Entries.Select(e=>e.FullName)),nameof(DiagnosticArchive));

    }
    // One more hit than fits: the final move must release only one key, not a viewport's worth.
    internal static string[] SeedActivity(TestHost host, string pair, string? newest = null, string? logId = null)
    {
        var settings = SettingsParser.Load();
        var files = new LogFiles();
        var path = files.Resolve(host.Disk.State, pair, logId ?? ResourceNames.NewId())!;
        using var log = new RunLog(files, path, settings.LogBufferCharacters);
        var names = Enumerable.Range(0, settings.StoragePageSize + 1).Select(i => $"sample-{i}.txt").ToArray();
        if (newest != null) names[0] = newest;
        foreach (var name in names.Reverse())
            log.Line(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.Upload), name, "", nameof(Side.Remote)));
        return names;
    }

    internal static async Task SeedNotice(TestHost host)
    {
        const string id = "pair";
        await host.Add(id);
        await host.Store.Pairs.SetPausedAsync([id], true, default);
        await RecordNotice(host, id, "blocked");
        ShellNavigationTests.SeedRun(host,id);
    }

    private static async Task RecordNotice(TestHost host, string id, string leaf)
    {
        var facts = new LocalFacts(false, 1, 1, 1);
        await host.Store.Observed.ApplyLocalAsync(id, [new(leaf, facts)], null, default);
        var row = host.Store.Pairs.Find(id, PathNames.Key(leaf))!;
        await host.Store.Base.RecordAsync(id, [new(row, RecordKind.Failed, facts, null, null, nameof(TextKey.FailLocalInUse), long.MaxValue)], default);
    }

    private static async Task RestoreIgnored(Instrumentation runner,Main main,Notices notices)
    {
        const string leaf="blocked";
        ShellNavigationTests.Pick(runner,()=>notices.overlay.FindViewById(Resource.Id.notice_bulk),Notices.T(ClientKey.NoticeIgnore));
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && !notices.working &&
            notices.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!.Contains(ClientText.Format(ClientKey.NoticeIgnored,1)) &&
            notices.overlay.FindViewById(Resource.Id.notice_bulk)!.Visibility==ViewStates.Gone,"bulk ignore reported the committed count");
        IEnumerable<View> Visible()=>WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).Where(v=>v.IsShown);
        void Click(string text)=>Check.Require(Visible().OfType<TextView>().Last(v=>v.Text==text).PerformClick(),text);
        runner.RunOnMainSync(()=>notices.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick()); runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var picker=Visible().OfType<AutoCompleteTextView>().Single(v=>v.Id==Resource.Id.choice_input);
            Check.Require(picker.Text==Notices.T(ClientKey.ActivityAllPairs) && picker.Adapter!.Count==main.Pairs.Count+1,
                "Default notice scope must include all pairs");
            // A filter chip selects through its checked change, so its PerformClick reports no click listener.
            var ignored=Visible().OfType<CompoundButton>().Last(v=>v.Text==Notices.T(ClientKey.IgnoredRows)); ignored.PerformClick();
            Check.Require(ignored.Checked,nameof(ClientKey.IgnoredRows)); Click(main.GetString(Resource.String.apply_filters));
        });
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.hidden && Visible().OfType<TextView>().Any(v=>v.Text==leaf));
        runner.RunOnMainSync(()=>notices.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu)!.PerformClick());
        runner.WaitForIdleSync(); runner.RunOnMainSync(()=>{
            var text=Visible().OfType<TextView>().Last(v=>v.Text==Notices.T(ClientKey.NoticeUnhide));
            var list=Visible().OfType<ListView>().Last(l=>UiWait.Tree(l).Contains(text)); int position=list.GetPositionForView(text);
            Check.Require(list.PerformItemClick(list.GetChildAt(position-list.FirstVisiblePosition),position,list.GetItemIdAtPosition(position)),nameof(ClientKey.NoticeUnhide));
        });
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.ChildCount==0);
        var restored=ScreenHost.Value<Page<ItemInfo>>(await main.Host.Call(ScreenHost.Method(nameof(ItemList)),new NoticeFilter().Page("pair",false,null,null)));
        Check.Require(restored.Items.Single().Path==leaf,nameof(RestoreIgnored));
    }

    private static void LargeHomeFact(Main main)
    {
        var config=new global::Android.Content.Res.Configuration(main.Resources!.Configuration){FontScale=2f};
        using var context=new global::Android.Views.ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var row=LayoutInflater.From(context)!.Inflate(Resource.Layout.home_fact,null)!;
        var label=row.FindViewById<TextView>(Resource.Id.home_fact_label)!; var value=row.FindViewById<TextView>(Resource.Id.home_fact_value)!;
        label.Text=main.GetString(Resource.String.editor_dropbox_folder); value.Text=main.Pairs.First().Definition.RemoteRoot;
        int width=(int)label.Paint!.MeasureText(label.Text!);
        row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        row.Layout(0,0,width,row.MeasuredHeight);
        Check.Require(label.Layout!.LineCount>0 && value.Width>=value.Paint!.MeasureText(value.Text!) && value.Right<=width,nameof(LargeHomeFact));
    }

    private static void Peers(Main main)
    {
        var nav = main.FindViewById<Google.Android.Material.BottomNavigation.BottomNavigationView>(Resource.Id.peer_navigation)!;
        Check.Require(nav.Menu.Size() == 4 && nav.SelectedItemId == Resource.Id.tab_home, nameof(Resource.Id.peer_navigation));
        Check.Require(!main.FindViewById(Resource.Id.add_pair_fab)!.IsShown, nameof(Resource.Id.tab_home));
        nav.SelectedItemId = Resource.Id.tab_pairs;
        Check.Require(main.FindViewById(Resource.Id.add_pair_fab)!.IsShown, nameof(Resource.Id.add_pair_fab));
        var toolbar = main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!;
        var bell = toolbar.Menu.FindItem(Resource.Id.notices_action)!.ActionView!;
        Check.Require(bell.IsShown && bell.FindViewById<TextView>(Resource.Id.notice_count)!.Text == "1", nameof(Notices));
        foreach (var peer in new[]{Resource.Id.tab_settings,Resource.Id.tab_activity,Resource.Id.tab_pairs}) {
            Check.Require(nav.FindViewById(peer)!.PerformClick() && nav.SelectedItemId == peer, nameof(nav.SelectedItemId));
            Check.Require(main.FindViewById(Resource.Id.add_pair_fab)!.IsShown == (peer == Resource.Id.tab_pairs), nameof(Resource.Id.add_pair_fab));
        }
    }

    private static async Task AllPairsActivity(Instrumentation runner,Main main,TestHost fixture)
    {
        const string first="pair", second="second", leaf="activity-second.txt";
        await fixture.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(false,first));
        await fixture.Settle();
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count(p=>p.CurrentLog!=null)==2);
        var logId = ResourceNames.NewId();
        var names = SeedActivity(fixture, first, logId: logId);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        ActivityRows? Rows()=>UiWait.Tree(main.Page).OfType<ListView>().Select(list=>list.Adapter)
            .OfType<HeaderViewListAdapter>().Select(adapter=>adapter.WrappedAdapter).OfType<ActivityRows>().FirstOrDefault();
        ActivityRows? initial=null;
        await UiWait.Rendered(runner,main,()=> (initial=Rows()) is { Count: >0 } && initial[0].Line.Log == logId);
        ListView List() => UiWait.Tree(main.Page).OfType<ListView>().Single(v => v.Adapter is HeaderViewListAdapter { WrappedAdapter: ActivityRows });
        bool Unreadable() => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == ClientText.Get(ClientKey.ActivityUnreadable));
        runner.SetInTouchMode(false);
        runner.RunOnMainSync(() => {
            var list = List();
            Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
            list.SetSelectionFromTop(names.Length - 2, 0);
        });
        await UiWait.Rendered(runner, main, () => List().FirstVisiblePosition > 0 && !List().CanScrollVertically(1));
        // Temporarily shorten only the synthetic, closed seed log to fail an overlapping Older read.
        var path = new LogFiles().Resolve(fixture.Disk.State, first, logId)!;
        var seed = File.ReadAllBytes(path);
        try {
            File.WriteAllBytes(path, Array.Empty<byte>());
            runner.RunOnMainSync(() => {
                using var key = new KeyEvent(KeyEventActions.Down, Keycode.DpadDown);
                Check.Require(List().DispatchKeyEvent(key), "Older edge not handled");
            });
            await UiWait.Rendered(runner, main, Unreadable, "failed movement offers retry");
            runner.RunOnMainSync(() => Check.Require(initial![0].Line.Event.Path == names[0], "failed movement shifted the list"));
        } finally { File.WriteAllBytes(path, seed); runner.SetInTouchMode(true); }
        // Append only after the initial snapshot was painted. A reopened view must not satisfy the test.
        fixture.Accounts[second].User.Create(fixture.Definition(second).RemoteRoot+"/"+leaf,[1]);
        await UiWait.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Any(i=>initial[i].Line.Pair==second && initial[i].Line.Event.Path==leaf));
        runner.RunOnMainSync(() => Check.Require(!Unreadable(), "A stale movement retry survived a newer live page"));
        // Renaming a followed pair while Activity is open relabels its rows and the follow banner in the same view.
        const string renamed="renamed pair";
        await fixture.Call("pair.update",new PairUpdate(second,Name:renamed));
        await UiWait.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Where(i=>initial[i].Line.Pair==second).All(i=>initial[i].PairName==renamed) &&
            UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.IsShown && v.Text!=renamed && v.Text?.Contains(renamed)==true),"renamed pair");
    }
    internal static async Task Overlay(Instrumentation runner, TestHost fixture)
    {
        using var intent = new Intent(runner.TargetContext, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)runner.StartActivitySync(intent)!;
        try
        {
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = main.Window!.DecorView;
            void Layout(object? sender, EventArgs args)
            {
                if (main.Pairs.Any(p => p.Notices > 0)) rendered.TrySetResult();
            }
            runner.RunOnMainSync(() => { root.ViewTreeObserver!.GlobalLayout += Layout; Layout(null, EventArgs.Empty); });
            try { await StageLimit.Run("Main shows the seeded notice", token => rendered.Task.WaitAsync(token)); }
            finally { runner.RunOnMainSync(() => root.ViewTreeObserver!.GlobalLayout -= Layout); }
            // A fresh Main may also have its own first-run setup dialog in front of the toolbar.
            runner.RunOnMainSync(() => {
                var setup = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<Button>(global::Android.Resource.Id.Button2)).LastOrDefault(b => b?.IsShown == true);
                setup?.PerformClick();
            });
            runner.WaitForIdleSync();
            runner.RunOnMainSync(() => Peers(main));
            var notices = new Notices(main);
            Task load = Task.CompletedTask;
            runner.RunOnMainSync(() => load = notices.Show());
            await StageLimit.Run("notice overlay loaded", token => load.WaitAsync(token));
            runner.RunOnMainSync(() => {
                Check.Require(notices.overlay.IsShowing && notices.filter.Reasons.Single().Count == 1, nameof(Notices));
                LargeHomeFact(main);
            });
            await RestoreIgnored(runner,main,notices); runner.RunOnMainSync(notices.overlay.Dismiss);
            await FolderPickerTests.Account(runner, main);
            await ExportScreenTests.Cancel(runner,main);
            await FolderSettingsTests.Editor(runner,main,fixture);
            await ShellNavigationTests.Run(runner,main);
            var cards=(Main)runner.StartActivitySync(intent)!;
            try { await PairCardTests.Run(runner,cards,fixture); await HealthScreenTests.Run(runner,fixture); await AllPairsActivity(runner,cards,fixture); } finally { runner.RunOnMainSync(cards.Finish); }
        }
        finally { runner.RunOnMainSync(main.Finish); }
    }
}
