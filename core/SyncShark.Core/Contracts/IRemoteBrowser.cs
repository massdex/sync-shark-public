namespace SyncShark.Core.Contracts;

/// <summary>Read-only browsing at an account root, independent of any sync pair.</summary>
public interface IRemoteBrowser
{
    IAsyncEnumerable<RemotePage> Children(string path, bool deleted, CancellationToken ct);
    IAsyncEnumerable<RemotePage> Search(string path, string query, CancellationToken ct);
    Task<(bool Changes, TimeSpan? Backoff)> Poll(string cursor, CancellationToken ct);
    IAsyncEnumerable<RemotePage> Changes(string cursor, CancellationToken ct);
    Task<string?[]> Thumbnails(string[] paths, string size, CancellationToken ct);
}
