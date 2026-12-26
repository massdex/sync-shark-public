namespace SyncShark.Core.Store;

/// <summary>One listing of a range, by a Repair or of a folder that was unread, merged into the store as a whole.</summary>
public interface IRepairSession : IAsyncDisposable
{
    /// <summary>The pair's rules as saved when the listing was opened. The listing goes by them: what they hide is not looked at, so it never counts as missing.</summary>
    PathScope Scope { get; }
    Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct);
    Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct);
    Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct);
    /// <summary>Stores the complete sides: of one item in one write, of the whole pair in one for each side. With <paramref name="start"/>, where the change
    /// journal stood when the scan of one item began, the write of its local side also takes a later saved place back there: the scan's older facts then lie
    /// over what was recorded while it ran, and whatever happens after the write, those changes are read again.</summary>
    Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct, JournalPosition? start = null);
}
