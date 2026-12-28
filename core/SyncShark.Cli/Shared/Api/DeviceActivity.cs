namespace SyncShark.Cli.Shared.Api;

/// <summary>What has arrived from a followed device: how it describes itself now, and the time of its newest downloaded line.</summary>
public sealed record DeviceActivity(DeviceInfo Device, DateTimeOffset? Latest = null);
