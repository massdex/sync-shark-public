namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>The five host API v1 pair states, plus nothing guessed by the Desktop.</summary>
public enum SyncState
{
    /// <summary>The pair is syncing now.</summary>
    Working,

    /// <summary>The pair is on and waiting for a change.</summary>
    Watching,

    /// <summary>The pair or all pairs are paused.</summary>
    Paused,

    /// <summary>The pair is switched off.</summary>
    Off,

    /// <summary>The host reports a notice or failure needing attention.</summary>
    NeedsAttention,
}
