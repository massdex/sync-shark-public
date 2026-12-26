namespace SyncShark.Host.Presentation;

/// <summary>
/// Builds the Dropbox web folder link from a Dropbox root. This is a string operation and makes no
/// network or Dropbox call.
/// </summary>
public static class DropboxFolderLink
{
    /// <summary>The account home base for a folder link.</summary>
    public static string Home => ClientText.Get(ClientKey.DropboxHomePage);

    /// <summary>The Dropbox page of deleted files.</summary>
    public static string Deleted => ClientText.Get(ClientKey.DropboxDeletedPage);

    /// <summary>The Dropbox account management page.</summary>
    public static string Account => ClientText.Get(ClientKey.DropboxAccountPage);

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
