using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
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
            await fixture.Store.Pairs.SetPausedAsync([id], true, default);
            var log = ResourceNames.NewId();
            var names = ScreensTests.SeedActivity(fixture, id, logId: log);
            await ScreensTests.RefreshPairs(runner, main);
            await run(log, names);
        }
        finally
        {
            await fixture.Store.Pairs.RemoveAsync(id, default);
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
            await Read(() => ActivityReader.ScrollRequest(memory.Reading.Page!.Next, ActivityRead.Older, 1, memory.Reading.Above));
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

    // A status update leaves the last window of a long history on the page, with the way back to its first rows.
    private static async Task LastWindowStays(Instrumentation runner, Main main, string id, string[] names)
    {
        ListView List() => UiWait.Tree(main.Page).OfType<ListView>().Single(v => v.Adapter is ActivityRows);
        bool Window(int start) => List() is { IsShown: true, IsLayoutRequested: false } list && list.Adapter is ActivityRows rows &&
            rows.Count == names.Length - 1 && Enumerable.Range(0, rows.Count).All(i => rows[i].Line.Event.Path == names[start + i]);
        async Task Move(Keycode key, int edge, int start)
        {
            runner.RunOnMainSync(() => {
                Check.Require(List().RequestFocus(), nameof(View.RequestFocus));
                List().SetSelectionFromTop(edge, 0);
            });
            await UiWait.Rendered(runner, main, () => !List().IsLayoutRequested && !List().CanScrollVertically(key == Keycode.DpadDown ? 1 : -1), "the edge for " + key);
            runner.RunOnMainSync(() => {
                using var press = new KeyEvent(KeyEventActions.Down, key);
                Check.Require(List().DispatchKeyEvent(press), key + " at the edge was not handled");
            });
            await UiWait.Rendered(runner, main, () => Window(start), "the window after " + key);
        }
        runner.SetInTouchMode(false);
        try
        {
            runner.RunOnMainSync(() => main.PairHistory(id));
            await UiWait.Rendered(runner, main, () => Window(0), "the first window");
            await Move(Keycode.DpadDown, names.Length - 2, 1);
            await ScreensTests.RefreshPairs(runner, main);
            await UiWait.Rendered(runner, main, () => Window(1), "the last window after a status update");
            await Move(Keycode.DpadUp, 0, 0);
        }
        finally
        {
            runner.SetInTouchMode(true);
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }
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
                var sheet = Windows().ToArray();
                Check.Require(sheet.OfType<CheckedTextView>().Single(v => v.Text == ClientText.Get(ClientKey.ActivityRuns)).PerformClick(), nameof(ClientKey.ActivityRuns));
                Check.Require(sheet.OfType<Button>().Single(b => b.Text == main.GetString(Resource.String.apply_filters)).PerformClick(), nameof(Resource.String.apply_filters));
            });
            View? row = null;
            await UiWait.Rendered(runner, main, () => !Shows(leaf) && (row = UiWait.Tree(main.Page).FirstOrDefault(v => v is { Clickable: true, IsShown: true } and not ListView &&
                v.FindViewById<TextView>(Resource.Id.row_title)?.Text == ClientText.Get(ClientKey.RunKindRepair) && v.FindViewById<TextView>(Resource.Id.row_pair)?.Text == id)) != null, "the run of " + id);
            runner.RunOnMainSync(() => Check.Require(row!.PerformClick(), nameof(ClientKey.RunKindRepair)));
            UiWait.Rest(runner);
            runner.RunOnMainSync(() => Check.Require(Windows().OfType<Button>().Single(b => b.IsShown && b.Text == ClientText.Get(ClientKey.RunEvents)).PerformClick(), nameof(ClientKey.RunEvents)));
            await UiWait.Rendered(runner, main, () => Rows(id).Any() && main.FindViewById(Resource.Id.activity_filter) == null, "the events of the run of " + id);
        }
        static IEnumerable<View> Windows() => WindowInspector.GlobalWindowViews.Where(root => root.IsShown).SelectMany(UiWait.Tree);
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
