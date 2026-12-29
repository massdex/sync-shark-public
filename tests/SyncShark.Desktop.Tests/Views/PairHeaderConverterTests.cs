using System.Globalization;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Views.FolderPairs;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The state word in a pair's header on the Pairs page, with the values the view gives the converter.</summary>
public sealed class PairHeaderConverterTests
{
    /// <summary>The header of a pair that another device reported shows the word for its state.</summary>
    [Theory]
    [InlineData(false, "No open notices.")]
    [InlineData(true, "Waiting for disk space")]
    public void A_reported_pair_shows_its_state_word_in_the_header(bool fullDisk, string word)
    {
        var reported = new DevicePair(DeviceHost.PairId, "Laptop pair", "/", false, fullDisk, 0, []);
        var row = OtherDevices.Reported(DeviceHost.Laptop, [reported]).Single();

        Assert.Equal(word, HeaderWord(row, away: true));
    }

    /// <summary>The header of a pair of this PC has no word for its state.</summary>
    [Fact]
    public void A_pair_of_this_pc_shows_no_state_word_in_the_header()
    {
        var pair = TestHost.Pair(TestHost.DesignPairId, "Pair A", @"C:\A", "/A", "account");

        Assert.Null(HeaderWord(pair, away: false));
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
