#nullable enable
using Android.App;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>What Home and Activity keep on screen while a pair's history cannot be read or its pair is gone.</summary>
internal static class HistoryMemoryTests
{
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
        await fixture.Add(id, "/Unread");
        try
        {
            await fixture.Store.Pairs.SetPausedAsync([id], true, default);
            var log = ResourceNames.NewId();
            var names = ScreensTests.SeedActivity(fixture, id, logId: log);
            await ScreensTests.RefreshPairs(runner, main);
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
        }
        finally
        {
            await fixture.Store.Pairs.RemoveAsync(id, default);
            fixture.Accounts.Remove(id);
            await ScreensTests.RefreshPairs(runner, main);
        }
    }

    /// <summary>When the log that a shown window continues is gone, the same selection is opened again, and nothing is left to retry.</summary>
    internal static async Task GoneBookmarkOpensAgain(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "pruned";
        await fixture.Add(id, "/Pruned");
        try
        {
            await fixture.Store.Pairs.SetPausedAsync([id], true, default);
            var log = ResourceNames.NewId();
            var names = ScreensTests.SeedActivity(fixture, id, logId: log);
            await ScreensTests.RefreshPairs(runner, main);
            var (since, until) = ActivityFilter.Bounds(DateTime.Today, ActivityFilter.Days(ActivityFilter.SevenDays));
            var open = new ActivityRequest(ActivityRead.Open, new(since, until, ActivityFilter.FileChanges, "", [], []), Pair: id);
            HistoryMemory memory = null!;
            ActivityRequest? sent = null;
            Task Read(Func<ActivityRequest> build) => ScreensTests.OnScreen(runner, async () => sent = await memory.Read(build, default), "history read");
            runner.RunOnMainSync(() => memory = new HistoryMemory());
            await Read(() => open);
            Check.Require(sent == open && memory.Reading.Page.Rows.Length == names.Length - 1 && memory.Reading.Page.OlderAvailable, "the first window of the log");
            File.Delete(new LogFiles().Resolve(fixture.Disk.State, id, log)!);
            await Read(() => ActivityReader.ScrollRequest(memory.Reading.Page.Next, ActivityRead.Older, 1, memory.Reading.Above));
            Check.Require(sent is { Action: ActivityRead.Open, Pair: id } && memory.Reading.Page.Rows.Length == 0 && memory.Reading.Retry == null,
                "a window whose log is gone was not opened again");
        }
        finally
        {
            await fixture.Store.Pairs.RemoveAsync(id, default);
            fixture.Accounts.Remove(id);
            await ScreensTests.RefreshPairs(runner, main);
        }
    }

    /// <summary>Removing the pair chosen in Activity shows all pairs again, not a history that cannot be read.</summary>
    internal static async Task RemovedPairResetsChoice(Instrumentation runner, Main main, TestHost fixture)
    {
        const string id = "chosen", leaf = "chosen.txt";
        await fixture.Add(id, "/Chosen");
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
            ScreensTests.SeedActivity(fixture, id, leaf);
            await ScreensTests.RefreshPairs(runner, main);
            runner.RunOnMainSync(() => main.PairHistory(id));
            Check.Require(Chosen() == id, "the pair is chosen");
            await UiWait.Rendered(runner, main, () => Shows(leaf), "the chosen pair's history");
            await Remove();
            Check.Require(Chosen() == null, "the removed pair stayed chosen");
            await UiWait.Rendered(runner, main, () => !Shows(leaf) &&
                !Shows(ClientText.Get(ClientKey.ActivityReading)) && !Shows(ClientText.Get(ClientKey.ActivityUnreadable)), "all pairs after the removal");
        }
        finally
        {
            if (added) await Remove();
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_home);
        }

        bool Shows(string text) => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == text);
        string? Chosen()
        {
            string? pair = null;
            runner.RunOnMainSync(() => {
                using var state = new global::Android.OS.Bundle();
                runner.CallActivityOnSaveInstanceState(main, state);
                pair = state.GetBundle("history")!.GetString(nameof(HistoryPage.PairId));
            });
            return pair;
        }
    }
}
