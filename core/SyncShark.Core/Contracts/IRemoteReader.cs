namespace SyncShark.Core.Contracts;

public interface IRemoteReader
{
    string Provider { get; }
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; }
    Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct);
    Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct);
    IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct);
    /// <summary>One folder's children; retry false fails at once instead of waiting out transport errors, for one-shot checks.</summary>
    IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true);
    /// <summary>The next page after cursor; retry false fails at once instead of waiting out transport errors, for one-shot checks.</summary>
    Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true);
    Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct);
    Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct);
    Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct);
    /// <summary>Run file work in the same admission pool as a download, when the provider has one.</summary>
    Task<T> WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct) => work();
    IContentHash NewHash();
}
