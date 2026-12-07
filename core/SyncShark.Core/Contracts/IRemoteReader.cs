namespace SyncShark.Core.Contracts;

public interface IRemoteReader
{
    string Provider { get; }
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; }
    Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct);
    Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct);
    IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct);
    IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct) => throw new NotSupportedException();
    Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct);
    Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct);
    Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct);
    Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct);
    IContentHash NewHash();
}
