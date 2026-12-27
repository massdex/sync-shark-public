using System.Runtime.CompilerServices;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>The reader and writer for one scoped Dropbox connection.</summary>
public sealed class DropboxProvider(DropboxApi scope, Dispatcher dispatcher) : IRemoteReader,
    IRemoteWriter, IRemoteBrowser, IAccountFiles
{
    private (long Received, TimeSpan Duration) pollFloor;
    /// <summary>A reader for one feed; only the longpoll wait is private to it.</summary>
    public IRemoteReader ForObserver() => new DropboxProvider(scope, dispatcher);
    /// <summary>A reader and writer for the user's home space, with the same sign-in.</summary>
    public (IRemoteReader Reader, IRemoteWriter Writer) ForHome()
    {
        var home = scope.ForHome();
        var provider = new DropboxProvider(home, new Dispatcher(home));
        return (provider, provider);
    }
    /// <summary>Number of uploads one commit accepts.</summary>
    public int UploadBatchMaximum => Routes.MaxEntries(UploadSessionFinishBatch);
    /// <summary>The provider's stored name.</summary>
    public string Provider => ProviderId;
    /// <summary>The sampled offset of Dropbox's clock, or null before the first reply.</summary>
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => scope.ServerClock.Offset;
    /// <summary>The folder and namespace a pair's root is bound to; the account's root is its
    /// namespace.</summary>
    public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot,
        CancellationToken ct)
    {
        var account = await DropboxAccount.GetCurrentAsync((route, argument) =>
            scope.CallJsonAsync(route, argument, ct));
        var ns = DropboxEntries.Required(account.GetProperty(RootInfo), RootNamespaceId);
        if (scope.Namespace.Length > 0 && ns != scope.Namespace)
            throw DropboxErrors.AccountMoved;
        var root = PathNames.TrimDropboxRoot(remoteRoot);
        if (root.Length == 0)
            return (NamespacePrefix + ns, ns);
        var seen = await ReadOneAsync(root, ct);
        if (seen.Facts is not { IsFolder: true })
            throw new RemoteReadStoppedException(TextKey.FailRootChanged,
                Text.Get(TextKey.FailRootChanged));
        return seen.Facts is { Size: >= 0 } f ? (f.Id, ns) : throw new InvalidDataException();
    }
    /// <summary>Reads one item by path, file ID or revision; a missing item has no facts.</summary>
    public async Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct)
    {
        // Dropbox has no such path, so its "not found" would read as a deletion: the item is there and unreadable.
        if (RelativePaths.IsRespelled(remotePath)) return new(remotePath, new(false, "", null, null, -1, 0));
        try
        {
            var metadata = await scope.CallJsonAsync(GetMetadata, JsonSerializer.Serialize(new
            {
                path = remotePath,
                include_deleted = true
            }), ct, remotePath);
            var seen = DropboxEntries.Parse(metadata);
            // Dropbox names no ID for a deleted item: asked by its ID, the item itself is gone.
            bool matches = remotePath.StartsWith(IdPrefix, StringComparison.Ordinal)
                ? seen.Facts is null || seen.Facts.Id == remotePath
                : remotePath.StartsWith(RemoteFacts.RevisionPrefix,
                    StringComparison.Ordinal)
                    ? seen.Facts?.Rev == remotePath[RemoteFacts.RevisionPrefix.Length..]
                    : PathNames.Same(seen.Path, remotePath);
            DropboxPaths.RequireUnder("", seen.Path);
            return matches ? seen : throw new InvalidDataException();
        }
        catch (FileNotFoundException)
        {
            return new(remotePath, null);
        }
    }
    /// <summary>Lists a folder with everything below it.</summary>
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted,
        CancellationToken ct) => DropboxListing.List(scope, remotePath, includeDeleted, ct);
    /// <summary>Lists one folder's own entries.</summary>
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct,
        bool retry = true) => DropboxListing.List(scope, remotePath, false, ct, recursive: false,
        retryFeed: retry);
    /// <summary>Reads the page after a cursor.</summary>
    public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) =>
        DropboxListing.Continue(scope, cursor, ct, retryFeed: retry);
    /// <summary>Waits for a change behind the cursor, after the pause Dropbox last asked
    /// for.</summary>
    public async Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
    {
        var clock = scope.Clock;
        if (pollFloor.Duration > TimeSpan.Zero)
            await ClockWait.WaitAsync(
                pollFloor.Duration - clock.GetElapsedTime(pollFloor.Received), clock, ct);
        var (changes, backoff) = await scope.LongpollAsync(cursor, ct);
        pollFloor = (clock.GetTimestamp(), backoff.GetValueOrDefault());
        return changes;
    }
    /// <summary>Reads whether and when the path was deleted, and the hash it last held.</summary>
    public Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct) =>
        DeletedHistory.Read(scope, remotePath, ct);
    /// <summary>Opens one file revision.</summary>
    public Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct) =>
        ContentDownload.DownloadAsync(scope, remotePath, rev, ct);
    /// <summary>Runs a transfer within the account's concurrency limit.</summary>
    public async Task<T> WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        using var slot = await scope.Limiter.Transfers.AdmitAsync(ct);
        var result = await work();
        scope.Limiter.Transfers.Finished(true);
        return result;
    }
    /// <summary>A digest comparable with Dropbox's content_hash.</summary>
    public IContentHash NewHash() => new ContentHash();
    /// <summary>Creates folders, with one result each.</summary>
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths,
        CancellationToken ct) => dispatcher.Folders(remotePaths, ct);
    /// <summary>Uploads files conditionally, with one result each.</summary>
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items,
        CancellationToken ct) => UploadContent.Send(scope, items, ct);
    /// <summary>Moves or renames items, with one result each.</summary>
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items,
        CancellationToken ct) => dispatcher.Moves(items, ct);
    /// <summary>Deletes items recoverably, with one result each.</summary>
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items,
        CancellationToken ct) => dispatcher.Deletes(items, ct);
    /// <summary>Lists one folder for browsing, failing at once instead of retrying.</summary>
    public IAsyncEnumerable<RemotePage> Children(string path, bool deleted, CancellationToken ct) =>
        DropboxListing.List(scope, path, deleted, ct, recursive: false, retryFeed: false);
    /// <summary>Waits once for a change in a browsed folder.</summary>
    public Task<(bool Changes, TimeSpan? Backoff)> Poll(string cursor, CancellationToken ct) =>
        scope.LongpollAsync(cursor, ct, retryFeed: false);
    /// <summary>Reads every page of changes after a browsed folder's cursor.</summary>
    public async IAsyncEnumerable<RemotePage> Changes(string cursor,
        [EnumeratorCancellation] CancellationToken ct)
    {
        RemotePage page;
        do
        {
            page = await ContinueAsync(cursor, ct, retry: false);
            yield return page;
            cursor = page.Cursor;
        } while (page.HasMore);
    }
    /// <summary>Searches names and content below a folder.</summary>
    public IAsyncEnumerable<RemotePage> Search(string path, string query, CancellationToken ct) =>
        AccountBrowser.Search(scope, path, query, ct);
    /// <summary>Reads small pictures in the order of the paths; an item without one is
    /// null.</summary>
    public Task<string?[]> Thumbnails(string[] paths, string size, CancellationToken ct) =>
        AccountBrowser.Thumbnails(scope, paths, size, ct);
    /// <summary>Maximum number of entries accepted by the Dropbox batch delete route.</summary>
    public int DeleteMaximum => Routes.MaxEntries(DeleteBatch);
    /// <summary>Maximum entries accepted by the selected Dropbox relocation route.</summary>
    public int RelocateMaximum(bool copy) => Routes.MaxEntries(copy ? CopyBatch : MoveBatch);
    // The documented child address is ns:<namespace>/<leaf>, not id:<ordinary folder>/<leaf>.
    /// <summary>Returns the namespace identifier for a namespace-root destination.</summary>
    public string? DestinationNamespace(string path, string id) =>
        path.Length == 0 && scope.Namespace.Length > 0 && id == scope.RootId ? id : null;
    /// <summary>Submits a Dropbox move or copy batch.</summary>
    public Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves, bool copy,
        CancellationToken ct, Func<CancellationToken, Task<bool>>? confirm = null) =>
        dispatcher.Moves(moves, ct, copy, confirm);
    /// <summary>Reads available revisions and deletion state for a Dropbox path.</summary>
    public Task<RevisionList> Revisions(string path, CancellationToken ct) =>
        DeletedHistory.List(scope, path, ct);
    /// <summary>Restores a file revision through Dropbox.</summary>
    public Task<WriteResult> Restore(string path, string? rev, CancellationToken ct) =>
        DeletedHistory.RestoreFile(scope, path, rev, ct);
    /// <summary>Opens the Dropbox preview or folder archive stream.</summary>
    public Task<(Stream Body, long? Size)> Content(string path, bool zip, CancellationToken ct) =>
        ContentDownload.ContentAsync(scope, zip ? DownloadZip : GetPreview, path, null, ct);
    /// <summary>Returns a temporary Dropbox URL for playback.</summary>
    public Task<string> VideoLink(string path, CancellationToken ct) =>
        ShareLinks.VideoLink(scope, path, ct);
    /// <summary>Obtains a Dropbox sharing link or its provider failure.</summary>
    public Task<(string? Link, WriteResult? Failure)> Link(string path, CancellationToken ct) =>
        ShareLinks.Link(scope, path, ct);
    /// <summary>Submits one admitted request for the command line; a failure on this device is
    /// thrown.</summary>
    public Task<(Outcome Outcome, object? Value)> CallRouteAsync(string route, string argument,
        Stream? input, long size, Stream? download, CancellationToken ct) =>
            RouteCalls.CallAsync(scope, dispatcher, route, argument, input, size, download, ct);
}
