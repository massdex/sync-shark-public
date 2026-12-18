using Posted = Android.Service.Notification.StatusBarNotification;
using Toolbar = Google.Android.Material.AppBar.MaterialToolbar;
using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Runtime;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;
using SyncShark.Android.Screens;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

// An actual activity supplies a window for the picker/setup and an independently observable close.
[Activity(Exported = false, Theme = "@style/ShellTheme")]
public sealed class ServiceTests : Activity
{
    public ServiceTests() { }
    public ServiceTests(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }
    private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TestStorage? setup;
    public override Java.IO.File? NoBackupFilesDir => setup == null ? base.NoBackupFilesDir : new(setup.State);
    protected override void OnCreate(Bundle? state) { base.OnCreate(state); setup = new TestStorage(ApplicationContext!); }
    protected override void OnDestroy() { setup?.Dispose(); setup = null; base.OnDestroy(); closed.TrySetResult(); }

    internal static async Task Network(Context context)
    {
        Check.Require(!SyncService.NotificationsAllowed(true,NotificationImportance.None),"blocked service channel");
        Check.Require(SyncService.NotificationsAllowed(true,NotificationImportance.Low),"quiet channel remains enabled");
        Check.Require(!SyncService.NotificationsAllowed(false,NotificationImportance.Low),"package disabled");
        Check.Require(HealthChecks.RunnerState(false,false,false)==Resource.String.health_network_hold, "held runner");
        Check.Require(HealthChecks.RunnerState(false,false,true)==Resource.String.health_stopped, "stopped runner");
        Check.Require(HealthChecks.RunnerState(true,false,true)==Resource.String.health_paused, "paused runner");
        AccountResult();
        Check.Require(NetworkPolicy.Evaluate(false,true,false)==NetworkPolicy.Decision.WaitingForWifi,"cellular held");
        Check.Require(NetworkPolicy.Evaluate(false,true,true)==NetworkPolicy.Decision.Allowed,"cellular allowed");
        var offline = NetworkPolicy.Evaluate(false, false, false);
        Check.Require(offline == NetworkPolicy.Decision.Offline, "offline is not a Wi-Fi hold");
        await using var host = new TestHost(context);
        await host.Open();
        await host.Add("pair");
        await NetworkPolicy.Apply(context, host.ServiceEndpoint.Host, offline, default);
        await host.Start();
        var pair = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId("pair")));
        var state = PairStateMapper.Map([pair]);
        Check.Require(!pair.Running && state == TrayState.Waiting && PairStateMapper.StateText(state, pair) == "Waiting for network", "offline hold label");
        await ResumeIgnored(context, host);
        Check.Require(NetworkPolicy.Evaluate(true,true,false)==NetworkPolicy.Decision.Allowed,"Wi-Fi takes precedence");
        using var disk = new TestStorage(context);
        using var first = new TestStorage.BinContext(context, disk.State);
        Check.Require(NetworkPolicy.AllowsMobileData(first), "default");
        NetworkPolicy.SetMobileData(first, false);
        using var reopened = new TestStorage.BinContext(context, disk.State);
        Check.Require(!NetworkPolicy.AllowsMobileData(reopened), "reopen");
        NetworkPolicy.SetMobileData(reopened, true);
        Check.Require(NetworkPolicy.AllowsMobileData(first), "enable");
    }

    private static async Task ResumeIgnored(Context context, TestHost host)
    {
        const string id = "pair";
        var cloud = host.Accounts[id]; var root = host.Definition(id).RemoteRoot;
        Task Apply(NetworkPolicy.Decision policy) => NetworkPolicy.Apply(context, host.ServiceEndpoint.Host, policy, default);
        IgnoreRule[] rules = [new(IgnoreRule.KindName.FileName, "offline"), new(IgnoreRule.KindName.FileName, "wifi"), new(IgnoreRule.KindName.FileName, "paused")];
        await host.Call("pair.update", new PairUpdate(id, rules));
        byte[] bytes = [7, 8];
        var versions = rules.ToDictionary(r => r, r => cloud.User.Create(root + "/" + r.Value, bytes));
        await Apply(NetworkPolicy.Decision.Allowed); await host.Settle();
        foreach (var policy in new[] { NetworkPolicy.Decision.Offline, NetworkPolicy.Decision.WaitingForWifi, NetworkPolicy.Decision.Allowed }) {
            var rule = rules[0]; var local = Path.Combine(host.Parent, rule.Value);
            Check.Require(host.Definition(id).FirstSyncDone && host.Store.Pairs.RepairOwed(id) == null && !File.Exists(local) &&
                await host.Store.Observed.RemoteCursorAsync(id, default) == cloud.Snapshot(root).Cursor, "Ignored file not behind the saved cursor");
            if (policy == NetworkPolicy.Decision.Allowed) await host.Call("pair.setPaused", new SetPaused(true, id));
            else await Apply(policy);
            var opened = PairDraft.IgnoreText(host.Definition(id).Rules.Ignores);
            rules = rules[1..];
            await host.Call("pair.update", PairDraft.IgnoreEdit(id, opened, rules)!);
            if (policy == NetworkPolicy.Decision.WaitingForWifi) {
                await host.Stop(); await host.Open(); await Apply(policy); await host.Start();
            }
            Check.Require(!ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Running && !File.Exists(local) &&
                host.Store.Pairs.RepairOwed(id) is { Requested: true }, "Held removal ran early or lost its request");
            if (policy == NetworkPolicy.Decision.Allowed) await host.Call("pair.setPaused", new SetPaused(false, id));
            else await Apply(NetworkPolicy.Decision.Allowed);
            await host.Settle();
            Check.Require(File.ReadAllBytes(local).SequenceEqual(bytes) && (await cloud.ReadOneAsync(root + "/" + rule.Value, default)).Facts == versions[rule] &&
                host.Store.Pairs.RepairOwed(id) == null && (await host.Store.Pairs.NoticeCountsAsync(id, false, default))?.Count == 0, "Resume did not fetch the original file cleanly");
        }
        cloud.Faults.Add(new(nameof(IRemoteReader.ListAsync), 0, 1, FaultKind.ListingFailed));
        await Apply(NetworkPolicy.Decision.Offline); await Apply(NetworkPolicy.Decision.Allowed); await host.Settle();
        Check.Require(cloud.Faults.PendingCount == 1, "Releasing an unchanged pair listed Dropbox again");
    }

    private static void AccountResult()
    {
        int observed=0;
        void Changed() => observed=HealthChecks.LastAccount;
        HealthChecks.AccountChanged+=Changed;
        try {
            HealthChecks.AccountsChecked([]);
            HealthChecks.AccountsChecked([new AccountInfo("example","cached")]);
            Check.Require(observed==Resource.String.health_account_unknown,"cached name is inconclusive");
            HealthChecks.AccountsChecked([new AccountInfo("example",UsedBytes:0,Verified:false)]);
            Check.Require(observed==Resource.String.health_account_failed,"verification failure overrides cached facts");
            HealthChecks.AccountsChecked([new AccountInfo("example",Verified:true)]);
            Check.Require(observed==Resource.String.health_account_ok,"open health receives account completion");
        } finally { HealthChecks.AccountChanged-=Changed; HealthChecks.AccountsChecked(null); }
    }

    internal static async Task Lifecycle(Instrumentation runner)
    {
        var context = runner.TargetContext!;
        await using var fixture = new TestHost(context);
        await fixture.Open();
        await ScreensTests.SeedNotice(fixture);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var intent = new Intent(context, typeof(ServiceTests)).AddFlags(ActivityFlags.NewTask)!;
        var activity = (ServiceTests)runner.StartActivitySync(intent)!;
        try
        {
            await InterruptedStart(runner, activity);
            SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(fixture.ServiceEndpoint); };
            Setup(runner, activity);
            ScreensTests.Picker(runner, activity);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            var api = await StageLimit.Run("service endpoint published", token => SyncService.Api.WaitAsync(token));
            Check.Require(api != null, nameof(SyncService.Api));
            var accounts = await StageLimit.Run("account list through service", token => api!.Call(ScreenHost.Method(nameof(AccountList)), new AccountList(), token));
            Check.Require(accounts.IsOk(), nameof(AccountList));
            await Shade(context, TrayState.NeedsAttention, "Resume all");
            runner.RunOnMainSync(activity.Finish);
            await StageLimit.Run("opening activity destroyed", token => activity.closed.Task.WaitAsync(token));
            var info = await StageLimit.Run("host state after activity close", token => api!.Call("host.get", new Empty(), token));
            Check.Require(info.IsOk() && ScreenHost.Value<HostInfo>(info.Value).State == HostInfo.Ready && !stopped.Task.IsCompleted, nameof(HostInfo.Ready));
            await ScreensTests.Overlay(runner, fixture);
        }
        finally
        {
            if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
            using var service = new Intent(context, typeof(SyncService));
            if (context.StopService(service))
            {
                await StageLimit.Run("host stopped by service destroy", token => stopped.Task.WaitAsync(token));
                Check.Require(await StageLimit.Run("endpoint cleared after stop", token => SyncService.Api.WaitAsync(token)) == null, nameof(SyncService.Api));
            }
        }
        Check.Require(stopped.Task.IsCompletedSuccessfully, nameof(SyncService.OnDestroy));

        await FailedStart(runner, context);
        await NotificationControls(runner, context);
        await StartupLabel(runner, context, null, TrayState.Off);
        await StartupLabel(runner, context, "unreadable", TrayState.Refused);
        foreach (var count in new[] { 1, 2 }) await StatusPages(count);
    }

    private static async Task StatusPages(int count)
    {
        var status = new SyncStatus();
        var rows = Enumerable.Range(0, count).Select(i => new PairInfo(
            new PairDef(i.ToString(), "pair", "local", "/remote", "provider", "account", new([], []), null, null),
            true, "Idle", 0, null, ObservationAttached: true)).ToArray();
        var live = rows.ToDictionary(p => p.Definition.Id, _ => new PairLiveStatus("Acting", true, new(PairActivityKind.Upload)));
        var pages = new List<bool>();
        var states = new List<TrayState>();
        var wakes = new Queue<Wake>([
            new(2, null, false) { LastStatusChange = 1, LivePairs = live },
            new(3, null, false) { LastStatusChange = 1, LivePairs = [] },
            new(4, null, false) { LastStatusChange = 1 },
            new(6, null, false) { LastStatusChange = 5, LivePairs = live }
        ]);
        using var stop = new CancellationTokenSource();
        var host = new ScreenHost(stop.Token, (_, input, _, _) => {
            object Reply() {
                if (input is Empty) return new HostInfo("host", 1, [], HostInfo.Ready, null, 1);
                if (input is PageFrom page) {
                    pages.Add(page.DefinitionOnly);
                    return new Page<PairInfo>(page.DefinitionOnly ? rows.Select(p => p with { Notices = null }).ToArray() : rows, null);
                }
                var watch = (Watch)input;
                Check.Require(watch.FollowActivity == true && watch.Generation == status.Generation, "watch cursor");
                states.Add(status.State);
                if (wakes.TryDequeue(out var wake)) return wake;
                stop.Cancel();
                throw new System.OperationCanceledException(stop.Token);
            }
            return Task.FromResult(new ApiResult(ApiResult.Ok, Reply()));
        });
        await status.Observe(host, stop.Token);
        Check.Require(pages.SequenceEqual([false, true, false]) && status.Generation == 6 &&
            states.SequenceEqual([TrayState.Watching, TrayState.Working, TrayState.Off, TrayState.Watching, TrayState.Watching]),
            "full pages only at startup and coarse changes; omitted delta alone reads light pages");
    }

    private static Posted? Foreground(Context context) => ((NotificationManager)context.GetSystemService(NotificationService)!)
        .GetActiveNotifications()!.SingleOrDefault(n => n.Notification!.Flags.HasFlag(NotificationFlags.ForegroundService));

    private static Task<Posted> Shade(Context context, TrayState state, string? command) =>
        StageLimit.Run<Posted>($"notification: {state} / {command}", async token => {
            var word = PairStateMapper.StateText(state);
            while (true) {
                token.ThrowIfCancellationRequested();
                var posted = Foreground(context);
                if (posted?.Notification is {} notice && notice.Extras?.GetString(Notification.ExtraText) == word) {
                    var labels = notice.Actions?.Select(a => a.Title?.ToString()).ToArray() ?? [];
                    if (labels.SequenceEqual(command == null ? ["Quit"] : new[] { command, "Quit" })) {
                        Check.Require(notice.ContentIntent != null &&
                            notice.Actions!.All(a => a.ActionIntent != null) && notice.ChannelId == SyncService.Channel &&
                            notice.Flags.HasFlag(NotificationFlags.OnlyAlertOnce), "quiet actionable foreground entry");
                        return posted;
                    }
                }
                await Task.Yield();
            }
        });

    private static async Task NotificationControls(Instrumentation runner, Context context)
    {
        await using var host = new TestHost(context);
        var walking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await host.Open(observer => new StartupCursorTests.InterruptedWalk(observer, (_, token) => {
            walking.TrySetResult(); return release.Task.WaitAsync(token);
        }));
        await host.Add("first", "/first");
        await host.Add("second", "/second");
        await host.Store.Pairs.SetPausedAsync(["second"], true, default);
        File.WriteAllText(Path.Combine(host.Parent, "sample"), "data");
        using var launch = new Intent(context, typeof(ServiceTests)).AddFlags(ActivityFlags.NewTask)!;
        var activity = (ServiceTests)runner.StartActivitySync(launch)!;
        SyncService.CreateHost = (_, _) => Task.FromResult(host.ServiceEndpoint);
        using var service = new Intent(context, typeof(SyncService));
        try {
            runner.RunOnMainSync(() => SyncService.Open(activity));
            await StageLimit.Run("initial walk", token => walking.Task.WaitAsync(token));
            runner.RunOnMainSync(activity.FinishAndRemoveTask);
            await StageLimit.Run("no screen", token => activity.closed.Task.WaitAsync(token));
            await Shade(context, TrayState.Working, "Pause all");
            release.TrySetResult();
            var watching = await Shade(context, TrayState.Watching, "Pause all");
            await AllPairs(context, host, watching);
            await NotificationTask(runner, context, host);
        } finally {
            release.TrySetResult();
            if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
            await StopServiceAndDrain(context, service);
        }
    }

    private static async Task StopServiceAndDrain(Context context, Intent service)
    {
        var endpoint = SyncService.Api;
        if (!context.StopService(service)) return;
        await StageLimit.Run("drain test service", async token => {
            while (SyncService.Api == endpoint) { token.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(await SyncService.Api.WaitAsync(token) == null, "service endpoint still live");
        });
    }

    private static async Task AllPairs(Context context, TestHost host, Posted watching)
    {
        var pause = watching.Notification!.Actions!.First().ActionIntent!;
        pause.Send();
        var paused = await Shade(context, TrayState.Paused, "Resume all");
        foreach (var id in host.Accounts.Keys) {
            var pair = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id)));
            Check.Require(pair.Definition.Rules.Paused && !pair.Running, "Pause all stopped both runners");
        }
        await Replay(host, pause);
        Check.Require(host.Accounts.Keys.All(id => host.Definition(id).Rules.Paused), "replayed Pause resumed a pair");
        var resume = paused.Notification!.Actions!.First().ActionIntent!;
        resume.Send();
        var resumed = await Shade(context, TrayState.Watching, "Pause all");
        await host.Settle();
        Check.Require(host.Accounts.Keys.All(id => !host.Definition(id).Rules.Paused) && resumed.Id == watching.Id,
            "Resume all includes individually paused pairs and updates one notification");
        // A runner restart can walk the local root; replaying Resume must not restart it again.
        var settled = host.RepairCount(LogLine.InProgressOutcome);
        await Replay(host, resume);
        await host.Settle();
        Check.Require(host.RepairCount(LogLine.InProgressOutcome) == settled &&
            (await Shade(context, TrayState.Watching, "Pause all")).PostTime == resumed.PostTime,
            "explicit Resume replay restarted sync or reposted unchanged status");
    }

    // Even an idempotent accepted command advances the host generation. Wait for actual dispatch before asserting.
    private static async Task Replay(TestHost host, PendingIntent command)
    {
        var before = ScreenHost.Value<HostInfo>(await host.Call("host.get", new Empty()));
        command.Send();
        await StageLimit.Run("replayed command reached host", token => host.ServiceEndpoint.Api.Call("host.watch", new Watch(before.Generation), token));
    }

    private static async Task NotificationTask(Instrumentation runner, Context context, TestHost host)
    {
        var endpoint = SyncService.Api;
        var notice = (await Shade(context, TrayState.Watching, "Pause all")).Notification!;
        var main = await UiWait.Opened<Main>(runner, () => notice.ContentIntent!.Send());
        await UiWait.Rendered(runner, main, () => main.HasWindowFocus && main.Pairs.Count == host.Accounts.Count);
        runner.RunOnMainSync(() => {
            main.Navigation.SelectedItemId = Resource.Id.tab_pairs;
            Check.Require(main.MoveTaskToBack(true), "background Main");
        });
        await UiWait.Rendered(runner, main, () => !main.HasWindowFocus);
        await BackgroundRecovery(runner, main, host, notice.ContentIntent!);
        Check.Require(SyncService.Api == endpoint && main.Navigation.SelectedItemId == Resource.Id.tab_pairs, "tap replaced task or host");
        runner.RunOnMainSync(() => main.MoveTaskToBack(true));
        await UiWait.Rendered(runner, main, () => !main.HasWindowFocus);
        var quit = notice.Actions!.Last().ActionIntent!;
        var observer = host.Observer!;
        quit.Send();
        var tasks = (ActivityManager)context.GetSystemService(ActivityService)!;
        await StageLimit.Run("Quit removed task and foreground service", async token => {
            while (tasks.AppTasks!.Count != 0 || Foreground(context) != null || SyncService.Api == endpoint) {
                token.ThrowIfCancellationRequested(); await Task.Yield();
            }
            Check.Require(await SyncService.Api.WaitAsync(token) == null && !observer.CaughtUp("first", observer.Head()), "Quit left sync running");
        });
        var stopped = SyncService.Api;
        quit.Send();
        runner.WaitForIdleSync();
        Check.Require(SyncService.Api == stopped && Foreground(context) == null, "stale intent restarted service");
        await host.Open();
        using var launch = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var reopened = (Main)runner.StartActivitySync(launch)!;
        await UiWait.Rendered(runner, reopened, () => reopened.Pairs.Count == host.Accounts.Count && reopened.Pairs.All(p => !p.Definition.Rules.Paused));
        Check.Require(await SyncService.Api == host.ServiceEndpoint.Api, "reopen lost the endpoint");
        runner.RunOnMainSync(reopened.FinishAndRemoveTask);
    }

    private static async Task BackgroundRecovery(Instrumentation runner, Main main, TestHost host, PendingIntent tap)
    {
        var engine = host.ServiceEndpoint.Host;
        void Attach(string? refusal) => engine.Attach(host.Store, refusal, Path.Combine(host.Disk.State, "fixture.db"), host.Disk.State, () => { });
        Attach("not ready");
        await engine.SetRunnersHeldAsync(true, default);
        await Shade(main, TrayState.Unreachable, null);
        Attach(null);
        await engine.SetRunnersHeldAsync(false, default);
        tap.Send();
        await UiWait.Rendered(runner, main, () => main.HasWindowFocus && main.FindViewById<Toolbar>(Resource.Id.screen_bar)!.LogoDescription == PairStateMapper.StateText(TrayState.Watching));
        await Shade(main, TrayState.Watching, "Pause all");
    }

    private static async Task StartupLabel(Instrumentation runner, Context context, string? refusal, TrayState expected)
    {
        await using var host = new TestHost(context);
        await host.Open();
        host.ServiceEndpoint.Host.Attach(host.Store, refusal, Path.Combine(host.Disk.State, "fixture.db"), host.Disk.State, () => { });
        SyncService.CreateHost = (_, _) => Task.FromResult(host.ServiceEndpoint);
        using var launch = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)runner.StartActivitySync(launch)!;
        using var service = new Intent(context, typeof(SyncService));
        try {
            await Shade(context, expected, null);
            var word = expected == TrayState.Refused ? "Startup refused" : "Off";
            await UiWait.Rendered(runner, main, () => main.FindViewById<Toolbar>(Resource.Id.screen_bar)!.LogoDescription == word);
        } finally {
            runner.RunOnMainSync(main.Finish);
            await StopServiceAndDrain(context, service);
        }
    }

    private static async Task InterruptedStart(Instrumentation instrumentation, Activity activity)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new TaskCompletionSource<(global::SyncShark.Host.Host, global::SyncShark.Host.HostApi)>(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = async (_, token) => {
            entered.SetResult();
            return await factory.Task.WaitAsync(token);
        };
        instrumentation.RunOnMainSync(() => SyncService.Open(activity));
        var pending = SyncService.Api;
        await StageLimit.Run("factory entered", token => entered.Task.WaitAsync(token));
        using var intent = new Intent(activity, typeof(SyncService));
        try { await Shade(activity, TrayState.Starting, null); }
        finally { Check.Require(activity.StopService(intent), "stop during factory startup"); }
        Check.Require(await StageLimit.Run("interrupted start settled", token => pending.WaitAsync(token)) == null, "interrupted startup did not publish a host");
    }

    private static async Task FailedStart(Instrumentation instrumentation, Context context)
    {
        var refused = new IOException(nameof(FailedStart));
        var destroyed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => destroyed.TrySetResult()); throw refused; };
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var activity = (Main)instrumentation.StartActivitySync(intent)!;
        try {
            try { await StageLimit.Run("failed start reported", token => SyncService.Api.WaitAsync(token)); throw new InvalidDataException("factory failure reported success"); }
            catch (System.ComponentModel.WarningException error) when (error.InnerException == refused) { }
            await StageLimit.Run("failed start released factory", token => destroyed.Task.WaitAsync(token));
            await RecoverPairs(instrumentation, activity);
        } finally { instrumentation.RunOnMainSync(activity.Finish); }
    }

    private static async Task RecoverPairs(Instrumentation runner, Main main)
    {
        runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_pairs);
        var page = main.Page;
        var banner = main.FindViewById<TextView>(Resource.Id.screen_message)!;
        Button Retry() => page.FindViewById<Button>(Resource.Id.retry_pairs);
        await UiWait.Rendered(runner, main, () => Retry()?.IsShown == true);
        // Entering Pairs clears the previous page's message. Retry still sees the failed endpoint.
        void TryAgain() => Check.Require(Retry()!.PerformClick(), nameof(Resource.Id.retry_pairs));
        runner.RunOnMainSync(TryAgain);
        await UiWait.Rendered(runner, main, () => Retry()!.IsShown && banner.IsShown && banner.Text == main.GetString(Resource.String.host_unavailable));
        runner.RunOnMainSync(TryAgain);
        await UiWait.Rendered(runner, main, () => main.Snapshot.Failed && Retry()!.IsShown && banner.IsShown && banner.Text == main.GetString(Resource.String.host_unavailable));
        await using var recovered = new TestHost(main);
        await recovered.Open();
        await ScreensTests.SeedNotice(recovered);
        using var service = new Intent(main, typeof(SyncService));
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(recovered.ServiceEndpoint); };
        try {
            runner.RunOnMainSync(() => { SyncService.Open(main); TryAgain(); });
            await UiWait.Rendered(runner, main, () => main.Snapshot.Items != null && page.FindViewById<TextView>(Resource.Id.pair_name_text)?.Text == "pair");
            var accepted = main.Snapshot.Items;
            runner.RunOnMainSync(() => {
                Check.Require(main.Page == page && !banner.IsShown, "Recovered Pairs retained its host warning");
                main.Message(nameof(RecoverPairs)); SyncService.Status.Refresh();
            });
            await UiWait.Rendered(runner, main, () => main.Snapshot.Items != null && main.Snapshot.Items != accepted);
            runner.RunOnMainSync(() => Check.Require(banner.IsShown && banner.Text == nameof(RecoverPairs), "Snapshot cleared unrelated feedback"));
        } finally {
            if (main.StopService(service)) {
                await StageLimit.Run("recovered service stopped", token => stopped.Task.WaitAsync(token));
                Check.Require(await StageLimit.Run("recovered endpoint closed", token => SyncService.Api.WaitAsync(token)) == null, nameof(SyncService.Api));
            }
        }
    }

    private static void Setup(Instrumentation runner, ServiceTests activity)
    {
        runner.RunOnMainSync(() => BatterySetup.ShowFirstRun(activity));
        runner.WaitForIdleSync();
        runner.RunOnMainSync(() => {
            Check.Require(!File.Exists(BatterySetup.Marker(activity)), "opening setup is not an answer");
            var text = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Last(v => v?.IsShown == true)!.Text!;
            if (OperatingSystem.IsAndroidVersionAtLeast(33) && activity.CheckSelfPermission(global::Android.Manifest.Permission.PostNotifications)
                != global::Android.Content.PM.Permission.Granted) {
                Check.Require(text == activity.GetString(Resource.String.notification_reason), nameof(BatterySetup.ShowFirstRun));
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
            }
        });
        runner.WaitForIdleSync();
        runner.RunOnMainSync(() => {
            var text = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Last(v => v?.IsShown == true)!.Text!;
            Check.Require(text.Contains(activity.GetString(Resource.String.battery_guidance), StringComparison.Ordinal), nameof(BatterySetup));
            ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
        });
        runner.WaitForIdleSync();
        runner.RunOnMainSync(() => {
            Check.Require(File.Exists(BatterySetup.Marker(activity)), "setup answer persisted");
            BatterySetup.ShowFirstRun(activity);
            Check.Require(!WindowInspector.GlobalWindowViews.Any(v => v.FindViewById<Button>(global::Android.Resource.Id.Button2)?.IsShown == true), nameof(BatterySetup.ShowFirstRun));
            string? failure = null;
            using var mobile = Settings.MobileSwitch(activity, text => failure = text);
            Check.Require(mobile.Checked && NetworkPolicy.AllowsMobileData(activity), "fresh mobile switch");
            mobile.Checked = false;
            using var reopened = Settings.MobileSwitch(activity, text => failure = text);
            Check.Require(!reopened.Checked, "saved mobile switch");
            reopened.Checked = true;
            using var blocked = new TestStorage.BinContext(activity, BatterySetup.Marker(activity));
            using var unsaved = Settings.MobileSwitch(blocked, text => failure = text);
            unsaved.Checked = false;
            Check.Require(unsaved.Checked && failure == activity.GetString(Resource.String.storage_operation_failed), "failed write restored the saved choice");
            var power = (PowerManager)activity.GetSystemService(PowerService)!;
            Check.Require(BatterySetup.ShouldWarn(activity) != power.IsIgnoringBatteryOptimizations(activity.PackageName), nameof(BatterySetup.ShouldWarn));
        });
    }
}
