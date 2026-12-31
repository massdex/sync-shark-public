using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>The whole present state of the look at a followed device.</summary>
/// <param name="Device">How it describes itself now.</param>
/// <param name="Latest">The time of its newest downloaded line.</param>
/// <param name="Report">Its current pairs with their state and notices; null when it has not reported them, empty when it has no pairs.</param>
/// <param name="ChangedAt">When that device last changed its report.</param>
/// <param name="Reading">Whether the host is reading a group.</param>
/// <param name="RetryAtUtc">Known end of the admission pause, if any.</param>
/// <param name="History">Number of pieces joined for this device since the host started.</param>
/// <param name="Busy">Whether Dropbox is holding up this read, even without a known end.</param>
public sealed record DeviceActivity(DeviceInfo Device, DateTimeOffset? Latest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DevicePair>? Report = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ChangedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Reading = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? RetryAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long History = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Busy = false);
