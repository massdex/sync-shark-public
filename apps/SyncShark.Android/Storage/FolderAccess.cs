#nullable enable
using System;
using System.IO;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Provider;
using SyncShark.Android.Screens;
using SyncShark.Core.Contracts;
using StorageEnvironment = Android.OS.Environment;

namespace SyncShark.Android.Storage;

/// <summary>Picks a directory on the phone's primary shared volume without a document-provider grant.</summary>
public static class FolderAccess
{
    /// <summary>The private root for engine state, stages kept privately, and the bin; never backed up.</summary>
    public static string DataRoot(Context context) => context.NoBackupFilesDir!.AbsolutePath;

    internal static string SharedRoot => StorageEnvironment.ExternalStorageDirectory!.CanonicalPath;

    internal static void RequireAvailable(string path)
    {
        if (!StorageEnvironment.IsExternalStorageManager)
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
    public static void Pick(Activity activity, Action<string> selected, string? start = null)
    {
        if (!StorageEnvironment.IsExternalStorageManager)
        {
            using var settings = new Intent(global::Android.Provider.Settings.ActionManageAppAllFilesAccessPermission,
                global::Android.Net.Uri.Parse("package:" + activity.PackageName));
            activity.StartActivity(settings);
            return;
        }
        new PhoneFolderPicker(activity, selected).Show(start ?? SharedRoot);
    }

    internal static string DirectoryPath(string path)
    {
        RequireAvailable(path);
        using var folder = new Java.IO.File(path);
        if (!folder.IsDirectory || !folder.CanRead() || !folder.CanWrite() || !folder.CanExecute())
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
        return folder.CanonicalPath;
    }

    internal static string[] Children(string path) => Directory.EnumerateDirectories(DirectoryPath(path))
        .Select(p => Path.GetFileName(p)).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal static string Create(string parent, string name)
    {
        if (!PathNames.IsSingleSegment(name)) throw new ArgumentException(Text.Get(TextKey.UnsafePathSegment));
        using var child = new Java.IO.File(DirectoryPath(parent),name);
        if (child.Mkdir()) return DirectoryPath(child.AbsolutePath);
        if (child.Exists()) throw new IOException(Application.Context.GetString(Resource.String.picker_conflict));
        throw new IOException(Application.Context.GetString(Resource.String.storage_operation_failed));
    }

    internal static string FromTree(global::Android.Net.Uri? uri)
    {
        const string primary = "primary:";
        if (uri?.Scheme == ContentResolver.SchemeContent && uri.Authority == "com.android.externalstorage.documents" && DocumentsContract.IsTreeUri(uri)) {
            var id = DocumentsContract.GetTreeDocumentId(uri);
            if (id != null && id.StartsWith(primary,StringComparison.OrdinalIgnoreCase)) {
                var relative = id.Substring(primary.Length);
                if (relative.Length == 0 || relative.Split('/').All(PathNames.IsSingleSegment))
                    return DirectoryPath(Path.Combine(SharedRoot,relative));
            }
        }
        throw new UnauthorizedAccessException(Application.Context.GetString(Resource.String.picker_primary));
    }
}
