namespace Massdex.SyncShark.Desktop.Tests.Services;

/// <summary>The copyable Dropbox link is built offline.</summary>
public sealed class DropboxFolderLinkTests
{
    [Fact]
    public void A_nested_folder_escapes_each_segment()
    {
        Assert.Equal("https://www.dropbox.com/home/Design%20assets/Sub",
            DropboxFolderLink.Build("/Design assets/Sub"));
    }

    [Fact]
    public void The_root_is_the_account_home()
    {
        Assert.Equal(DropboxFolderLink.Home, DropboxFolderLink.Build("/"));
    }

    /// <summary>The three fixed pages open at their exact Dropbox addresses.</summary>
    [Fact]
    public void The_fixed_pages_keep_their_addresses()
    {
        Assert.Equal(("https://www.dropbox.com/home", "https://www.dropbox.com/deleted_files", "https://www.dropbox.com/account"),
            (DropboxFolderLink.Home, DropboxFolderLink.Deleted, DropboxFolderLink.Account));
    }

    [Fact]
    public void Empty_root_opens_account_home()
    {
        Assert.Equal(DropboxFolderLink.Home, DropboxFolderLink.Build(string.Empty));
    }

    [Fact]
    public void A_file_opens_its_parent_previewing_the_escaped_name()
    {
        Assert.Equal("https://www.dropbox.com/home/Parent%20Folder?preview=A%20%23%26.txt",
            DropboxFolderLink.File("/Parent Folder", "A #&.txt"));
    }
}
