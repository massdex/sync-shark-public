#nullable enable
using System;
using System.IO;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Provider;
using SyncShark.Core.Contracts;
using StorageEnvironment = Android.OS.Environment;

namespace SyncShark.Android.Storage;

/// <summary>Validates directories on the phone's primary shared volume without a document-provider grant.</summary>
public static class FolderAccess
{
    /// <summary>The private root for engine state, stages kept privately, and the bin; never backed up.</summary>
    public static string DataRoot(Context context) => context.NoBackupFilesDir!.AbsolutePath;

    internal const string TreeAuthority = "com.android.externalstorage.documents";
    internal const string PrimaryVolume = "primary:";
    internal static string SharedRoot => StorageEnvironment.ExternalStorageDirectory!.CanonicalPath;

    internal static bool Allowed => StorageEnvironment.IsExternalStorageManager;
    internal static void OpenSettings(Activity activity) => activity.StartActivity(new Intent(Settings.ActionManageAppAllFilesAccessPermission,
        global::Android.Net.Uri.FromParts("package",activity.PackageName,null)));

    internal static long RequireAvailable(string path)
    {
        if (!Allowed)
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
        if (StorageEnvironment.ExternalStorageState != StorageEnvironment.MediaMounted)
            throw new IOException(Text.Get(TextKey.RootUnavailable));
        using var folder = new Java.IO.File(path);
        var physical = folder.CanonicalPath;
        var root = SharedRoot;
        if (physical != root && !physical.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
        // Environment.ExternalStorageDirectory is the primary shared volume, the only one the picker admits.
        return RootIds.AndroidPrimary;
    }

    internal static bool Exists(string path)
    {
        RequireAvailable(path);
        return Directory.Exists(path);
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
        if (uri?.Scheme == ContentResolver.SchemeContent && uri.Authority == TreeAuthority && DocumentsContract.IsTreeUri(uri)) {
            var id = DocumentsContract.GetTreeDocumentId(uri);
            if (id != null && id.StartsWith(PrimaryVolume,StringComparison.OrdinalIgnoreCase)) {
                var relative = id.Substring(PrimaryVolume.Length);
                if (relative.Length == 0 || relative.Split('/').All(PathNames.IsSingleSegment))
                    return DirectoryPath(Path.Combine(SharedRoot,relative));
            }
        }
        throw new UnauthorizedAccessException(Application.Context.GetString(Resource.String.picker_primary));
    }
}
