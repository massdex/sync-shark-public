namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for HostInfo; Settings are the app settings and DeviceName is the name this device goes by, the chosen one or else the system's; both null before the host has started.</summary>
public sealed record HostInfo(string Instance, int Version, string[] Methods, string State, string? Reason,long Generation,global::SyncShark.Core.Contracts.AppSettings? Settings = null,string? DeviceName = null)
{
    public const string Ready = "ready", Starting = "starting", Stopping = "stopping";
}
