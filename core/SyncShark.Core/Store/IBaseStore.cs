using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IBaseStore
{
    Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct);
    Task<long> ImportAsync(PairDef pair, IAsyncEnumerable<ItemRow> rows, CancellationToken ct);
}
