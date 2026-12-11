using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Runtime;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;
using SyncShark.Android.Screens;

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

    internal static void Network(Context context)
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
        Check.Require(NetworkPolicy.Evaluate(false,false,false)==NetworkPolicy.Decision.Offline,"offline is not a Wi-Fi hold");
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
        SyncService.CreateHost = (_, token) => { token.Register(() => stopped.TrySetResult()); return Task.FromResult(fixture.ServiceEndpoint); };
        using var intent = new Intent(context, typeof(ServiceTests)).AddFlags(ActivityFlags.NewTask)!;
        var activity = (ServiceTests)runner.StartActivitySync(intent)!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        try
        {
            Setup(runner, activity);
            ScreensTests.Picker(runner, activity);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            var api = await SyncService.Api.WaitAsync(limit.Token);
            Check.Require(api != null, nameof(SyncService.Api));
            var accounts = await api!.Call(ScreenHost.Method(nameof(AccountList)), new AccountList(), limit.Token);
            Check.Require(accounts.IsOk(), nameof(AccountList));
            var notifications = (NotificationManager)context.GetSystemService(NotificationService)!;
            Check.Require(notifications.GetActiveNotifications().Any(n => n.Notification!.Flags.HasFlag(NotificationFlags.ForegroundService)), nameof(NotificationFlags.ForegroundService));
            runner.RunOnMainSync(activity.Finish);
            await activity.closed.Task.WaitAsync(limit.Token);
            var info = await api!.Call("host.get", new Empty(), limit.Token);
            Check.Require(info.IsOk() && ScreenHost.Value<HostInfo>(info.Value).State == HostInfo.Ready && !stopped.Task.IsCompleted, nameof(HostInfo.Ready));
            await ScreensTests.Overlay(runner, fixture, limit.Token);
        }
        finally
        {
            if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
            using var service = new Intent(context, typeof(SyncService));
            if (context.StopService(service))
            {
                using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
                await stopped.Task.WaitAsync(shutdown.Token);
                Check.Require(await SyncService.Api.WaitAsync(shutdown.Token) == null, nameof(SyncService.Api));
            }
        }
        Check.Require(stopped.Task.IsCompletedSuccessfully, nameof(SyncService.OnDestroy));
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
            using var mobile = Settings.MobileSwitch(activity);
            Check.Require(mobile.Checked && NetworkPolicy.AllowsMobileData(activity), "fresh mobile switch");
            mobile.Checked = false;
            using var reopened = Settings.MobileSwitch(activity);
            Check.Require(!reopened.Checked, "saved mobile switch");
            var power = (PowerManager)activity.GetSystemService(PowerService)!;
            Check.Require(BatterySetup.ShouldWarn(activity) != power.IsIgnoringBatteryOptimizations(activity.PackageName), nameof(BatterySetup.ShouldWarn));
        });
    }
}
