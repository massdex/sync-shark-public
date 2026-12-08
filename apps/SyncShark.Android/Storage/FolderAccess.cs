#nullable enable
using System;
using System.IO;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Provider;
using Android.Widget;
using SyncShark.Core.Contracts;
using StorageEnvironment = Android.OS.Environment;

namespace SyncShark.Android.Storage;

/// <summary>Picks a directory on the phone's primary shared volume without a document-provider grant.</summary>
public static class FolderAccess
{
    /// <summary>The private root for engine state, stages kept privately, and the bin; never backed up.</summary>
    public static string DataRoot(Context context) => context.NoBackupFilesDir!.AbsolutePath;

    private static string SharedRoot => StorageEnvironment.ExternalStorageDirectory!.CanonicalPath;

    internal static void RequireAvailable(string path)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30) || !StorageEnvironment.IsExternalStorageManager)
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
        if (StorageEnvironment.ExternalStorageState != StorageEnvironment.MediaMounted)
            throw new IOException(Text.Get(TextKey.RootUnavailable));
        using var folder = new Java.IO.File(path);
        var physical = folder.CanonicalPath;
        var root = SharedRoot;
        if (physical != root && !physical.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
    }

    /// <summary>Requests All files access when needed; call again after Settings returns to select a folder.</summary>
    public static void Pick(Activity activity, Action<string> selected)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) throw new PlatformNotSupportedException();
        if (!StorageEnvironment.IsExternalStorageManager)
        {
            using var settings = new Intent(Settings.ActionManageAppAllFilesAccessPermission,
                global::Android.Net.Uri.Parse("package:" + activity.PackageName));
            activity.StartActivity(settings);
            return;
        }
        Browse(SharedRoot);

        void Confirm(string path)
        {
            try { RequireAvailable(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Java.IO.IOException)
            { Toast.MakeText(activity, e.Message, ToastLength.Long)!.Show(); return; }
            selected(path);
        }

        void Browse(string path)
        {
            try
            {
                RequireAvailable(path);
                string[] names = Directory.EnumerateDirectories(path).Select(p => Path.GetFileName(p)).Order().ToArray();
                using var dialog = new AlertDialog.Builder(activity);
                dialog.SetTitle(path).SetItems(names, (_, e) => Browse(Path.Combine(path, names[e.Which])))!
                    .SetPositiveButton(global::Android.Resource.String.Ok, (_, _) => Confirm(path))!
                    .SetNegativeButton(global::Android.Resource.String.Cancel, (_, _) => { });
                if (path != SharedRoot)
                    dialog.SetNeutralButton("..", (_, _) => Browse(Path.GetDirectoryName(path)!));
                dialog.Show();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Java.IO.IOException)
            {
                Toast.MakeText(activity, e.Message, ToastLength.Long)!.Show();
            }
        }
    }
}
