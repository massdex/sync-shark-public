namespace SyncShark.Core.Contracts;

/// <summary>Read-only browsing at an account root, independent of any sync pair.</summary>
public interface IRemoteBrowser
{
    /// <summary>Lists one folder's direct children, deleted ones included on request.</summary>
    IAsyncEnumerable<RemotePage> Children(string path, bool deleted, CancellationToken ct);
    /// <summary>Finds items below the path that match the query.</summary>
    IAsyncEnumerable<RemotePage> Search(string path, string query, CancellationToken ct);
    /// <summary>Waits until the cursor's folder changes or the wait ends, with the pause Dropbox asks for before the next poll.</summary>
    Task<(bool Changes, TimeSpan? Backoff)> Poll(string cursor, CancellationToken ct);
    /// <summary>Lists what changed since the cursor.</summary>
    IAsyncEnumerable<RemotePage> Changes(string cursor, CancellationToken ct);
    /// <summary>Reads one thumbnail per path at the given size, in order; null where there is none.</summary>
    Task<string?[]> Thumbnails(string[] paths, string size, CancellationToken ct);
}
