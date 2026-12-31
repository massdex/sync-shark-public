using System.Globalization;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Views.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The state word in a pair's header on the Pairs page, with the values the view gives the converter.</summary>
public sealed class PairHeaderConverterTests
{
    /// <summary>The header of a pair that another device reported shows the word for its state.</summary>
    [Theory]
    [InlineData(false, "No current notices.")]
    [InlineData(true, "Waiting for disk space")]
    public void A_reported_pair_shows_its_state_word_in_the_header(bool fullDisk, string word)
    {
        var reported = new DevicePair(DeviceHost.PairId, "Laptop pair", "/", false, fullDisk, 0, []);
        var row = OtherDevices.Reported(DeviceHost.Laptop, [reported]).Single();

        Assert.Equal(word, HeaderWord(row, away: true));
    }

    /// <summary>A pair of this PC shows the same status word as Home.</summary>
    [Fact]
    public void A_pair_of_this_pc_shows_the_Home_word()
    {
        var pair = TestHost.Pair(TestHost.DesignPairId, "Pair A", @"C:\A", "/A", "account");

        Assert.Equal(PairStateMapper.Word(pair), HeaderWord(pair, away: false));
    }

    /// <summary>A draft has no host status, even when its creation reply arrives before its first listing.</summary>
    [Fact]
    public async Task A_pair_waits_for_its_first_status_word()
    {
        var host = new StatusPairsHost(new([PairsPageTests.ServicePair(false)]));
        var page = ViewModels.FolderPairs.PairsViewModelTests.Page(host, new RecordingDialogService());
        await page.Add.ExecuteAsync();
        page.Folders.PickRoot("local", AppContext.BaseDirectory);
        page.Folders.PickRoot("remote", "/B");
        var draft = page.SelectedRow!.Facts;
        await page.Save.ExecuteAsync();
        var created = page.SelectedRow!.Facts;
        Assert.False(PairDraft.IsUnsaved(created.Definition));
        host.Set(created with { Running = true, Phase = "Acting", Notices = 0, ObservationAttached = true });
        page.Refresh();
        Assert.Multiple(
            () => Assert.Null(HeaderWord(draft, false)),
            () => Assert.Null(HeaderWord(created, false)),
            () => Assert.Equal(ClientText.Get(ClientKey.Working), HeaderWord(page.SelectedRow!.Facts, false)));
    }

    /// <summary>The header takes the account's name of a Google Drive pair from the same list by ID as that of a Dropbox pair.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void The_header_names_the_account_from_the_list_by_ID(bool drive)
    {
        var names = new Dictionary<string, string> { ["account"] = "Account A" };
        var header = new PairHeaderConverter().Convert([PairsPageTests.ServicePair(drive), names, null!, false], typeof(object), null!, CultureInfo.InvariantCulture);

        Assert.EndsWith(drive ? "Account A: Google Drive" : "Account A: /Folder A", (string)header.GetType().GetProperty("Subtitle")!.GetValue(header)!);
    }

    private static string? HeaderWord(PairInfo row, bool away)
    {
        var converter = new PairHeaderConverter();
        var values = new object[]
        {
            row,
            new Dictionary<string, string>(),
            new AsyncRelayCommand(_ => Task.CompletedTask, null, _ => { }),
            away,
        };

        var header = converter.Convert(values, typeof(object), null!, CultureInfo.InvariantCulture);

        return (string?)header.GetType().GetProperty("PairName")!.GetValue(header);
    }
}
