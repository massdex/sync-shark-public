namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>How a host start ended.</summary>
public enum HostStartStatus
{
    /// <summary>The host signalled ready.</summary>
    Ready,

    /// <summary>The start failed or timed out without evidence that it may have taken effect.</summary>
    Failed,

    /// <summary>
    /// The start may have taken effect but no ready or confirmed-failure answer arrived. The Desktop
    /// must not resend it by itself; it re-reads status, reports the uncertain answer honestly and leaves Start to the user.
    /// </summary>
    Uncertain,

    /// <summary>Setup owns the install; no start was attempted.</summary>
    Updating,
}
