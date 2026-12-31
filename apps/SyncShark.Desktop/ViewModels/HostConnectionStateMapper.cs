using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>Derives the one effective connection state, the one action gate and the start answer's precedence from a status read.</summary>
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

    /// <summary>Whether a start answer still explains an unusable reread: neither it nor the reread is a definite host state, and a failed answer yields to a host that answers.</summary>
    public static bool StartAnswerStands(HostStartStatus start, StatusRead status) =>
        start is not (HostStartStatus.Ready or HostStartStatus.Updating) &&
        Map(status) is not (HostConnectionState.Connected or HostConnectionState.Incompatible or HostConnectionState.StartupRefused or
            HostConnectionState.NotTrusted or HostConnectionState.Updating) &&
        (start != HostStartStatus.Failed || !(status.Reply.IsOk() && status.Host is not null));
}
