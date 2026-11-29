using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.RemoteFeed;

public sealed class RemoteFeed
{
    public RemoteFeed(PairDef pair, Func<PathScope> scope, IRemoteReader reader, IObservedStore store, ILog log) => throw new NotImplementedException();
    public bool CaughtUp => throw new NotImplementedException();
    public Task DrainAsync(CancellationToken ct) => throw new NotImplementedException();
    public Task RunAsync(string startCursor, Action changed, Action<string> stop, Action needRepair, CancellationToken ct) => throw new NotImplementedException();
}
