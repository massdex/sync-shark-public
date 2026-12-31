namespace SyncShark.Core.Store;

/// <summary>Records the result of each attempt and so what both sides last agreed on.</summary>
public interface IBaseStore
{
    IAsyncEnumerable<ItemRow> RestoreRowsAsync(string pairId, CancellationToken ct);
    /// <summary>Clears the baseline of each given key alone, so it is decided afresh with no agreed version.</summary>
    Task ForgetAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct);
    Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct);
}
