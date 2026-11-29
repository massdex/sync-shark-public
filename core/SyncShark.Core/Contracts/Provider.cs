namespace SyncShark.Core.Contracts;

public sealed record RemotePage(IReadOnlyList<RemoteSeen> Entries, string Cursor, bool HasMore);

public sealed record DeletionRecord(bool IsDeleted, DateTimeOffset? DeletedAt, string? LastHash);

public interface IRemoteReader
{
    string Provider { get; }
    (TimeSpan Offset, TimeSpan Uncertainty)? Clock { get; }
    Task<(string FolderId, string NamespaceId)> RootIdAsync(string remoteRoot, CancellationToken ct);
    Task<RemoteSeen> ReadOneAsync(string remotePath, CancellationToken ct);
    IAsyncEnumerable<RemotePage> ListAsync(string remotePath, bool includeDeleted, CancellationToken ct);
    Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct);
    Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct);
    Task<DeletionRecord?> LastDeletionAsync(string remotePath, CancellationToken ct);
    Task<Stream> DownloadAsync(string remotePath, string rev, CancellationToken ct);
    IContentHash NewHash();
}

public interface IContentHash : IDisposable
{
    void Append(ReadOnlySpan<byte> bytes);
    string Finish();
}

public enum Outcome { Done, Changed, Transient, Lost, Permanent }

public sealed record WriteResult(Outcome Outcome, RemoteFacts? Facts, string? Error, TimeSpan? Wait);

public sealed record UploadItem(Stream Content, string RemotePath, string? IfRev, LocalFacts Source);

public sealed record MoveItem(string FromPath, string ToPath);

public sealed record DeleteItem(string RemotePath, string? ParentRev);

public interface IRemoteWriter
{
    Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct);
}
