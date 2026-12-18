namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>How a host start ended.</summary>
public enum HostStartStatus
{
    /// <summary>The host signalled ready.</summary>
    Ready,

    /// <summary>The host signalled ready after refusing startup; its refusal is in status.</summary>
    ReadyButRefused,

    /// <summary>The start failed or timed out without evidence that it may have taken effect.</summary>
    Failed,

    /// <summary>
    /// The start may have taken effect but no ready or confirmed-failure answer arrived. The Desktop
    /// must not resend it; it re-reads status and reports the uncertain answer honestly.
    /// </summary>
    Uncertain,

    /// <summary>The host does not trust this Desktop build.</summary>
    NotTrusted,

    /// <summary>The host cannot serve this Desktop version.</summary>
    Incompatible,

    /// <summary>Setup owns the install; no start was attempted.</summary>
    Updating,
}
