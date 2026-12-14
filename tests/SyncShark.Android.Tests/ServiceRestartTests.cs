using Android.App;
using Android.Net;
using Android.Net.Wifi;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Tests;

/// <summary>Changes the emulator's real network policy during host startup, then reopens during a failing stop.</summary>
internal static class ServiceRestartTests
{
    internal static async Task Run(Instrumentation runner)
    {
        var context = runner.TargetContext!;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        var deadline = limit.Token;
        var wifi = (WifiManager)context.GetSystemService(Context.WifiService)!;
        var automation = runner.UiAutomation!;
        automation.AdoptShellPermissionIdentity(global::Android.Manifest.Permission.AccessWifiState);
        bool restoreWifi;
        try { restoreWifi = wifi.IsWifiEnabled; } finally { automation.DropShellPermissionIdentity(); }
        bool restoreMobile = NetworkPolicy.AllowsMobileData(context);
        using var launch = new Intent(context, typeof(ServiceTests)).AddFlags(ActivityFlags.NewTask)!;
        var activity = (ServiceTests)runner.StartActivitySync(launch)!;
        using var service = new Intent(context, typeof(SyncService));
        await using var first = new TestHost(context);
        await using var next = new TestHost(context);
        var atTrim = Signal(); var finishStart = Signal(); var atStop = Signal(); var finishStop = Signal(); var nextDestroyed = Signal();
        var refused = new IOException("observer stop refused");
        const string id = "network";
        try {
            if (restoreWifi) await SetWifi(runner, false, deadline);
            NetworkPolicy.SetMobileData(context, true);
            var connectivity = (ConnectivityManager)context.GetSystemService(Context.ConnectivityService)!;
            while (connectivity.GetNetworkCapabilities(connectivity.ActiveNetwork)?.HasTransport(TransportType.Cellular) != true || !NetworkPolicy.HasInternet(context)) {
                deadline.ThrowIfCancellationRequested(); await Task.Yield();
            }
            await first.Open(observer => new StartupCursorTests.InterruptedWalk(observer, (_, _) => Task.CompletedTask, async () => {
                atStop.TrySetResult(); await finishStop.Task.WaitAsync(deadline); throw refused;
            }), local: new StartupFiles(first.Disk.Files, async () => { atTrim.TrySetResult(); await finishStart.Task.WaitAsync(deadline); }));
            await first.Add(id); await next.Open();
            SyncService.CreateHost = (_, _) => Task.FromResult(first.ServiceEndpoint);
            runner.RunOnMainSync(() => SyncService.Open(activity));
            var opened = SyncService.Api;
            await atTrim.Task.WaitAsync(deadline);
            // Trim follows membership creation. Even on allowed cellular there must be no launch until startup finishes.
            Check.Require(first.Observer == null && !opened.IsCompleted, "runner admitted during startup");
            NetworkPolicy.SetMobileData(context, false);
            finishStart.TrySetResult();
            var api = await opened.WaitAsync(deadline);
            async Task<PairInfo> Pair() => ScreenHost.Value<PairInfo>((await api.Call("pair.get", new PairId(id, true), deadline)).Value);
            var held = await Pair();
            Check.Require(!held.Running && !held.Definition.Rules.Paused && held.HoldReason == context.GetString(Resource.String.waiting_for_wifi), "service ignored startup network change");
            NetworkPolicy.SetMobileData(context, true);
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
            NetworkPolicy.SetMobileData(context, restoreMobile);
            runner.RunOnMainSync(activity.Finish);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            if (restoreWifi) await SetWifi(runner, true, cleanup.Token);
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task SetWifi(Instrumentation runner, bool enabled, CancellationToken deadline)
    {
        using var result = runner.UiAutomation!.ExecuteShellCommand(enabled ? "svc wifi enable" : "svc wifi disable");
        using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)result!.Fd, ownsHandle: false);
        using var reader = new StreamReader(new FileStream(handle, FileAccess.Read));
        await reader.ReadToEndAsync(deadline).WaitAsync(deadline);
    }
}
