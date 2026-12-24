#nullable enable
using System;
using Android.App;
using Android.Content;
using Android.Content.PM;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Update;

/// <summary>Returns PackageInstaller's answer only to the foreground activity that submitted the job.</summary>
[BroadcastReceiver(Exported = false)]
public sealed class UpdateInstallResult : BroadcastReceiver
{
    internal static UpdateInstallActivity? Owner { get; set; }

    /// <summary>Accepts an Android confirmation only for the current session and selected job.</summary>
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent == null) return;
        var session = intent.GetIntExtra(PackageInstaller.ExtraSessionId, -1);
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        if (status == PackageInstallStatus.Success)
        {
            LogFiles.Result(nameof(UpdateInstallResult), status.ToString());
            return;
        }
        try
        {
            var current = UpdateSelection.Current;
            var job = current.State.Job;
            if (job?.Session != session || job.Id != intent.GetLongExtra(DownloadManager.ExtraDownloadId, -1)) return;
            if (status == PackageInstallStatus.PendingUserAction && Owner is { IsFinishing: false } owner &&
                UpdateForeground.Visible == owner && UpdateDownload.Complete(current, job) &&
                context.PackageManager!.CanRequestPackageInstalls() && intent.GetParcelableExtra(Intent.ExtraIntent) is Intent confirmation)
            {
                owner.StartActivity(confirmation);
                LogFiles.Result(nameof(UpdateInstallResult), status.ToString());
                owner.Finish();
                return;
            }
            if (status == PackageInstallStatus.PendingUserAction) UpdateInstallerSession.Abandon(session);
            LogFiles.Result(nameof(UpdateInstallResult), status == PackageInstallStatus.PendingUserAction ? LogLine.Stopped : status.ToString(),
                detail: intent.GetStringExtra(PackageInstaller.ExtraStatusMessage) ?? "");
            current.Select(job, job with { Session = null });
            Owner?.Fail(Resource.String.update_stopped);
        }
        catch (Exception error) when (UpdateFailure.Explains(error))
        {
            UpdateFailure.Log(nameof(UpdateInstallResult), error);
            Owner?.Fail(Resource.String.update_verify_failed);
        }
    }
}
