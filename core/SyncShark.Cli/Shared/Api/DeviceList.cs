namespace SyncShark.Cli.Shared.Api;

/// <summary>Lists the other devices that have sent activity to one connected account, or to any; the reply is <see cref="DeviceInfo"/> rows.</summary>
public sealed record DeviceList(string? Account = null);
