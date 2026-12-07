namespace Massdex.SyncShark.Desktop.Services;

/// <summary>The one tray state the icon, tooltip and menu agree on (design section 2.2 R5).</summary>
public enum TrayState
{
    /// <summary>On and waiting; the icon is untinted.</summary>
    Watching,

    /// <summary>Working now; shown in steady blue.</summary>
    Working,

    /// <summary>A pair or the host needs attention.</summary>
    NeedsAttention,

    /// <summary>Paused for everything or a pair.</summary>
    Paused,

    /// <summary>Every pair is off.</summary>
    Off,

    /// <summary>The Desktop asked the host to start and it has not answered yet.</summary>
    Starting,

    /// <summary>The host cannot be reached.</summary>
    Unreachable,

    /// <summary>The host signalled ready after refusing startup.</summary>
    Refused,

    /// <summary>Sync will resume when disk space becomes available.</summary>
    Waiting,

    /// <summary>Setup is replacing the application.</summary>
    Updating,
}
