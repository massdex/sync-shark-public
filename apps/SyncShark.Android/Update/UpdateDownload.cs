using System;
using System.IO;
using Android.App;
using Android.Content;
using Uri = Android.Net.Uri;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Owns DownloadManager rows; never removes a file by a path supplied by another app.</summary>
internal static class UpdateDownload
{
    private const string Mime = "application/vnd.android.package-archive";
    private static DownloadManager Service => (DownloadManager)Application.Context.GetSystemService(Context.DownloadService);

    internal static void Start(AndroidRelease offer, bool install)
    {
        var updates = UpdateCheck.Current;
        if (updates.State.Job != null || updates.State.Offer(updates.Installed) != offer) throw Invalid();
        var context = Application.Context;
        using var folder = context.GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads) ?? throw Invalid();
        using var file = new Java.IO.File(folder, Guid.NewGuid().ToString("N") + ".apk");
        using var target = Uri.FromFile(file);
        using var request = new DownloadManager.Request(Uri.Parse(offer.Url));
        request.SetDestinationUri(target).SetMimeType(Mime).SetAllowedOverMetered(true).SetAllowedOverRoaming(true)
            .SetTitle(context.GetString(Resource.String.app_name) + " " + offer.Version)
            .SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
        var id = Service.Enqueue(request);
        if (id < 0) throw Invalid();
        try { updates.Select(null, new(id, offer with { Notes = null }, target.ToString(), install)); }
        catch { Service.Remove(id); throw; }
        UpdateForeground.Refresh(UpdateForeground.Visible);
    }

    internal static UpdateDownloadState Read(UpdateJob job)
    {
        using var query = new DownloadManager.Query();
        using var row = Service.InvokeQuery(query.SetFilterById(job.Id)) ?? throw Invalid();
        if (!row.MoveToFirst()) return null;
        long Number(string column) => row.GetLong(row.GetColumnIndexOrThrow(column));
        string Value(string column) => row.GetString(row.GetColumnIndexOrThrow(column));
        var status = (DownloadStatus)Number(DownloadManager.ColumnStatus);
        if (!job.Matches(Number(DownloadManager.ColumnId), Value(DownloadManager.ColumnUri), Value(DownloadManager.ColumnLocalUri), status)) return null;
        return new(job.Id, status, Number(DownloadManager.ColumnBytesDownloadedSoFar),
            Number(DownloadManager.ColumnTotalSizeBytes), Number(DownloadManager.ColumnLastModifiedTimestamp), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    internal static bool Complete(UpdateJob job) => job is { Failed: false } && UpdateCheck.Current.State.Job == job && Read(job)?.Complete == true;

    internal static Stream Open(UpdateJob job)
    {
        if (!Complete(job)) throw Invalid();
        using var file = Service.OpenDownloadedFile(job.Id) ?? throw Invalid();
        return new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)file.DetachFd(), true), FileAccess.Read);
    }

    internal static void Clear(UpdateJob job)
    {
        var updates = UpdateCheck.Current;
        if (job == null || updates.State.Job != job) throw Invalid();
        if (job.Session is int session) UpdateInstallerSession.Abandon(session);
        if (Read(job) != null) Remove(job);
        UpdateDownloadReceiver.Dismiss(job);
        updates.Select(job, null);
    }

    private static void Remove(UpdateJob job)
    {
        if (Service.Remove(job.Id) == 0 && Read(job) != null) throw Invalid();
    }

    internal static bool Sample(Activity activity, UpdateCheck updates)
    {
        if (updates.State.Job is not {} job) return false;
        if (job.Asset.Version <= updates.Installed)
        {
            Clear(job);
            return false;
        }
        if (job.Failed) return false;
        var sample = Read(job)?.Measure(updates.Progress);
        if (sample?.Status == DownloadStatus.Failed)
        {
            // Keep the failed choice for Retry, not the failed download or its files.
            Remove(job);
            updates.Select(job, job with { Failed = true, InstallWhenReady = false });
            return false;
        }
        updates.Display(sample);
        if (job.Launch(sample))
            activity.StartActivity(UpdateInstallActivity.For(activity, job.Id));
        return sample?.Pending == true;
    }
}
