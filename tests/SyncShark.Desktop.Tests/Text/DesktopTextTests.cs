namespace Massdex.SyncShark.Desktop.Tests.Text;

/// <summary>All user-visible wording is served by the one Desktop text module.</summary>
public sealed class DesktopTextTests
{
    [Fact]
    public void A_known_key_returns_its_wording()
    {
        Assert.Equal("Sync Shark Desktop", ClientText.Get(ClientKey.AppTitle));
        Assert.Equal("Folders", ClientText.Get(ClientKey.FolderTab));
        Assert.Equal("Sync Shark - Watching", ClientText.Format(ClientKey.SyncSharkTrayFormat, "Watching"));
    }

    [Theory]
    [InlineData("Today", "Today")]
    [InlineData("ActivityWeek", "7 days")]
    [InlineData("ActivityMonth", "30 days")]
    public void Period_choices_have_the_requested_labels(string key, string label) =>
        Assert.Equal(label, ClientText.Get(key));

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
        { "Failed", "Record", "Failed", "Could not sync" },
        { "Wait", "files/list_folder", "Transient", "Reading from Dropbox was interrupted" },
        { "Wait", "files/list_folder/continue", "Transient", "Reading from Dropbox was interrupted" },
        { "Wait", "files/list_folder/longpoll", "Transient", "Reading from Dropbox was interrupted" },
        { "Wait", "", "", "Dropbox was busy" },
        { "Wait", "PairLoop", "Transient", "Was waiting to retry" },
        { "Wait", "Apply", "Transient", "Checking for changes on this PC was interrupted" },
    };

    [Theory]
    [MemberData(nameof(AuditedOperations))]
    public void Activity_describes_only_the_recorded_operation(string kind, string what, string outcome, string expected) =>
        Assert.Equal(expected, RunEventText.ActionText(new(Enum.Parse<global::SyncShark.Cli.Shared.RunEventKind>(kind), what, "", "", outcome), DesktopText.Device, DesktopText.Bin));

    /// <summary>These messages have a place for the device's word: a phone reads its own, and the screens of this app read PC.</summary>
    [Fact]
    public void Messages_about_this_device_take_the_clients_own_word()
    {
        foreach (var key in new[] { ClientKey.ThisDevice, ClientKey.KeepOnDevice, ClientKey.FolderNotOnDevice, ClientKey.ChooseFolderTitle, ClientKey.CopyLocalPath })
        {
            var shown = ClientText.Format(key, "phone");
            Assert.Contains("phone", shown);
            Assert.DoesNotContain("PC", shown);
            Assert.Equal(shown.Replace("phone", "PC"), new TextExtension { Key = key, Device = true }.ProvideValue(null!));
        }
        Assert.Equal("Permanently delete this version of a.txt from this phone? Pair: Pair A. This cannot be undone.", ClientText.Format(ClientKey.DeleteConfirmation, "Pair A", "a.txt", "phone"));
        Assert.Equal("Permanently delete this version of a.txt from this PC? Pair: Pair A. This cannot be undone.", ConfirmRequest.DeletePcFile("Delete", "Pair A", "a.txt").Message);
    }

    [Fact]
    public void An_unknown_key_is_returned_honestly()
    {
        Assert.Equal("NotARealKey", ClientText.Get("NotARealKey"));
    }
}
