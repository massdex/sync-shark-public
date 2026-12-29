namespace SyncShark.Cli.Shared.Api;

/// <summary>One open notice in a device's report.</summary>
/// <param name="Path">The item's path in the pair, or null for a notice of the pair itself.</param>
/// <param name="Code">The key of its reason, which each device puts into its own words.</param>
public sealed record DeviceNotice(string? Path, string Code);
