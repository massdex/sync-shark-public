namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Whether a pair's pause comes from the global pause or from the pair itself.</summary>
public enum PauseScope
{
    /// <summary>The pair is not paused.</summary>
    None,

    /// <summary>This pair alone is paused.</summary>
    Pair,

    /// <summary>The global pause outranks the pair.</summary>
    Global,
}
