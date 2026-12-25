using System;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Update;

/// <summary>Notifies about a verified download, without starting an activity in the background.</summary>
// Android's download provider sends the completion under its own user ID, so only an exported receiver gets it.
// OnReceive acts on nothing but the saved job, whose file is verified again.
[BroadcastReceiver(Exported = true)]
[IntentFilter(new[] { DownloadManager.ActionDownloadComplete })]
public sealed class UpdateDownloadReceiver : BroadcastReceiver
{
    private const string Channel = "app-updates";
    private static NotificationManager Notifications => (NotificationManager)Application.Context.GetSystemService(Context.NotificationService)!;
    internal static void Dismiss(UpdateJob job) => Notifications.Cancel(Channel, job.Id.GetHashCode());

    /// <summary>Ignores unrelated broadcasts and rechecks the job after asynchronous verification.</summary>
    // Android gives a receiver seconds, and the check of a whole package has no such bound: the broadcast ends at the first wait. The process
    // goes on with the running service; without one, the next return to the app follows the finished download.
    public override async void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent?.Action != DownloadManager.ActionDownloadComplete) return;
        try
        {
            var updates = UpdateSelection.Current;
            if (updates.State.Job is not { Failed: false } job || job.Asset.Version <= updates.Installed ||
                job.Id != intent.GetLongExtra(DownloadManager.ExtraDownloadId, -1)) return;
            if (UpdateDownload.Read(job)?.Complete == true)
                LogFiles.Result(nameof(UpdateDownload), ApiResult.Ok, detail: job.Asset.Version.ToString());
            var manager = Notifications;
            manager.CreateNotificationChannel(new NotificationChannel(Channel, ClientText.Get(ClientKey.UpdatesTitle), NotificationImportance.High));
            if (!SyncService.NotificationsAllowed(manager.AreNotificationsEnabled(), manager.GetNotificationChannel(Channel)?.Importance))
            {
                LogFiles.Result(nameof(UpdateDownloadReceiver), ApiResult.Refused);
                return;
            }
            await UpdateArtifact.Verify(updates, job, _ => Notify(context, job, manager), CancellationToken.None);
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(UpdateDownloadReceiver), error);
        }
    }

    private static Task Notify(Context context, UpdateJob job, NotificationManager manager)
    {
        using var intent = UpdateInstallActivity.For(context, job.Id).AddFlags(ActivityFlags.NewTask);
        using var tap = PendingIntent.GetActivity(context, 0, intent, PendingIntentFlags.Immutable)!;
        using var builder = new Notification.Builder(context, Channel);
        using var notice = builder.SetSmallIcon(global::Android.Resource.Drawable.StatSysDownloadDone)!.SetOnlyAlertOnce(true)!.SetAutoCancel(true)!
            .SetContentTitle(context.GetString(Resource.String.update_ready))!.SetContentText(job.Asset.Version.ToString())!
            .SetContentIntent(tap)!.Build()!;
        manager.Notify(Channel, job.Id.GetHashCode(), notice);
        LogFiles.Result(nameof(UpdateDownloadReceiver), ApiResult.Ok, detail: job.Asset.Version.ToString());
        return Task.CompletedTask;
    }
}
