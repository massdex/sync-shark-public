namespace SyncShark.Cli.Shared.Api;

/// <summary>One immediate read of a selected activity window.</summary>
public enum ActivityRead
{
    /// <summary>Capture the selection at its newest edge.</summary>
    Open,
    /// <summary>Advance below the accepted window.</summary>
    Older,
    /// <summary>Restore saved keys or read observed growth.</summary>
    Newer,
    /// <summary>Resume a failed read.</summary>
    Retry,
    /// <summary>Read the executing prefix without touching physical history.</summary>
    Progress,
}
