namespace SyncShark.Cli.Shared.Api;

/// <summary>One current pair of a device as that device last reported it.</summary>
/// <param name="Id">The pair's ID on that device.</param>
/// <param name="Local">The name of its folder on the device; a whole drive keeps the drive's name.</param>
/// <param name="Remote">The name of its Dropbox folder; the whole Dropbox is "/".</param>
/// <param name="Paused">Whether it is paused.</param>
/// <param name="Attention">Whether its disk is full, it has an error or it has open notices.</param>
/// <param name="Total">How many notices are open, the pair's own included.</param>
/// <param name="Preview">The first of them, the pair's own before those of its items; it can be shorter than the total.</param>
public sealed record DevicePair(string Id, string Local, string Remote, bool Paused, bool Attention, long Total, IReadOnlyList<DeviceNotice> Preview);
