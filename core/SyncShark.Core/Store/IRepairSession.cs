using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IRepairSession : IAsyncDisposable
{
    Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct);
    Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct);
    Task AddUnreadAsync(string key, bool isFolder, bool skipped, CancellationToken ct);
    Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct);
    Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct);
}
