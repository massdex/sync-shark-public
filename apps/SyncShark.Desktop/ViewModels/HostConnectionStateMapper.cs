using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Derives the one effective connection state and the one action gate from a status read.</summary>
public static class HostConnectionStateMapper
{
    /// <summary>The effective state; refusal and incompatibility win over a reachable transport.</summary>
    public static HostConnectionState Map(StatusRead status)
    {
        if (status.IsUpdating) return HostConnectionState.Updating;
        if(!status.Reply.IsOk()) return status.Reply.Status switch {ApiResult.NotRunning=>HostConnectionState.NotRunning,ApiResult.NotTrusted=>HostConnectionState.NotTrusted,ApiResult.Unsupported=>HostConnectionState.Incompatible,_=>HostConnectionState.NoAnswer};
        if(status.Host?.Version!=ApiWire.Version) return HostConnectionState.Incompatible;
        return status.Host.State switch { HostInfo.Ready=>HostConnectionState.Connected,ApiResult.Refused=>HostConnectionState.StartupRefused,_=>HostConnectionState.NoAnswer };
    }

    /// <summary>Whether changing actions are allowed in this state.</summary>
    public static bool IsUsable(HostConnectionState state)
    {
        return state == HostConnectionState.Connected;
    }
}
