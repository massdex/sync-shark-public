using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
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
        await RecordNotice(host, id, leaf);
        var info = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id)));
        var method = ScreenHost.Method(nameof(ItemList));
        var visible = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, false, null, null)));
        Check.Require(info.Notices == 1 && visible.Items.Single().Path == leaf, nameof(ItemList.Notices));
        await host.Call(ScreenHost.Method(CommandKeys.Ignore), new SetIgnored(id, leaf, true));
        var hidden = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, true, null, null)));
        Check.Require(hidden.Items.Single().Path == leaf && ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Notices == 0, nameof(ItemList.Ignored));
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
        await ShellNavigationTests.Rendered(runner,main,()=>main.Pairs.Count(p=>p.CurrentLog!=null)==2);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        ActivityRows? Rows()=>ShellNavigationTests.Tree(main.Page).OfType<ListView>().Select(list=>list.Adapter)
            .OfType<HeaderViewListAdapter>().Select(adapter=>adapter.WrappedAdapter).OfType<ActivityRows>().FirstOrDefault();
        ActivityRows? initial=null;
        await ShellNavigationTests.Rendered(runner,main,()=> (initial=Rows()) is { Count: >0 });
        // Append only after the initial snapshot was painted. A reopened view must not satisfy the test.
        fixture.Accounts[second].User.Create(fixture.Definition(second).RemoteRoot+"/"+leaf,[1]);
        await ShellNavigationTests.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Any(i=>initial[i].Line.Pair==second && initial[i].Line.Event.Path==leaf));
    }
    internal static async Task Overlay(Instrumentation runner, TestHost fixture, CancellationToken ct)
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
            try { await rendered.Task.WaitAsync(ct); }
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
            await load.WaitAsync(ct);
            runner.RunOnMainSync(() => {
                Check.Require(notices.overlay.IsShowing && notices.filter.Reasons.Single().Count == 1, nameof(Notices));
                notices.overlay.Dismiss();
            });
            FolderPickerTests.Account(runner, main);
            await FolderSettingsTests.Editor(runner,main,ct);
            await ShellNavigationTests.Run(runner,main);
            var cards=(Main)runner.StartActivitySync(intent)!;
            try { await PairCardTests.Run(runner,cards,fixture); await AllPairsActivity(runner,cards,fixture); } finally { runner.RunOnMainSync(cards.Finish); }
        }
        finally { runner.RunOnMainSync(main.Finish); }
    }
}
