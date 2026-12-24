#nullable enable
using System;
using System.IO;
using Android.App;
using Android.Content;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using Uri = Android.Net.Uri;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Owns DownloadManager rows; never removes a file by a path supplied by another app.</summary>
internal static class UpdateDownload
{
    private const string Extension = ".apk";
    private const string Mime = "application/vnd.android.package-archive";
    private static DownloadManager Service => (DownloadManager)Application.Context.GetSystemService(Context.DownloadService)!;

    internal static void Start(UpdateSelection updates, AndroidRelease offer, bool install)
    {
        if (updates.State.Job != null || updates.State.Offer(updates.Installed) != offer) throw Invalid();
        var context = Application.Context;
        using var folder = Folder();
        using var file = new Java.IO.File(folder, Guid.NewGuid().ToString("N") + Extension);
        using var target = Uri.FromFile(file)!;
        using var request = new DownloadManager.Request(Uri.Parse(offer.Url));
        request.SetDestinationUri(target)!.SetMimeType(Mime)!.SetAllowedOverMetered(true)!.SetAllowedOverRoaming(true)!
            .SetTitle(context.GetString(Resource.String.app_name) + " " + offer.Version)!
            .SetNotificationVisibility(DownloadVisibility.VisibleNotifyCompleted);
        var id = Service.Enqueue(request);
        if (id < 0) throw Invalid();
        try { updates.Select(null, new(id, offer with { Notes = null }, target.ToString()!, install)); }
        catch { Service.Remove(id); throw; }
        LogFiles.Result(nameof(UpdateDownload), LogLine.Requested, detail: offer.Version.ToString());
        UpdateForeground.Refresh(UpdateForeground.Visible);
    }

    internal static UpdateDownloadState? Read(UpdateJob job)
    {
        using var query = new DownloadManager.Query();
        using var row = Service.InvokeQuery(query.SetFilterById(job.Id)) ?? throw Invalid();
        if (!row.MoveToFirst()) return null;
        long Number(string column) => row.GetLong(row.GetColumnIndexOrThrow(column));
        string? Value(string column) => row.GetString(row.GetColumnIndexOrThrow(column));
        var status = (DownloadStatus)Number(DownloadManager.ColumnStatus);
        if (!job.Matches(Number(DownloadManager.ColumnId), Value(DownloadManager.ColumnUri), Value(DownloadManager.ColumnLocalUri), status)) return null;
        return new(job.Id, status, Number(DownloadManager.ColumnBytesDownloadedSoFar),
            Number(DownloadManager.ColumnTotalSizeBytes), Number(DownloadManager.ColumnLastModifiedTimestamp), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            Reason = Number(DownloadManager.ColumnReason)
        };
    }

    internal static bool Complete(UpdateSelection updates, UpdateJob job) => job is { Failed: false } && updates.State.Job == job && Read(job)?.Complete == true;

    internal static Stream Open(UpdateSelection updates, UpdateJob job)
    {
        if (!Complete(updates, job)) throw Invalid();
        using var file = Service.OpenDownloadedFile(job.Id) ?? throw Invalid();
        return new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle((IntPtr)file.DetachFd(), true), FileAccess.Read);
    }

    internal static void Clear(UpdateSelection updates, UpdateJob job)
    {
        if (updates.State.Job != job) throw Invalid();
        if (job.Session is int session) UpdateInstallerSession.Abandon(session);
        if (Read(job) != null) Remove(job);
        UpdateDownloadReceiver.Dismiss(job);
        updates.Select(job, null);
        LogFiles.Result(nameof(Clear), ApiResult.Ok, detail: job.Asset.Version.ToString());
    }

    /// <summary>Removes every update download and file of the app unless a download of a newer version is still selected,
    /// then the selection of an installed version. Decided from what is there, so a stopped clean-up finishes at the next start.</summary>
    internal static void ClearLeftovers(UpdateSelection updates)
    {
        var job = updates.State.Job;
        // A running download owns the folder, and Android may hold its file under a name of its own until it ends.
        if (job is { Failed: false } && job.Asset.Version > updates.Installed) return;
        // DownloadManager returns only this app's downloads, and the app downloads nothing but updates.
        using var all = new DownloadManager.Query();
        using (var rows = Service.InvokeQuery(all) ?? throw Invalid())
            while (rows.MoveToNext())
            {
                var id = rows.GetLong(rows.GetColumnIndexOrThrow(DownloadManager.ColumnId));
                if (Service.Remove(id) > 0) LogFiles.Result(nameof(ClearLeftovers), ApiResult.Ok, detail: id.ToString());
            }
        using var folder = Folder();
        foreach (var file in Directory.GetFiles(folder.AbsolutePath, "*" + Extension))
        {
            File.Delete(file);
            // The app names its downloads itself, so the name is never the user's.
            LogFiles.Result(nameof(ClearLeftovers), ApiResult.Ok, detail: Path.GetFileName(file));
        }
        if (job != null && job.Asset.Version <= updates.Installed) Clear(updates, job);
    }

    private static Java.IO.File Folder() =>
        Application.Context.GetExternalFilesDir(global::Android.OS.Environment.DirectoryDownloads) ?? throw Invalid();

    private static void Remove(UpdateJob job)
    {
        if (Service.Remove(job.Id) == 0 && Read(job) != null) throw Invalid();
    }

    /// <summary>Keeps a failed choice for Retry, not the failed download or its files.</summary>
    internal static void Fail(UpdateSelection updates, UpdateJob job, long reason)
    {
        Remove(job);
        updates.Select(job, job with { Failed = true, InstallWhenReady = false });
        LogFiles.Result(nameof(UpdateDownload), ApiResult.Failed, detail: reason.ToString());
    }
}
