using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IBaseStore
{
    IAsyncEnumerable<ItemRow> RestoreRowsAsync(string pairId, CancellationToken ct);
    Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct);
}
