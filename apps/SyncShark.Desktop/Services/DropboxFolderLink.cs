namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// Builds the Dropbox web folder link from a Dropbox root. This is a string operation and makes no
/// network or Dropbox call (R11); it ports the v0.3.88 link builder.
/// </summary>
public static class DropboxFolderLink
{
    /// <summary>The account home base for a folder link.</summary>
    public const string Home = "https://www.dropbox.com/home";

    /// <summary>The Dropbox account management page.</summary>
    public const string Deleted = "https://www.dropbox.com/deleted_files";
    public const string Account = "https://www.dropbox.com/account";

    /// <summary>Builds the link for one Dropbox root, escaping each path segment.</summary>
    public static string Build(string dropboxRoot)
    {
        var root = (dropboxRoot ?? string.Empty).Trim('/');
        var encoded = string.Join('/',
            root.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        return Home + (encoded.Length == 0 ? string.Empty : "/" + encoded);
    }

    /// <summary>Builds the preview link for one file: its parent folder's link opened on the file name.</summary>
    public static string File(string parent, string name) => Build(parent) + "?preview=" + Uri.EscapeDataString(name);
}
