using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

public sealed class VolumeFeed : IAsyncDisposable
{
    public VolumeFeed(string volumeRoot, IObservedStore store, ILog log) => throw new NotImplementedException();
    public void Attach(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string> stop, Action needRepair) => throw new NotImplementedException();
    public void Detach(string pairId) => throw new NotImplementedException();
    public Task DrainAsync(string pairId, CancellationToken ct) => throw new NotImplementedException();
    public JournalPosition Head() => throw new NotImplementedException();
    public Task RunAsync(CancellationToken ct) => throw new NotImplementedException();
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}
