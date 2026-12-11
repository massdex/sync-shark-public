using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using System.Reflection;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Path = System.IO.Path;

namespace SyncShark.Android.Tests;

/// <summary>Fresh-process emulator visual tour; the test host never connects to a real account.</summary>
[Instrumentation(Name = "runner.ReleaseVisual", TargetPackage = "io.massdex.syncshark.tests")]
public sealed class ReleaseVisualTests : Instrumentation
{
    /// <summary>Creates the Android instrumentation entry point.</summary>
    public ReleaseVisualTests() { }
    /// <summary>Attaches the managed wrapper to its Android peer.</summary>
    public ReleaseVisualTests(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }
    private string profile = "";
    /// <inheritdoc/>
    public override void OnCreate(Bundle? arguments) { base.OnCreate(arguments); profile = arguments!.GetString("profile")!; Start(); }
    /// <inheritdoc/>
    public override async void OnStart()
    {
        var report = new Bundle();
        try { await Task.Run(Tour); Finish(Result.Ok, report); }
        catch (Exception e) { report.PutString("stream", e.ToString()); Finish(Result.Canceled, report); }
    }
    private async Task Tour()
    {
        var ctx = TargetContext!;
        await using var host = new TestHost(ctx, "visual-fixture");
        await host.Open(); await ScreensTests.SeedNotice(host); await host.Add("samples", "/Samples");
        await host.Store.Pairs.SetPausedAsync(["samples"], true, default);
        var files = new LogFiles();
        using (var log = new RunLog(files, files.Resolve(host.Disk.State, "pair", ResourceNames.NewId())!, SettingsParser.Load().LogBufferCharacters))
            log.Line(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.DeleteRemote), VisualTour.Leaf, "", nameof(Side.Remote)));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(host.ServiceEndpoint); };
        new Appearance(ctx).Select(profile == "dark" ? Appearance.Palette.Dark : Appearance.Palette.Light);
        File.WriteAllText(BatterySetup.Marker(ctx), "");
        using var launch = new Intent(ctx, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)StartActivitySync(launch)!;
        try { await new VisualTour(this, main, profile).Run(); }
        finally {
            RunOnMainSync(main.Finish);
            using var service = new Intent(ctx, typeof(SyncService));
            if (ctx.StopService(service)) {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
                await stopped.Task.WaitAsync(timeout.Token);
                Check.Require(await SyncService.Api.WaitAsync(timeout.Token) == null, "fixture service stopped");
            }
        }
    }

    /// <summary>Drives production controls; captures the composited display, including transient windows.</summary>
    private sealed class VisualTour(Instrumentation runner, Main main, string profile)
    {
        internal const string Leaf = "notes.txt";
        // Owner work order: cap a screen at 8 captures and repeat a tenth of each viewport so a row split at a page edge still appears whole.
        private const int MaxPagesPerScreen = 8;
        private const int PageOverlapDivisor = 10;
        private Activity page = main;
        private readonly string output = Path.Combine(main.GetExternalMediaDirs()![0]!.AbsolutePath, "release-visual", profile);
        // IsShown includes offscreen pager siblings. Use the foreground window and Main's selected body.
        private IEnumerable<View> Views {
            get {
                var root = WindowInspector.GlobalWindowViews.LastOrDefault(v => v.IsShown);
                if (root == null) return [];
                View[] roots = root == main.Window!.DecorView
                    ? [main.Page, main.Navigation, main.FindViewById(Resource.Id.screen_bar)!] : [root];
                return roots.SelectMany(ShellNavigationTests.Tree).Where(v => v.IsShown);
            }
        }
        private View? Text(string label) => Views.OfType<TextView>().FirstOrDefault(v => v.Text == label);
        private View? Id(int id) => Views.FirstOrDefault(v => v.Id == id);
        private View? Named(string label) => Views.FirstOrDefault(v => v.ContentDescription?.Contains(label, StringComparison.OrdinalIgnoreCase) == true || v.TooltipText?.Contains(label, StringComparison.OrdinalIgnoreCase) == true);
        private Task Ready(Func<bool> test, string step) => ShellNavigationTests.Rendered(runner, page, test, step);
        private void Back() => runner.SendKeyDownUpSync(Keycode.Back);
        private async Task Tap(Func<View?> target, string step)
        {
            await Ready(() => target() != null, step);
            using var rect = new Rect();
            runner.RunOnMainSync(() => { var v = target()!; v.GetDrawingRect(rect); v.RequestRectangleOnScreen(rect, true); });
            runner.WaitForIdleSync();
            runner.RunOnMainSync(() => {
                var v = target()!; Check.Require(v.GetGlobalVisibleRect(rect), step);
                int[] xy = new int[2]; v.RootView!.GetLocationOnScreen(xy); rect.Offset(xy[0], xy[1]);
            });
            var down = SystemClock.UptimeMillis();
            foreach (var action in new[] { MotionEventActions.Down, MotionEventActions.Up }) {
                using var e = MotionEvent.Obtain(down, SystemClock.UptimeMillis(), action, (rect.Left + rect.Right) / 2f, (rect.Top + rect.Bottom) / 2f, 0)!;
                runner.SendPointerSync(e);
            }
        }
        private async Task Capture(string name, Func<bool> ready)
        {
            await Ready(ready, name); runner.WaitForIdleSync();
            var scroller = Scroller();
            if (scroller == null) { Save(name); return; }
            ScrollToTop(scroller); runner.WaitForIdleSync();
            for (int page = 1; ; page++) {
                Save(page == 1 ? name : $"{name}-{page}");
                if (!CanScrollDown(scroller)) return;
                if (page == MaxPagesPerScreen) throw new InvalidOperationException($"{name}: still scrollable after {MaxPagesPerScreen} captures");
                ScrollPage(scroller, PageStep(scroller));
                runner.WaitForIdleSync();
            }
        }
        // The shell lists each body's page ScrollView as Main.Page's parent, so it is an ancestor rather than a Views descendant.
        private View? Scroller()
        {
            View? found = null;
            runner.RunOnMainSync(() => {
                var root = WindowInspector.GlobalWindowViews.LastOrDefault(v => v.IsShown);
                if (root == null) return;
                var candidates = root == main.Window!.DecorView && main.Page.Parent is View parent ? Views.Concat([parent]) : Views;
                found = candidates.FirstOrDefault(v => v.IsShown && (v.CanScrollVertically(1) || v.CanScrollVertically(-1)));
            });
            return found;
        }
        private void ScrollToTop(View scroller) => runner.RunOnMainSync(() => {
            if (scroller is AbsListView list) list.SetSelectionFromTop(0, 0);
            else scroller.ScrollTo(0, 0);
        });
        private void ScrollPage(View scroller, int distance) => runner.RunOnMainSync(() => {
            if (scroller is AbsListView list) list.ScrollListBy(distance);
            else scroller.ScrollBy(0, distance);
        });
        private int PageStep(View scroller)
        {
            int height = 0; runner.RunOnMainSync(() => height = scroller.Height);
            if (height <= 0) throw new InvalidOperationException("scrollable view has no viewport");
            return height - height / PageOverlapDivisor;
        }
        private bool CanScrollDown(View scroller)
        {
            bool more = false; runner.RunOnMainSync(() => more = scroller.CanScrollVertically(1));
            return more;
        }
        private void Save(string name)
        {
            using var bitmap = runner.UiAutomation!.TakeScreenshot() ?? throw new IOException(name);
            using var file = File.Create(Path.Combine(output, name + ".png"));
            Check.Require(bitmap.Compress(Bitmap.CompressFormat.Png!, 100, file) && file.Length > 0, name);
        }
        private void RecordFixture()
        {
            Directory.CreateDirectory(output);
            var revision = typeof(Main).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SyncSharkSourceRevision").Value;
            var config = main.Resources!.Configuration!;
            File.WriteAllText(Path.Combine(output, "fixture.txt"), $"revision={revision}\nfixture=visual-fixture\nprofile={profile}\nwidthDp={config.ScreenWidthDp}\ndensityDpi={config.DensityDpi}\nfontScale={config.FontScale}\nnight={(config.UiMode & global::Android.Content.Res.UiMode.NightMask)}\n");
        }
        internal async Task Run()
        {
            RecordFixture();
            await Ready(() => main.Pairs.Count == 2, "two synthetic pairs");
            await Home();
            await Pairs();
            await Capture("activity", () => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_activity &&
                Id(Resource.Id.activity_filter) != null && Text(ClientText.Get(ClientKey.EffectDeleteRemote)) != null);
            await Tap(() => Id(Resource.Id.activity_filter), "Activity filter");
            await Capture("activity-filter", () => Text(ClientText.Get(ClientKey.ActivityShow)) != null); Back();
            await Tap(() => Text(Leaf), "Activity event");
            await Capture("activity-details", () => Text(ClientText.Get(ClientKey.RelativePath)) != null); Back();
            await Tap(() => Id(Resource.Id.tab_settings), "Settings tab");
            await Capture("settings", () => main.IsSettings && Text(main.GetString(Resource.String.dropbox_accounts)) != null);
            await Tap(() => Named(main.GetString(Resource.String.notices)), "Notices bell");
            await Capture("notices", () => Id(Resource.Id.notice_filter)?.Enabled == true);
        }
        private async Task Home()
        {
            await Capture("home-all", () => Id(Resource.Id.home_pair_picker)?.ContentDescription == ClientText.Get(ClientKey.TrayAllPairs) && Text(Leaf) != null);
            await Tap(() => Id(Resource.Id.home_pair_picker), "pair selector");
            await Capture("pair-selector", () => Text("samples") != null);
            await Tap(() => Text("pair"), "choose pair");
            await Capture("home-selected", () => Id(Resource.Id.home_pair_picker)?.ContentDescription == "pair" && Text(Leaf) != null);
            await Tap(() => Id(Resource.Id.home_period_picker), "period selector");
            await Capture("period-selector", () => Text(ClientText.Get(ClientKey.ActivityWeek)) != null); Back();
        }
        private async Task Pairs()
        {
            await Tap(() => Id(Resource.Id.tab_pairs), "Pairs tab");
            View? PairMenu() => Named(string.Format(main.GetString(Resource.String.pair_action), "pair", main.GetString(Resource.String.row_options)));
            using var bounds = new Rect();
            await Capture("pairs", () => main.Navigation.SelectedItemId == Resource.Id.tab_pairs &&
                PairMenu() is {} menu && menu.GetGlobalVisibleRect(bounds));
            await Tap(PairMenu, "pair options");
            var edit = main.GetString(Resource.String.pair_edit_action);
            await Capture("pair-overflow", () => Text(edit) != null);
            var monitor = runner.AddMonitor(Java.Lang.Class.FromType(typeof(PairActivity)).Name!, null, false)!;
            try {
                await Tap(() => Text(edit), edit);
                page = runner.WaitForMonitorWithTimeout(monitor, (long)TimeSpan.FromSeconds(EngineSettings.QuietSeconds).TotalMilliseconds) as PairActivity ?? throw new TimeoutException(edit);
            } finally { runner.RemoveMonitor(monitor); }
            await Capture("edit-folders", () => Id(Resource.Id.editor_input) != null && Named(main.GetString(Resource.String.expand_dropbox)) != null);
            await Tap(() => Views.OfType<ImageButton>().FirstOrDefault(v => v.TooltipText == ClientText.Get(ClientKey.Account) || v.ContentDescription == "pair"), "account selector");
            await Capture("account-selector", () => Views.OfType<TextView>().Any(v => v.Text?.StartsWith(ClientText.Get("AddAccount"), StringComparison.Ordinal) == true)); Back();
            runner.RunOnMainSync(() => ((EditText)Id(Resource.Id.editor_input)!).Text = "Updated pair");
            await Tap(() => Id(Resource.Id.tab_activity), "leave edited draft");
            await Capture("confirmation", () => Text(ClientText.Get("DiscardRules")) != null);
            await Tap(() => Text(ClientText.Get("DiscardRules")), "discard fixture edit"); page = main;
        }
    }
}
