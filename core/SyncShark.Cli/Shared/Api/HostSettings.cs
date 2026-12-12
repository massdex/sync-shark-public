namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire input for host.setSettings: the app settings to change; the host saves them, and a setting left out keeps its saved value.</summary>
public sealed record HostSettings(bool? FixWindowsNames = null);
