namespace SyncShark.Core.Contracts;

/// <summary>Writes to Dropbox for a pair. Each call returns one result per item, in the order given.</summary>
public interface IRemoteWriter
{
    /// <summary>Number of uploads accepted in one provider batch.</summary>
    int UploadBatchMaximum { get; }
    /// <summary>Creates the folders.</summary>
    Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct);
    /// <summary>Uploads the files, each over the revision it names or into a free name.</summary>
    Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct);
    /// <summary>Moves or renames the items.</summary>
    Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct);
    /// <summary>Deletes the items; Dropbox keeps them restorable.</summary>
    Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct);
}
