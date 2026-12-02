namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The host and every pair as one status read returns them.</summary>
public sealed record HostStatusResult(
    HostReachability Reachability,
    string? Version,
    string? StartupNotice,
    bool StartupRefused,
    bool GlobalPaused,
    HostCompatibility Compatibility,
    string? CompatibilityMessage,
    IReadOnlyList<PairStatus> Pairs)
{
    /// <summary>The fixture run currently shown in tray Activity, if one is live.</summary>
    public string? CurrentRunId { get; init; }
}
