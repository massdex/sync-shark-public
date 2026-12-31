using Android.Views;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>What Home, Pairs, Activity and Notices show of another device, and when they read it.</summary>
internal static class ShownPagesTests
{
    internal static Task Run(ConvergenceTests runner) => ShownDeviceTests.Run(runner, nameof(ShownPagesTests), HomeIsTheDevices, HomeCountsWhatIsHere, OneGroup, OnePairFails, LeftDuringItsRead, RepeatedAnswer, ReadingIsNoArrival, AwaitsItsReport,
        PairsOnlyShow, HiddenActivityReadsOnce, FailedIsReadAgain, FailedScrollIsReadAgain, NothingIsKept, RowsAreRemote, LeftUnderASheet, CopiesOnlyWhatIsShown, NoReport, NoticesOfTheReport, OnePageOfNotices, NewerFormat);

    private static string Partial(FarDevice far, string count) => count + far.Main.GetString(Resource.String.row_separator) + ClientText.Get(ClientKey.HomePartial);

    /// <summary>T4: a pair of the device can have the ID of a pair of this phone. Home shows nothing of the one that was shown before, and both of its reads name the device and its account. The way from Home to Activity keeps the device and the picked pair. Refresh reads what failed again, although the device reports the same, and nothing that was read well. Red when a count stays, when the logs of this phone are read, when a failed read stays or a good one is repeated, and when the way leaves the device.</summary>
    private static async Task HomeIsTheDevices(FarDevice far)
    {
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => long.TryParse(far.UploadCount?.Text, out _), "Home of this phone");
        far.Refuse = _ => new(ApiResult.NotReady);
        far.Do(() => {
            far.Main.Choose(far.Desk);
            Check.Require(far.UploadCount == null && far.Shows(ClientText.Get(ClientKey.LoadingRows)), "Before the first answer: " + far.Texts);
        });
        await far.Arrive();
        far.Do(() => {
            Check.Require(far.UploadCount!.Text == ClientText.Get(ClientKey.Unavailable) && far.Shows("Far pair") && far.Shows("Second pair") && !far.Shows(far.Main.Pairs[0].Definition.Name), "Home after reads that failed: " + far.Texts);
            Check.Require(far.Main.Page.FindViewById(Resource.Id.home_pause)!.Visibility == ViewStates.Gone && far.Main.Page.FindViewById(Resource.Id.home_health_summary) == null, "Home offers what is on this phone");
        });
        far.Refuse = _ => null;
        for (int i = 0; i < 2; i++)
        {
            far.Do(far.Main.Refresh);
            await far.Arrive();
        }
        far.Do(() => {
            Check.Require(far.UploadCount!.Text == "3" && far.Lists.Count == 6 && far.Lists.All(q => q.Account == FarDevice.Account && q.Device == far.Desk.Id) && far.Lines.Count == 3 && far.Lines.All(q => q.Account == FarDevice.Account && q.Device == far.Desk.Id), "The reads of Home: " + string.Join(" | ", far.Lists));
        });
        ShellNavigationTests.Pick(far.Runner, () => far.Main.Page.FindViewById(Resource.Id.home_pair_picker), "Far pair");
        far.Do(() => {
            Check.Require(far.Main.Page.FindViewById(Resource.Id.home_open_recent)!.PerformClick(), nameof(Resource.Id.home_open_recent));
            Check.Require(far.Main.Chosen?.Id == far.Desk.Id && far.History.PairId == far.First && far.Reads[^1].Pair == far.First && far.Reads[^1].Device == far.Desk.Id && far.Follows.Count(f => !f.Token.IsCancellationRequested) == 1, "The link to Activity left the device");
        });
    }

    /// <summary>T5: a list of logs that is not whole still counts, and is marked. Red when its rows are thrown away or shown as all.</summary>
    private static async Task HomeCountsWhatIsHere(FarDevice far)
    {
        far.Refuse = _ => new(ApiResult.Partial, FarDevice.Logs, Refusal: TextKey.DeviceHistoryIncomplete);
        await far.Open(Resource.Id.tab_home);
        far.Do(() => Check.Require(far.UploadCount!.Text == Partial(far, "3") && far.Message.Length == 0, "A list that is not whole: " + far.UploadCount.Text + ", " + far.Message));
    }

    private static List<string> Counted(FarDevice far)
    {
        var said = new List<string>();
        far.Do(() => far.UploadCount!.AfterTextChanged += (_, e) => said.Add(e.Editable!.ToString()!));
        return said;
    }

    /// <summary>T6: one arrival reads each pair once and is shown once, after the last read; the follow waits for it. Red when each pair is shown by itself, and when the numbers go meanwhile.</summary>
    private static async Task OneGroup(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        var said = Counted(far);
        int lists = far.Lists.Count;
        far.Uploads = 2;
        far.Pieces++;
        var held = far.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var arriving = far.Arrive();
        await far.Until(() => far.Lists.Count == lists + 3, "the reads of the arrival");
        far.Do(() => Check.Require(!arriving.IsCompleted && far.UploadCount!.Text == "3" && said.Count == 0, "While the arrival is read: " + string.Join(" | ", said)));
        far.Held = null;
        held.SetResult();
        await arriving;
        far.Do(() => Check.Require(said.SequenceEqual(["6"]) && far.Lists.Count == lists + 3, "The arrival was shown as " + string.Join(" | ", said)));
    }

    /// <summary>T6: a pair that fails keeps its last numbers, is marked, and holds back neither the others nor the next arrival. Refresh reads it alone again. Red when the failure ends the follow or is not told, and when Refresh leaves it or reads the others too.</summary>
    private static async Task OnePairFails(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        var said = Counted(far);
        far.Uploads = 2;
        far.Pieces++;
        far.Refuse = q => q.Pair == FarDevice.Second ? new(ApiResult.NotReady) : null;
        await far.Arrive();
        await far.Until(() => far.Message.Length != 0, "the failure is told");
        far.Do(() => Check.Require(said.SequenceEqual([Partial(far, "5")]) && !far.Follows[^1].Token.IsCancellationRequested, "One pair failed: " + string.Join(" | ", said)));
        far.Refuse = _ => null;
        int lists = far.Lists.Count;
        far.Do(far.Main.Refresh);
        await far.Arrive();
        far.Do(() => Check.Require(far.UploadCount!.Text == "6" && far.Lists.Count == lists + 1 && far.Lists[^1].Pair == FarDevice.Second, "After Refresh: " + far.UploadCount.Text + ", " + (far.Lists.Count - lists) + " reads"));
        far.Uploads = 3;
        far.Pieces++;
        await far.Arrive();
        far.Do(() => Check.Require(far.UploadCount!.Text == "9", "The next arrival: " + far.UploadCount.Text));
    }

    /// <summary>T6: Home that is left while it reads shows nothing any more, and the follow goes on for the next page. Red when the end of the read ends the follow.</summary>
    private static async Task LeftDuringItsRead(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        var said = Counted(far);
        int lists = far.Lists.Count;
        far.Uploads = 2;
        far.Pieces++;
        far.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var arriving = far.Arrive();
        await far.Until(() => far.Lists.Count == lists + 3, "the reads of the arrival");
        far.Tab(Resource.Id.tab_pairs);
        await arriving;
        far.Do(() => Check.Require(said.Count == 0 && far.Follows is [{ Token.IsCancellationRequested: false }], "Home after it was left: " + string.Join(" | ", said) + ", " + far.Asked));
        await far.Arrive(far.Report(FarDevice.Pair(FarDevice.Third)));
        await far.Until(() => far.Shows("Third pair") && !far.Shows("Second pair"), "the next arrival on Pairs");
    }

    /// <summary>T6: the same answer again, to say that the request failed, is told but read by no page; as the first answer of a device it is an arrival. Red when Home reads twice, and when the first answer is taken for a repeated one.</summary>
    private static async Task RepeatedAnswer(FarDevice far)
    {
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Main.Snapshot.Items != null, "the page of this phone");
        far.Do(() => far.Main.Choose(far.Desk));
        await far.Arrive(problem: TextKey.RequestFailed);
        far.Do(() => Check.Require(far.UploadCount!.Text == "3" && far.Lists.Count == 3, "A first answer whose request failed was not read: " + far.Lists.Count));
        far.Pieces++;
        var answer = far.Report();
        await far.Arrive(answer);
        int lists = far.Lists.Count;
        await far.Arrive(answer, TextKey.RequestFailed);
        far.Do(() => Check.Require(far.Lists.Count == lists && lists == 6 && far.Viewed.Problem?.EndsWith(Text.Get(TextKey.RequestFailed), StringComparison.Ordinal) == true && far.Shows(far.Viewed.Problem) && far.Shows(ClientText.Get(ClientKey.Retry)) && far.Viewed.Ask,
            "The same answer again: " + far.Lists.Count + ", " + far.Texts));
    }

    /// <summary>A message that only tells that a reading or a wait begins or ends is read by no page, and what was reported stays, also when the host has only begun to read. Activity says that it reads for as long as the reading goes on. Red when each message is an arrival, and when an empty one takes the report away.</summary>
    private static async Task ReadingIsNoArrival(FarDevice far)
    {
        var here = far.Report();
        await far.Open(Resource.Id.tab_home, here);
        far.Tab(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
        var reading = ClientText.Get(ClientKey.ActivityReading);
        foreach (var tab in new[] { Resource.Id.tab_activity, Resource.Id.tab_home })
        {
            far.Tab(tab);
            await far.Until(() => far.Shows("Far pair"), "the page of the device");
            var before = (0, 0, 0);
            far.Do(() => before = (far.Lists.Count, far.Reads.Count, far.Viewed.Arrivals));
            foreach (var news in new[] { here with { Reading = true }, here with { Reading = true, Busy = true, RetryAtUtc = DateTimeOffset.UnixEpoch }, new(far.Desk, Reading: true), here })
            {
                await far.Arrive(news);
                far.Do(() => Check.Require((far.Lists.Count, far.Reads.Count, far.Viewed.Arrivals) == before && far.Shows("Far pair") && far.Main.Viewed?.Count == 3 &&
                    far.Shows(reading) == (news.Reading && tab == Resource.Id.tab_activity), "After " + news + ": " + far.Texts));
            }
        }
    }

    /// <summary>While the first reading or a wait of it goes on, the page says that and not that the device has not reported; this it says at the end. Red when a missing report is told before the reading has ended, and when the wait is not told.</summary>
    private static async Task AwaitsItsReport(FarDevice far)
    {
        var none = ClientText.Get(ClientKey.DeviceNoReport);
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Main.Snapshot.Items != null, "the page of this phone");
        far.Do(() => far.Main.Choose(far.Desk));
        foreach (var (news, said) in new[] { (new DeviceActivity(far.Desk, Reading: true, Busy: true), ClientText.Format(ClientKey.DeviceWait, "Desk")),
            (new DeviceActivity(far.Desk, Reading: true), ClientText.Get(ClientKey.LoadingRows)), (new DeviceActivity(far.Desk), none) })
        {
            await far.Arrive(news);
            far.Do(() => Check.Require(far.Shows(said) && far.Shows(none) == (said == none), "After " + news + ": " + far.Texts));
        }
    }

    /// <summary>Pairs names the folders and the state of each reported pair and offers only its history, which opens on Activity for that pair of the device. Red when a switch, Add or Repair All is there, or another entry of the menu, and when the entry leaves the device.</summary>
    private static async Task PairsOnlyShow(FarDevice far)
    {
        await far.Open(Resource.Id.tab_pairs, far.Report(FarDevice.Pair(FarDevice.Second)));
        await far.Until(() => far.Shows("Second pair") && far.Shows("Photos") && far.Shows("Pictures") && far.Shows(ClientText.Get(ClientKey.NoOpenNotices)), "the reported pair");
        far.Do(() => {
            Check.Require(!far.Shows(ClientText.Get(ClientKey.SyncAllNow)) && far.Main.FindViewById(Resource.Id.add_pair_fab)!.Visibility == ViewStates.Gone &&
                UiWait.Tree(far.Main.Page).Where(v => v.Id == Resource.Id.pair_switch).All(v => !v.IsShown), "Pairs offers what acts on this phone: " + far.Texts);
            UiWait.Tree(far.Main.Page).First(v => v.Id == Resource.Id.pair_menu && v.IsShown).PerformClick();
        });
        var history = far.Main.GetString(Resource.String.show_history);
        await far.Until(() => FarDevice.Windows.OfType<TextView>().Any(v => v.Text == history && v.HasWindowFocus), "the menu of the pair");
        far.Do(() => {
            var entries = FarDevice.Windows.Where(v => v.HasWindowFocus && v.Id == Resource.Id.row_title).OfType<TextView>().Select(v => v.Text).ToArray();
            Check.Require(entries.SequenceEqual([history]), "The menu of the pair: " + string.Join(" | ", entries));
        });
        far.Tap(history);
        await far.Until(() => far.Main.HasWindowFocus && far.Reads.Count != 0, "the history of the pair");
        far.Do(() => Check.Require(far.Main.Navigation.SelectedItemId == Resource.Id.tab_activity && far.Main.Chosen?.Id == far.Desk.Id && far.History.PairId == FarDevice.Second &&
            far.Reads[^1].Pair == FarDevice.Second && far.Reads[^1].Device == far.Desk.Id, "The link of the pair: " + far.Reads[^1]));
        far.Tab(Resource.Id.tab_pairs);
        await far.Arrive(far.Report() with { Report = [] });
        far.Do(() => Check.Require(far.Shows(ClientText.Get(ClientKey.EmptyPairs)) && !far.Shows(ClientText.Get(ClientKey.AddPair)), "A device without pairs: " + far.Texts));
        far.Do(() => far.Main.Choose(null));
        far.Do(() => Check.Require(far.Main.FindViewById(Resource.Id.add_pair_fab)!.Visibility == ViewStates.Visible && far.Shows(ClientText.Get(ClientKey.SyncAllNow)), "This phone lost its actions"));
    }

    /// <summary>T7: what arrives while Activity is hidden is read once when it is shown; older rows on screen stay without a read. Red when the hidden page reads, when it misses the arrivals, and when older rows go.</summary>
    private static async Task HiddenActivityReadsOnce(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
        far.Tab(Resource.Id.tab_pairs);
        int reads = far.Reads.Count;
        far.Newest = "newer.txt";
        for (int i = 0; i < 2; i++)
        {
            far.Pieces++;
            await far.Arrive();
        }
        far.Do(() => Check.Require(far.Reads.Count == reads, "The hidden page read"));
        far.Tab(Resource.Id.tab_activity);
        await far.Until(() => far.Shows("newer.txt"), "what arrived meanwhile");
        far.Do(() => {
            Check.Require(far.Reads.Count == reads + 1, "The page read " + (far.Reads.Count - reads) + " times");
            far.History.memory.Reading.Above.Add(new(far.First, FarDevice.Log, 1, 2));
        });
        far.Pieces++;
        await far.Arrive();
        far.Do(() => {
            Check.Require(far.Reads.Count == reads + 1, "An arrival took the older rows away");
            far.History.memory.Reading.Above.Clear();
        });
        // A read that ends with its page is made when the page is shown again.
        far.Pieces++;
        far.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var arriving = far.Arrive();
        await far.Until(() => far.Reads.Count == reads + 2, "the read of an arrival");
        far.Tab(Resource.Id.tab_pairs);
        await arriving;
        far.Held = null;
        far.Newest = "newest.txt";
        far.Tab(Resource.Id.tab_activity);
        await far.Until(() => far.Shows("newest.txt"), "the arrival whose read was cut off");
    }

    /// <summary>Refresh reads again what Activity could not read, although the device reports the same, and not a page that was read well. A sheet of notices that was opened without the host is filled when the host is back. Red when the failure stays, and when the good page is read twice.</summary>
    private static async Task FailedIsReadAgain(FarDevice far)
    {
        var unreadable = ClientText.Get(ClientKey.ActivityUnreadable);
        await far.Open(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
        int reads = far.Reads.Count;
        far.Do(far.Main.Refresh);
        await far.Arrive();
        far.Do(() => {
            Check.Require(far.Reads.Count == reads, "A page that was read well was read again");
            far.History.memory.Reading.Retry = far.History.Selection;
            far.Main.Refresh();
            Check.Require(far.Shows(unreadable), "Setup: the page has not failed: " + far.Texts);
        });
        await far.Arrive();
        await far.Until(() => far.Reads.Count == reads + 1 && far.Shows(FarDevice.Leaf) && !far.Shows(unreadable), "the page read again");
        await far.Arrive(far.Report(FarDevice.Pair(far.First, 1, new DeviceNotice("a/first.txt", nameof(TextKey.FailLocalInUse)))));
        Notices sheet = null!;
        far.Do(() => {
            PairInfo[] pairs = [.. far.Main.Pairs];
            ShellNavigationTests.Serve(far.Main, null);
            sheet = new Notices(far.Main);
            far.Main.Run(sheet.Show);
            var said = sheet.Sheet.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text;
            Check.Require(said == ClientText.Get(ClientKey.NoticeUnreadable), "Notices without the host: " + said);
            ShellNavigationTests.Serve(far.Main, pairs);
        });
        await far.Until(() => UiWait.Tree(sheet.Sheet).OfType<TextView>().Any(v => v.IsShown && v.Text == "first.txt"), "the notices once the host is back");
    }

    /// <summary>When the first way to older rows has failed, Refresh asks for these again, although the device reports the same. Red when the newest rows are opened in their place.</summary>
    private static async Task FailedScrollIsReadAgain(FarDevice far)
    {
        const string older = "older.txt";
        var unreadable = ClientText.Get(ClientKey.ActivityUnreadable);
        far.Older = older;
        await far.Open(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
        far.Unread = true;
        far.Runner.SetInTouchMode(false);
        try { await HistoryMemoryTests.Press(far.Runner, far.Main, Keycode.DpadDown, far.Desk.Pairs.Count - 1); }
        finally { far.Runner.SetInTouchMode(true); }
        await far.Until(() => far.Shows(unreadable) && far.Shows(ClientText.Get(ClientKey.Retry)) && far.Shows(FarDevice.Leaf), "the failure of the older rows");
        far.Unread = false;
        int reads = far.Reads.Count;
        far.Do(far.Main.Refresh);
        await far.Arrive();
        await far.Until(() => far.Shows(older) && !far.Shows(FarDevice.Leaf) && !far.Shows(unreadable), "the older rows after Refresh");
        far.Do(() => Check.Require(far.Reads.Count == reads + 1 && far.Reads[^1].Action == ActivityRead.Older, "Refresh read " + (far.Reads.Count - reads) + " times, last " + far.Reads[^1].Action));
    }

    /// <summary>T7: another source takes the pair, day and opened run of the one before with it at once, also when the first one is chosen again before Activity is shown. Red when only the present device is compared with the one the page was read for.</summary>
    private static async Task NothingIsKept(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the old Activity rows");
        View activity = null!, pairs = null!, home = null!;
        far.Do(() => activity = far.Main.Page);
        far.Tab(Resource.Id.tab_pairs);
        await far.Until(() => far.Shows("Far pair"), "the old Pairs rows");
        far.Do(() => pairs = far.Main.Page);
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Shows("Far pair"), "the old Home rows");
        far.Do(() => {
            var reads = far.Reads.Count;
            far.Main.Choose(null);
            home = far.Main.Page;
            Check.Require(!activity.IsShown && !pairs.IsShown && far.Reads.Count == reads, "A swipe can show the old Activity or Pairs");
        });
        far.Tab(Resource.Id.tab_pairs);
        await far.Until(() => far.Shows(ClientText.Get(ClientKey.SyncAllNow)), "the local Pairs page");
        far.Do(() => {
            var lists = far.Lists.Count;
            far.Main.Choose(far.Desk);
            Check.Require(!home.IsShown && far.Lists.Count == lists, "A swipe can show the old Home or read it early");
        });
        await far.Arrive();
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Shows("Far pair"), "Home after the choice");
        far.Tab(Resource.Id.tab_activity);
        foreach (var (name, way) in new (string, Action)[] {
            ("another device and back", () => { far.Main.Choose(far.Twin); far.Main.Choose(far.Desk); }),
            ("this phone and back", () => { far.Main.Choose(null); far.Main.Choose(far.Desk); }),
            ("disconnected and chosen again", () => { far.Main.Disconnected(FarDevice.Account); far.Main.Choose(far.Desk); }) })
        {
            await far.Until(() => far.Shows(FarDevice.Leaf), "the rows before " + name);
            int reads = 0;
            far.Do(() => {
                far.History.SelectPair(far.First);
                far.History.LastDay = DateTime.Today.AddDays(-1);
                far.History.DrillDown(new RunLine(1, far.First, FarDevice.Log, DateTimeOffset.Now, new(RunEventKind.Stage, "", "", "", "")) { RecordStart = 0, RecordEnd = 1 },
                    new(RunHistory.Repair, LogLine.Requested, DateTimeOffset.Now, RunHistory.Completed));
                Check.Require(far.Reads[^1] is { DetailLog: FarDevice.Log } detail && detail.Device == far.Desk.Id, "The events of the run: " + far.Reads[^1]);
                far.Main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
                reads = far.Reads.Count;
                way();
                Check.Require(far.Reads.Count == reads && far.History is { PairId: null, LastDay: null, HasDetail: false } && far.History.memory.Reading.Page == null, name + " kept something");
                far.Main.Navigation.SelectedItemId = Resource.Id.tab_activity;
            });
            // A read of this phone that the way began can still be ending; the new one follows it.
            await far.Until(() => far.Reads.Count > reads, "the read after " + name);
            far.Do(() => Check.Require(far.Reads.Count == reads + 1 && far.Reads[^1] is { Pair: null, DetailLog: null }, name + ": " + far.Reads[^1]));
        }
    }

    /// <summary>A row speaks in the words of its device, opens no pair of this phone and names no place of it, although a pair here has the same ID. Red when this phone's words or places are used.</summary>
    private static async Task RowsAreRemote(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
        far.Do(() => {
            var said = UiWait.Tree(far.Main.Page).OfType<TextView>().First(v => v.IsShown && v.Id == Resource.Id.row_detail).Text;
            Check.Require(said == RunLineText.Subtitle(far.History.memory.Reading.Page!.Rows[0].Line, null, FarDevice.Word, FarDevice.Bin) && said!.Contains(FarDevice.Word, StringComparison.Ordinal) && said.Contains(FarDevice.Bin, StringComparison.Ordinal), "The row says: " + said);
            UiWait.Tree(far.Main.Page).First(v => v.IsShown && v.Id == Resource.Id.activity_menu).PerformClick();
        });
        var copy = ClientText.Get(ClientKey.CopyRelativePath);
        await far.Until(() => FarDevice.Windows.OfType<TextView>().Any(v => v.Text == copy && v.HasWindowFocus), "the menu of the row");
        far.Do(() => Check.Require(!FarDevice.Windows.OfType<TextView>().Any(v => v.Text == ClientText.Get(ClientKey.OpenCurrentPair)), "The row opens a pair of this phone"));
        await ScreensTests.CloseLeft(far.Runner, far.Main);
        far.Empty = true;
        far.Pieces++;
        await far.Arrive();
        await far.Until(() => far.Shows(ClientText.Get(ClientKey.DeviceNoMatch)) && !far.Shows(ClientText.Get(ClientKey.EmptyFileChangesToday)), "an empty list of the device");
    }

    /// <summary>A sheet or menu that is still open when its device is left, here because the account is gone, does nothing any more: a pair of this phone can have the same ID. Red for each one that opens a run, a pair or a filter of the device on this phone.</summary>
    private static async Task LeftUnderASheet(FarDevice far)
    {
        far.Ran = new(RunHistory.Repair, LogLine.Requested, DateTimeOffset.Now, RunHistory.Completed);
        View InPage(int id) => UiWait.Tree(far.Main.Page).First(v => v.IsShown && v.Id == id);
        string events = ClientText.Get(ClientKey.RunEvents);
        foreach (var (name, tab, open, label) in new (string, int, Action, string)[] {
            ("the menu of a run", Resource.Id.tab_activity, () => InPage(Resource.Id.activity_menu).PerformClick(), events),
            ("the details of a run", Resource.Id.tab_activity, () => {
                var row = InPage(Resource.Id.row_title);
                while (!row.Clickable) row = (View)row.Parent!;
                row.PerformClick();
            }, events),
            ("the filter", Resource.Id.tab_activity, () => { far.History.SelectPair(FarDevice.Second); far.History.Filters(); }, far.Main.GetString(Resource.String.apply_filters)),
            ("the menu of a pair", Resource.Id.tab_pairs, () => InPage(Resource.Id.pair_menu).PerformClick(), far.Main.GetString(Resource.String.show_history)) })
        {
            await far.Open(tab);
            await far.Until(() => far.Shows("Far pair"), "the device before " + name);
            far.Do(open);
            await far.Until(() => FarDevice.Offers(label), name);
            far.Do(() => far.Follows[^1].End.SetResult(new(ApiResult.Absent, Refusal: TextKey.AccountMissing)));
            await far.Until(() => far.Main.Chosen == null, "this phone behind " + name);
            far.Tap(label);
            await far.Until(() => far.Main.HasWindowFocus, name + " is closed");
            far.Do(() => Check.Require(far.Main.Navigation.SelectedItemId == tab && far.History is { PairId: null, HasDetail: false }, name + " acted on this phone: " + far.History.PairId));
        }
    }

    /// <summary>The menu of a file copies its path while its device is shown, and nothing once the device is gone. Red when the path of a device that is not shown any more takes the place of what was copied last.</summary>
    private static async Task CopiesOnlyWhatIsShown(FarDevice far)
    {
        const string kept = "copied before";
        var copy = ClientText.Get(ClientKey.CopyRelativePath);
        ClipboardManager Board() => (ClipboardManager)far.Main.GetSystemService(Context.ClipboardService)!;
        foreach (var gone in new[] { false, true })
        {
            await far.Open(Resource.Id.tab_activity);
            await far.Until(() => far.Shows(FarDevice.Leaf), "the rows of the device");
            far.Do(() => {
                Board().PrimaryClip = ClipData.NewPlainText("", kept);
                UiWait.Tree(far.Main.Page).First(v => v.IsShown && v.Id == Resource.Id.activity_menu).PerformClick();
            });
            await far.Until(() => FarDevice.Offers(copy), "the menu of the file");
            if (gone)
            {
                far.Do(() => far.Follows[^1].End.SetResult(new(ApiResult.Absent, Refusal: TextKey.AccountMissing)));
                await far.Until(() => far.Main.Chosen == null, "this phone behind the menu");
            }
            far.Tap(copy);
            await far.Until(() => far.Main.HasWindowFocus, "the menu is closed");
            far.Do(() => {
                var clip = Board().PrimaryClip?.GetItemAt(0)?.Text;
                Check.Require(clip == (gone ? kept : FarDevice.Leaf), "The clipboard " + (gone ? "after the device is gone: " : "while the device is shown: ") + clip);
                far.Main.Choose(null);
            });
        }
    }

    private static string? Badge(FarDevice far) => far.Main.FindViewById<TextView>(Resource.Id.notice_count) is { Visibility: ViewStates.Visible } badge ? badge.Text : null;

    /// <summary>T8: a device that has not reported says so, never 0; totals that no number can hold are not known. Red when either looks like a device without notices or pairs.</summary>
    private static async Task NoReport(FarDevice far)
    {
        var none = ClientText.Get(ClientKey.DeviceNoReport);
        await far.Open(Resource.Id.tab_home, new(far.Desk));
        foreach (var tab in new[] { Resource.Id.tab_home, Resource.Id.tab_pairs })
        {
            far.Tab(tab);
            await far.Until(() => far.Shows(none) && Badge(far) == null && far.UploadCount == null && !far.Shows(ClientText.Get(ClientKey.EmptyPairs)), "a device without a report");
        }
        await far.Arrive(far.Report(FarDevice.Pair(far.First, long.MaxValue), FarDevice.Pair(FarDevice.Second, 1)));
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => Badge(far) == null && far.Main.Page.FindViewById<Google.Android.Material.Button.MaterialButton>(Resource.Id.home_notices) is { Icon: not null, Text: null or "", Enabled: false } bell &&
            bell.ContentDescription == string.Format(far.Main.GetString(Resource.String.pair_action), ClientText.Get(ClientKey.Notices), ClientText.Get(ClientKey.UnknownCount)), "totals that are too large");
        await far.Arrive(far.Report(FarDevice.Pair(far.First, 3), FarDevice.Pair(FarDevice.Second, 4)));
        await far.Until(() => Badge(far) == "7", "the number of the reported notices");
    }

    /// <summary>T9: the sheet lists the notices that the report holds, in words without gaps, and says how many of all these are; no action is offered. An arrival with the same number and time but another path is shown. Red when the last row goes with the rows, when root changes offer their choices, and when the arrival is compared by number or time.</summary>
    private static async Task NoticesOfTheReport(FarDevice far)
    {
        DeviceNotice[] three = [new(null, nameof(TextKey.FailRootChanged)), new("a/first.txt", nameof(TextKey.FailLocalInUse)), new("odd.txt", "NoSuchReason")];
        await far.Open(Resource.Id.tab_home, far.Report(FarDevice.Pair(far.First, 7, three)));
        Notices sheet = null!;
        await ScreensTests.OnScreen(far.Runner, () => (sheet = new Notices(far.Main)).Show(), "the notices of the device");
        IEnumerable<TextView> Texts() => UiWait.Tree(sheet.Sheet).OfType<TextView>().Where(v => v.IsShown);
        bool Says(string text) => Texts().Any(v => v.Text == text);
        string First(int shown) => ClientText.Format(ClientKey.DevicePreview, shown, 7);
        await far.Until(() => Says(First(3)) && Says("first.txt"), "the first notices");
        far.Do(() => {
            Check.Require(!Texts().Any(v => v.Text!.Contains('{')), "A text has a gap: " + string.Join(" | ", Texts().Select(v => v.Text)));
            Check.Require(UiWait.Tree(sheet.Sheet).Where(v => v.Id == Resource.Id.activity_menu || v.Id == Resource.Id.notice_bulk || v.Id == Resource.Id.notice_next).All(v => !v.IsShown), "The sheet offers an action or another page");
        });
        await far.Arrive(far.Report(FarDevice.Pair(far.First, 7, [three[0], new("a/second.txt", nameof(TextKey.FailLocalInUse)), three[2]])));
        await far.Until(() => Says("second.txt") && !Says("first.txt"), "another path behind the same number");
        await far.Arrive(far.Report(FarDevice.Pair(far.First, 7)));
        await far.Until(() => Says(First(0)) && !Says(ClientText.Get(ClientKey.EmptyNotices)), "a report without room for its notices");
        await far.Arrive(new(far.Desk));
        await far.Until(() => Says(ClientText.Get(ClientKey.DeviceNoReport)) && !Says(First(0)), "a report that is gone");
        far.Do(() => {
            far.Main.Choose(far.Twin);
            Check.Require(!sheet.overlay.IsShowing, "The sheet of the device before stays open");
        });
        await far.Until(() => far.Main.HasWindowFocus, "the page of the second device");
    }

    /// <summary>All notices that a report holds stand on one page, however many the first pair has. Red when a full page offers a next one, which can be empty.</summary>
    private static async Task OnePageOfNotices(FarDevice far)
    {
        DeviceNotice[] full = [.. Enumerable.Range(0, ScreenHost.PageSize).Select(i => new DeviceNotice($"a/{i}.txt", nameof(TextKey.FailLocalInUse)))];
        await far.Open(Resource.Id.tab_home, far.Report(FarDevice.Pair(far.First, full.Length, full), FarDevice.Pair(FarDevice.Second)));
        Notices sheet = null!;
        await ScreensTests.OnScreen(far.Runner, () => (sheet = new Notices(far.Main)).Show(), "the notices of the device");
        // The last row says how many there are.
        void Holds(int rows) => far.Do(() => {
            int shown = sheet.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.Count;
            Check.Require(shown == rows + 1 && sheet.overlay.FindViewById(Resource.Id.notice_next)!.Visibility == ViewStates.Gone, "The page of notices has " + shown + " rows, or offers a next one");
        });
        Holds(full.Length);
        await far.Arrive(far.Report(FarDevice.Pair(far.First, full.Length, full), FarDevice.Pair(FarDevice.Second), FarDevice.Pair(FarDevice.Third, 1, new DeviceNotice("last.txt", nameof(TextKey.FailLocalInUse)))));
        Holds(full.Length + 1);
    }

    /// <summary>A device with a newer format shows the word to update in place of its rows, and the button by which another one is chosen. Red when its rows, its folder or Retry stay.</summary>
    private static async Task NewerFormat(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        await far.Arrive(problem: TextKey.DeviceFormatNewer);
        foreach (var tab in new[] { Resource.Id.tab_home, Resource.Id.tab_pairs, Resource.Id.tab_activity })
        {
            far.Tab(tab);
            await far.Until(() => far.Shows(Text.Get(TextKey.DeviceFormatNewer)) && !far.Shows(ClientText.Get(ClientKey.Retry)) && !far.Shows("Far pair") && !far.Shows(FarDevice.Leaf) &&
                far.Main.FindViewById(Resource.Id.device_action)?.ContentDescription is { } name && !name.Contains(far.Desk.Id, StringComparison.Ordinal), "the word to update");
        }
    }
}
