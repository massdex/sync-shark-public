namespace SyncShark.Android.Tests;

/// <summary>Hold the page following the moved source tombstone, after the feed committed that partial page.</summary>
internal sealed class MoveFeedReader(FakeDropbox account) : IRemoteReader
{
    internal string? HoldAfter { private get; set; }
    internal TaskCompletionSource<PairActivitySlot> Partial { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? partialCursor;

    public async Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true)
    {
        if (cursor == partialCursor)
        {
            Partial.TrySetResult(PairActivitySlot.Current.Value!);
            await Resume.Task.WaitAsync(ct);
        }
        var page = await account.ContinueAsync(cursor, ct, retry);
        if (page.HasMore && page.Entries.Any(e => e.Path == HoldAfter && e.Facts == null)) partialCursor = page.Cursor;
        return page;
    }

    public string Provider => account.Provider;
    public IRemoteReader ForObserver() => this;
    // The planner reads Clock for its decision input, before the actor can independently hold a delete.
    internal volatile bool PlannedDuringPartial;
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock
    {
        get { if (Partial.Task.IsCompleted && !Resume.Task.IsCompleted) PlannedDuringPartial = true; return account.Clock; }
    }
    public Task<(string FolderId, string NamespaceId)> RootIdAsync(string path, CancellationToken ct) => account.RootIdAsync(path, ct);
    public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) => account.ReadOneAsync(path, ct);
    public IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) => account.ListAsync(path, deleted, ct);
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) => account.ChildrenAsync(path, ct, retry);
    public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => account.WaitForChangeAsync(cursor, ct);
    public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) => account.LastDeletionAsync(path, ct);
    public Task<Stream> DownloadAsync(string path, string revision, CancellationToken ct) => account.DownloadAsync(path, revision, ct);
    public IContentHash NewHash() => account.NewHash();
}
