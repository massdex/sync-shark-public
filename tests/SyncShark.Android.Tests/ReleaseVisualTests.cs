using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using System.Reflection;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using UiMode = global::Android.Content.Res.UiMode;
using Secure = global::Android.Provider.Settings.Secure;
using Path = System.IO.Path;

namespace SyncShark.Android.Tests;

/// <summary>Fresh-process emulator visual tour; the test host never connects to a real account.</summary>
internal static class ReleaseVisualTests
{
    internal static async Task Tour(Instrumentation runner, string profile)
    {
        var ctx = runner.TargetContext!;
        await using var host = new TestHost(ctx, "visual-fixture");
        await host.Open();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(host.ServiceEndpoint); };
        var appearance = new Appearance(ctx);
        var original = profile == "dark" ? Appearance.Palette.Dark : Appearance.Palette.Light;
        appearance.Select(original);
        File.WriteAllText(BatterySetup.Marker(ctx), "");
        using var launch = new Intent(ctx, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)runner.StartActivitySync(launch)!;
        Exception? bodyFailure = null;
        try {
            var tour = new VisualTour(runner, main, profile);
            await tour.EmptyHome();
            await ScreensTests.SeedNotice(host);
            var sample = await SeedAccount(host);
            await host.Store.Pairs.SetPairErrorAsync(sample.Id,nameof(TextKey.FailRootChanged),default);
            var files = new LogFiles();
            using (var log = new RunLog(files, files.Resolve(host.Disk.State, "pair", ResourceNames.NewId())!, SettingsParser.Load().LogBufferCharacters))
                log.Line(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.DeleteRemote), VisualTour.Leaf, "", nameof(Side.Remote)));
            runner.RunOnMainSync(main.Snapshot.Refresh);
            await tour.Run();
            await host.Store.Pairs.SetPairErrorAsync(sample.Id,null,default);
            // Keep the original empty selector and Settings evidence before publishing synthetic membership.
            var root = host.Disk.State;
            new Connections().SetConnected(root, ref root, sample.ConnectionId, true, VisualTour.Account);
            await tour.SavedFolder(sample.Id);
            var names = ScreensTests.SeedActivity(host, sample.Id, VisualTour.Leaf);
            main = await tour.ActivityWindows(sample.Id, names, "activity");
            if (profile == "dark") await CapturePalettes(sample.Id, names, [Appearance.Palette.Amoled, Appearance.Palette.HighContrast]);
            if (profile == "large") await CapturePalettes(sample.Id, names, [Appearance.Palette.Light, Appearance.Palette.Dark]);
        }
        catch (Exception error) {
            bodyFailure = error;
            throw;
        }
        finally {
            try {
                runner.RunOnMainSync(main.Finish);
                appearance.Select(original);
                using var service = new Intent(ctx, typeof(SyncService));
                if (ctx.StopService(service)) {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
                    await stopped.Task.WaitAsync(timeout.Token);
                    Check.Require(await SyncService.Api.WaitAsync(timeout.Token) == null, "fixture service stopped");
                }
            }
            catch (Exception cleanup) when (bodyFailure != null) {
                // Cleanup failure must not replace the body's failure, so surface both.
                throw new AggregateException(bodyFailure!, cleanup);
            }
        }

        async Task CapturePalettes(string pair, string[] names, Appearance.Palette[] palettes)
        {
            foreach (var palette in palettes) {
                appearance.Select(palette);
                var previous = main;
                main = await UiWait.Opened<Main>(runner, () => {
                    previous.StartActivity(new Intent(previous, typeof(Main)));
                    previous.Finish();
                });
                // Switching night mode can replace the first Main reported by the launch monitor.
                if (profile == "large") await UiWait.Rendered(runner, main, () => {
                    var shell = WindowInspector.GlobalWindowViews.LastOrDefault(v => v.IsShown && v.HasWindowFocus)?.FindViewById(Resource.Id.screen_shell);
                    if (shell == null || ShellNavigationTests.OwningMain(shell) is not {} current || current == previous ||
                        !current.Lifecycle.CurrentState.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed)) return false;
                    var night = palette == Appearance.Palette.Dark ? UiMode.NightYes : UiMode.NightNo;
                    if ((current.Resources!.Configuration!.UiMode & UiMode.NightMask) != night) return false;
                    main = current;
                    return UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == VisualTour.Leaf);
                }, $"{palette} live Home");
                var themed = new VisualTour(runner, main, profile);
                if (profile == "large") await themed.LiveStatus(palette);
                else await themed.ThemedPopups(palette);
                if (palette == Appearance.Palette.HighContrast)
                    main = await themed.ActivityWindows(pair, names, "high-contrast-activity");
            }
        }
    }

    private static async Task<PairDef> SeedAccount(TestHost host)
    {
        await host.Add("samples", "/Samples");
        var sample = host.Definition("samples");
        // TestHost uses the pair ID as the connection key; the account list accepts only provider-format IDs.
        var account = Connections.CreateConnectionId(sample.Id);
        var cloud = host.Accounts[sample.Id];
        host.Accounts[account] = cloud;
        cloud.User.CreateFolder(PathNames.RootedDropboxPath(sample.RemoteRoot, VisualTour.Folder));
        var rules = sample.Rules with { Paused = true, Exclusions = [new(VisualTour.Folder, Kept.Remote)] };
        sample = sample with { ConnectionId = account, Rules = rules };
        await host.Store.Pairs.AcceptRootsAsync(sample, sample.Roots!, rules.FirstSyncs.Single(), default);
        return sample;
    }

    /// <summary>Drives production controls; captures the composited display, including transient windows.</summary>
    private sealed class VisualTour(Instrumentation runner, Main main, string profile)
    {
        internal const string Leaf = "notes.txt";
        internal const string Account = "Sample account";
        internal const string Folder = "Archive";
        // Owner work order: cap a screen at 8 captures and repeat a tenth of each viewport so a row split at a page edge still appears whole.
        private const int MaxPagesPerScreen = 8;
        private const int PageOverlapDivisor = 10;
        private Activity page = main;
        private readonly string output = Path.Combine(main.GetExternalMediaDirs()![0]!.AbsolutePath, "release-visual", profile);
        private static View? Top => WindowInspector.GlobalWindowViews.LastOrDefault(v => v.IsShown);
        // IsShown includes offscreen pager siblings. Use the foreground window and Main's selected body.
        private IEnumerable<View> Views {
            get {
                var root = Top;
                if (root == null) return [];
                View[] roots = root == main.Window!.DecorView
                    ? [main.Page, main.Navigation, main.FindViewById(Resource.Id.screen_bar)!] : [root];
                return roots.SelectMany(UiWait.Tree).Where(v => v.IsShown);
            }
        }
        private View? Text(string label) => Views.OfType<TextView>().FirstOrDefault(v => v.Text == label);
        private View? Id(int id) => Views.FirstOrDefault(v => v.Id == id);
        private View? Named(string label) => Views.FirstOrDefault(v => v.ContentDescription?.Contains(label, StringComparison.OrdinalIgnoreCase) == true || v.TooltipText?.Contains(label, StringComparison.OrdinalIgnoreCase) == true);
        private Task Ready(Func<bool> test, string step) => UiWait.Rendered(runner, page, test, step);
        private void Back() => runner.SendKeyDownUpSync(Keycode.Back);
        private async Task Tap(Func<View?> target, string step)
        {
            await Ready(() => target() != null, step);
            using var rect = new Rect();
            Reveal(target, rect);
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
        private void Reveal(Func<View?> target, Rect rect) =>
            runner.RunOnMainSync(() => { var v = target()!; v.GetDrawingRect(rect); v.RequestRectangleOnScreen(rect, true); });
        private async Task Capture(string name, Func<bool> ready)
        {
            await Ready(ready, name);
            var scroller = Scroller();
            if (scroller != null) ScrollToTop(scroller);
            var shown = await Settled(name, ready);
            try {
                for (int page = 1; ; page++) {
                    Save(shown, page == 1 ? name : $"{name}-{page}");
                    if (scroller == null || !ScrollPage(scroller, PageStep(scroller), out var position)) return;
                    if (page == MaxPagesPerScreen) throw new InvalidOperationException($"{name}: still scrollable after {MaxPagesPerScreen} captures");
                    var previous = shown;
                    shown = await Settled($"{name}-{page + 1}", () => ready() && Offset(scroller) == position, previous);
                    previous.Dispose();
                }
            } finally { shown.Dispose(); }
        }
        // The display shows a frame some time after the view tree that drew it. A capture counts only when two consecutive
        // screenshots match while its state still holds, and a later page only when it also differs from the page before it.
        private Task<Bitmap> Settled(string step, Func<bool> ready, Bitmap? previous = null) => StageLimit.Run<Bitmap>(step, token => {
            Bitmap? last = null;
            try {
                while (true) {
                    token.ThrowIfCancellationRequested();
                    runner.WaitForIdleSync();
                    var shot = runner.UiAutomation!.TakeScreenshot() ?? throw new IOException(step);
                    bool held = false; runner.RunOnMainSync(() => held = ready());
                    if (held && last != null && last.SameAs(shot) && previous?.SameAs(shot) != true) return Task.FromResult(shot);
                    last?.Dispose(); last = null;
                    if (held) last = shot; else shot.Dispose();
                }
            } finally { last?.Dispose(); }
        });
        // Draw only the background, so text and icons cannot obscure the fill at its centre.
        private static int BackgroundPixel(View view)
        {
            using var pixel = Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!)!;
            using var canvas = new Canvas(pixel);
            canvas.Translate(-(view.Width / 2), -(view.Height / 2));
            view.Background!.Draw(canvas);
            return pixel.GetPixel(0, 0);
        }
        // Opens a menu, sheet or dialog from its trigger, captures it on top, then closes it back to the window beneath.
        private async Task CaptureOpened(string name, Func<View?> trigger, Action? inspect = null)
        {
            await Ready(() => trigger() != null, name);
            View? under = null; runner.RunOnMainSync(() => under = Top);
            await Tap(trigger, name);
            await Capture(name, () => Top is {} top && top != under);
            if (inspect != null) runner.RunOnMainSync(inspect);
            Back();
            await Ready(() => Top == under && under?.HasWindowFocus == true, name + " closed");
        }
        // Brings the whole view on screen and captures it only when all of it is inside the visible window.
        private async Task CaptureWhole(string name, Func<View?> target)
        {
            await Ready(() => target() != null, name);
            using var rect = new Rect();
            Reveal(target, rect);
            using var shot = await Settled(name, () => target() is {} v && v.GetGlobalVisibleRect(rect) && rect.Height() == v.Height && rect.Width() == v.Width);
            Save(shot, name);
        }
        // Home cards are children of the page; the period picker sits in the Changes card's header.
        private View? ChangesCard()
        {
            for (View? v = Id(Resource.Id.home_period_picker); v?.Parent is View parent; v = parent) if (parent == main.Page) return v;
            return null;
        }
        // The shell lists each body's page ScrollView as Main.Page's parent, so it is an ancestor rather than a Views descendant.
        // Take the tallest scrollable view (the page or list): a small descendant, such as an overflowing text view, can also report scrolling.
        private View? Scroller()
        {
            View? found = null;
            runner.RunOnMainSync(() => {
                var root = Top;
                if (root == null) return;
                var candidates = root == main.Window!.DecorView && main.Page.Parent is View parent ? Views.Concat([parent]) : Views;
                found = candidates.Where(v => v.IsShown && (v.CanScrollVertically(1) || v.CanScrollVertically(-1))).MaxBy(v => v.Height);
            });
            return found;
        }
        private void ScrollToTop(View scroller) => runner.RunOnMainSync(() => {
            if (scroller is AbsListView list) list.SetSelectionFromTop(0, 0);
            else scroller.ScrollTo(0, 0);
        });
        // A page turn is proved by the scroller's own position moving; a scroller that cannot move has no further page.
        private bool ScrollPage(View scroller, int distance, out (int Row, int Top) position)
        {
            (int Row, int Top) before = default, after = default;
            runner.RunOnMainSync(() => {
                before = Offset(scroller);
                if (scroller is AbsListView list) list.ScrollListBy(distance);
                else scroller.ScrollBy(0, distance);
                after = Offset(scroller);
            });
            position = after;
            return after != before;
        }
        private static (int Row, int Top) Offset(View scroller) =>
            scroller is AbsListView list ? (list.FirstVisiblePosition, list.GetChildAt(0)?.Top ?? 0) : (0, scroller.ScrollY);
        private int PageStep(View scroller)
        {
            int height = 0; runner.RunOnMainSync(() => height = scroller.Height);
            if (height <= 0) throw new InvalidOperationException("scrollable view has no viewport");
            return height - height / PageOverlapDivisor;
        }
        private void Save(Bitmap shot, string name)
        {
            using var file = File.Create(Path.Combine(output, name + ".png"));
            Check.Require(shot.Compress(Bitmap.CompressFormat.Png!, 100, file) && file.Length > 0, name);
        }
        private void RecordFixture()
        {
            Directory.CreateDirectory(output);
            var revision = typeof(Main).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SyncSharkSourceRevision").Value;
            var config = main.Resources!.Configuration!;
            File.WriteAllText(Path.Combine(output, "fixture.txt"), $"revision={revision}\nfixture=visual-fixture\nprofile={profile}\nwidthDp={config.ScreenWidthDp}\ndensityDpi={config.DensityDpi}\nfontScale={config.FontScale}\nnight={(config.UiMode & global::Android.Content.Res.UiMode.NightMask)}\n");
        }
        internal async Task EmptyHome()
        {
            RecordFixture();
            await Capture("home-empty", () => Text(main.GetString(Resource.String.empty_pairs)) is TextView advisory &&
                advisory.Id!=Resource.Id.home_fact_label && Id(Resource.Id.home_health_toggle)!=null);
        }
        internal async Task Run()
        {
            await Ready(() => main.Pairs.Count == 2, "two synthetic pairs");
            await Home();
            await Pairs();
            await Capture("activity", () => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_activity &&
                Id(Resource.Id.activity_filter) != null && Text(ClientText.Get(ClientKey.EffectDeleteRemote)) != null);
            await Tap(() => Id(Resource.Id.activity_filter), "Activity filter");
            await Capture("activity-filter", () => Text(ClientText.Get(ClientKey.ActivityShow)) != null);
            await CaptureOpened("activity-filter-show", () => Text(ClientText.Get(ClientKey.ActivityShow)));
            await CaptureOpened("activity-filter-operation", () => Text(ClientText.Get(ClientKey.ActivityOperation)));
            await FilterKeyboard();
            Back();
            await Tap(() => Id(Resource.Id.activity_filter), "filter to no results");
            await Ready(() => Id(Resource.Id.editor_input) is EditText, "activity search ready");
            runner.RunOnMainSync(() => ((EditText)Id(Resource.Id.editor_input)!).Text="absent-visual-fixture");
            await Tap(() => Text(main.GetString(Resource.String.apply_filters)), "apply empty filter");
            await Capture("activity-filter-empty", () => Text(ClientText.Get(ClientKey.ActivityNoMatch)) is TextView empty &&
                empty.Gravity==GravityFlags.Center && empty.GetCompoundDrawables()[1]!=null);
            await Tap(() => Id(Resource.Id.activity_filter), "reopen filter");
            await Tap(() => Text(ClientText.Get(ClientKey.ClearFilters)), "clear empty filter");
            await CaptureOpened("activity-menu", () => Id(Resource.Id.activity_menu));
            await Tap(() => Text(Leaf), "Activity event");
            await Capture("activity-details", () => Text(ClientText.Get(ClientKey.RelativePath)) != null); Back();
            await Tap(() => Id(Resource.Id.tab_settings), "Settings tab");
            await Capture("settings", () => main.IsSettings && Text(main.GetString(Resource.String.dropbox_accounts)) != null);
            await CaptureOpened("settings-theme", () => Text(ClientText.Get(ClientKey.ThemeChoice)));
            await Tap(() => Named(main.GetString(Resource.String.notices)), "Notices bell");
            await Capture("notices", () => Id(Resource.Id.notice_filter)?.Enabled == true && Text("blocked")!=null &&
                Views.OfType<TextView>().Any(v=>v.Id==Resource.Id.activity_pair && v.Text=="samples") && Id(Resource.Id.notice_bulk)==null);
            await Tap(() => Id(Resource.Id.notice_filter), "Notices filter");
            await Capture("notices-filter", () => Text(ClientText.Get(ClientKey.ActivityAllPairs)) != null);
            await CaptureOpened("notices-pairs", () => Id(Resource.Id.choice_input));
            Back();
            await Tap(() => Named(string.Format(main.GetString(Resource.String.notice_actions_for), "samples")), "root actions");
            await Capture("notice-root-actions", () => Text(main.GetString(Resource.String.keep_roots)) != null && Text(main.GetString(Resource.String.reset_roots)) != null);
            await Tap(() => Text(main.GetString(Resource.String.keep_roots)), "Keep roots");
            await Capture("notice-keep-confirm", () => Text(ClientText.Get(ClientKey.ConfirmKeepRoots)) != null && Id(global::Android.Resource.Id.Button2) != null);
            Back();
            await Ready(() => Id(Resource.Id.notice_filter) != null, "root confirmation dismissed");
            await CaptureOpened("notice-actions", () => Named(string.Format(main.GetString(Resource.String.notice_actions_for), "blocked")));
        }
        private async Task FilterKeyboard()
        {
            // A hardware keyboard on the emulator otherwise suppresses the software keyboard even on a tap.
            const string key = "show_ime_with_hard_keyboard";
            var resolver = main.ContentResolver!;
            var original = Secure.GetString(resolver, key);
            void SetKeyboard(string? value) {
                var automation = runner.UiAutomation!;
                automation.AdoptShellPermissionIdentity(global::Android.Manifest.Permission.WriteSecureSettings);
                try { Check.Require(Secure.PutString(resolver, key, value), key); }
                finally { automation.DropShellPermissionIdentity(); }
            }
            SetKeyboard("1");
            try {
                await Tap(() => Id(Resource.Id.editor_input), "Activity search");
                var ime = WindowInsets.Type.Ime();
                await Capture("activity-filter-keyboard", () => Id(Resource.Id.editor_input) is EditText { HasFocus: true } field &&
                    field.RootWindowInsets is {} insets && insets.IsVisible(ime) && insets.GetInsets(ime).Bottom > 0 && Id(Resource.Id.sheet_actions) != null);
                Back();
                await Ready(() => Id(Resource.Id.editor_input)?.RootWindowInsets?.IsVisible(ime) == false, "keyboard closed");
            } finally { SetKeyboard(original); }
        }
        internal async Task SavedFolder(string id)
        {
            await Tap(() => Id(Resource.Id.notice_close), "close notices");
            await Tap(() => Id(Resource.Id.tab_pairs), "return to Pairs");
            await Ready(() => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "Pairs visible");
            page = await UiWait.Opened<PairActivity>(runner, () => PairActivity.Open(main, id));
            await Tap(() => Views.OfType<ImageButton>().FirstOrDefault(v => v.ContentDescription == Account), "selected account");
            await Capture("account-selector-populated", () => Text(Account) != null && Text(main.GetString(Resource.String.editor_add_account)) != null);
            await Tap(() => Text(Account), Account);
            // The browser title identifies which account owns the displayed children.
            await Tap(() => Named(main.GetString(Resource.String.expand_dropbox)), "open selected account");
            await Capture("account-selected", () => Text(Account) != null && Text(Folder) != null && Id(Resource.Id.folder_new)?.Enabled == true);
            runner.RunOnMainSync(() => {
                var primary = Google.Android.Material.Color.MaterialColors.GetColor(page, Resource.Attribute.colorPrimary, nameof(SavedFolder));
                Check.Require(BackgroundPixel(Id(Resource.Id.folder_save)!) == primary, "Folder Save must be filled");
                Check.Require(Color.GetAlphaComponent(BackgroundPixel(Id(Resource.Id.folder_cancel)!)) == 0, "Folder Cancel must be unfilled");
            });
            await Tap(() => Id(Resource.Id.folder_cancel), "return to editor");
            await Tap(() => Text(ClientText.Get(ClientKey.Exclusions)), "saved rules");
            View? Rule() => Views.OfType<Button>().SingleOrDefault(b => b.Text?.Contains(Folder, StringComparison.Ordinal) == true);
            await CaptureWhole("saved-folder", Rule);
            await Tap(Rule, "saved folder actions");
            await Capture("saved-folder-actions", () => Text(Folder) != null && Text(main.GetString(Resource.String.apply_to_draft)) != null);
            Back();
            await Ready(() => page.HasWindowFocus && Rule() != null, "saved rule restored");
            runner.RunOnMainSync(() => Check.Require(Rule()!.PerformLongClick(), "saved folder history"));
            await Capture("saved-folder-history", () => Text(main.GetString(Resource.String.show_history)) != null);
            Back();
            await Tap(() => Id(Resource.Id.discard_pair), "close sample pair");
            page = main;
            await Ready(() => main.HasWindowFocus, "sample editor closed");
        }
        internal async Task<Main> ActivityWindows(string pair, string[] names, string prefix)
        {
            runner.RunOnMainSync(() => main.ShowChanges(pair, ActivityFilter.Today, RunHistory.Download));
            await Capture(prefix + "-empty", () => Text(ClientText.Get(ClientKey.ActivityNoMatch)) != null);
            await Tap(() => Id(Resource.Id.tab_pairs), "leave empty Activity");
            await Ready(() => main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "Pairs selected");
            runner.RunOnMainSync(() => main.PairHistory(pair));
            ListView? List() => Views.OfType<ListView>().FirstOrDefault(v => v.Adapter is HeaderViewListAdapter { WrappedAdapter: ActivityRows });
            bool Window(int start) => List()?.Adapter is HeaderViewListAdapter { WrappedAdapter: ActivityRows rows } &&
                rows.Count == names.Length - 1 && Enumerable.Range(0, rows.Count).All(i => rows[i].Line.Event.Path == names[i + start]);
            await Ready(() => Window(0) && Text(names[0]) != null, prefix);
            using var newest = await Settled(prefix, () => Window(0) && Text(names[0]) != null);
            Save(newest, prefix + "-long");
            int Size()
            {
                using var state = new Bundle();
                runner.CallActivityOnSaveInstanceState(main, state);
                var history = state.GetBundle("history")!;
                Check.Require(!history.ContainsKey("Reading") && !history.ContainsKey("parentReading"), "Bundle contains a continuation");
                using var parcel = Parcel.Obtain()!;
                parcel.WriteBundle(history);
                return parcel.DataSize();
            }
            int shallow = 0;
            runner.SetInTouchMode(false);
            runner.RunOnMainSync(() => {
                shallow = Size();
                var list = List()!;
                Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
                list.SetSelectionFromTop(names.Length - 2, 0);
            });
            await Ready(() => Window(0) && !List()!.CanScrollVertically(1), "layout alone must not read older rows");
            void Press(Keycode key) => runner.RunOnMainSync(() => {
                using var ev = new KeyEvent(KeyEventActions.Down, key);
                Check.Require(List()!.DispatchKeyEvent(ev), key.ToString());
            });
            Press(Keycode.DpadDown);
            runner.SetInTouchMode(true);
            await Ready(() => Window(1), prefix + " older");
            using var older = await Settled(prefix, () => Window(1));
            Save(older, prefix + "-scrolled");
            (int Row, int Top) anchor = default;
            runner.RunOnMainSync(() => {
                Check.Require(Size() == shallow, "history depth changed saved selection size");
                anchor = Offset(List()!);
                main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
                main.Navigation.SelectedItemId = Resource.Id.tab_activity;
            });
            await Ready(() => Window(1) && Offset(List()!) == anchor, "return to reading position");
            main = await UiWait.Opened<Main>(runner, main.Recreate);
            page = main;
            await Ready(() => Window(1) && Offset(List()!) == anchor, "recreate at the same physical row and offset");
            runner.SetInTouchMode(false);
            runner.RunOnMainSync(() => {
                var list = List()!;
                Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
                list.SetSelectionFromTop(0, 0);
            });
            await Ready(() => Window(1) && !List()!.CanScrollVertically(-1), "newer edge");
            Press(Keycode.DpadUp);
            runner.SetInTouchMode(true);
            await Ready(() => Window(0) && Text(names[1]) != null, "newer window and surviving anchor");
            return main;
        }
        internal async Task ThemedPopups(Appearance.Palette palette)
        {
            var name = palette == Appearance.Palette.Amoled ? "amoled" : "high-contrast";
            await Ready(() => main.HasWindowFocus && Text(Leaf) != null, name);
            // Both palettes paint a black canvas; only High contrast also paints a black raised panel.
            int Role(int attr) => Google.Android.Material.Color.MaterialColors.GetColor(main, attr, name);
            runner.RunOnMainSync(() => Check.Require(Role(Resource.Attribute.colorSurface) == Color.Black.ToArgb() &&
                (Role(Resource.Attribute.colorSurfaceContainerHigh) == Color.Black.ToArgb()) == (palette == Appearance.Palette.HighContrast), name));
            await CaptureOpened(name + "-pair-selector", () => Id(Resource.Id.home_pair_picker));
            runner.RunOnMainSync(() => Check.Require(BackgroundPixel(main.Navigation) ==
                Role(Resource.Attribute.colorSurfaceContainer), name + " navigation fill"));
            await Tap(() => Id(Resource.Id.tab_settings), "Settings tab");
            await CaptureWhole(name + "-theme", () => Id(Resource.Id.account_menu) != null ? Text(main.Appearance.Label(palette)) : null);
            await CaptureOpened(name + "-confirmation", () => Text(main.GetString(Resource.String.empty_bin)),
                () => Check.Require(BackgroundPixel(Id(Resource.Id.design_bottom_sheet)!) == Role(Resource.Attribute.colorSurfaceContainerHigh), name + " confirmation fill"));
            await Tap(() => Named(main.GetString(Resource.String.notices)), "Notices bell");
            await Capture(name + "-notices", () => Id(Resource.Id.notice_filter)?.Enabled == true && Text("blocked") != null);
            runner.RunOnMainSync(() => Check.Require(BackgroundPixel(Id(Resource.Id.design_bottom_sheet)!) ==
                Role(Resource.Attribute.colorSurfaceContainerHigh), name + " notices fill"));
            Back();
            await Ready(() => main.HasWindowFocus, "notices closed");
        }
        internal async Task LiveStatus(Appearance.Palette palette)
        {
            ShellNavigationTests.Pick(runner, () => Id(Resource.Id.home_pair_picker), "pair");
            await Ready(() => Id(Resource.Id.home_pair_picker)?.TooltipText == "pair" && Text(Leaf) != null, "selected Home");
            // Freeze the synthetic reply list, not the host's stored pair or its runner.
            runner.RunOnMainSync(main.Snapshot.Stop);
            var config = main.Resources!.Configuration!;
            Check.Require(config.ScreenWidthDp == 360 && config.FontScale == 1.5f, palette.ToString());
            const string path = "Archive/Reports/Quarter/notes.txt";
            var upload = new PairActivityInfo(PairActivityKind.Upload, Side.Local, Side.Remote, path, path, 12, 3, 9L << 20, 20L << 20) {
                Reason = Core.Contracts.Text.Get(TextKey.ReasonAddRemote) };
            var rename = new PairActivityInfo(PairActivityKind.Move, Side.Remote, Side.Remote, path, "Archive/Reports/Quarter/log.txt") {
                IsFolder = false, Reason = Core.Contracts.Text.Get(TextKey.ReasonChangedLocal) };
            (int Actions, int Next)? idle = null;
            foreach (var activity in new[] { new PairActivityInfo(PairActivityKind.Idle), upload, rename }) {
                HomeActivityCard card = null!;
                runner.RunOnMainSync(() => {
                    var pairs = (List<PairInfo>)main.Pairs;
                    var index = pairs.FindIndex(p => p.Definition.Id == "pair");
                    var definition = pairs[index].Definition;
                    var pair = pairs[index] = pairs[index] with { Running = true, Notices = 0, ObservationAttached = true, Activity = activity,
                        Definition = definition with { Rules = definition.Rules with { Paused = false } } };
                    card = HomeActivityCard.From(activity, pair, DateTimeOffset.UtcNow, main.GetString(Resource.String.this_phone), DeviceWords.Device);
                    main.PairsChanged();
                });
                var name = $"home-selected-{palette}-{(activity == rename ? "rename" : activity.Kind.ToString().ToLowerInvariant())}";
                using var shot = await Settled(name, () => Text(card.Headline) != null && !main.Page.IsLayoutRequested);
                Save(shot, name);
                runner.RunOnMainSync(() => {
                    var actions = (View)Named(main.GetString(Resource.String.sync_now))!.Parent!;
                    var bounds = (actions.Top, main.Page.GetChildAt(0)!.Bottom);
                    idle ??= bounds;
                    Check.Require(bounds == idle && Named(main.GetString(Resource.String.home_pause))?.Parent == actions, name);
                    Check.Require(Text(main.GetString(Resource.String.editor_dropbox_folder)) is TextView { LineCount: > 1 }, name);
                    if (activity.Kind != PairActivityKind.Idle) Check.Require(Text(card.CompactNote!) is TextView item && item.ContentDescription == card.Note &&
                        item.LineCount == 1 && item.Width == ((View)item.Parent!).Width && Text(card.Operation!) != null, name);
                });
            }
        }
        private async Task Home()
        {
            await Capture("home-all", () => Id(Resource.Id.home_pair_picker)?.TooltipText == ClientText.Get(ClientKey.TrayAllPairs) && Text(Leaf) != null);
            await CaptureWhole("home-all-changes", ChangesCard);
            await Tap(() => Id(Resource.Id.home_health_toggle), "collapse health");
            await CaptureWhole("home-health-hidden", () => Named(main.GetString(Resource.String.health_show)));
            await Tap(() => Id(Resource.Id.home_health_toggle), "restore health");
            await Tap(() => Id(Resource.Id.home_pair_picker), "pair selector");
            await Capture("pair-selector", () => Text("samples") != null);
            await Tap(() => Text("pair"), "choose pair");
            await Capture("home-selected", () => Id(Resource.Id.home_pair_picker)?.TooltipText == "pair" && Text(Leaf) != null);
            await CaptureWhole("home-selected-changes", ChangesCard);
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
            page = await UiWait.Opened<PairActivity>(runner, () => Tap(() => Text(edit), edit));
            await Capture("edit-folders", () => Id(Resource.Id.editor_input) != null && Named(main.GetString(Resource.String.expand_dropbox)) != null);
            await Tap(() => Views.OfType<ImageButton>().FirstOrDefault(v => v.TooltipText == ClientText.Get(ClientKey.Account) || v.ContentDescription == "pair"), "account selector");
            await Capture("account-selector", () => Text(main.GetString(Resource.String.editor_add_account)) != null); Back();
            await Ready(() => page.HasWindowFocus && Id(Resource.Id.editor_input) is EditText, "account selector closed");
            runner.RunOnMainSync(() => ((EditText)Id(Resource.Id.editor_input)!).Text = "Updated pair");
            await Tap(() => Id(Resource.Id.tab_activity), "leave edited draft");
            await Capture("confirmation", () => Text(ClientText.Get("DiscardRules")) != null);
            await Tap(() => Text(ClientText.Get("DiscardRules")), "discard fixture edit"); page = main;
        }
    }
}
