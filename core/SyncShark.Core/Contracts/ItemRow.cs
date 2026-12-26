namespace SyncShark.Core.Contracts;

/// <summary>The stored observations, last agreement and retry state for one pair-relative item.</summary>
public sealed record ItemRow(string Key, string Path, string? LocalName, string? RemoteName, LocalFacts? Local, RemoteFacts? Remote, BaseFacts? Base, int Tries, string? LastError)
{
    /// <summary>Whether a pressed Retry scans this item: a folder this device could not open, or an item whose details Dropbox did not give.
    /// An unread file of this device is tried as a due row and needs no scan; nor does a respelled item, which only the pair's whole listing shows.</summary>
    public bool Unread => !RelativePaths.IsRespelled(Path) && (Local is { IsFolder: true, Size: -1 } || Remote?.Size == -1 || RemoteRefused);

    /// <summary>Whether this item, taken as it was when Retry was pressed, has been read by now. A notice from Dropbox can be replaced by another without
    /// a read, so only new details from Dropbox answer it.</summary>
    public bool AnsweredBy(ItemRow now) => !now.Unread && (!RemoteRefused || now.Remote != Remote);

    private bool RemoteRefused => SavedNotice.Read(LastError).Reason == nameof(TextKey.FailRemoteUnreadable);
}
