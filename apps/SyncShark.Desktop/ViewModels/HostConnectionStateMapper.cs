using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Derives the one effective connection state and the one action gate from a status read.</summary>
public static class HostConnectionStateMapper
{
    /// <summary>The effective state; refusal and incompatibility win over a reachable transport.</summary>
    public static HostConnectionState Map(HostStatusResult status)
    {
        if (status.Reachability != HostReachability.Ok)
        {
            return status.Reachability switch
            {
                HostReachability.NotRunning => HostConnectionState.NotRunning,
                HostReachability.NoAnswer => HostConnectionState.NoAnswer,
                HostReachability.NotTrusted => HostConnectionState.NotTrusted,
                HostReachability.VersionMismatch => HostConnectionState.Incompatible,
                _ => HostConnectionState.NoAnswer,
            };
        }

        if (status.Compatibility == HostCompatibility.Incompatible)
        {
            return HostConnectionState.Incompatible;
        }

        return status.StartupRefused ? HostConnectionState.StartupRefused : HostConnectionState.Connected;
    }

    /// <summary>Whether changing actions are allowed in this state.</summary>
    public static bool IsUsable(HostConnectionState state)
    {
        return state == HostConnectionState.Connected;
    }
}
