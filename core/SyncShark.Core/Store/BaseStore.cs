using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public enum RecordKind { Synced, Refused, Waiting, Lost, Failed, Unbase, Split }

public sealed record Recorded(ItemRow Read, RecordKind Kind, LocalFacts? Local, RemoteFacts? Remote, string? NewPath, string? Note, long NextTryMs, ItemRow? Other = null);

public interface IBaseStore
{
    Task RecordAsync(string pairId, IReadOnlyList<Recorded> results, CancellationToken ct);
    Task ForgetSubtreeAsync(string pairId, string key, CancellationToken ct);
    Task<long> ImportAsync(PairDef pair, IAsyncEnumerable<ItemRow> rows, CancellationToken ct);
}
