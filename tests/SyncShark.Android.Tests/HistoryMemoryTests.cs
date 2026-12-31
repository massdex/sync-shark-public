using Android.App;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>What Home and Activity keep on screen while a pair's history cannot be read or its pair is gone.</summary>
internal static class HistoryMemoryTests
{
    // A paused pair with a history, for as long as the case runs.
    private static async Task WithHistory(Instrumentation runner, Main main, TestHost fixture, string id, string root, Func<string, string[], Task> run)
    {
        await fixture.Add(id, root);
        try
        {
            await StageLimit.Run("the store takes the pause", token => fixture.Store.Pairs.SetPausedAsync([id], true, token));
            var log = ResourceNames.NewId();
            var names = ScreensTests.SeedActivity(fixture, id, logId: log);
            await ScreensTests.RefreshPairs(runner, main);
            await run(log, names);
        }
        finally
        {
            await fixture.Call("pair.remove", new RemovePair(id)); // Through the host, which may have the pair in its own list.
            fixture.Accounts.Remove(id);
            await ScreensTests.RefreshPairs(runner, main);
        }
    }

    /// <summary>A log that cannot be read marks Home as partial, keeps its numbers and rows, and is read again at the next status update.</summary>
    internal static async Task HomeRecovers(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "unread", renamed = "unread again";
        runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        string? Uploads() => main.Page.FindViewById(Resource.Id.home_uploads_row) is {} row
            ? (ListRow.Trailing(row).GetChildAt(0) as TextView)?.Text : null;
        bool Recent(string leaf) => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == leaf);
        await UiWait.Rendered(runner, main, () => long.TryParse(Uploads(), out _), "Home counts before the unreadable pair");
        var before = 0L;
        var said = new List<string>();
        runner.RunOnMainSync(() => {
            before = long.Parse(Uploads()!);
            ((TextView)ListRow.Trailing(main.Page.FindViewById(Resource.Id.home_uploads_row)!).GetChildAt(0)!).AfterTextChanged += (_, e) => said.Add(e.Editable!.ToString()!);
        });
        await WithHistory(runner, main, fixture, id, "/Unread", async (log, names) =>
        {
            var total = (before + names.Length).ToString();
            await UiWait.Rendered(runner, main, () => Uploads() == total && Recent(names[0]), "counts of every pair");
            var counting = ClientText.Get(ClientKey.HomeCounting);
            Check.Require(said.Contains(before + main.GetString(Resource.String.row_separator) + counting) && !said.Contains(counting),
                "the first count of a new pair keeps the sum of the counted ones: " + string.Join(" | ", said));
            var path = new LogFiles().Resolve(fixture.Disk.State, id, log)!;
            var saved = File.ReadAllBytes(path);
            try
            {
                File.WriteAllText(path, "torn\n");
                // Another name makes Home read this pair again.
                await fixture.Store.Pairs.SetNameAsync(id, renamed, default);
                await ScreensTests.RefreshPairs(runner, main);
                var partial = total + main.GetString(Resource.String.row_separator) + ClientText.Get(ClientKey.HomePartial);
                await UiWait.Rendered(runner, main, () => Uploads() == partial && Recent(names[0]), "partial Home keeps its numbers and rows");
            }
            finally { File.WriteAllBytes(path, saved); }
            await ScreensTests.RefreshPairs(runner, main);
            await UiWait.Rendered(runner, main, () => Uploads() == total && Recent(names[0]) && Recent(renamed) &&
                !main.FindViewById(Resource.Id.screen_message)!.IsShown, "Home reads the pair again at a status update");
        });
    }

    /// <summary>When the log that a shown window continues is gone, the same selection is opened again, and nothing is left to retry.</summary>
    internal static async Task GoneBookmarkOpensAgain(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "pruned";
        await WithHistory(runner, main, fixture, id, "/Pruned", async (log, names) =>
        {
            await LastWindowStays(runner, main, id, names);
            await FilterNamesPair(runner, main, fixture, id);
            var (since, until) = ActivityFilter.Bounds(DateTime.Today, ActivityFilter.Days(ActivityFilter.SevenDays));
            var open = new ActivityRequest(ActivityRead.Open, new(since, until, ActivityFilter.FileChanges, "", [], []), Pair: id);
            HistoryMemory memory = null!;
            ActivityRequest? sent = null;
            Task Read(Func<ActivityRequest> build) => ScreensTests.OnScreen(runner, async () => sent = await memory.Read(build, default), "history read");
            runner.RunOnMainSync(() => memory = new HistoryMemory());
            await Read(() => open);
            Check.Require(sent == open && memory.Reading.Page!.Rows.Length == names.Length - 1 && memory.Reading.Page.OlderAvailable, "the first window of the log");
            File.Delete(new LogFiles().Resolve(fixture.Disk.State, id, log)!);
            await Read(() => ActivityClient.ScrollRequest(memory.Reading.Page!.Next, ActivityRead.Older, 1, memory.Reading.Above));
            Check.Require(sent is { Action: ActivityRead.Open, Pair: id } && memory.Reading.Page!.Rows.Length == 0 && memory.Reading.Retry == null,
                "a window whose log is gone was not opened again");
        });
    }

    // The filter button names the chosen pair, also when the pair gets another name while the list is shown.
    private static async Task FilterNamesPair(Instrumentation runner, Main main, TestHost fixture, string id)
    {
        const string renamed = "pruned again";
        var separator = main.GetString(Resource.String.row_separator);
        bool Names(string name) => main.FindViewById(Resource.Id.activity_filter)?.ContentDescription?.StartsWith(
            main.GetString(Resource.String.filters_active) + separator + name + separator, StringComparison.Ordinal) == true;
        try
        {
            runner.RunOnMainSync(() => main.PairHistory(id));
            await UiWait.Rendered(runner, main, () => Names(id), "the filter button names the chosen pair");
            await fixture.Store.Pairs.SetNameAsync(id, renamed, default);
            await ScreensTests.RefreshPairs(runner, main);
            await UiWait.Rendered(runner, main, () => Names(renamed), "the filter button follows the new name");
        }
        finally { runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home); }
    }

    // For use on the main thread, as the next one.
    private static ListView List(Main main) => UiWait.Tree(main.Page).OfType<ListView>().Single(v => v.Adapter is ActivityRows);
    private static bool Window(Main main, string[] names, int start) => List(main) is { IsShown: true, IsLayoutRequested: false } list && list.Adapter is ActivityRows rows &&
        rows.Count == names.Length - 1 && Enumerable.Range(0, rows.Count).All(i => rows[i].Line.Event.Path == names[start + i]);
    private static async Task OpenHistory(Instrumentation runner, Main main, string id, string[] names)
    {
        runner.RunOnMainSync(() => main.PairHistory(id));
        await UiWait.Rendered(runner, main, () => Window(main, names, 0) && List(main).ChildCount > 0, "the first window");
    }
    // Goes to the first or last row of the window and presses the key that asks for the rows beyond it.
    internal static async Task Press(Instrumentation runner, Main main, Keycode key, int edge)
    {
        runner.RunOnMainSync(() => {
            Check.Require(List(main).RequestFocus(), nameof(View.RequestFocus));
            List(main).SetSelectionFromTop(edge, 0);
        });
        await UiWait.Rendered(runner, main, () => !List(main).IsLayoutRequested && !List(main).CanScrollVertically(key == Keycode.DpadDown ? 1 : -1), "the edge for " + key);
        runner.RunOnMainSync(() => {
            using var press = new KeyEvent(KeyEventActions.Down, key);
            Check.Require(List(main).DispatchKeyEvent(press), key + " at the edge was not handled");
        });
    }

    // A status update leaves the last window of a long history on the page, with the way back to its first rows.
    private static async Task LastWindowStays(Instrumentation runner, Main main, string id, string[] names)
    {
        async Task Move(Keycode key, int edge, int start)
        {
            await Press(runner, main, key, edge);
            await UiWait.Rendered(runner, main, () => Window(main, names, start), "the window after " + key);
        }
        runner.SetInTouchMode(false);
        try
        {
            await OpenHistory(runner, main, id, names);
            await Move(Keycode.DpadDown, names.Length - 2, 1);
            await ScreensTests.RefreshPairs(runner, main);
            await UiWait.Rendered(runner, main, () => Window(main, names, 1), "the last window after a status update");
            await Move(Keycode.DpadUp, 0, 0);
        }
        finally
        {
            runner.SetInTouchMode(true);
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }
    }

    /// <summary>On the return to Activity the row that was read stands where it stood. That happens once: after the user has scrolled on, an update leaves the list there. Red when the place is lost, and when an update brings it back.</summary>
    internal static Task PlaceReturnsOnce(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "place", renamed = "place again";
        const int read = 3, further = 8;
        return WithHistory(runner, main, fixture, id, "/Place", async (_, names) =>
        {
            (int First, int Top) Place() => (List(main).FirstVisiblePosition, List(main).GetChildAt(0)!.Top);
            async Task<(int First, int Top)> Scrolled(int row)
            {
                (int First, int Top) place = default;
                runner.RunOnMainSync(() => List(main).SetSelectionFromTop(row, -List(main).GetChildAt(0)!.Height / 2));
                await UiWait.Rendered(runner, main, () => !List(main).IsLayoutRequested && (place = Place()).First == row && place.Top < 0, "the list at row " + row);
                return place;
            }
            try
            {
                await OpenHistory(runner, main, id, names);
                var left = await Scrolled(read);
                (int First, int Top) shown = default;
                runner.RunOnMainSync(() => {
                    var before = List(main);
                    main.Navigation.SelectedItemId = Resource.Id.tab_home;
                    main.Navigation.SelectedItemId = Resource.Id.tab_activity;
                    Check.Require(!ReferenceEquals(before, List(main)), "Setup: the return kept the old list");
                });
                await UiWait.Rendered(runner, main, () => Window(main, names, 0) && List(main).ChildCount > 0, "the window on the return");
                runner.RunOnMainSync(() => shown = Place());
                Check.Require(shown == left, $"The return shows {shown} instead of {left}");
                left = await Scrolled(further);
                await StageLimit.Run("the store takes the name", token => fixture.Store.Pairs.SetNameAsync(id, renamed, token));
                await ScreensTests.RefreshPairs(runner, main);
                await UiWait.Rendered(runner, main, () => Window(main, names, 0) && ((ActivityRows)List(main).Adapter!)[0].PairName == renamed, "the update of the rows");
                runner.RunOnMainSync(() => shown = Place());
                Check.Require(shown == left, $"An update moved the list from {left} to {shown}");
            }
            finally { runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home); }
        });
    }

    /// <summary>When the host is lost Activity shows none of its rows, and when it is back it reads them again without being opened anew. Red when the old rows stay, and when the page stays empty.</summary>
    internal static Task LostHostReturns(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "lost";
        return WithHistory(runner, main, fixture, id, "/Lost", async (_, names) =>
        {
            try
            {
                await OpenHistory(runner, main, id, names);
                // Both in one step: a status of the host between them would bring the pairs back by itself.
                runner.RunOnMainSync(() => {
                    PairInfo[] pairs = [.. main.Pairs];
                    ShellNavigationTests.Serve(main, null);
                    Check.Require(List(main).Adapter!.Count == 0, "The rows of a lost host stayed");
                    var words = UiWait.Tree(main.Page).OfType<TextView>().Where(v => v.IsShown).Select(v => v.Text).ToArray();
                    Check.Require(words.Contains(ClientText.Get(ClientKey.Unavailable)) && words.Contains(ClientText.Get(ClientKey.Retry)) &&
                        !words.Contains(ClientText.Get(ClientKey.ActivityReading)), "Activity kept reading instead of offering Retry");
                    ShellNavigationTests.Serve(main, pairs);
                });
                await UiWait.Rendered(runner, main, () => Window(main, names, 0), "the rows after the host is back");
            }
            finally { runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home); }
        });
    }

    /// <summary>A scroll up that waits while Retry opens the page anew finds itself at the newest rows and reads nothing. Red when it asks with the rows that stood above the old window.</summary>
    internal static Task WaitingScrollTakesTheNewPlace(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "waiting";
        return WithHistory(runner, main, fixture, id, "/Waiting", async (_, names) =>
        {
            HistoryMemory memory = null!;
            runner.RunOnMainSync(() => memory = ShellNavigationTests.History(main).memory);
            var real = memory.Request;
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task opened = Task.CompletedTask;
            int asked = 0;
            runner.SetInTouchMode(false);
            try
            {
                await OpenHistory(runner, main, id, names);
                await Press(runner, main, Keycode.DpadDown, names.Length - 2);
                await UiWait.Rendered(runner, main, () => Window(main, names, 1), "the last window");
                runner.RunOnMainSync(() => {
                    Check.Require(memory.Reading.Above.Count == 1, "Setup: no row stands above the last window");
                    memory.Request = async (method, input, token, progress) => {
                        asked++;
                        await held.Task.WaitAsync(token);
                        return await real(method, input, token, progress);
                    };
                    var next = memory.Reading.Page!.Next;
                    opened = StageLimit.Run("the held history opens", token => memory.Read(() => new(ActivityRead.Open, next.Query, next.Account, next.Pair), token).WaitAsync(token));
                });
                await Press(runner, main, Keycode.DpadUp, 0);
                // Reads follow each other in the order in which they were asked for, so this one ends after the scroll.
                await ScreensTests.OnScreen(runner, () => {
                    var last = StageLimit.Run("the queued scroll finishes", token => memory.Read(() => null, token));
                    held.SetResult();
                    return Task.WhenAll(opened, last);
                }, "the page opened anew and the scroll after it");
                runner.RunOnMainSync(() => Check.Require(asked == 1 && memory.Reading.Above.Count == 0 && memory.Reading.Page!.Rows[0].Line.Event.Path == names[0],
                    $"The scroll asked with its old place: {asked} reads, {memory.Reading.Above.Count} rows above"));
            }
            finally
            {
                held.TrySetResult();
                // The normal way has already awaited opened, so its failure is told there; here it must not replace the first failure.
                try { await opened; } catch { }
                runner.SetInTouchMode(true);
                runner.RunOnMainSync(() => { memory.Request = real; main.Navigation.SelectedItemId = Resource.Id.tab_home; });
            }
        });
    }

    /// <summary>The warning that the working files could not be read goes with the next good page, also when a scroll came between and the page has nothing new, and when no pair works any more; a plain status keeps it. When a page has failed too, Retry stands until the page is read again, also when no pair works any more. Red when the good page is compared with the rows on screen, when a status takes the warning or Retry away, and when the end of the work leaves the one or takes the other. While the working files go on failing, their warning is back after Retry of a failed log has succeeded. Red when their reading does not begin anew. While one log stays marked, another log that grows leaves the running request of the working files alone. Red when each growth begins it anew, and when the page does not hear the growth.</summary>
    internal static Task WarningEndsWithItsFailure(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "working";
        return WithHistory(runner, main, fixture, id, "/Working", async (log, names) =>
        {
            var endpoint = typeof(SyncService).GetField("endpoint", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var own = endpoint.GetValue(null);
            var api = await StageLimit.Run("the running service", token => SyncService.Api.WaitAsync(token));
            // Each request of the page waits for the service that stood here when it was made.
            TaskCompletionSource<global::SyncShark.Host.HostApi?>? held = null;
            bool Shows(ClientKey text) => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == ClientText.Get(text));
            bool Warns(bool retry) => Shows(ClientKey.ActivityUnreadable) && Shows(ClientKey.Retry) == retry;
            void Works(bool running = true) => ShellNavigationTests.Serve(main, [.. main.Pairs.Select(p => p.Definition.Id != id ? p : p with { Running = running, CurrentLog = log, Activity = new(PairActivityKind.Upload) })]);
            // The first request of the work fails, and those after it wait.
            async Task Fails()
            {
                runner.RunOnMainSync(() => {
                    TaskCompletionSource<global::SyncShark.Host.HostApi?> broken = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Works(false);
                    held?.TrySetResult(api);
                    endpoint.SetValue(null, broken);
                    Works();
                    endpoint.SetValue(null, held = new(TaskCreationOptions.RunContinuationsAsynchronously));
                    broken.SetException(new System.ComponentModel.WarningException("no service"));
                });
                await UiWait.Rendered(runner, main, () => Warns(false), "the warning of the working files");
            }
            HistoryMemory memory = null!;
            runner.RunOnMainSync(() => memory = ShellNavigationTests.History(main).memory);
            var real = memory.Request;
            runner.SetInTouchMode(false);
            try
            {
                await OpenHistory(runner, main, id, names);
                runner.RunOnMainSync(() => {
                    // The pages are read by the running service, whatever the working files get.
                    memory.Request = (method, input, token, progress) => {
                        var now = endpoint.GetValue(null);
                        endpoint.SetValue(null, own);
                        try { return real(method, input, token, progress); }
                        finally { endpoint.SetValue(null, now); }
                    };
                    // A closed log is not watched, so only the working files are asked for.
                    ActivityClient.MarkClosed(ref memory.Reading.Page!, id, log, ActivityClient.Position(memory.Reading.Page!, id, log)!.Forward);
                });
                await Fails();
                runner.RunOnMainSync(() => { Works(); Check.Require(Warns(false), "A plain status took the warning away"); });
                // The scroll asks anew, and its own answer comes too late for the place.
                runner.RunOnMainSync(() => memory.Reading.Before = 1);
                await Press(runner, main, Keycode.DpadUp, 0);
                runner.RunOnMainSync(() => {
                    Check.Require(Shows(ClientKey.ActivityUnreadable), "The warning went before a good page");
                    memory.Reading.Before = null;
                    endpoint.SetValue(null, own);
                    held!.SetResult(api);
                });
                await UiWait.Rendered(runner, main, () => !Shows(ClientKey.ActivityUnreadable) && Window(main, names, 0), "a good page ends the warning");
                await Fails();
                TaskCompletionSource<global::SyncShark.Host.HostApi?> before = held!, again = new(TaskCreationOptions.RunContinuationsAsynchronously);
                // Removing Retry is the last change to the list's available height before Paint starts Progress.
                const System.Reflection.BindingFlags fields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                ActivityScreen? Screen() => (ActivityScreen?)typeof(HistoryPage).GetField("screen", fields)?.GetValue(ShellNavigationTests.History(main));
                CancellationTokenSource? Sampling() => Screen() is {} screen ? (CancellationTokenSource?)typeof(ActivityScreen).GetField("sampling", fields)?.GetValue(screen) : null;
                ActivityRequest? initialSelection = null;
                HistoryRow[]? initialDisplay = null;
                string Sample(bool initial = false)
                {
                    if (Screen() is not {} screen || main.Page == null) return "no screen";
                    var list = UiWait.Tree(main.Page).OfType<ListView>().FirstOrDefault(v => v.Adapter is ActivityRows);
                    if (list?.Adapter is not ActivityRows rows) return "no list";
                    var first = list.FirstVisiblePosition;
                    var count = first < rows.Count ? Math.Min(rows.Count - first, list.ChildCount) : 0;
                    var selection = memory.Reading.Above.Count == 0 ? memory.Reading.Page?.Next : null;
                    var display = (HistoryRow[]?)typeof(ActivityScreen).GetField("display", fields)?.GetValue(screen);
                    if (initial) (initialSelection, initialDisplay) = (selection, display);
                    var pair = memory.Pairs.FirstOrDefault(p => p.Definition.Id == id);
                    return $"selection={selection?.Pair}/{selection?.Action}/{selection?.Query.Show} same={selection == initialSelection} " +
                        $"first/count/take/before={first}/{count}/{ScreenHost.PageSize}/{memory.Reading.Before} display={display?.Length} same={display == initialDisplay} " +
                        $"running={pair?.Running} logMatches={pair?.CurrentLog == log} activity={pair?.Activity?.Kind}";
                }
                string? given = null, atFault = null, present = null;
                CancellationTokenSource? prior = null, restarted = null;
                bool? waiting = null;
                var fault = new System.ComponentModel.WarningException("no service");
                FrameLayout? note = null;
                void Removed(object? sender, EventArgs args) => given ??= Sample(initial: true);
                try
                {
                    runner.RunOnMainSync(() => {
                        ActivityClient.MarkFailed(ref memory.Reading.Page!, ref memory.Reading.Retry, id, log);
                        Works();
                        Check.Require(Warns(true), "A log that failed beside the working files has no Retry");
                        prior = Sampling();
                        if (Screen() is {} active) note = (FrameLayout?)typeof(ActivityView).GetField("note", fields)?.GetValue(active);
                        if (note != null) note.ChildViewRemoved += Removed;
                        endpoint.SetValue(null, held = again);
                        UiWait.Tree(main.Page).OfType<Button>().Single(b => b.IsShown && b.Text == ClientText.Get(ClientKey.Retry)).PerformClick();
                    });
                    await UiWait.Rendered(runner, main, () => !Shows(ClientKey.ActivityUnreadable) && Window(main, names, 0), "the failed log read again");
                }
                finally { runner.RunOnMainSync(() => { if (note != null) note.ChildViewRemoved -= Removed; }); }
                runner.RunOnMainSync(() => {
                    endpoint.SetValue(null, held = new(TaskCreationOptions.RunContinuationsAsynchronously));
                    restarted = Sampling();
                    atFault = Sample();
                    // This runtime field is optional. A waiter alone does not identify who asked; the fault stack does.
                    if (typeof(Task).GetField("m_continuationObject", fields) is {} continuations)
                        waiting = continuations.GetValue(again.Task) != null;
                    again.SetException(fault);
                });
                try { await UiWait.Rendered(runner, main, () => Warns(false), "the warning of the working files that still fail"); }
                catch (TimeoutException error)
                {
                    runner.RunOnMainSync(() => present = $"{Sample()} sameSampler={ReferenceEquals(restarted, Sampling())}");
                    // A cancelled waiter may never observe the fault. Its absence from the stack is not proof it never asked.
                    var reached = fault.StackTrace?.Contains(nameof(ActivityProgress), StringComparison.Ordinal);
                    throw new TimeoutException($"{error.Message}; endpoint waiter={waiting?.ToString() ?? "unknown"}, fault reached Progress={reached?.ToString() ?? "unknown"}, " +
                        $"prior cancelled={prior?.IsCancellationRequested}, restarted={restarted != null && restarted != prior}, cancelled={restarted?.IsCancellationRequested}; " +
                        $"before Progress: {given ?? "not observed"}; at fault: {atFault}; at timeout: {present}", error);
                }
                before.TrySetResult(api);
                runner.RunOnMainSync(() => { Works(false); Check.Require(!Shows(ClientKey.ActivityUnreadable), "The warning stands although no pair works"); });
                await Fails();
                runner.RunOnMainSync(() => {
                    memory.Reading.Retry = ShellNavigationTests.History(main).Selection;
                    Works();
                    Check.Require(Warns(true), "A page that failed beside the working files has no Retry");
                    Works(false);
                    Check.Require(Warns(true), "The end of the work took Retry away");
                    endpoint.SetValue(null, own);
                    Works();
                    Check.Require(Warns(true), "A failed page lost its Retry");
                    UiWait.Tree(main.Page).OfType<Button>().Single(b => b.IsShown && b.Text == ClientText.Get(ClientKey.Retry)).PerformClick();
                });
                await UiWait.Rendered(runner, main, () => !Shows(ClientKey.ActivityUnreadable) && Window(main, names, 0), "the page read again");
                const string healthy = "healthy", moving = "moving.txt";
                await WithHistory(runner, main, fixture, healthy, "/Healthy", async (_, _) =>
                {
                    var pause = ScreenHost.Method(CommandKeys.Pause);
                    string[] grown = ["grown-1.txt", "grown-2.txt"];
                    TaskCompletionSource<global::SyncShark.Host.HostApi?> asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var free = new ManualResetEventSlim();
                    bool Seen(string leaf) => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == leaf);
                    bool Read(Func<HistoryRow, bool> row) => List(main).Adapter is ActivityRows rows && Enumerable.Range(0, rows.Count).Any(i => row(rows[i]));
                    try
                    {
                        // The fixture adds a pair to the store alone. Keeping the folders of one gives the host its list of all pairs anew; without it the host tells no working files of these two.
                        await fixture.Call("pair.acceptRoots", new AcceptRoots(healthy, OptionKeys.KeepValue));
                        foreach (var pair in new[] { id, healthy })
                        {
                            await fixture.Call(pause, new SetPaused(false, pair));
                            await fixture.Settle(pair);
                        }
                        await UiWait.Rendered(runner, main, () => main.Pairs.Count(p => p.Definition.Id is id or healthy && p.CurrentLog != null && p.CurrentLog != log) == 2, "both pairs run");
                        runner.RunOnMainSync(() => main.PairHistory(null));
                        await UiWait.Rendered(runner, main, () => Read(row => row.Line.Pair == healthy), "the history of all pairs");
                        fixture.Accounts[id].DuringDownload = free.Wait;
                        fixture.Accounts[id].User.Create("/Working/" + moving, [1, 2]);
                        await UiWait.Rendered(runner, main, () => Seen(moving), "the file that is being downloaded");
                        PairInfo[] busy = [];
                        // The status names a log that nobody writes any more: the page's watch cannot follow it, and the page marks it.
                        runner.RunOnMainSync(() => { busy = [.. main.Pairs]; Works(); });
                        await UiWait.Rendered(runner, main, () => Warns(true), "the marked log");
                        runner.RunOnMainSync(() => {
                            ShellNavigationTests.Serve(main, [.. busy.Select(p => p with { Running = false })]);
                            endpoint.SetValue(null, asked);
                            ShellNavigationTests.Serve(main, busy);
                            endpoint.SetValue(null, held = new(TaskCreationOptions.RunContinuationsAsynchronously));
                        });
                        await UiWait.Rendered(runner, main, () => !Seen(moving) && Warns(true), "the working files are asked for anew");
                        foreach (var leaf in grown)
                        {
                            fixture.Accounts[healthy].User.Create("/Healthy/" + leaf, [1]);
                            await UiWait.Rendered(runner, main, () => {
                                // Once the row is read nothing more is let go: a request for the working files that this growth began anew would wait for good.
                                if (Read(row => row.Line.Pair == healthy && row.Line.Event.Path == leaf)) return Seen(leaf);
                                // Until then the page's watch goes on, also over lines of the log that are no rows.
                                var last = held!;
                                endpoint.SetValue(null, held = new(TaskCreationOptions.RunContinuationsAsynchronously));
                                last.SetResult(api);
                                return false;
                            }, "the page hears and shows " + leaf);
                        }
                        runner.RunOnMainSync(() => {
                            Check.Require(!Seen(moving) && Warns(true), "A log that grew began the request of the working files anew, or took the warning away");
                            endpoint.SetValue(null, own);
                            asked.SetResult(api);
                        });
                        await UiWait.Rendered(runner, main, () => Seen(moving) && grown.All(Seen) && Warns(true), "the working files, the new rows and the warning of the marked log");
                    }
                    finally
                    {
                        endpoint.SetValue(null, own);
                        asked.TrySetResult(api);
                        held?.TrySetResult(api);
                        fixture.Accounts[id].DuringDownload = null;
                        free.Set();
                        foreach (var pair in new[] { id, healthy }) await fixture.Call(pause, new SetPaused(true, pair));
                        foreach (var leaf in grown.Append(moving)) File.Delete(fixture.At(leaf));
                    }
                });
            }
            finally
            {
                endpoint.SetValue(null, own);
                held?.TrySetResult(api); // Whatever else of the app waits for it goes on.
                runner.SetInTouchMode(true);
                runner.RunOnMainSync(() => { memory.Request = real; main.Navigation.SelectedItemId = Resource.Id.tab_home; });
            }
        });
    }

    /// <summary>Removing the pair shown in Activity, by choice or by a run opened from either list, shows all pairs again, not a history that cannot be read.</summary>
    internal static Task RemovedPairResetsChoice(Instrumentation runner, Main main, TestHost fixture)
    {
        const string kept = "kept";
        return WithHistory(runner, main, fixture, kept, "/Kept", async (_, _) =>
        {
            ShellNavigationTests.SeedRun(fixture, kept);
            await RemovedPair(runner, main, fixture, kept, "chosen", true, false);
            await RemovedPair(runner, main, fixture, kept, "runofpair", true, true);
            await RemovedPair(runner, main, fixture, kept, "runofall", false, true);
        });
    }
    private static async Task RemovedPair(Instrumentation runner, Main main, TestHost fixture, string kept, string id, bool chosen, bool opened)
    {
        const string leaf = "chosen.txt";
        await fixture.Add(id, "/" + id);
        var added = true;
        async Task Remove()
        {
            await fixture.Store.Pairs.RemoveAsync(id, default);
            fixture.Accounts.Remove(id);
            added = false;
            await ScreensTests.RefreshPairs(runner, main);
        }
        try
        {
            await fixture.Store.Pairs.SetPausedAsync([id], true, default);
            if (opened) ShellNavigationTests.SeedRun(fixture, id);
            ScreensTests.SeedActivity(fixture, id, opened ? leaf : "folder/" + leaf);
            await ScreensTests.RefreshPairs(runner, main);
            runner.RunOnMainSync(() => main.PairHistory(chosen ? id : null));
            Check.Require(Chosen() == (chosen ? id : null, false), "the pair is chosen: " + id);
            await UiWait.Rendered(runner, main, () => Shows(leaf), "the pair's history: " + id);
            if (opened)
            {
                await OpenRun();
                Check.Require(Chosen() == (chosen ? id : null, true), "the run is open: " + id);
                runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
            }
            else
            {
                var editor = await UiWait.Opened<PairActivity>(runner, () => PairActivity.Open(main, id));
                try
                {
                    await UiWait.Rendered(runner, editor, () => editor.FindViewById(Resource.Id.editor_fields)?.IsShown == true);
                    runner.RunOnMainSync(() => editor.History(id, "folder", true));
                    await UiWait.Rendered(runner, main, () => main.HasWindowFocus && Shows(leaf) &&
                        UiWait.Tree(main.Page).OfType<ListView>().Any(v => v.IsShown && v.Adapter is ActivityRows { Count: 1 }),
                        "only the chosen folder on return to Activity");
                }
                finally { runner.RunOnMainSync(() => { if (!editor.IsFinishing && !editor.IsDestroyed) editor.Finish(); }); }
            }
            await Remove();
            Check.Require(Chosen() == (null, false), "the removed pair stayed: " + id);
            if (opened) runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_activity);
            await UiWait.Rendered(runner, main, () => Rows(kept).Any() && !Rows(id).Any() && !Shows(leaf) && main.FindViewById(Resource.Id.activity_filter)?.IsShown == true &&
                !Shows(ClientText.Get(ClientKey.ActivityReading)) && !Shows(ClientText.Get(ClientKey.ActivityUnreadable)), "all pairs after the removal: " + id);
        }
        finally
        {
            if (added) await Remove();
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }

        IEnumerable<TextView> Rows(string pair) => UiWait.Tree(main.Page).OfType<TextView>().Where(v => v.IsShown && v.Id == Resource.Id.row_pair && v.Text == pair);
        bool Shows(string text) => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == text);
        // The way of a user: only runs in the filters, then the details of the pair's run and its events.
        async Task OpenRun()
        {
            runner.RunOnMainSync(() => Check.Require(main.FindViewById(Resource.Id.activity_filter)!.PerformClick(), nameof(Resource.Id.activity_filter)));
            UiWait.Rest(runner);
            runner.RunOnMainSync(() => {
                var sheet = FarDevice.Windows.ToArray();
                Check.Require(sheet.OfType<CheckedTextView>().Single(v => v.Text == ClientText.Get(ClientKey.ActivityRuns)).PerformClick(), nameof(ClientKey.ActivityRuns));
                Check.Require(sheet.OfType<Button>().Single(b => b.Text == main.GetString(Resource.String.apply_filters)).PerformClick(), nameof(Resource.String.apply_filters));
            });
            View? row = null;
            await UiWait.Rendered(runner, main, () => !Shows(leaf) && (row = UiWait.Tree(main.Page).FirstOrDefault(v => v is { Clickable: true, IsShown: true } and not ListView &&
                v.FindViewById<TextView>(Resource.Id.row_title)?.Text == ClientText.Get(ClientKey.RunKindRepair) && v.FindViewById<TextView>(Resource.Id.row_pair)?.Text == id)) != null, "the run of " + id);
            runner.RunOnMainSync(() => Check.Require(row!.PerformClick(), nameof(ClientKey.RunKindRepair)));
            UiWait.Rest(runner);
            runner.RunOnMainSync(() => Check.Require(FarDevice.Windows.OfType<Button>().Single(b => b.IsShown && b.Text == ClientText.Get(ClientKey.RunEvents)).PerformClick(), nameof(ClientKey.RunEvents)));
            await UiWait.Rendered(runner, main, () => Rows(id).Any() && main.FindViewById(Resource.Id.activity_filter) == null, "the events of the run of " + id);
        }
        (string? Pair, bool Run) Chosen()
        {
            (string?, bool) pair = default;
            runner.RunOnMainSync(() => {
                using var state = new global::Android.OS.Bundle();
                runner.CallActivityOnSaveInstanceState(main, state);
                var history = state.GetBundle("history")!;
                pair = (history.GetString(nameof(HistoryPage.PairId)), history.GetBundle(nameof(HistoryPage.Run)) != null);
            });
            return pair;
        }
    }
}
