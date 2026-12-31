using Android.App;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using Path = System.IO.Path;

namespace SyncShark.Android.Tests;

/// <summary>Drives production controls and captures the composited display, including transient windows.</summary>
internal abstract class VisualCapture(Instrumentation runner, Main main, string profile)
{
    internal const string Leaf = "notes.txt";
    internal const string Account = "Sample account";
    internal const string Folder = "Archive";
    // Every fixture screen ends within 8 captures; one that still scrolls has grown without end. Each page repeats a tenth of
    // the one before it, so a row split at a page edge still appears whole.
    private const int MaxPagesPerScreen = 8;
    private const int PageOverlapDivisor = 10;
    protected readonly Instrumentation runner = runner;
    protected readonly string profile = profile;
    protected Main main = main;
    protected Activity page = main;
    protected readonly string output = Path.Combine(main.GetExternalMediaDirs()![0]!.AbsolutePath, "release-visual", profile);
    protected static View? Top => WindowInspector.GlobalWindowViews.LastOrDefault(v => v.IsShown);
    // IsShown includes offscreen pager siblings. Use the foreground window and Main's selected body.
    protected IEnumerable<View> Views {
        get {
            var root = Top;
            if (root == null) return [];
            View[] roots = root == main.Window!.DecorView
                ? [main.Page, main.Navigation, main.FindViewById(Resource.Id.screen_bar)!] : [root];
            return roots.SelectMany(UiWait.Tree).Where(v => v.IsShown);
        }
    }

    protected View? Text(string label) => Views.OfType<TextView>().FirstOrDefault(v => v.Text == label);
    protected View? Id(int id) => Views.FirstOrDefault(v => v.Id == id);
    protected View? Named(string label) => Views.FirstOrDefault(v => v.ContentDescription?.Contains(label, StringComparison.OrdinalIgnoreCase) == true || v.TooltipText?.Contains(label, StringComparison.OrdinalIgnoreCase) == true);
    protected Task Ready(Func<bool> test, string step) => UiWait.Rendered(runner, page, test, step);
    protected void Back() => runner.SendKeyDownUpSync(Keycode.Back);
    protected async Task Tap(Func<View?> target, string step)
    {
        await Ready(() => target() != null, step);
        using var rect = new Rect();
        Reveal(target, rect);
        UiWait.Rest(runner);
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

    // The view tree scrolls before the display shows it. Returns once Android has submitted a frame drawn after the scroll;
    // the view is drawn again even if it did not move, so the frame always comes.
    private Task Drawn(string step, Func<View?> scrolled) => StageLimit.Run(step + " drawn", token => {
        var submitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.RunOnMainSync(() => {
            var v = scrolled()!;
            v.ViewTreeObserver!.RegisterFrameCommitCallback(new Java.Lang.Runnable(() => submitted.TrySetResult()));
            v.Invalidate();
        });
        return submitted.Task.WaitAsync(token);
    });

    protected async Task Capture(string name, Func<bool> ready)
    {
        await Ready(ready, name);
        var scroller = Scroller();
        if (scroller != null) { ScrollToTop(scroller); await Drawn(name, () => scroller); }
        var shown = await Settled(name, ready);
        try {
            scroller = Scroller();
            for (int page = 1; ; page++) {
                Save(shown, page == 1 ? name : $"{name}-{page}");
                if (scroller == null || !ScrollPage(scroller, PageStep(scroller), out var position)) return;
                if (page == MaxPagesPerScreen) throw new InvalidOperationException($"{name}: still scrollable after {MaxPagesPerScreen} captures");
                await Drawn($"{name}-{page + 1}", () => scroller);
                var previous = shown;
                shown = await Settled($"{name}-{page + 1}", () => ready() && Offset(scroller) == position, previous);
                previous.Dispose();
            }
        } finally { shown.Dispose(); }
    }

    // The display shows a frame some time after the view tree that drew it. A capture counts only when two consecutive
    // screenshots match while its state still holds; after a scroll, Drawn comes first, and a later page counts only when
    // it also differs from the page before it.
    protected Task<Bitmap> Settled(string step, Func<bool> ready, Bitmap? previous = null) => StageLimit.Run<Bitmap>(step, token => {
        Bitmap? last = null;
        try {
            while (true) {
                token.ThrowIfCancellationRequested();
                UiWait.Rest(runner);
                var shot = runner.UiAutomation!.TakeScreenshot() ?? throw new IOException(step);
                bool held = false; runner.RunOnMainSync(() => held = ready());
                if (held && last != null && last.SameAs(shot) && previous?.SameAs(shot) != true) return Task.FromResult(shot);
                last?.Dispose(); last = null;
                if (held) last = shot; else shot.Dispose();
            }
        } finally { last?.Dispose(); }
    });

    // Draw only the background, so text and icons cannot obscure the fill at its centre.
    protected static int BackgroundPixel(View view)
    {
        using var pixel = Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!)!;
        using var canvas = new Canvas(pixel);
        canvas.Translate(-(view.Width / 2), -(view.Height / 2));
        view.Background!.Draw(canvas);
        return pixel.GetPixel(0, 0);
    }

    // Opens a menu, sheet or dialog from its trigger, captures it on top, then closes it back to the window beneath.
    protected async Task CaptureOpened(string name, Func<View?> trigger, Action? inspect = null)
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
    protected async Task CaptureWhole(string name, Func<View?> target)
    {
        await Ready(() => target() != null, name);
        using var rect = new Rect();
        Reveal(target, rect);
        await Drawn(name, target);
        using var shot = await Settled(name, () => target() is {} v && v.GetGlobalVisibleRect(rect) && rect.Height() == v.Height && rect.Width() == v.Width);
        Save(shot, name);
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
            found = candidates.Where(v => v.IsShown && v.Height > 0 && (v.CanScrollVertically(1) || v.CanScrollVertically(-1))).MaxBy(v => v.Height);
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

    protected static (int Row, int Top) Offset(View scroller) =>
        scroller is AbsListView list ? (list.FirstVisiblePosition, list.GetChildAt(0)?.Top ?? 0) : (0, scroller.ScrollY);
    private int PageStep(View scroller)
    {
        int height = 0; runner.RunOnMainSync(() => height = scroller.Height);
        if (height <= 0) throw new InvalidOperationException("scrollable view has no viewport");
        return height - height / PageOverlapDivisor;
    }

    protected void Save(Bitmap shot, string name)
    {
        using var file = File.Create(Path.Combine(output, name + ".png"));
        Check.Require(shot.Compress(Bitmap.CompressFormat.Png!, 100, file) && file.Length > 0, name);
    }
}
