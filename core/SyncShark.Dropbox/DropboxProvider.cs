using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>The reader and writer for one scoped Dropbox connection.</summary>
public sealed partial class DropboxProvider(DropboxApi scope, Dispatcher dispatcher) : IRemoteReader, IRemoteWriter, IRemoteBrowser, IAccountFiles
{
    private (long Received, TimeSpan Duration) pollFloor;
    /// <summary>A reader for one feed; only the longpoll wait is private to it.</summary>
    public DropboxProvider ForObserver() => new(scope, dispatcher);
    public int UploadBatchMaximum => Routes.MaxEntries(UploadSessionFinishBatch);
    public string Provider => ProviderId;
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => scope.ClockOffset;
    public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct)
    {
        var account = await DropboxAccount.GetCurrentAsync((route, argument) => scope.CallJsonAsync(route, argument, ct));
        var ns = DropboxEntries.Required(account.GetProperty(RootInfo), RootNamespaceId);
        var root = PathNames.TrimDropboxRoot(remoteRoot);
        if (root.Length == 0) return ("ns:" + ns, ns);
        var seen = await ReadOneAsync(root, ct);
        if (seen.Facts is not { IsFolder: true }) throw new RemoteReadStoppedException(TextKey.FailRootChanged, Text.Get(TextKey.FailRootChanged));
        return seen.Facts is { Size: >= 0 } f ? (f.Id, ns) : throw new InvalidDataException();
    }
    public async Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct)
    {
        try
        {
            var metadata = await scope.CallJsonAsync(GetMetadata, JsonSerializer.Serialize(new { path = remotePath, include_deleted = true }), ct,remotePath);
            var seen = DropboxEntries.Parse(metadata);
            bool matches = remotePath.StartsWith("id:", StringComparison.Ordinal) ? seen.Facts?.Id == remotePath
                : remotePath.StartsWith(RevisionPrefix,StringComparison.Ordinal) ? seen.Facts?.Rev==remotePath[RevisionPrefix.Length..] : PathNames.Same(seen.Path, remotePath);
            return matches ? seen : throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return new(remotePath, null); }
    }
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) => DropboxListing.List(scope, remotePath, includeDeleted, ct);
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true) => DropboxListing.List(scope, remotePath, false, ct, recursive: false, retryFeed: retry);
    public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) => DropboxListing.Continue(scope, cursor, ct, retryFeed: retry);
    public async Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
    {
        var clock = scope.Clock;
        if (pollFloor.Duration > TimeSpan.Zero)
            await scope.Settings.Backoff.WaitAsync(pollFloor.Duration - clock.GetElapsedTime(pollFloor.Received), clock, ct);
        var (changes, backoff) = await scope.LongpollAsync(cursor, ct);
        pollFloor = (clock.GetTimestamp(), backoff.GetValueOrDefault());
        return changes;
    }
    public Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct) => DeletedHistory.Read(scope, remotePath, ct);
    public Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct) => scope.DownloadAsync(remotePath, rev, ct);
    /// <summary>Runs a transfer within the account's concurrency limit.</summary>
    public async Task<T> WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await using var slot = await scope.Limiter.AdmitAsync(ct);
        var result = await work();
        scope.Limiter.TransferFinished(true);
        return result;
    }
    public IContentHash NewHash() => new ContentHash();
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => dispatcher.Folders(remotePaths, ct);
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) => UploadContent.Send(scope, items, ct);
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => dispatcher.Moves(items, ct);
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) => dispatcher.Deletes(items, ct);
}
