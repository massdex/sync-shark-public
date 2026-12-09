using Android.App;
using Android.OS;
using Android.Views.Inspectors;
using Android.Runtime;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;
using SyncShark.Android.Screens;

[assembly: UsesPermission(global::Android.Manifest.Permission.ForegroundService)]
[assembly: UsesPermission(global::Android.Manifest.Permission.AccessNetworkState)]
namespace SyncShark.Android.Tests;

// An actual activity supplies a window for the picker/setup and an independently observable close.
[Activity(Exported = false)]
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
        using var disk = new TestStorage(context);
        using var first = new TestStorage.BinContext(context, disk.State);
        Check.Require(NetworkPolicy.AllowsMobileData(first), "default");
        NetworkPolicy.SetMobileData(first, false);
        using var reopened = new TestStorage.BinContext(context, disk.State);
        Check.Require(!NetworkPolicy.AllowsMobileData(reopened), "reopen");
        NetworkPolicy.SetMobileData(reopened, true);
        Check.Require(NetworkPolicy.AllowsMobileData(first), "enable");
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
            var notifications = (NotificationManager)context.GetSystemService(NotificationService)!;
            Check.Require(notifications.GetActiveNotifications().Any(n => n.Notification!.Flags.HasFlag(NotificationFlags.ForegroundService)), nameof(NotificationFlags.ForegroundService));
            runner.RunOnMainSync(activity.Finish);
            await activity.closed.Task.WaitAsync(limit.Token);
            var info = await api!.Call("host.get", new Empty(), limit.Token);
            Check.Require(info.IsOk() && ScreenHost.Value<HostInfo>(info.Value).State == HostInfo.Ready && !stopped.Task.IsCompleted, nameof(HostInfo.Ready));
            await ScreensTests.Overlay(runner, limit.Token);
        }
        finally
        {
            if (!activity.IsFinishing) runner.RunOnMainSync(activity.Finish);
            using var service = new Intent(context, typeof(SyncService));
            if (context.StopService(service))
            {
                await stopped.Task.WaitAsync(limit.Token);
                Check.Require(await SyncService.Api.WaitAsync(limit.Token) == null, nameof(SyncService.Api));
            }
        }
        Check.Require(stopped.Task.IsCompletedSuccessfully, nameof(SyncService.OnDestroy));
    }

    private static void Setup(Instrumentation runner, ServiceTests activity)
    {
        runner.RunOnMainSync(() => BatterySetup.ShowFirstRun(activity));
        runner.WaitForIdleSync();
        runner.RunOnMainSync(() => {
            var text = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<TextView>(global::Android.Resource.Id.Message)).Last(v => v?.IsShown == true)!.Text!;
            Check.Require(text.Contains(activity.GetString(activity.Resources!.GetIdentifier("battery_guidance", "string", activity.PackageName)), StringComparison.Ordinal), nameof(BatterySetup));
            ScreensTests.ClickDialog(global::Android.Resource.Id.Button2);
        });
        runner.WaitForIdleSync();
        runner.RunOnMainSync(() => {
            BatterySetup.ShowFirstRun(activity);
            Check.Require(!WindowInspector.GlobalWindowViews.Any(v => v.FindViewById<Button>(global::Android.Resource.Id.Button2)?.IsShown == true), nameof(BatterySetup.ShowFirstRun));
            var power = (PowerManager)activity.GetSystemService(PowerService)!;
            Check.Require(BatterySetup.ShouldWarn(activity) != power.IsIgnoringBatteryOptimizations(activity.PackageName), nameof(BatterySetup.ShouldWarn));
        });
    }
}
