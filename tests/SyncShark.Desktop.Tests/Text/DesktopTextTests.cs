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

    [Theory]
    [InlineData("Today", "Today")]
    [InlineData("ActivityWeek", "7 days")]
    [InlineData("ActivityMonth", "30 days")]
    public void Period_choices_have_the_requested_labels(string key, string label) =>
        Assert.Equal(label, DesktopText.Get(key));

    [Fact]
    public void An_unknown_key_is_returned_honestly()
    {
        Assert.Equal("NotARealKey", DesktopText.Get("NotARealKey"));
    }
}
