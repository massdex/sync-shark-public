using SyncShark.Core.Contracts;
using SyncShark.Core.Store;
using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Loop;

public sealed record RepairResult(bool LocalComplete, bool RemoteComplete, int MarkedDirty, JournalPosition LocalStart, string RemoteStart);

public static class Repair
{
    public static Task<RepairResult> RunAsync(PairDef pair, PathScope scope, VolumeFeed volume, IObservedStore store, IRemoteReader reader, bool firstSync, string? rangeKey, ILog log, CancellationToken ct) => throw new NotImplementedException();
}
