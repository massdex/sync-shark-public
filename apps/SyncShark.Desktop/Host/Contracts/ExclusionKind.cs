namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>Whether an exclusion keeps a path in place or removes it.</summary>
public enum ExclusionKind
{
    /// <summary>Stop syncing the path; remove nothing.</summary>
    Keep,

    /// <summary>Remove the path from both sides. Shown only; not added in the MVP.</summary>
    Removing,
}
