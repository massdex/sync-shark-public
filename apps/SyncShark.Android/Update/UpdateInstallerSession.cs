#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Content.PM;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;
using static SyncShark.Cli.Shared.ReleaseMetadata;

namespace SyncShark.Android.Update;

/// <summary>Stages one APK, then commits only while its selection and install permission still hold.</summary>
internal static class UpdateInstallerSession
{
    private const string Entry = "base.apk";
    private static PackageInstaller Installer => Application.Context.PackageManager!.PackageInstaller;
    internal static void Abandon(int id)
    {
        using var info = Installer.GetSessionInfo(id);
        if (info == null) return;
        var package = Application.Context.PackageName;
        if (info.IsActive || info.InstallerPackageName != package || info.AppPackageName != package) throw Invalid();
        Installer.AbandonSession(id);
    }

    internal static async Task Submit(UpdateSelection updates, UpdateJob job, Stream snapshot, CancellationToken token)
    {
        var context = Application.Context;
        using var options = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
        options.SetAppPackageName(context.PackageName);
        options.SetSize(job.Asset.Size);
        if (OperatingSystem.IsAndroidVersionAtLeast(31)) options.SetRequireUserAction((int)PackageInstallUserAction.Required);
        var id = Installer.CreateSession(options);
        var bound = job with { Session = id };
        try
        {
            updates.Select(job, bound);
            using var session = Installer.OpenSession(id);
            try
            {
                using (var output = session.OpenWrite(Entry, 0, job.Asset.Size))
                {
                    await snapshot.CopyToAsync(output, token);
                    await Task.Run(() => session.Fsync(output), token);
                }
                token.ThrowIfCancellationRequested();
                if (!bound.CanSubmit(updates.State.Job, UpdateDownload.Read(bound)?.Complete == true, context.PackageManager!.CanRequestPackageInstalls())) throw Invalid();
                using var callback = new Intent(context, typeof(UpdateInstallResult));
                callback.SetIdentifier(id.ToString())!.PutExtra(DownloadManager.ExtraDownloadId, job.Id);
                // PackageInstaller supplies the status and confirmation intent at send time.
                var flags = OperatingSystem.IsAndroidVersionAtLeast(31) ? PendingIntentFlags.Mutable : PendingIntentFlags.UpdateCurrent;
                using var result = PendingIntent.GetBroadcast(context, id, callback, flags)!;
                session.Commit(result.IntentSender);
            }
            finally { session.Close(); } // Dispose releases only the binding: Android counts the session as active until it is closed.
            LogFiles.Result(nameof(Submit), LogLine.Requested, detail: job.Asset.Version.ToString());
        }
        catch
        {
            Abandon(id);
            if (updates.State.Job == bound) updates.Select(bound, job);
            throw;
        }
    }
}
