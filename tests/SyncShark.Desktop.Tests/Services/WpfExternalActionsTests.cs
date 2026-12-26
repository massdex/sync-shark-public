namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The log tells the kinds of link apart.</summary>
public sealed class WpfExternalActionsTests
{
    /// <summary>Each page the app opens leaves one line with the name of its action; a link of no known kind keeps the general name.</summary>
    [Fact]
    public void Each_kind_of_link_is_logged_under_its_own_name()
    {
        string[] links = [DropboxFolderLink.Build("/Folder"), DropboxFolderLink.File("/Folder", "a.txt"), DropboxFolderLink.Deleted, DropboxFolderLink.Account,
            WpfExternalActions.InstalledApps, "https://example.com/"];
        var opened = new List<string>();
        var actions = new WpfExternalActions(request => opened.Add(request.FileName));
        using var log = new FailureLog();
        foreach (var link in links) actions.OpenLink(link);
        Assert.Equal(links, opened);
        Assert.Equal(["FilesOnline", "FilesOnline", "FilesDeletedWebsite", "ManageDropbox", "InstalledApps", "OpenLink"], log.Lines().Select(line => line.Split('\t')[2]));
    }
}
