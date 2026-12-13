namespace SyncShark.Core.Contracts;

public interface IRemoteWriter
{
    /// <summary>Number of uploads accepted in one provider batch.</summary>
    int UploadBatchMaximum { get; }
    Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct);
    Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct);
}
