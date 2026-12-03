using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Derives the one effective connection state and the one action gate from a status read.</summary>
public static class HostConnectionStateMapper
{
    /// <summary>The effective state; refusal and incompatibility win over a reachable transport.</summary>
    public static HostConnectionState Map(StatusRead status)
    {
        if(status.Reply.Status!="ok") return status.Reply.Status switch {"notRunning"=>HostConnectionState.NotRunning,"notTrusted"=>HostConnectionState.NotTrusted,"unsupported"=>HostConnectionState.Incompatible,_=>HostConnectionState.NoAnswer};
        if(status.Host?.Version!=ApiWire.Version) return HostConnectionState.Incompatible;
        return status.Host.State switch { "ready"=>HostConnectionState.Connected,"refused"=>HostConnectionState.StartupRefused,_=>HostConnectionState.NoAnswer };
    }

    /// <summary>Whether changing actions are allowed in this state.</summary>
    public static bool IsUsable(HostConnectionState state)
    {
        return state == HostConnectionState.Connected;
    }
}
