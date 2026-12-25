namespace SyncShark.Core.Store;

/// <summary>One listing of a range, by a Repair or of a folder that was unread, merged into the store as a whole.</summary>
public interface IRepairSession : IAsyncDisposable
{
    /// <summary>The pair's rules as saved when the listing was opened. The listing goes by them: what they hide is not looked at, so it never counts as missing.</summary>
    PathScope Scope { get; }
    Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct);
    Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct);
    Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct);
    Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct);
}
