using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public interface IRepairSession : IAsyncDisposable
{
    /// <summary>The current pair run's trace sink, when observation tracing is enabled.</summary>
    ObservationTrace? Trace { set { } }
    Task AddLocalAsync(IReadOnlyList<LocalSeen> batch, CancellationToken ct);
    Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch, CancellationToken ct);
    Task AddUnreadAsync(string key, bool isFolder, CancellationToken ct);
    Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct);
    Task<int> MergeAsync(bool localComplete, bool remoteComplete, CancellationToken ct);
}
