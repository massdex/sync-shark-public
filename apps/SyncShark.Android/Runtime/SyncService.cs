using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host;
using Appearance = SyncShark.Android.Screens.Appearance;
using Runner = SyncShark.Host.Host;

namespace SyncShark.Android.Runtime;

/// <summary>Keeps the account endpoint available and holds only pair runners on restricted networks.</summary>
[Service(Name = "io.massdex.syncshark.SyncService", Exported = false)]
public sealed class SyncService : Service
{
    internal const string Channel = "background-sync";
    internal static SyncStatus Status { get; } = new();
    private SyncNotification notification;
    private SyncNotificationActions actions;
    private NetworkChanges network;
    internal static bool NotificationsAllowed(Context context)
    {
        var manager = (NotificationManager)context.GetSystemService(NotificationService);
        return NotificationsAllowed(manager.AreNotificationsEnabled(), manager.GetNotificationChannel(Channel)?.Importance);
    }
    internal static bool NotificationsAllowed(bool packageAllowed, NotificationImportance? importance) =>
        packageAllowed && importance.HasValue && importance != NotificationImportance.None;
    private static SyncService current;
    private static SyncService hosting;
    private static Runner runner;
    private HostApi api;
    private NetworkPolicy.Decision? applied;
    private TaskCompletionSource<HostApi> stopping;
    private CancellationTokenSource release;
    private static bool reconciling;
    private static CancellationTokenSource lifetime;
    internal static CancellationToken Lifetime => lifetime.Token;

    /// <summary>Set by the application before Android starts a service, including after process recreation.</summary>
    public static Func<Action, CancellationToken, Task<(Runner Host, HostApi Api)>> CreateHost { private get; set; }
    /// <summary>The app's own log, set by the application with <see cref="CreateHost"/>.</summary>
    internal static ILog AppLog { private get; set; }
    // The same endpoint is awaited before Android delivers OnCreate and while the runner starts.
    private static volatile TaskCompletionSource<HostApi> endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes with the running endpoint, or null once the service is destroyed.</summary>
    public static Task<HostApi> Api => endpoint.Task;

    /// <summary>Start from the visible activity, not a receiver triggered by boot or connectivity.</summary>
    public static void Open(Context context)
    {
        if (current != null) return;
        PrepareOpen();
        using var intent = new Intent(context, typeof(SyncService));
        try { context.StartForegroundService(intent); }
        catch (Java.Lang.RuntimeException error) { Fail(endpoint, error); }
    }

    private static void PrepareOpen()
    {
        if (Api.IsCompleted || endpoint == hosting?.stopping) {
            endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Status.Starting();
        }
    }

    public override void OnCreate()
    {
        base.OnCreate();
        var notifications = (NotificationManager)GetSystemService(NotificationService);
        notifications.CreateNotificationChannel(new NotificationChannel(Channel, GetString(Resource.String.background_sync), NotificationImportance.Low));
        PrepareOpen();
        notification = new SyncNotification(this, notifications);
        actions = new SyncNotificationActions(this, notification);
        actions.Register();
        notification.Render();
        Status.Changed += notification.Render;
        current = this;
        network = new NetworkChanges { Changed = Reconcile };
        network.Register(this);
        Reconcile();
    }

    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId) => StartCommandResult.Sticky;
    public override IBinder OnBind(Intent intent) => null;

    public override void OnDestroy()
    {
        Status.Changed -= notification.Render;
        notification.Stop();
        Status.Stop();
        UnregisterReceiver(actions);
        UnregisterReceiver(network);
        current = null;
        if (Api.IsCompletedSuccessfully) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
        stopping = endpoint;
        if (hosting == this) lifetime.Cancel();
        else stopping.TrySetResult(null);
        Reconcile();
        base.OnDestroy();
    }

    // Lifecycle and receiver callbacks run on Android's main thread. Each await resumes there;
    // rereading current state avoids queuing one start/stop operation per broadcast.
    private static async void Reconcile()
    {
        if (reconciling) {
            if (current?.release != null && NetworkPolicy.Evaluate(current) != NetworkPolicy.Decision.Allowed)
                current.release.Cancel();
            return;
        }
        reconciling = true;
        try {
            while (true) {
                if (hosting != current && hosting != null) { await StopHost(); continue; }
                var service = current;
                if (service == null || Api.IsFaulted) return;
                try {
                    if (hosting == null) { await StartHost(service); continue; }
                    var policy = NetworkPolicy.Evaluate(service);
                    if (service.applied == policy) {
                        if (endpoint.TrySetResult(service.api)) Status.Refresh();
                        // NetworkPolicy announces each restore, so a restored choice arrives here too.
                        if (BatterySetup.IsHonor) _ = MagicCapsule().ContinueWith(read => LogFiles.Result(nameof(MagicCapsule), ApiResult.Failed,
                            detail: RunLog.FailureTag(read.Exception.InnerException)), TaskContinuationOptions.OnlyOnFaulted);
                        return;
                    }
                    await service.ApplyCurrentPolicy(policy);
                } catch (Exception error) when (error is not OutOfMemoryException) {
                    if (service != current) { Fail(service.stopping, error); continue; }
                    if (Api.IsCompleted) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    Fail(endpoint, error);
                    service.StopSelf();
                    return;
                }
            }
        } finally { reconciling = false; }
    }

    /// <summary>Reads the saved choice to show sync in the pill of an HONOR phone, and lets the notification follow it.</summary>
    internal static async Task<bool> MagicCapsule()
    {
        // Sync shows in the pill until the user turns it off.
        var shown = (await Appearance.Saved())?.MagicCapsule ?? true;
        current?.notification.ShowCapsule(shown);
        return shown;
    }

    /// <summary>Saves the user's choice through the host, then lets the notification follow it; a choice that cannot be saved changes nothing.</summary>
    internal static async Task SetMagicCapsule(bool shown)
    {
        try { await Appearance.Send(new HostSettings(MagicCapsule: shown)); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            LogFiles.Result(nameof(SetMagicCapsule), ApiResult.Failed, detail: RunLog.FailureTag(error));
            throw;
        }
        LogFiles.Result(nameof(SetMagicCapsule), ApiResult.Ok, detail: shown.ToString());
        current?.notification.ShowCapsule(shown);
    }

    private static void Fail(TaskCompletionSource<HostApi> target, Exception error)
    {
        // Thrown here, because LogFiles.Report knows our sentences by who threw them.
        try { throw new System.ComponentModel.WarningException(global::Android.App.Application.Context.GetString(Resource.String.host_unavailable), error); }
        catch (System.ComponentModel.WarningException said) { target.TrySetException(said); }
        AppLog.Result(nameof(SyncService), LogLine.Stopped, error: error);
    }

    private async Task ApplyCurrentPolicy(NetworkPolicy.Decision policy)
    {
        using var pending = policy == NetworkPolicy.Decision.Allowed
            ? CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token) : null;
        release = pending;
        try { await ApplyPolicy(policy, pending?.Token ?? lifetime.Token); }
        catch (System.OperationCanceledException) when (pending?.IsCancellationRequested == true || lifetime.IsCancellationRequested) {
            applied = null; // The host may already have admitted part of the release.
        } finally { release = null; }
    }

    private async Task ApplyPolicy(NetworkPolicy.Decision policy, CancellationToken token)
    {
        var changed = applied != policy;
        await Task.Run(() => Hold(this, runner, policy, token), token);
        applied = policy;
        if (changed) LogFiles.Result(nameof(NetworkPolicy), ApiResult.Ok, detail: policy.ToString());
    }

    internal static Task Hold(Context context, Runner host, NetworkPolicy.Decision policy, CancellationToken token) =>
        host.SetRunnersHeldAsync(policy != NetworkPolicy.Decision.Allowed, token,
            reason: policy switch
            {
                NetworkPolicy.Decision.WaitingForWifi => context.GetString(Resource.String.waiting_for_wifi),
                NetworkPolicy.Decision.Offline => context.GetString(Resource.String.waiting_for_network),
                _ => null
            });

    private static async Task StartHost(SyncService service)
    {
        hosting = service;
        lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        try {
            var session = await Task.Run(() => CreateHost(service.StopSelf, token));
            runner = session.Host;
            token.ThrowIfCancellationRequested();
            // Build membership held: the network seen before an asynchronous start cannot admit transfers afterwards.
            await service.ApplyPolicy(NetworkPolicy.Decision.Offline, token);
            await Task.Run(() => runner.StartAsync(token));
            service.api = session.Api;
        } catch (System.OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static async Task StopHost()
    {
        try {
            if (runner != null) await Task.Run(() => runner.StopAsync(CancellationToken.None));
            hosting.stopping.TrySetResult(null);
        } catch (Exception error) when (error is not OutOfMemoryException) {
            Fail(hosting.stopping, error);
        } finally {
            lifetime.Dispose();
            lifetime = null;
            runner = null;
            hosting = null;
        }
    }
}
