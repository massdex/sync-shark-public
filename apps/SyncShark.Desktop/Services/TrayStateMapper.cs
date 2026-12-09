using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.Text;
using K = SyncShark.Core.Contracts.PairActivityKind;
using PairPhase = SyncShark.Core.Loop.PairPhase;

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

        var pairs = scope ?? status.Pairs;
        // A full disk stops the pair until the user frees space: it needs the user, it is not a Dropbox wait.
        if (pairs.Any(p => p.Notices > 0 || p.ProblemText != null || p.Definition.LastError != null || p.Running && p.Phase == nameof(PairPhase.DiskFull)))
            return TrayState.NeedsAttention;
        if (pairs.Count == 0) return TrayState.Off;
        if (pairs.All(p => p.Definition.Rules.Paused)) return TrayState.Paused;
        if (pairs.Any(p => p.Running && p.Activity != null && ActivityState(p.Activity.Kind) == TrayState.Waiting)) return TrayState.Waiting;
        if (pairs.Any(p => p.Running && (p.Activity is {} a ? ActivityState(a.Kind) == TrayState.Working : p.Phase is not (null or nameof(PairPhase.Idle))))) return TrayState.Working;
        if (pairs.Any(p => p.Running && p.Activity?.Kind == K.Starting)) return TrayState.Starting;
        return pairs.Any(p => p.Notices == null) ? TrayState.Unreachable : TrayState.Watching;
    }

    internal static TrayState ActivityState(K kind) => kind switch {
        K.Idle => TrayState.Watching, K.Starting => TrayState.Starting,
        K.WaitForRetry or K.WaitForDropbox => TrayState.Waiting,
        _ => TrayState.Working
    };

    /// <summary>The scope's total is unknown unless the host supplied every count.</summary>
    public static long? NoticeCount(IReadOnlyList<PairInfo> pairs) =>
        pairs.Count == 0 || pairs.Any(p => p.Notices == null) ? null : pairs.Sum(p => p.Notices);

    /// <summary>The state word shown in the tooltip and menu.</summary>
    public static string StateText(TrayState state)
    {
        return state switch
        {
            TrayState.Updating => DesktopText.Get("UpdateInProgress"),
            TrayState.Waiting => DesktopText.Get("ActivityWaitTitle"),
            TrayState.Working => DesktopText.Get("Working"),
            TrayState.NeedsAttention => DesktopText.Get("NeedsAttention"),
            TrayState.Paused => DesktopText.Get("PausedState"),
            TrayState.Off => DesktopText.Get("Off"),
            TrayState.Starting => DesktopText.Get("Starting"),
            TrayState.Unreachable => DesktopText.Get("Unavailable"),
            TrayState.Refused => DesktopText.Get("StartupRefused"),
            _ => DesktopText.Get("Watching"),
        };
    }
}
