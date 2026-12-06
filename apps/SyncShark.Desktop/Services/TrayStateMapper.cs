using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Maps the host's v1 state and reachability to the one tray state (design R5).</summary>
public static class TrayStateMapper
{
    internal static bool EveryPairPaused(StatusRead status) => status.Pairs.Count != 0 && status.Pairs.All(p => p.Definition.Rules.Paused);

    /// <summary>Derives status for all pairs, or just the pairs displayed in the supplied scope.</summary>
    public static TrayState Map(StatusRead status, bool starting, IReadOnlyList<PairInfo>? scope = null)
    {
        if (starting || status.Reply.IsOk() && status.Host is { Version: ApiWire.Version, State: HostInfo.Starting })
            return TrayState.Starting;
        var connection = HostConnectionStateMapper.Map(status);
        if (connection == HostConnectionState.StartupRefused) return TrayState.Refused;
        if (!HostConnectionStateMapper.IsUsable(connection)) return TrayState.Unreachable;

        var pairs = scope ?? status.Pairs;
        if (pairs.Count == 0) return TrayState.Unreachable;
        if (pairs.Any(p => p.Notices > 0 || p.ProblemText != null || p.Definition.LastError != null))
            return TrayState.NeedsAttention;
        if (pairs.All(p => !p.Definition.Enabled)) return TrayState.Off;
        if (pairs.All(p => !p.Definition.Enabled || p.Definition.Rules.Paused)) return TrayState.Paused;
        if (pairs.Any(p => p.Running && p.Phase == "DiskFull")) return TrayState.Waiting;
        if (pairs.Any(p => p.Running && p.Phase is not (null or "Idle"))) return TrayState.Working;
        return pairs.Any(p => p.Notices == null) ? TrayState.Unreachable : TrayState.Watching;
    }

    /// <summary>The scope's total is unknown unless the host supplied every count.</summary>
    public static long? NoticeCount(IReadOnlyList<PairInfo> pairs) =>
        pairs.Count == 0 || pairs.Any(p => p.Notices == null) ? null : pairs.Sum(p => p.Notices);

    /// <summary>The state word shown in the tooltip and menu.</summary>
    public static string StateText(TrayState state)
    {
        return state switch
        {
            TrayState.Waiting => DesktopText.Get("WaitingForDiskSpace"),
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

    /// <summary>The theme resource key for the state's colour.</summary>
    public static string BrushKey(TrayState state)
    {
        return state switch
        {
            TrayState.Working => "RunningBrush",
            TrayState.NeedsAttention => "AttentionBrush",
            TrayState.Refused => "AttentionBrush",
            TrayState.Unreachable => "AttentionBrush",
            TrayState.Paused or TrayState.Waiting => "PausedBrush",
            TrayState.Off => "PausedBrush",
            _ => "MutedInkBrush",
        };
    }
}
