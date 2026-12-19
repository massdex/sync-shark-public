using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Tests.Text;

/// <summary>All user-visible wording is served by the one Desktop text module.</summary>
public sealed class DesktopTextTests
{
    [Fact]
    public void A_known_key_returns_its_wording()
    {
        Assert.Equal("Folders", DesktopText.Get("FolderTab"));
        Assert.Equal("Sync Shark - Watching", DesktopText.Format("SyncSharkTrayFormat", "Watching"));
    }

    [Theory]
    [InlineData("Today", "Today")]
    [InlineData("ActivityWeek", "7 days")]
    [InlineData("ActivityMonth", "30 days")]
    public void Period_choices_have_the_requested_labels(string key, string label) =>
        Assert.Equal(label, DesktopText.Get(key));

    public static TheoryData<string,string,string,string> AuditedOperations => new() {
        { "Effect", "Upload", "Remote", "Uploaded to Dropbox" },
        { "Effect", "Download", "Local", "Downloaded to PC" },
        { "Effect", "DeleteRemote", "Remote", "Deletion synced to Dropbox" },
        { "Effect", "DeleteLocal", "Local", "Deletion synced to PC (in private recovery bin)" },
        { "Effect", "PlaceOnline", "Local", "Made online-only on PC" },
        { "Effect", "Keep", "Local", "Kept on this PC" },
        { "Effect", "Release", "Local", "Freed space on PC (still on Dropbox)" },
        { "Effect", "Fetch", "Failed", "Could not fetch file from Dropbox for PC" },
        { "Effect", "ReconcilePin", "Failed", "Could not update online-only status on PC" },
        { "Effect", "MarkAgreedRoot", "Failed", "Could not update the pair's sync status in Explorer" },
        { "Failed", "Record", "Failed", "Could not sync item" },
        { "Wait", "files/list_folder", "Transient", "Retrying Dropbox listing" },
        { "Wait", "files/list_folder/continue", "Transient", "Retrying Dropbox listing" },
        { "Wait", "files/list_folder/longpoll", "Transient", "Retrying Dropbox listing" },
        { "Wait", "", "", "Waiting for Dropbox to accept requests" },
        { "Wait", "PairLoop", "Transient", "Waiting to retry sync" },
        { "Wait", "Apply", "Transient", "Retrying PC change scan" },
    };

    [Theory]
    [MemberData(nameof(AuditedOperations))]
    public void Activity_describes_only_the_recorded_operation(string kind, string what, string outcome, string expected) =>
        Assert.Equal(expected, RunEventText.ActionText(new(Enum.Parse<global::SyncShark.Cli.Shared.RunEventKind>(kind), what, "", "", outcome), DesktopText.Device, DesktopText.Bin));

    [Fact]
    public void An_unknown_key_is_returned_honestly()
    {
        Assert.Equal("NotARealKey", DesktopText.Get("NotARealKey"));
    }
}
