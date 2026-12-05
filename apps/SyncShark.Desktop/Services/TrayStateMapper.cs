using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>Maps the host's v1 state and reachability to the one tray state (design R5).</summary>
public static class TrayStateMapper
{
    internal static bool EveryPairPaused(StatusRead status) => status.Pairs.Count != 0 && status.Pairs.All(p => p.Definition.Rules.Paused);

    /// <summary>Derives the tray state; never infers a state the host did not send.</summary>
    public static TrayState Map(StatusRead status, bool starting)
    {
        if (starting)
        {
            return TrayState.Starting;
        }

        if (status.Host is { State:HostInfo.Starting }) return TrayState.Starting;
        if (status.Host is { State:ApiResult.Refused })
        {
            return TrayState.Refused;
        }

        if (status.Host is { Version:not ApiWire.Version })
        {
            return TrayState.Unreachable;
        }

        if (!status.Reply.IsOk())
        {
            return TrayState.Unreachable;
        }

        if (status.Pairs.Any(pair => pair.Notices>0 || pair.Definition.LastError!=null))
        {
            return TrayState.NeedsAttention;
        }

        if (EveryPairPaused(status))
        {
            return TrayState.Paused;
        }

        if (status.Pairs.Any(pair => pair.Running && pair.Phase is not (null or "Idle")))
        {
            return TrayState.Working;
        }

        if (status.Pairs.Count > 0 && status.Pairs.All(pair => !pair.Definition.Enabled))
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
