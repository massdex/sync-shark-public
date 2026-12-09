namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for host.setSettings: the Desktop's app settings the host uses; the host holds them in memory until the next call.</summary>
public sealed record HostSettings([property: System.Text.Json.Serialization.JsonRequired] bool FixWindowsNames);
