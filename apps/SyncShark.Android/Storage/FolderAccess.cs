using System;
using System.IO;
using System.Linq;
using Android.App;
using Android.Content;
using Android.Provider;
using SyncShark.Cli.Shared;
using StorageEnvironment = Android.OS.Environment;

namespace SyncShark.Android.Storage;

/// <summary>Validates directories on the phone's primary shared volume without a document-provider grant.</summary>
public static class FolderAccess
{
    /// <summary>The private root for engine state and the bin; never backed up.</summary>
    public static string DataRoot(Context context) => context.NoBackupFilesDir!.AbsolutePath;
    // A note in the private root holds one answer of the user.
    internal static void WriteNote(string path, string value) => File.WriteAllText(path, value);
    internal static void DeleteNote(string path) => File.Delete(path);

    internal const string TreeAuthority = "com.android.externalstorage.documents";
    internal const string PrimaryVolume = "primary:";
    internal static string SharedRoot => StorageEnvironment.ExternalStorageDirectory!.CanonicalPath;

    internal static bool Allowed => StorageEnvironment.IsExternalStorageManager;
    private const string PackageScheme = "package"; // The address form Android's per-app settings pages take.
    private const int NoRequest = -1; // Android reports no return for a request below zero.
    /// <summary>Opens one of Android's settings pages for this app, by default the all-files access page. Android reports the return only for a request of zero or more.</summary>
    internal static void OpenSettings(Activity activity, string page = Settings.ActionManageAppAllFilesAccessPermission, int request = NoRequest) =>
        OpenSettings(activity, new Intent(page, global::Android.Net.Uri.FromParts(PackageScheme, activity.PackageName, null)), request);
    /// <summary>Opens a page of the phone's own settings and writes to the app's log which one, also when Android refuses it. A screen says the refusal; any other caller gets it to explain.</summary>
    internal static void OpenSettings(Activity activity, Intent page, int request = NoRequest)
    {
        try
        {
            activity.StartActivityForResult(page, request);
            LogFiles.Result(nameof(OpenSettings), LogFiles.Requested, page.Action!);
        }
        catch (Exception error) when (error is ActivityNotFoundException or Java.Lang.SecurityException)
        {
            LogFiles.Result(nameof(OpenSettings), ApiResult.Refused, page.Action!, SyncShark.Host.RunLog.FailureTag(error));
            if (activity is not Screens.ScreenActivity ui) throw;
            ui.Message(ui.GetString(Resource.String.request_not_completed));
        }
    }

    internal static long RequireAvailable(string path)
    {
        if (!Allowed)
            throw new UnauthorizedAccessException(Text.Get(TextKey.RootLocalAccessDenied));
        if (StorageEnvironment.ExternalStorageState != StorageEnvironment.MediaMounted)
            throw new IOException(Text.Get(TextKey.RootUnavailable));
        string physical, root;
        try
        {
            using var folder = new Java.IO.File(path);
            (physical, root) = (folder.CanonicalPath, SharedRoot);
        }
        catch (Java.IO.IOException e) { throw new IOException(Text.Get(TextKey.RequestFailed), e); }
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
        using var child = new Java.IO.File(DirectoryPath(parent), name);
        if (child.Mkdir()) return DirectoryPath(child.AbsolutePath);
        if (child.Exists()) throw new IOException(Application.Context.GetString(Resource.String.picker_conflict));
        throw new IOException(Application.Context.GetString(Resource.String.storage_operation_failed));
    }

    internal static string FromTree(global::Android.Net.Uri? uri)
    {
        if (uri?.Scheme == ContentResolver.SchemeContent && uri.Authority == TreeAuthority && DocumentsContract.IsTreeUri(uri))
        {
            var id = DocumentsContract.GetTreeDocumentId(uri);
            if (id != null && id.StartsWith(PrimaryVolume, StringComparison.OrdinalIgnoreCase))
            {
                var relative = id.Substring(PrimaryVolume.Length);
                if (relative.Length == 0 || relative.Split('/').All(PathNames.IsSingleSegment))
                    return DirectoryPath(Path.Combine(SharedRoot, relative));
            }
        }
        throw new UnauthorizedAccessException(Application.Context.GetString(Resource.String.picker_primary));
    }
}
