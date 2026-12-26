namespace SyncShark.Core.Store;

/// <summary>How an attempt on an item ended, which selects what the store records.</summary>
public enum RecordKind
{
    /// <summary>Both sides agree; the result becomes the baseline.</summary>
    Synced,
    /// <summary>The item changed before the effect; it is tried again and counted.</summary>
    Refused,
    /// <summary>Nothing went wrong; the item waits until the given time without a notice.</summary>
    Waiting,
    /// <summary>The outcome is unknown; recorded like Refused.</summary>
    Lost,
    /// <summary>The attempt failed; the reason is kept as a notice until the next try.</summary>
    Failed,
    /// <summary>The baseline is removed, unless a change of kind in a folder that syncs again still needs it, and the item stays due.</summary>
    Unbase,
    /// <summary>One row becomes two, because its two sides are different items.</summary>
    Split,
    /// <summary>Dropbox offers the item for export only; it is settled without a copy.</summary>
    ExportOnly
}
