using System.Net;
using System.Text.Json;

namespace SyncShark.Google;

// The verified opener and admission pool belong to the account, never to the most recent pair.
internal sealed class DriveProvider(DriveApi api, PairDef pair, Func<CancellationToken, Task<string>> open,
    int batch, TextKey pending, Func<string, string[], string[], CancellationToken, Task<IReadOnlyList<ItemRow>>> readRows,
    Func<string, (string Id, string Parent, string Version, string? Head), CancellationToken, Task<Stream>> download,
    Func<CancellationToken, Task<IDisposable>> admit, Action<bool> finished) : IRemoteReader, IRemoteWriter
{
    public string Provider => pair.Provider;
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
    public IRemoteReader ForObserver() => this;
    public IRemoteReader For(PathScope scope) =>
        new DriveProvider(api, pair with { Rules = scope.Rules }, open, batch, pending, readRows, download, admit, finished);
    public Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct) => Task.FromResult<DeletionRecord?>(null);
    public int UploadBatchMaximum => batch;

    public async Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct)
    {
        // The saved roots name the folder once it was proved for this pair. One that is only being chosen still has to be.
        var known = pair.Roots?.RemoteRootId == pair.RemoteRootId && pair.Roots?.RemoteNamespaceId == pair.ConnectionId;
        try { return (await api.ResolveAsync(await open(ct), pair.RemoteRootId!, ct, known), pair.ConnectionId); }
        catch (InvalidDataException) { throw new RemoteReadStoppedException(TextKey.FolderUnavailable, Text.Get(TextKey.FolderUnavailable)); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new RemoteReadStoppedException(TextKey.GoogleReconnect, Text.Get(TextKey.GoogleReconnect));
        }
    }

    public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => new TaskCompletionSource<bool>().Task.WaitAsync(ct);

    public async Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true)
    {
        // A quiet Drive is not proof for a one-shot removal or Save.
        if (!retry) throw new RemoteReadStoppedException(TextKey.FolderListIncomplete, Text.Get(TextKey.FolderListIncomplete));
        var position = await QuietPosition(cursor, ct) ?? throw new ListingCursorResetException(null, Text.Get(TextKey.GoogleDriveChanged));
        return new([], position, false);
    }

    public Func<string?, CancellationToken, Task> ValidateListing => async (cursor, ct) =>
    {
        if (await QuietPosition(cursor, ct) == null) throw new InventoryIncompleteException(Text.Get(TextKey.GoogleDriveChanged), null);
    };

    private async Task<string?> QuietPosition(string? cursor, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cursor)) throw DriveApi.Incomplete();
        await RootIdAsync(pair.RemoteRoot, ct);
        return await changes.QuietPosition(cursor, ct);
    }

    private Task<IReadOnlyList<WriteResult>> Refuse(int count) => Task.FromResult<IReadOnlyList<WriteResult>>(
        Enumerable.Repeat(new WriteResult(Outcome.Permanent, null, pending.ToString(), null), count).ToArray());

    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => Refuse(remotePaths.Count);
    public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) => Refuse(items.Count);
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => Refuse(items.Count);
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) => Refuse(items.Count);

    public IContentHash NewHash() => DriveApi.NewHash();
    public async Task<T> WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        using var permit = await admit(ct);
        var result = await work();
        finished(true);
        return result;
    }

    public Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct)
    {
        if (JsonSerializer.Deserialize<string?[]>(rev) is not [var account, var root, { } id, { } parent, { } version, var head] ||
            account != pair.ConnectionId || root != pair.RemoteRootId) throw new ChangedUnderneathException(remotePath);
        return download(remotePath, (id, parent, version, head), ct);
    }

    private readonly DriveChanges changes = new(api, pair, open, batch, readRows);
    public Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct) => changes.Resolve(remotePath, ct);
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string remotePath, CancellationToken ct, bool retry = true) =>
        changes.Inventory(remotePath, false, ct);
    public IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct) =>
        changes.Inventory(remotePath, true, ct);
}
