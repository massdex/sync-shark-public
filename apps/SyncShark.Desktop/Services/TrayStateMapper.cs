using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Maps the host's v1 state and reachability to the one tray state (design R5).</summary>
public static class TrayStateMapper
{
    /// <summary>Derives the tray state; never infers a state the host did not send.</summary>
    public static TrayState Map(HostStatusResult status, bool starting)
    {
        if (starting)
        {
            return TrayState.Starting;
        }

        if (status.StartupRefused)
        {
            return TrayState.Refused;
        }

        if (status.Compatibility == HostCompatibility.Incompatible)
        {
            return TrayState.Unreachable;
        }

        if (status.Reachability != HostReachability.Ok)
        {
            return TrayState.Unreachable;
        }

        if (status.Pairs.Any(pair => pair.State == SyncState.NeedsAttention))
        {
            return TrayState.NeedsAttention;
        }

        if (status.GlobalPaused || status.Pairs.Any(pair => pair.IsPaused))
        {
            return TrayState.Paused;
        }

        if (status.Pairs.Any(pair => pair.State == SyncState.Working))
        {
            return TrayState.Working;
        }

        if (status.Pairs.Count > 0 && status.Pairs.All(pair => pair.State == SyncState.Off))
        {
            return TrayState.Off;
        }

        return TrayState.Watching;
    }

    /// <summary>The state word shown in the tooltip and menu.</summary>
    public static string StateText(TrayState state)
    {
        return state switch
        {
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
            TrayState.Paused => "PausedBrush",
            TrayState.Off => "PausedBrush",
            _ => "MutedInkBrush",
        };
    }
}
