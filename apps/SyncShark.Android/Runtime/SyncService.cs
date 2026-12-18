using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using SyncShark.Host;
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
    private NetworkPolicy network;
    internal static bool NotificationsAllowed(Context context)
    {
        var manager=(NotificationManager)context.GetSystemService(NotificationService);
        return NotificationsAllowed(manager.AreNotificationsEnabled(),manager.GetNotificationChannel(Channel)?.Importance);
    }
    internal static bool NotificationsAllowed(bool packageAllowed,NotificationImportance? importance) =>
        packageAllowed && importance.HasValue && importance!=NotificationImportance.None;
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
        actions = new SyncNotificationActions(this);
        actions.Register();
        notification = new SyncNotification(this, notifications);
        notification.Render();
        Status.Changed += notification.Render;
        current = this;
        network = new NetworkPolicy { Changed = Reconcile };
        network.Register(this);
        Reconcile();
    }

    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId) => StartCommandResult.Sticky;
    public override IBinder OnBind(Intent intent) => null;

    public override void OnDestroy()
    {
        Status.Changed -= notification.Render;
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

    private static void Fail(TaskCompletionSource<HostApi> target, Exception error)
    {
        target.TrySetException(new System.ComponentModel.WarningException(
            global::Android.App.Application.Context.GetString(Resource.String.host_unavailable), error));
        global::Android.Util.Log.Error(nameof(SyncService), error.GetType().Name);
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
        await Task.Run(() => NetworkPolicy.Apply(this, runner, policy, token), token);
        applied = policy;
    }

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
