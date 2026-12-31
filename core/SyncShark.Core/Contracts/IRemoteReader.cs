namespace SyncShark.Core.Contracts;

/// <summary>Reads remote observations, retained deletion history and revision content for a pair.</summary>
public interface IRemoteReader
{
    /// <summary>The identifier of the remote provider.</summary>
    string Provider { get; }
    /// <summary>How far the provider's clock is ahead of this device's, by what a reply proves, and how much further it may be, or null before a sample.</summary>
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; }
    /// <summary>Resolves the configured root to its folder and namespace identities.</summary>
    Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct);
    /// <summary>Reads one observation; a missing item has no facts, while a failed read may throw.</summary>
    Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct);
    /// <summary>Lists a subtree in pages, optionally including deleted entries.</summary>
    IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct);
    /// <summary>The reader for one scan, which leaves out by the scan's own rules.</summary>
    IRemoteReader For(PathScope scope) => this;
    /// <summary>When required, prove the entire scan is still current before either side can merge.</summary>
    Func<string?, CancellationToken, Task>? ValidateListing => null;
    /// <summary>One folder's children; retry false fails at once instead of waiting out transport errors, for one-shot checks.</summary>
    IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true);
    /// <summary>The next page after cursor; retry false fails at once instead of waiting out transport errors, for one-shot checks.</summary>
    Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true);
    /// <summary>Waits for the provider to report whether the listing cursor has changes.</summary>
    Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct);
    /// <summary>Reads retained deletion evidence, or null when none is available.</summary>
    Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct);
    /// <summary>Opens the requested file revision for reading.</summary>
    Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct);
    /// <summary>Run file work in the same admission pool as a download, when the provider has one.</summary>
    Task<T> WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct) => work();
    /// <summary>The reader for one change feed: its waits delay no other feed of the account.</summary>
    IRemoteReader ForObserver();
    /// <summary>Creates a digest compatible with this provider’s file hashes.</summary>
    IContentHash NewHash();
}
