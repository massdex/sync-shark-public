using System.Globalization;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>What a client shows for the devices whose activity it can read: their names, their pairs, and what they reported.</summary>
public static class OtherDevices
{
    /// <summary>One name for each device, in their order. Devices of one name also show the start of their ID; <paramref name="ofAllAccounts"/> adds the account of each.</summary>
    public static string[] Names(IReadOnlyCollection<DeviceInfo> devices, bool ofAllAccounts, IReadOnlyDictionary<string, string>? accounts)
    {
        var shared = devices.GroupBy(d => d.Name).Where(g => g.DistinctBy(d => d.Id).Skip(1).Any()).Select(g => g.Key).ToHashSet();
        return devices.Select(d => {
            // The start of an ID is the first group of its GUID.
            var name = shared.Contains(d.Name) ? ClientText.Format(ClientKey.DeviceDetail, d.Name, Guid.Parse(d.Id).ToString().Split('-')[0]) : d.Name;
            return ofAllAccounts ? ClientText.Format(ClientKey.DeviceDetail, name, AccountName.Label(accounts, d.Account)) : name;
        }).ToArray();
    }

    /// <summary>The pairs with activity by name, also those the device no longer has. None of them runs here, so none is followed or shows files in progress.</summary>
    public static PairInfo[] Pairs(DeviceInfo device) => device.Pairs.Select(pair => new PairInfo(
        new(pair.Key, pair.Value, string.Empty, string.Empty, string.Empty, device.Account, new([], []), null, null), false, null, null, null)).ToArray();

    /// <summary>The current pairs as the device reported them, under the names of their folders. One that needs attention without a notice has a full disk.</summary>
    public static PairInfo[] Reported(DeviceInfo device, IReadOnlyList<DevicePair> report) => report.Select(pair => new PairInfo(
        new(pair.Id, device.Pairs.GetValueOrDefault(pair.Id, pair.Id), pair.Local, pair.Remote, string.Empty, device.Account, new([], [], Paused: pair.Paused), null, null),
        false, pair.Attention && pair.Total == 0 ? nameof(PairPhase.DiskFull) : null, pair.Total, null, HistoryReadable: true)).ToArray();

    /// <summary>The status word of a reported pair.</summary>
    public static string Word(PairInfo pair) => StateText(PairStateMapper.Map([pair]), pair);

    /// <summary>The status word of a reported pair. Whether it is watched is not reported, so at rest it says that no notice is open.</summary>
    public static string StateText(TrayState state, PairInfo? pair) => state switch
    {
        TrayState.Off => ClientText.Get(ClientKey.NoOpenNotices),
        _ => PairStateMapper.StateText(state, pair)
    };

    /// <summary>The first notices of a reported pair that a query asks for, or how many there are for each reason, in the device's own word. A reason without short words has the general one: the long ones are about this device.</summary>
    public static ItemInfo[] Notices(DevicePair pair, ItemList asked, string device)
    {
        var find = asked.Search == null ? null : PathNames.Key(asked.Search);
        var rows = pair.Preview.Where(n => asked.View == ItemList.Notices && (find == null || n.Path != null && PathNames.Key(n.Path).Contains(find, StringComparison.Ordinal)));
        if (asked.Group != null) rows = rows.Where(n => asked.GroupBy == ItemList.ByReason && n.Code == asked.Group);
        else if (asked.GroupBy != null) return asked.GroupBy != ItemList.ByReason ? [] :
            [.. rows.GroupBy(n => n.Code).Select(g => new ItemInfo(null, g.Key, ClientText.Get(ClientKey.Notices), Count: g.Count()))];
        return [.. rows.Select(n => new ItemInfo(n.Path, n.Code, RunEventText.ShortReason(n.Code, device) ?? ClientText.Get(ClientKey.Notices)))];
    }

    /// <summary>Whether two messages describe the device, its pairs and its report alike. They never share an object, so all is compared by value; how far the reading is, its history and its problem do not count.</summary>
    public static bool SameReport(DeviceActivity? one, DeviceActivity? other) => one == null || other == null ? one == other :
        one.Device with { Pairs = other.Device.Pairs, Problem = null } == other.Device with { Problem = null } && one.Device.Pairs.SequenceEqual(other.Device.Pairs) &&
        (one.ChangedAt, one.ChangedAt?.Offset) == (other.ChangedAt, other.ChangedAt?.Offset) &&
        (one.Report is { } rows && other.Report is { } others ? rows.Count == others.Count && rows.Zip(others).All(pair =>
            pair.First with { Preview = pair.Second.Preview } == pair.Second && pair.First.Preview.SequenceEqual(pair.Second.Preview)) : one.Report == other.Report);

    /// <summary>Why something of a device is missing, in words; null when nothing is.</summary>
    public static string? ProblemText(DeviceInfo device) => device.Problem switch {
        TextKey.RequestFailed => ClientText.Format(ClientKey.HomeLine, ClientText.Get(ClientKey.Refresh), Text.Get(TextKey.RequestFailed)),
        { } key => Text.Get(key),
        null => null
    };

    /// <summary>A device's shown name, the times of its report and of its newest downloaded line, and its folder; before its first answer no times.</summary>
    public static string Describe(string name, DeviceInfo device, DeviceActivity? last) => string.Join(Environment.NewLine, new[] {
        name,
        last == null ? null : last.Report == null ? ClientText.Get(ClientKey.DeviceNoReport)
            : last.ChangedAt is { } changed ? ClientText.Format(ClientKey.DeviceReport, changed.LocalDateTime.ToString(CultureInfo.CurrentCulture)) : null,
        last?.Latest?.LocalDateTime is { } at ? ClientText.Format(ClientKey.DeviceLatest, at.ToString(CultureInfo.CurrentCulture.DateTimeFormat.MonthDayPattern, CultureInfo.CurrentCulture), at.ToShortTimeString()) : null,
        ClientText.Format(ClientKey.DeviceFolder, device.Id) }.Where(line => line != null));
}
