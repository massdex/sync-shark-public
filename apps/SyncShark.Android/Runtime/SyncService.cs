using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using SyncShark.Host;
using Runner = SyncShark.Host.Host;

namespace SyncShark.Android.Runtime;

/// <summary>Keeps one shared sync runner in the app process while the selected network is available.</summary>
[Service(Name = "io.massdex.syncshark.SyncService", Exported = false, StopWithTask = false)]
public sealed class SyncService : Service
{
    private const string Channel = "background-sync";
    private const string ChannelName = "Background sync";
    private const string ServiceText = "Sync service running";
    // Android requires a nonzero notification ID; this service owns exactly one notification.
    private const int NotificationId = 1;
    private NetworkPolicy network;
    private static SyncService current;
    private static SyncService hosting;
    private static Runner runner;
    private static bool reconciling;
    private static CancellationTokenSource starting;

    /// <summary>Set by the application before Android starts a service, including after process recreation.</summary>
    public static Func<Action, CancellationToken, Task<(Runner Host, HostApi Api)>> CreateHost { private get; set; }
    /// <summary>The current host's in-process endpoint; absent while stopped or starting.</summary>
    public static HostApi Api { get; private set; }

    /// <summary>Start from the visible activity, not a receiver triggered by boot or connectivity.</summary>
    public static void Open(Context context)
    {
        var intent = new Intent(context, typeof(SyncService));
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
        else context.StartService(intent);
    }

    public override void OnCreate()
    {
        base.OnCreate();
        Notification.Builder notification;
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) {
            var notifications = (NotificationManager)GetSystemService(NotificationService);
            notifications.CreateNotificationChannel(new NotificationChannel(Channel, ChannelName, NotificationImportance.Low));
            notification = new Notification.Builder(this, Channel);
        } else {
            notification = new Notification.Builder(this).SetPriority((int)NotificationPriority.Low);
        }
        StartForeground(NotificationId, notification.SetContentTitle(ApplicationInfo.LoadLabel(PackageManager))
            .SetContentText(ServiceText).SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync).SetOngoing(true).Build());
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
            if (starting != null && (current != hosting || !NetworkPolicy.CanSync(hosting))) starting.Cancel();
            return;
        }
        reconciling = true;
        try {
            while (true) {
                var desired = current != null && NetworkPolicy.CanSync(current) ? current : null;
                if (hosting == desired && (runner == null || Api != null)) return;
                if (runner != null) {
                    Api = null;
                    await Task.Run(() => runner.StopAsync(CancellationToken.None));
                    runner = null;
                    hosting = null;
                    continue;
                }
                hosting = desired;
                using var startup = new CancellationTokenSource();
                starting = startup;
                try {
                    var session = await Task.Run(() => CreateHost(desired.StopSelf, startup.Token));
                    runner = session.Host;
                    startup.Token.ThrowIfCancellationRequested();
                    await Task.Run(() => runner.StartAsync(startup.Token));
                    startup.Token.ThrowIfCancellationRequested();
                    Api = session.Api;
                } catch (OperationCanceledException) when (startup.IsCancellationRequested) {
                    if (runner == null) hosting = null;
                } finally { starting = null; }
            }
        } finally { reconciling = false; }
    }
}
