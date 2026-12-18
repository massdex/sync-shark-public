using Android.App;
using Android.Content;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Runtime;

/// <summary>Updates the one quiet foreground entry only when its text or actions change.</summary>
internal sealed class SyncNotification(SyncService service, NotificationManager manager)
{
    // Android requires a nonzero foreground ID; the service owns one entry.
    private const int Id = 1;
    private (TrayState State, bool? Resume)? shown;

    internal void Render(System.Exception _ = null)
    {
        var status = SyncService.Status;
        bool? resume = status.Items is { Count: > 0 } pairs ? PairStateMapper.AllPaused(pairs) : null;
        if (shown == (status.State, resume)) return;
        using var open = new Intent(service, typeof(Screens.Main)).SetAction(Intent.ActionMain)
            .AddCategory(Intent.CategoryLauncher).AddFlags(ActivityFlags.NewTask);
        using var tap = PendingIntent.GetActivity(service, 0, open, PendingIntentFlags.Immutable);
        using var builder = new Notification.Builder(service, SyncService.Channel);
        builder.SetContentTitle(service.GetString(Resource.String.app_name)).SetContentIntent(tap)
            .SetSmallIcon(global::Android.Resource.Drawable.StatNotifySync).SetOngoing(true).SetOnlyAlertOnce(true)
            .SetContentText(PairStateMapper.StateText(status.State));
        if (resume is bool paused) Add(paused ? SyncNotificationActions.Resume : SyncNotificationActions.Pause,
            service.GetString(paused ? Resource.String.notification_resume_all : Resource.String.notification_pause_all));
        Add(SyncNotificationActions.Quit, ClientText.Get(ClientKey.Quit));
        using var entry = builder.Build();
        if (shown == null) service.StartForeground(Id, entry);
        else manager.Notify(Id, entry);
        shown = (status.State, resume);

        void Add(string action, string label)
        {
            using var intent = new Intent(action).SetPackage(service.PackageName);
            using var send = PendingIntent.GetBroadcast(service, 0, intent, PendingIntentFlags.Immutable);
            using var button = new Notification.Action.Builder((global::Android.Graphics.Drawables.Icon)null, label, send);
            builder.AddAction(button.Build());
        }
    }
}
