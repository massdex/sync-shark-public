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
    // Android requires a nonzero notification ID; this service owns exactly one notification.
    private const int NotificationId = 1;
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
    private static bool reconciling;
    private static CancellationTokenSource lifetime;

    /// <summary>Set by the application before Android starts a service, including after process recreation.</summary>
    public static Func<Action, CancellationToken, Task<(Runner Host, HostApi Api)>> CreateHost { private get; set; }
    // The same endpoint is awaited before Android delivers OnCreate and while the runner starts.
    private static TaskCompletionSource<HostApi> endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Completes with the running endpoint, or null once the service is destroyed.</summary>
    public static Task<HostApi> Api => endpoint.Task;

    /// <summary>Start from the visible activity, not a receiver triggered by boot or connectivity.</summary>
    public static void Open(Context context)
    {
        if (current == null && Api.IsCompleted) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var intent = new Intent(context, typeof(SyncService));
        context.StartForegroundService(intent);
    }

    public override void OnCreate()
    {
        base.OnCreate();
        var notifications = (NotificationManager)GetSystemService(NotificationService);
        notifications.CreateNotificationChannel(new NotificationChannel(Channel, GetString(Resource.String.background_sync), NotificationImportance.Low));
        var notification = new Notification.Builder(this, Channel);
        StartForeground(NotificationId, notification.SetContentTitle(ApplicationInfo.LoadLabel(PackageManager))
            .SetContentText(GetString(Resource.String.sync_service_running)).SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync).SetOngoing(true).Build());
        current = this;
        network = new NetworkPolicy { Changed = Reconcile };
        network.Register(this);
        Reconcile();
    }

    public override StartCommandResult OnStartCommand(Intent intent, StartCommandFlags flags, int startId) => StartCommandResult.Sticky;
    public override IBinder OnBind(Intent intent) => null;

    public override void OnDestroy()
    {
        UnregisterReceiver(network);
        current = null;
        Reconcile();
        base.OnDestroy();
    }

    // Lifecycle and receiver callbacks run on Android's main thread. Each await resumes there;
    // rereading current state avoids queuing one start/stop operation per broadcast.
    private static async void Reconcile()
    {
        if (reconciling) {
            if (lifetime != null && current != hosting) lifetime.Cancel();
            return;
        }
        reconciling = true;
        try {
            while (true) {
                if (hosting != current) {
                    if (Api.IsCompleted) endpoint = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (hosting != null) await StopHost();
                    else await StartHost(current);
                    continue;
                }
                if (current == null) { endpoint.TrySetResult(null); return; }
                var policy = NetworkPolicy.Evaluate(current);
                bool held = policy != NetworkPolicy.Decision.Allowed;
                await runner.SetRunnersHeldAsync(held, CancellationToken.None, reason: policy == NetworkPolicy.Decision.WaitingForWifi ? current.GetString(Resource.String.waiting_for_wifi) : null);
                if (hosting == current && policy == NetworkPolicy.Evaluate(current)) return;
            }
        } finally { reconciling = false; }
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
            var policy = NetworkPolicy.Evaluate(service);
            await runner.SetRunnersHeldAsync(policy != NetworkPolicy.Decision.Allowed, token, reason: policy == NetworkPolicy.Decision.WaitingForWifi ? service.GetString(Resource.String.waiting_for_wifi) : null);
            await Task.Run(() => runner.StartAsync(token));
            token.ThrowIfCancellationRequested();
            endpoint.SetResult(session.Api);
        } catch (System.OperationCanceledException) when (token.IsCancellationRequested) { await StopHost(); }
    }

    private static async Task StopHost()
    {
        lifetime.Cancel();
        if (runner != null) await Task.Run(() => runner.StopAsync(CancellationToken.None));
        lifetime.Dispose();
        lifetime = null;
        runner = null;
        hosting = null;
    }
}
