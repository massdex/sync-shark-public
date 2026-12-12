namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>How the last status read ended; a missing answer is never treated as a cached state.</summary>
public enum HostReachability
{
    /// <summary>The host answered with a usable status.</summary>
    Ok,

    /// <summary>The host is confirmed absent.</summary>
    NotRunning,

    /// <summary>The host gave no answer.</summary>
    NoAnswer,

    /// <summary>The host does not trust this Desktop build.</summary>
    NotTrusted,

    /// <summary>The host cannot serve this Desktop version.</summary>
    VersionMismatch,
}
