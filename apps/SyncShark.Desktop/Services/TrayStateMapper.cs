using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Maps the host's v1 state and reachability to the one tray state (design R5).</summary>
public static class TrayStateMapper
{
    internal static bool EveryPairPaused(StatusRead status) => status.Pairs.Count != 0 && status.Pairs.All(p => p.Definition.Rules.Paused);

    /// <summary>Derives status for all pairs, or just the pairs displayed in the supplied scope.</summary>
    public static TrayState Map(StatusRead status, bool starting, IReadOnlyList<PairInfo>? scope = null)
    {
        var connection = HostConnectionStateMapper.Map(status);
        if (connection == HostConnectionState.Updating) return TrayState.Updating;
        if (starting || status.Reply.IsOk() && status.Host is { Version: ApiWire.Version, State: HostInfo.Starting })
            return TrayState.Starting;
        if (connection == HostConnectionState.StartupRefused) return TrayState.Refused;
        if (!HostConnectionStateMapper.IsUsable(connection)) return TrayState.Unreachable;
        return PairStateMapper.Map(scope ?? status.Pairs);
    }
}
