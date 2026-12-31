using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>What is made of another device's report before a page shows it.</summary>
internal static class OtherDevicesTests
{
    private const string Id = "f00d0000000000000000000000000003";
    private static DevicePair Pair(string id, long total = 0, bool paused = false, bool attention = false, params DeviceNotice[] first) => new(id, "Photos", "Pictures", paused, attention || total != 0, total, first);

    internal static void Run()
    {
        Pairs();
        Totals();
        Notices();
        Names();
    }

    /// <summary>A reported pair says its own state: paused, a full disk, its notices, and at rest that none is open. Red when a pair at rest says Off, and when a full disk looks like a pair at rest.</summary>
    private static void Pairs()
    {
        var device = new DeviceInfo("account", Id, "Desk", new Dictionary<string, string> { ["one"] = "First" });
        var pairs = OtherDevices.Reported(device, [Pair("one"), Pair("two", paused: true), Pair("three", attention: true), Pair("four", 2)]);
        Check.Require(pairs.Select(p => p.Definition.Name).SequenceEqual(["First", "two", "three", "four"]) && pairs[0].Definition is { LocalRoot: "Photos", RemoteRoot: "Pictures" } && pairs.All(p => !p.Running && p.CurrentLog == null && p.HistoryReadable),
            "The reported pairs: " + string.Join(" | ", pairs.Select(p => p.Definition)));
        var words = pairs.Select(OtherDevices.Word).ToArray();
        ClientKey[] expected = [ClientKey.NoOpenNotices, ClientKey.PausedState, ClientKey.WaitingForDiskSpace, ClientKey.Notices];
        Check.Require(words.SequenceEqual(expected.Select(key => ClientText.Get(key))), "The words of the reported pairs: " + string.Join(" | ", words));
        Check.Require(OtherDevices.Pairs(device) is [{ Definition: { Id: "one", Name: "First" }, HistoryReadable: false }], "The pairs with activity");
    }

    /// <summary>Totals that no number can hold together are not known. Red when the sum throws or wraps; a sum that fits is the same as before.</summary>
    private static void Totals()
    {
        long? Count(params long[] totals) => PairStateMapper.NoticeCount(OtherDevices.Reported(new("account", Id, "Desk", new Dictionary<string, string>()), totals.Select((total, i) => Pair("pair" + i, total)).ToArray()));
        Check.Require(Count(long.MaxValue, 1) == null && Count(long.MaxValue, 0) == long.MaxValue && Count(3, 4) == 7 && Count() == null, "The sum of the totals");
    }

    /// <summary>The notices of a report have the short words of the device, and the general word when there are none. Red when the long sentence about this phone is taken, whose places would stay unfilled, and when a search or a reason is not used.</summary>
    private static void Notices()
    {
        var pair = Pair("one", 7, first: [new(null, nameof(TextKey.FailRootChanged)), new("a/first.txt", nameof(TextKey.FailLocalInUse)), new("b/second.txt", nameof(TextKey.FailLocalInUse)), new("odd.txt", "NoSuchReason")]);
        ItemInfo[] Asked(string? search = null, string? by = null, string? group = null, string view = ItemList.Notices) => OtherDevices.Notices(pair, new("one", view, GroupBy: by, Group: group, Search: search), "workstation");
        var all = Asked();
        Check.Require(all.Length == 4 && all.All(n => n.Actions == null && n.Text is { Length: > 0 } text && !text.Contains('{')) && all[1].Text == RunEventText.ShortReason(nameof(TextKey.FailLocalInUse), "workstation") &&
            all[3].Text == ClientText.Get(ClientKey.Notices), "The words of the notices: " + string.Join(" | ", all.Select(n => n.Text)));
        Check.Require(Asked("FIRST") is [{ Path: "a/first.txt" }] && Asked(by: ItemList.ByReason, group: nameof(TextKey.FailLocalInUse)).Length == 2 && Asked(by: ItemList.ByReason).Single(g => g.Code == nameof(TextKey.FailLocalInUse)).Count == 2 &&
            Asked(by: ItemList.ByCharacter).Length == 0 && Asked(view: ItemList.Ignored).Length == 0, "The filters of the notices");
    }

    /// <summary>Two devices of one name are told apart, and the description names the times only when they are known. Red when a device that has not reported looks as if it had.</summary>
    private static void Names()
    {
        DeviceInfo first = new("account", Id, "Desk", new Dictionary<string, string>()), second = first with { Id = "0123456789abcdef0123456789abcdef" };
        Check.Require(OtherDevices.Names([first, second], false, null).SequenceEqual(["Desk (f00d0000)", "Desk (01234567)"]) && OtherDevices.Names([first], true, new Dictionary<string, string> { ["account"] = "Me" }).SequenceEqual(["Desk (Me)"]), "The names");
        var folder = ClientText.Format(ClientKey.DeviceFolder, Id);
        Check.Require(OtherDevices.Describe("Desk", first, null) == "Desk" + System.Environment.NewLine + folder, "Before the first answer");
        Check.Require(OtherDevices.Describe("Desk", first, new(first)).Split(System.Environment.NewLine).SequenceEqual(["Desk", ClientText.Get(ClientKey.DeviceNoReport), folder]), "Without a report");
        Check.Require(OtherDevices.Describe("Desk", first, new(first, DateTimeOffset.UnixEpoch, [], DateTimeOffset.UnixEpoch)).Split(System.Environment.NewLine).Length == 4, "With a report and activity");
    }
}
