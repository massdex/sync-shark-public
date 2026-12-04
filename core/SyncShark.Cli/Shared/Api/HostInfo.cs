namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for HostInfo.</summary>
public sealed record HostInfo(string Instance, int Version, string[] Methods, string State, bool Paused, string? Reason,long Generation)
{
    public const string Ready = "ready", Starting = "starting", Stopping = "stopping";
}
