namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>One effective connection state derived before any screen or tray consumes a status read.</summary>
public enum HostConnectionState
{
    /// <summary>The host is reachable, compatible and not refused.</summary>
    Connected,

    /// <summary>The host is confirmed absent.</summary>
    NotRunning,

    /// <summary>The host gave no answer.</summary>
    NoAnswer,

    /// <summary>The host does not trust this Desktop build.</summary>
    NotTrusted,

    /// <summary>The host cannot serve this Desktop version.</summary>
    Incompatible,

    /// <summary>The host signalled ready after refusing startup.</summary>
    StartupRefused,

    /// <summary>Setup is replacing the application.</summary>
    Updating,
}
