using Android.App;
using Android.Net;
using Android.Net.Wifi;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using static SyncShark.Core.Store.AppSettingsEdits;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Changes the emulator's real network policy during host startup, then reopens during a failing stop.</summary>
internal static class ServiceRestartTests
{
    internal static async Task Run(Instrumentation runner)
    {
        var context = runner.TargetContext!;
        using var limit = new CancellationTokenSource(Check.HangLimit);
        var deadline = limit.Token;
        var restoreWifi = WifiEnabled(runner);
        var activity = ServiceActivity.Launch(runner, context);
        using var service = new Intent(context, typeof(SyncService));
        await using var first = new TestHost(context);
        await using var next = new TestHost(context);
        var atTrim = Signal(); var finishStart = Signal(); var atStop = Signal(); var finishStop = Signal(); var nextDestroyed = Signal();
        var refused = new IOException("observer stop refused");
        const string id = "network";
        try {
            if (restoreWifi) await SetRadio(runner, "wifi", false, deadline);
            var connectivity = (ConnectivityManager)context.GetSystemService(Context.ConnectivityService)!;
            while (connectivity.GetNetworkCapabilities(connectivity.ActiveNetwork)?.HasTransport(TransportType.Cellular) != true || !NetworkPolicy.HasInternet(context)) {
                deadline.ThrowIfCancellationRequested(); await Task.Yield();
            }
            await first.Open(observer => new InterruptedWalk(observer, (_, _) => Task.CompletedTask, async () => {
                atStop.TrySetResult(); await finishStop.Task.WaitAsync(deadline); throw refused;
            }), local: new StartupFiles(first.Disk.Files, async () => { atTrim.TrySetResult(); await finishStart.Task.WaitAsync(deadline); }) { EmptyBin = first.Disk.Files.EmptyBin });
            await first.Add(id); await next.Open();
            SyncService.CreateHost = (_, _) => Task.FromResult(first.ServiceEndpoint);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            var opened = SyncService.Api;
            await atTrim.Task.WaitAsync(deadline);
            await OfflineSignIn(runner, context, deadline);
            // Trim follows membership creation. Even on allowed cellular there must be no launch until startup finishes.
            Check.Require(first.Observer == null && !opened.IsCompleted, "runner admitted during startup");
            await first.Store.SetAppSettingsAsync(false, null, null, null, deadline, mobileData: false);
            var api = (await SizeAfterStart(runner, context, () => { finishStart.TrySetResult(); return opened.WaitAsync(deadline); }))!;
            async Task<PairInfo> Pair() => ScreenHost.Value<PairInfo>((await api.Call("pair.get", new PairId(id, true), deadline)).Value);
            var held = await Pair();
            Check.Require(!held.Running && !held.Definition.Rules.Paused && held.HoldReason == context.GetString(Resource.String.waiting_for_wifi), "service ignored the choice saved during its start");
            Check.Require(!await NetworkPolicy.MobileData(context).WaitAsync(deadline), "the saved choice was not read");
            await NetworkPolicy.SetMobileData(context, true).WaitAsync(deadline);
            while ((await Pair()).CurrentLog == null) { deadline.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(context.StopService(service), "stop first service");
            await atStop.Task.WaitAsync(deadline);
            var stopping = SyncService.Api;
            SyncService.CreateHost = (_, token) => { token.Register(() => nextDestroyed.TrySetResult()); return Task.FromResult(next.ServiceEndpoint); };
            runner.RunOnMainSync(() => SyncService.Open(activity));
            var reopened = SyncService.Api;
            finishStop.TrySetResult();
            try { await stopping.WaitAsync(deadline); throw new InvalidDataException("old stop reported success"); }
            catch (System.ComponentModel.WarningException error) when (error.InnerException == refused) { }
            Check.Require(await reopened.WaitAsync(deadline) == next.ServiceEndpoint.Api && !nextDestroyed.Task.IsCompleted, "old stop faulted replacement");
            Check.Require(context.StopService(service), "stop replacement");
            await nextDestroyed.Task.WaitAsync(deadline);
            Check.Require(await SyncService.Api.WaitAsync(deadline) == null, "replacement shutdown");
        } finally {
            finishStart.TrySetResult(); finishStop.TrySetResult();
            context.StopService(service);
            runner.RunOnMainSync(activity.Finish);
            using var cleanup = new CancellationTokenSource(Check.HangLimit);
            if (restoreWifi) await SetRadio(runner, "wifi", true, cleanup.Token);
        }
    }

    // Wi-Fi is off, cellular was verified above, and the held startup keeps Connect from completing and replacing Settings.
    private static async Task OfflineSignIn(Instrumentation runner, Context context, CancellationToken deadline)
    {
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = UiWait.Start<Main>(runner, intent);
        try {
            runner.RunOnMainSync(() => main.Navigation.SelectedItemId = Resource.Id.tab_settings);
            var page = main.Page;
            var banner = main.FindViewById<TextView>(Resource.Id.screen_message)!;
            var offline = main.GetString(Resource.String.sign_in_offline);
            void Connect() {
                var label = main.GetString(Resource.String.connect_dropbox_account);
                var row = UiWait.Tree(page).Single(v => v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text == label);
                Check.Require(row.IsShown && row.PerformClick(), nameof(Resource.String.connect_dropbox_account));
            }
            try {
                await SetRadio(runner, "data", false, deadline);
                await UiWait.Rendered(runner, main, () => page.IsShown && !NetworkPolicy.HasInternet(main));
                runner.RunOnMainSync(() => {
                    Connect(); Check.Require(banner.IsShown && banner.Text == offline, "Missing offline sign-in warning");
                    Connect(); Check.Require(banner.IsShown && banner.Text == offline, "Still offline after retry");
                });
            } finally {
                using var cleanup = new CancellationTokenSource(Check.HangLimit);
                await SetRadio(runner, "data", true, cleanup.Token);
            }
            await UiWait.Rendered(runner, main, () => NetworkPolicy.HasInternet(main));
            runner.RunOnMainSync(() => {
                Check.Require(banner.IsShown && banner.Text == offline, "Warning disappeared before Connect");
                Connect();
                Check.Require(!SyncService.Api.IsCompleted && main.Page == page && !banner.IsShown, "Offline warning survived online Connect");
                main.Message(nameof(OfflineSignIn)); Connect();
                Check.Require(banner.IsShown && banner.Text == nameof(OfflineSignIn), "Connect cleared unrelated feedback");
            });
        } finally { runner.RunOnMainSync(main.Finish); }
    }

    /// <summary>The host keeps the size of the bin, so until it has started Settings says that it loads and can ask for nothing more. The size then comes without a tap. Red when it goes on loading.</summary>
    private static async Task<T> SizeAfterStart<T>(Instrumentation runner, Context context, Func<Task<T>> start)
    {
        using var intent = new Intent(context, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = UiWait.Start<Main>(runner, intent);
        try {
            bool Says(string text, bool enabled) => UiWait.Tree(main.Page).Single(v => v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text == ClientText.Get(ClientKey.FilesSize)) is var size &&
                size.Enabled == enabled && size.FindViewById<TextView>(Resource.Id.row_detail) is { Visibility: global::Android.Views.ViewStates.Visible } said && said.Text == text;
            runner.RunOnMainSync(() => {
                main.Navigation.SelectedItemId = Resource.Id.tab_settings;
                Check.Require(Says(ClientText.Get(ClientKey.LoadingRows), false) && !SyncService.Api.IsCompleted, $"The bin does not say that it loads during startup, start {SyncService.Api.Status}");
            });
            var started = await start();
            await UiWait.Rendered(runner, main, () => Says("0 B", true), "the size after a slow start");
            return started;
        } finally { runner.RunOnMainSync(main.Finish); }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>The setting itself: a phone can have Wi-Fi on and use another network.</summary>
    internal static bool WifiEnabled(Instrumentation runner)
    {
        var wifi = (WifiManager)runner.TargetContext!.GetSystemService(Context.WifiService)!;
        var automation = runner.UiAutomation!;
        automation.AdoptShellPermissionIdentity(global::Android.Manifest.Permission.AccessWifiState);
        try { return wifi.IsWifiEnabled; } finally { automation.DropShellPermissionIdentity(); }
    }
    internal static async Task SetRadio(Instrumentation runner, string radio, bool enabled, CancellationToken deadline)
    {
        using var result = runner.UiAutomation!.ExecuteShellCommand($"svc {radio} {(enabled ? "enable" : "disable")}");
        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)result!.Fd, ownsHandle: false);
        using var reader = new StreamReader(new FileStream(handle, FileAccess.Read));
        await reader.ReadToEndAsync(deadline).WaitAsync(deadline);
    }
}
