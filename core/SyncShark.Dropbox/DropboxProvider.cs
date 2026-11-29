namespace SyncShark.Dropbox;

public sealed class DropboxProvider : IRemoteReader, IRemoteWriter
{
    public DropboxProvider(DropboxApi scope, Dispatcher dispatcher) => throw new NotImplementedException();
    public string Provider => throw new NotImplementedException();
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => throw new NotImplementedException();
    public Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct) => throw new NotImplementedException();
    public Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct) => throw new NotImplementedException();
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) => throw new NotImplementedException();
    public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct) => throw new NotImplementedException();
    public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => throw new NotImplementedException();
    public Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct) => throw new NotImplementedException();
    public Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct) => throw new NotImplementedException();
    public IContentHash NewHash() => throw new NotImplementedException();
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => throw new NotImplementedException();
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) => throw new NotImplementedException();
}
