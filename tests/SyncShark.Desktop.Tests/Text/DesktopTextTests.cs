using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Tests.Text;

/// <summary>R16: all user-visible wording is served by the one Desktop text module.</summary>
public sealed class DesktopTextTests
{
    [Fact]
    public void A_known_key_returns_its_wording()
    {
        Assert.Equal("Folder Pairs", DesktopText.Get("NavFolderPairs"));
        Assert.Equal("Sync Shark - Watching", DesktopText.Format("SyncSharkTrayFormat", "Watching"));
    }

    [Fact]
    public void An_unknown_key_is_returned_honestly()
    {
        Assert.Equal("NotARealKey", DesktopText.Get("NotARealKey"));
    }
}
