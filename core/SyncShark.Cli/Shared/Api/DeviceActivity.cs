using System.Text.Json.Serialization;

namespace SyncShark.Cli.Shared.Api;

/// <summary>What has arrived from a followed device.</summary>
/// <param name="Device">How it describes itself now.</param>
/// <param name="Latest">The time of its newest downloaded line.</param>
/// <param name="Report">Its current pairs with their state and notices; null when it has not reported them, empty when it has no pairs.</param>
/// <param name="ChangedAt">When that device last changed its report.</param>
public sealed record DeviceActivity(DeviceInfo Device, DateTimeOffset? Latest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<DevicePair>? Report = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ChangedAt = null);
