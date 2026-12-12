namespace SyncShark.Cli.Shared.Api;

/// <summary>Wire result for HostInfo; Settings are the app settings, null before the host has started.</summary>
public sealed record HostInfo(string Instance, int Version, string[] Methods, string State, string? Reason,long Generation,global::SyncShark.Core.Contracts.AppSettings? Settings = null)
{
    /// <summary>The host accepts FollowActivity on watch requests.</summary>
    public bool SupportsActivityWatch { get; init; }
    public const string Ready = "ready", Starting = "starting", Stopping = "stopping";
}
