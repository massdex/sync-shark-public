using Android.App;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using Google.Android.Material.AppBar;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>How another device is chosen, followed and left again, and what then may act on this phone.</summary>
internal static class ShownDeviceTests
{
    /// <summary>Runs every case on a Main of its own, which must be the only one of its task.</summary>
    internal static Task Run(ConvergenceTests runner) => Run(runner, nameof(ShownDeviceTests), ChangesNothingHere, WaitedForTheService, ChosenInTheSheet, OneFollow, EndsUnseen, AsksAgain, EndedFollowIsSilent, ButtonNamesIt, ReturnsWithTheEditor,
        LeavesWithItsAccount, TellsAfterTheReturn, ToldWhereItBegan, ToldWithoutItsSheet, AsksNothingLate, Turned, StartsHere);

    internal static async Task Run(ConvergenceTests runner, string name, params Func<FarDevice, Task>[] cases)
    {
        using var intent = new Intent(runner.TargetContext!, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        Main main = null!;
        try
        {
            await runner.Run("Main for " + name, async () => {
                main = UiWait.Start<Main>(runner, intent);
                await UiWait.Rendered(runner, main, () => main.HasWindowFocus && main.Pairs.Count != 0, "the first status");
            }, () => ScreensTests.CloseLeft(runner, main), cases.Select<Func<FarDevice, Task>, (string, Func<Task>)>(check =>
                (name + " " + check.Method.Name, async () => {
                    var far = new FarDevice(runner, main);
                    try { await check(far); }
                    finally { main = far.Main; far.End(); }
                })).ToArray());
        }
        finally { runner.RunOnMainSync(() => main?.Finish()); }
    }

    /// <summary>T1: a method that changes something does not reach the host while a page shows another device, also when it was bound before; a read does, and on Files both do. Red when one of the two ways is open, and when Files is closed.</summary>
    private static async Task ChangesNothingHere(FarDevice far)
    {
        var pause = ScreenHost.Method(CommandKeys.Pause);
        var input = new SetPaused(true, "no-such-pair", null);
        Func<SetPaused, Task<ApiResult>> bound = null!;
        far.Do(() => bound = far.Real.Bind<SetPaused>(pause));
        await far.Open(Resource.Id.tab_home);
        async Task<(string Asked, string Bound, bool Read)> Sent()
        {
            (string, string, bool) sent = default;
            await ScreensTests.OnScreen(far.Runner, async () => sent = ((await far.Real.Request(pause, input)).Status, (await bound(input)).Status,
                (await far.Real.Request(ScreenHost.Method(CommandKeys.Status), new Empty())).IsOk()), "requests of the page");
            return sent;
        }
        foreach (var tab in new[] { Resource.Id.tab_home, Resource.Id.tab_pairs, Resource.Id.tab_activity })
        {
            far.Tab(tab);
            Check.Require(await Sent() is (ApiResult.Stale, ApiResult.Stale, true), "A page of another device sent a change, or could not read");
        }
        far.Tab(Resource.Id.tab_files);
        var files = await Sent();
        Check.Require(files.Asked != ApiResult.Stale && files.Bound != ApiResult.Stale && files.Read, "Files is closed while another device is chosen: " + files);
    }

    /// <summary>T1: a change that was sent on this phone's page and still waits for the service is not made once another device is shown. Red when the page is looked at only before the wait.</summary>
    private static async Task WaitedForTheService(FarDevice far)
    {
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Main.Snapshot.Items != null, "the page of this phone");
        var endpoint = typeof(SyncService).GetField("endpoint", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var opening = new TaskCompletionSource<global::SyncShark.Host.HostApi?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = SyncService.Api;
        Task<ApiResult> sent = null!;
        far.Do(() => {
            var own = endpoint.GetValue(null);
            endpoint.SetValue(null, opening);
            try { sent = far.Real.Request(ScreenHost.Method(CommandKeys.Pause), new SetPaused(true, "no-such-pair", null)); }
            finally { endpoint.SetValue(null, own); }
            Check.Require(!sent.IsCompleted, "The change did not wait for the service");
            far.Main.Choose(far.Desk);
        });
        opening.SetResult(await StageLimit.Run("the running service", token => running.WaitAsync(token)));
        var answer = await StageLimit.Run("the end of the change", token => sent.WaitAsync(token));
        Check.Require(answer.Status == ApiResult.Stale, "The change was made while another device was shown: " + answer.Status);
    }

    /// <summary>T2: only opening the choice lists the devices, once; a pick follows with one request that asks. Red when the button lists by itself, when a pick asks twice, and when Refresh is offered for this phone.</summary>
    private static async Task ChosenInTheSheet(FarDevice far)
    {
        far.Tab(Resource.Id.tab_home);
        await far.Until(() => far.Main.FindViewById(Resource.Id.device_action)?.IsShown == true, "the device button");
        string refresh = ClientText.Get(ClientKey.Refresh), here = ClientText.Format(ClientKey.ThisDevice, DeviceWords.Device);
        string Named(string id) => ClientText.Format(ClientKey.DeviceDetail, ClientText.Format(ClientKey.DeviceDetail, "Desk", id), FarDevice.Account);
        TextView? Entry(string label) => FarDevice.Windows.OfType<TextView>().LastOrDefault(v => v.IsShown && v.Text == label);
        far.Do(() => {
            Check.Require(far.Listed == 0, "The page listed the devices by itself");
            Check.Require(far.Main.FindViewById(Resource.Id.device_action)!.PerformClick(), nameof(Resource.Id.device_action));
        });
        await far.Until(() => Entry(Named("f00d0000"))?.HasWindowFocus == true && Entry(Named("01234567")) != null && Entry(here) != null, "the devices of the choice");
        far.Do(() => {
            Check.Require(far.Listed == 1 && far.Follows.Count == 0 && Entry(refresh) == null, "The open choice: " + far.Listed);
        });
        far.Tap(Named("f00d0000"));
        far.Do(() => {
            Check.Require(far.Follows is [{ Asked: { Ask: true, Once: false } asked }] && asked.Device == far.Desk.Id && asked.Account == FarDevice.Account && asked.Since == DateTime.Today, "The pick asked for " + far.Asked);
        });
        await far.Until(() => far.Main.HasWindowFocus, "the choice is closed");
        far.Do(() => far.Main.FindViewById(Resource.Id.device_action)!.PerformClick());
        await far.Until(() => Entry(refresh)?.HasWindowFocus == true && far.Listed == 2, "Refresh for the shown device");
        await ScreensTests.CloseLeft(far.Runner, far.Main);
    }

    /// <summary>T2: the three pages share one follow; an earlier day replaces it without asking again, and a later one keeps it. The new one brings what is only of yesterday. Red when a page starts a second one, when more days ask, and when an arrival is read for the days before.</summary>
    private static async Task OneFollow(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        foreach (var tab in new[] { Resource.Id.tab_pairs, Resource.Id.tab_activity, Resource.Id.tab_home, Resource.Id.tab_activity }) far.Tab(tab);
        far.Do(() => {
            Check.Require(far.Follows is [{ Token.IsCancellationRequested: false }], "The pages follow for themselves: " + far.Asked);
            far.History.Period = ActivityFilter.ThirtyDays; far.History.Changed();
            Check.Require(far.Follows is [{ Token.IsCancellationRequested: true }, { Asked: { Ask: false } more, Token.IsCancellationRequested: false }] && more.Since == ActivityFilter.Bounds(DateTime.Today, 30).Since, "More days: " + far.Asked);
        });
        const string yesterday = "yesterday.txt";
        far.Earlier = yesterday;
        far.Pieces++;
        await far.Arrive();
        await far.Until(() => far.Shows(yesterday) && far.Shows(FarDevice.Leaf), "the row of yesterday");
        far.Do(() => {
            far.History.Period = ActivityFilter.Today; far.History.Changed();
            Check.Require(far.Follows.Count == 2 && !far.Follows[1].Token.IsCancellationRequested, "Fewer days: " + far.Asked);
        });
        await far.Until(() => far.Shows(FarDevice.Leaf) && !far.Shows(yesterday), "today alone");
    }

    /// <summary>T3: Files, a stopped page, a lost host and the choice of this phone end the follow, and the return follows without asking. Red for each way that keeps it, starts it unseen or asks again.</summary>
    private static async Task EndsUnseen(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        far.Do(() => {
            PairInfo[] pairs = [.. far.Main.Pairs];
            foreach (var (way, leave, back) in new (string, Action, Action)[] {
                ("Files", () => far.Main.Navigation.SelectedItemId = Resource.Id.tab_files, () => far.Main.Navigation.SelectedItemId = Resource.Id.tab_activity),
                ("a stopped page", () => far.Runner.CallActivityOnStop(far.Main), () => far.Runner.CallActivityOnStart(far.Main)),
                ("a lost host", () => ShellNavigationTests.Serve(far.Main, null), () => ShellNavigationTests.Serve(far.Main, pairs)) })
            {
                int before = far.Follows.Count;
                leave();
                Check.Require(far.Follows.Count == before && far.Follows[^1].Token.IsCancellationRequested && !far.Viewed.Loading, way + " goes on following");
                back();
                Check.Require(far.Follows.Count == before + 1 && !far.Follows[^1].Asked.Ask && far.Follows[^1].Asked.Device == far.Desk.Id, way + ", then back: " + far.Asked);
            }
            int last = far.Follows.Count;
            far.Main.Choose(null);
            Check.Require(far.Follows.Count == last && far.Follows[^1].Token.IsCancellationRequested, "This phone goes on following the other device");
        });
    }

    /// <summary>T3: Retry can repeat a failed request, but returning, resuming or widening the period cannot.</summary>
    private static async Task AsksAgain(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        void Back(string after) => far.Do(() => {
            int count = far.Follows.Count;
            far.Main.Navigation.SelectedItemId = Resource.Id.tab_files;
            far.Main.Navigation.SelectedItemId = Resource.Id.tab_activity;
            Check.Require(far.Follows.Count == count + 1 && !far.Follows[^1].Asked.Ask && !far.Viewed.Ask, after + ": " + far.Asked);
        });
        async Task Ended(ApiResult result, string why)
        {
            far.Do(() => far.Follows[^1].End.SetResult(result));
            await far.Until(() => !far.Viewed.Loading && far.Viewed.Problem != null, why);
        }
        await far.Arrive(problem: TextKey.RequestFailed);
        far.Do(() => {
            far.Main.FollowAgain();
            Check.Require(far.Follows.Count == 2 && far.Follows[^1].Asked.Ask, "Retry did not ask: " + far.Asked);
        });
        await far.Arrive(problem: TextKey.RequestFailed);
        Back("after a failed request");
        await far.Arrive(problem: TextKey.RequestFailed);
        far.Do(() => {
            int count = far.Follows.Count;
            far.Runner.CallActivityOnStop(far.Main);
            far.Runner.CallActivityOnStart(far.Main);
            Check.Require(far.Follows.Count == count + 1 && !far.Follows[^1].Asked.Ask, "Resume asked: " + far.Asked);
        });
        await far.Arrive(problem: TextKey.RequestFailed);
        await far.Arrive();
        far.Do(() => {
            Check.Require(!far.Viewed.Ask, "An ordinary answer kept the failure");
            far.History.Period = ActivityFilter.SevenDays; far.History.Changed();
            Check.Require(!far.Follows[^1].Asked.Ask, "More days after the failure was over: " + far.Asked);
        });
        await Ended(new(ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline), "an end that is partial");
        Back("after an end that did not ask");
        far.Do(far.Main.Refresh);
        await Ended(new(ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline), "a partial end that asked");
        Back("after a partial end");
        foreach (var end in new ApiResult[] { new(ApiResult.Failed, Refusal: TextKey.DeviceHistoryOffline), new(ApiResult.Partial, Refusal: TextKey.RequestFailed) })
        {
            far.Do(far.Main.Refresh);
            await Ended(end, "an end without the request");
            int count = far.Follows.Count;
            far.Do(() => Check.Require(far.Follows[^1].Asked.Ask, "Refresh did not ask: " + far.Asked));
            await ScreensTests.RefreshPairs(far.Runner, far.Main);
            far.Do(() => Check.Require(far.Follows.Count == count, "A status of this phone tried again"));
            Back("after " + end.Status);
        }
        far.Do(() => { far.Main.Refresh(); far.Follows[^1].End.SetException(new IOException("no answer")); });
        await far.Until(() => far.Viewed.Problem != null, "an error in place of an answer");
        Back("after an error");
    }

    /// <summary>A follow that was replaced changes nothing any more. Red when the token is not looked at before an arrival is taken.</summary>
    private static async Task EndedFollowIsSilent(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        var ended = far.Follows[0];
        int arrivals = 0;
        far.Do(() => { arrivals = far.Viewed.Arrivals; far.Main.Refresh(); far.Follows.Add(ended); });
        bool refused = false;
        try { await far.Arrive(new(far.Desk with { Name = "Renamed" })); }
        catch (System.OperationCanceledException) { refused = true; }
        far.Do(() => Check.Require(refused && far.Main.Chosen!.Name == "Desk" && far.Viewed.Arrivals == arrivals, "The ended follow was taken: " + far.Main.Chosen!.Name));
    }

    /// <summary>T10: the button stands on the three pages that change with the device, names it, carries the dot of a choice while a device is shown, and has no line under a title beside it; the logo keeps the status of this phone. Red when Files or Settings has it, when the name, the folder or the dot is missing, when the logo keeps an earlier status, and when a row of the device follows this phone.</summary>
    private static async Task ButtonNamesIt(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        View? Button() => far.Main.FindViewById(Resource.Id.device_action);
        MaterialToolbar Bar() => far.Main.FindViewById<MaterialToolbar>(Resource.Id.screen_bar)!;
        bool Dotted(bool chosen)
        {
            using var sign = ActivityIcon.Sign(far.Main, GlyphPaths.Phone, chosen: chosen);
            return Bar().Menu!.FindItem(Resource.Id.device_action)!.Icon is BitmapDrawable { Bitmap: { } shown } && shown.SameAs(sign.Bitmap);
        }
        foreach (var tab in new[] { Resource.Id.tab_home, Resource.Id.tab_pairs, Resource.Id.tab_activity })
        {
            far.Tab(tab);
            await far.Until(() => Button()?.ContentDescription is { } name && name.Contains("Desk", StringComparison.Ordinal) && name.Contains(ClientText.Format(ClientKey.DeviceFolder, far.Desk.Id), StringComparison.Ordinal), "the name of the device on the button");
            far.Do(() => {
                Check.Require(string.IsNullOrEmpty(far.Main.SupportActionBar!.Subtitle), "A line under the title: " + far.Main.SupportActionBar.Subtitle);
                Check.Require(Dotted(true) && !Dotted(false), "The sign of the chosen device has no dot");
                Check.Require(Bar().LogoDescription == PairStateMapper.StateText(far.Main.Snapshot.State), "The logo left this phone: " + Bar().LogoDescription);
            });
        }
        foreach (var tab in new[] { Resource.Id.tab_files, Resource.Id.tab_settings })
        {
            far.Tab(tab);
            await far.Until(() => far.Main.FindViewById(Resource.Id.notice_sign)?.IsShown == true && Button() == null, "a page without the device button");
        }
        far.Tab(Resource.Id.tab_home);
        int reads = 0;
        far.Do(() => reads = far.Lists.Count);
        await ScreensTests.RefreshPairs(far.Runner, far.Main);
        far.Do(() => Check.Require(far.Lists.Count == reads && far.Main.Viewed!.Count == 3 && far.Follows.Count(f => !f.Token.IsCancellationRequested) == 1, "A status of this phone read the other device again"));
        far.Do(() => {
            var own = far.Main.Snapshot;
            var rows = far.Texts;
            void Becomes(TrayState state, params PairInfo[] pairs)
            {
                typeof(ScreenActivity).GetProperty(nameof(ScreenActivity.Snapshot), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(far.Main, own with { Items = pairs, State = state });
                far.Main.PairsChanged();
            }
            foreach (var (state, notices) in new[] { (TrayState.NeedsAttention, 5L), (TrayState.Unreachable, 0L) })
            {
                Becomes(state, [.. own.Items!.Select(p => p with { Notices = notices })]);
                Check.Require(Bar().LogoDescription == PairStateMapper.StateText(state) && far.Shows("Far pair") && far.Texts == rows, "This phone " + state + ": " + Bar().LogoDescription + ", " + far.Texts);
            }
            Becomes(own.State, [.. own.Items!]);
        });
        far.Do(() => far.Main.Choose(null));
        await far.Until(() => Button()?.ContentDescription?.Contains("Desk", StringComparison.Ordinal) == false, "the button of this phone");
        far.Do(() => Check.Require(Dotted(false), "The sign of this phone has the dot of a choice"));
    }

    /// <summary>T4: the pair editor names a pair of this phone, so coming back from it to one of the three pages shows this phone; coming back to Settings does not. Red when the pair is looked for on the other device.</summary>
    private static async Task ReturnsWithTheEditor(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        void Return(int tab, string? pair) => far.Do(() => {
            using var data = new Intent();
            data.PutExtra(Main.PeerResult, tab);
            if (pair != null) data.PutExtra(nameof(PairId.Id), pair);
            typeof(Main).GetMethod("OnActivityResult", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(far.Main, [Main.EditRequest, Result.Ok, data]);
        });
        Return(Resource.Id.tab_settings, null);
        far.Do(() => Check.Require(far.Main.Chosen != null, "The way to Settings left the device"));
        far.Tab(Resource.Id.tab_files);
        Return(Resource.Id.tab_activity, far.First);
        far.Do(() => Check.Require(far.Main.Chosen == null && far.History.PairId == far.First && far.History.Selection is { Device: null, Account: null } && far.Reads.Count == 0, "The editor's pair on the other device"));
    }

    /// <summary>T7: an account that is disconnected takes its device along, another account does not, and a follow that ends because the account is gone does the same. Red when the page stays with a device that cannot be read.</summary>
    private static async Task LeavesWithItsAccount(FarDevice far)
    {
        await far.Open(Resource.Id.tab_home);
        far.Tab(Resource.Id.tab_settings);
        far.Do(() => {
            far.Main.Disconnected("account-two");
            Check.Require(far.Main.Chosen != null, "Another account took the device along");
            far.Main.Disconnected(FarDevice.Account);
            Check.Require(far.Main.Chosen == null, "The device of a disconnected account is still shown");
        });
        await far.Open(Resource.Id.tab_home);
        far.Do(() => far.Follows[^1].End.SetResult(new(ApiResult.Absent, Refusal: TextKey.AccountMissing)));
        await far.Until(() => far.Main.Chosen == null && far.Main.Viewed == far.Main.Snapshot.Items, "this phone after the account is gone");
    }

    // Every request of this kind waits for the answer that the case gives it.
    private static Queue<TaskCompletionSource<ApiResult>> Hold<T>(FarDevice far) where T : class
    {
        var answers = new Queue<TaskCompletionSource<ApiResult>>();
        far.Do(() => {
            var other = far.Main.Host;
            ScreensTests.Reach(far.Main, new ScreenHost(far.Main.Token, (method, input, token, told) => {
                if (input is not T) return other.With(token).Request(method, input, told);
                var answer = new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                answers.Enqueue(answer);
                return answer.Task;
            }));
        });
        return answers;
    }

    /// <summary>Only the last failure on this phone is told after the return: also after a second device, and with a command between that succeeds. Red when it stands on the page of a device, when it is lost, and when the success takes it away.</summary>
    private static async Task TellsAfterTheReturn(FarDevice far)
    {
        await far.Here(Resource.Id.tab_home);
        var answers = Hold<SetPaused>(far);
        far.Do(() => {
            var pair = far.Main.Pairs[0];
            for (int i = 0; i < 3; i++) far.Main.Command(pair, false, chooseDuration: false);
            Check.Require(answers.Count == 3, "The commands were not sent: " + answers.Count);
            far.Main.Message("said before");
            far.Main.Choose(far.Desk);
            Check.Require(far.Message.Length == 0, "What was said on this phone stays on the other device: " + far.Message);
            answers.Dequeue().SetResult(new(ApiResult.Failed, Refusal: TextKey.AccountMissing));
        });
        await far.Until(() => far.Viewed.Untold == Text.Get(TextKey.AccountMissing), "the failure waits");
        far.Do(() => {
            far.Main.Choose(far.Twin);
            answers.Dequeue().SetResult(new(ApiResult.Ok));
            // The host could not save: no question about this phone opens on the other device.
            answers.Dequeue().SetResult(new(ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed));
        });
        await far.Until(() => far.Viewed.Untold == Text.Get(TextKey.SettingsSaveFailed), "the second failure");
        far.Do(() => {
            far.Main.Tell("");
            far.Main.Tell("done", failed: false);
            var untold = far.Viewed.Untold;
            Check.Require(far.Message.Length == 0 && untold == Text.Get(TextKey.SettingsSaveFailed), "While the other device is shown: " + far.Message + " / " + untold);
            far.Main.Choose(null);
            Check.Require(far.Message == untold && far.Viewed.Untold == null, "After the return: " + far.Message);
        });
    }

    /// <summary>While a device is chosen, a command from this phone's Home that fails waits for the return on Files and Settings too. What Settings began is told there, and waits when a page of the device is in front by then. Red when the page in front decides instead of the choice, and when Settings writes on the device's page.</summary>
    private static async Task ToldWhereItBegan(FarDevice far)
    {
        await far.Here(Resource.Id.tab_home);
        var answers = Hold<SetPaused>(far);
        const string last = "a command of Settings fails behind the device";
        far.Do(() => {
            for (int i = 0; i < 2; i++) far.Main.Command(far.Main.Pairs[0], false, chooseDuration: false);
            far.Main.Choose(far.Desk);
        });
        async Task<bool> Waits(string step)
        {
            far.Do(() => answers.Dequeue().SetResult(new(ApiResult.Failed, Reason: step)));
            await far.Until(() => far.Viewed.Untold == step || far.Message == step, step);
            bool deferred = false;
            far.Do(() => deferred = far.Viewed.Untold == step && far.Message != step);
            return deferred;
        }
        async Task PauseAll()
        {
            far.Tab(Resource.Id.tab_settings);
            var row = ClientText.Get(ClientKey.AutomaticSync);
            await far.Until(() => FarDevice.Offers(row), "Settings");
            far.Tap(row);
            var choice = PairStateMapper.AllPaused(far.Main.Pairs) ? ClientText.Get(ClientKey.ResumeSync) : ClientText.Get(PauseChoice.All[0].TextKey);
            await far.Until(() => FarDevice.Offers(choice), "the question about all pairs");
            far.Tap(choice);
            await far.Until(() => answers.Count == 1 && far.Main.HasWindowFocus, "the command of Settings is sent");
        }
        foreach (var tab in new[] { Resource.Id.tab_files, Resource.Id.tab_settings })
        {
            far.Tab(tab);
            Check.Require(await Waits("a command of Home fails on " + tab), "The failure of Home does not wait on " + tab);
        }
        await PauseAll();
        Check.Require(!await Waits("a command of Settings fails there"), "Settings does not tell what it began");
        await PauseAll();
        far.Tab(Resource.Id.tab_home);
        Check.Require(await Waits(last), "Settings wrote on the page of the device");
        far.Do(() => {
            far.Main.Choose(null);
            Check.Require(far.Message == last && far.Viewed.Untold == null, "After the return: " + far.Message);
        });
    }

    /// <summary>The settings cannot be saved for a notice whose sheet is closed by then: nothing is asked, because a yes could do nothing, and it is told after the return. Red for each of the two ways that offers to try again.</summary>
    private static async Task ToldWithoutItsSheet(FarDevice far)
    {
        const string path = "a/kept.txt";
        string said = Text.Get(TextKey.SettingsSaveFailed), again = ClientText.Get(ClientKey.TryAgain);
        var saves = Hold<SetExclusion>(far);
        foreach (var state in new[] { true, false })
        {
            far.Tab(Resource.Id.tab_home);
            await far.Until(() => far.Main.Snapshot.Items != null && far.Main.HasWindowFocus, "the page of this phone");
            Notices sheet = null!;
            await ScreensTests.OnScreen(far.Runner, () => (sheet = new Notices(far.Main)).Show(), "the notices of this phone");
            far.Do(() => {
                var actions = new NoticeActions(far.Main, sheet);
                var pair = far.Main.Pairs[0];
                if (state) actions.Start([new(pair, new ItemInfo(path, nameof(TextKey.FailLocalInUse)))], false, NoticeAction.KeepNotSynced);
                else far.Main.Run(() => actions.Busy(async () => ScreenHost.CheckSave(await far.Main.Host.Request(ScreenHost.Method(CommandKeys.PairsExclude), new SetExclusion(pair.Definition.Id, [])))));
                Check.Require(saves.Count == 1, "The notice asked for " + saves.Count);
            });
            if (state)
            {
                far.Do(() => saves.Dequeue().SetResult(new(ApiResult.Ok, new Page<FolderStateOutcome>([new(path, FolderStateChange.Synced, FolderStateChange.Synced, false, FolderStateChange.NotSynced,
                    FolderStateOutcome.StopSync, null, null, FolderStateOutcome.Current, [], [])], null))));
                await far.Until(() => FarDevice.Offers(ClientText.Get(ClientKey.KeepNotSynced)), "the question about the file");
                far.Do(() => ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
                await far.Until(() => saves.Count == 1, "the save of the file");
            }
            far.Do(() => {
                sheet.overlay.Dismiss();
                far.Main.Choose(far.Desk);
                far.Main.Navigation.SelectedItemId = Resource.Id.tab_files;
                saves.Dequeue().SetResult(new(ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed));
            });
            bool Asked() => FarDevice.Windows.OfType<TextView>().Any(v => v.Text == again);
            await far.Until(() => far.Viewed.Untold != null || Asked(), "the failure without its sheet");
            far.Do(() => {
                Check.Require(!Asked() && far.Viewed.Untold == said && far.Message.Length == 0, "A closed sheet offers to try again, or its failure is lost: " + far.Viewed.Untold);
                far.Main.Choose(null);
                far.Main.Navigation.SelectedItemId = Resource.Id.tab_home;
                Check.Require(far.Message == said, "After the return: " + far.Message);
            });
        }
    }

    /// <summary>The second question of a removal does not open over another device, and nothing more is sent. Red when it stands on the page of the device.</summary>
    private static async Task AsksNothingLate(FarDevice far)
    {
        await far.Here(Resource.Id.tab_home);
        var removals = Hold<global::SyncShark.Cli.Shared.Api.RemovePair>(far);
        Task<bool> removed = null!;
        far.Do(() => removed = Pair.RemoveQuestion(far.Main, far.Main.Pairs[0].Definition));
        await far.Until(() => FarDevice.Offers(ClientText.Get(ClientKey.RemovePair)), "the first question");
        far.Do(() => ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
        await far.Until(() => removals.Count == 1, "the removal is sent");
        far.Do(() => {
            far.Main.Choose(far.Desk);
            removals.Dequeue().SetResult(new(ApiResult.Choice, new Removal(Removal.NeedsChoice, [OptionKeys.DownloadValue, OptionKeys.NowValue])));
        });
        var asked = ClientText.Get(ClientKey.RemoveCloudCopies);
        await far.Until(() => removed.IsCompleted || FarDevice.Windows.OfType<TextView>().Any(v => v.Text == asked), "the end of the removal");
        Check.Require(removed.IsCompletedSuccessfully && !removed.Result && removals.Count == 0, "The second question stands over the other device");
    }

    /// <summary>T11: turning the phone keeps the device, its pair and its rows; the old follow has ended, one new one brings the next arrival to the new page and does not ask. Red when the follow stays with what outlives the page.</summary>
    private static async Task Turned(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        far.Do(() => { far.History.SelectPair(FarDevice.Second); far.History.Changed(); });
        bool SecondOnly() => far.Shows(FarDevice.Leaf) && far.Shows("Second pair") && !far.Shows("Far pair");
        await far.Until(SecondOnly, "the pair of the other device");
        await far.Turn();
        await far.Until(() => SecondOnly() && far.Follows.Count == 2, "the other device after the turn");
        far.Do(() => Check.Require(far.Main.Chosen?.Id == far.Desk.Id && far.History.PairId == FarDevice.Second && far.Follows is [{ Token.IsCancellationRequested: true }, { Asked.Ask: false, Token.IsCancellationRequested: false }], "After the turn: " + far.Asked));
        far.Newest = "newer.txt";
        far.Pieces++;
        await far.Arrive();
        await far.Until(() => far.Shows("newer.txt"), "the arrival on the new page");
    }

    /// <summary>T11: what Android saves names no device. Without the app's memory the page starts on this phone, without the pair and day of the other one. Red when the device is saved, and when its pair is taken for one of this phone.</summary>
    private static async Task StartsHere(FarDevice far)
    {
        await far.Open(Resource.Id.tab_activity);
        far.Do(() => {
            far.History.SelectPair(far.First);
            far.History.LastDay = DateTime.Today.AddDays(-1);
            using var state = new global::Android.OS.Bundle();
            far.Runner.CallActivityOnSaveInstanceState(far.Main, state);
            Check.Require(state.GetBoolean(nameof(Main.Chosen)) && !state.ToString()!.Contains(far.Desk.Id, StringComparison.Ordinal), "The device is in the saved state: " + state);
            var kept = new HistoryPage(far.Main, state.GetBundle("history"));
            Check.Require(kept is { PairId: not null, LastDay: not null }, "The page of the same app lost its place");
        });
        await far.Turn(ended: true);
        far.Do(() => Check.Require(far.Main.Chosen == null && far.History is { PairId: null, LastDay: null, Run: null }, "The place of the other device came back on this phone"));
    }
}
