using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using SyncShark.Android.Runtime;

namespace SyncShark.Android.Update;

/// <summary>Notifies about a verified download, without starting an activity in the background.</summary>
[BroadcastReceiver(Exported = false)]
[IntentFilter(new[] { DownloadManager.ActionDownloadComplete })]
public sealed class UpdateDownloadReceiver : BroadcastReceiver
{
    private const string Channel = "app-updates";
    private static NotificationManager Notifications => (NotificationManager)Application.Context.GetSystemService(Context.NotificationService);
    internal static void Dismiss(UpdateJob job) => Notifications.Cancel(Channel, job.Id.GetHashCode());

    /// <summary>Ignores unrelated broadcasts and rechecks the job after asynchronous verification.</summary>
    public override async void OnReceive(Context context, Intent intent)
    {
        if (intent?.Action != DownloadManager.ActionDownloadComplete) return;
        var pending = GoAsync();
        try
        {
            var updates = UpdateCheck.Current;
            if (updates.State.Job is not { Failed: false } job || job.Asset.Version <= updates.Installed ||
                job.Id != intent.GetLongExtra(DownloadManager.ExtraDownloadId, -1)) return;
            var manager = Notifications;
            manager.CreateNotificationChannel(new NotificationChannel(Channel, context.GetString(Resource.String.app_updates), NotificationImportance.High));
            if (!SyncService.NotificationsAllowed(manager.AreNotificationsEnabled(), manager.GetNotificationChannel(Channel)?.Importance)) return;
            await UpdateArtifact.Verify(job, _ => Notify(context, job, manager), CancellationToken.None);
        }
        catch (Exception error) when (UpdateCheck.Failure(error))
        {
            global::Android.Util.Log.Warn(Channel, context.GetString(Resource.String.update_verify_failed));
        }
        finally { pending.Finish(); }
    }

    private static Task Notify(Context context, UpdateJob job, NotificationManager manager)
    {
        using var intent = UpdateInstallActivity.For(context, job.Id).AddFlags(ActivityFlags.NewTask);
        using var tap = PendingIntent.GetActivity(context, 0, intent, PendingIntentFlags.Immutable);
        using var builder = new Notification.Builder(context, Channel);
        using var notice = builder.SetSmallIcon(Resource.Mipmap.ic_launcher).SetOnlyAlertOnce(true).SetAutoCancel(true)
            .SetContentTitle(context.GetString(Resource.String.update_ready)).SetContentText(job.Asset.Version.ToString())
            .SetContentIntent(tap).Build();
        manager.Notify(Channel, job.Id.GetHashCode(), notice);
        return Task.CompletedTask;
    }
}
