namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The log tells the kinds of link apart.</summary>
public sealed class WpfExternalActionsTests
{
    /// <summary>Each page the app opens has the name of its action; a link of no known kind keeps the general name.</summary>
    [Fact]
    public void Each_kind_of_link_has_its_own_name() => Assert.Equal(
        ["FilesOnline", "FilesOnline", "FilesDeletedWebsite", "ManageDropbox", "InstalledApps", "OpenLink"],
        new[] { DropboxFolderLink.Build("/Folder"), DropboxFolderLink.File("/Folder", "a.txt"), DropboxFolderLink.Deleted, DropboxFolderLink.Account,
            WpfExternalActions.InstalledApps, "https://example.com/" }.Select(WpfExternalActions.LinkName));
}
