using SyncShark.Core.Contracts;

namespace SyncShark.Core.Store;

public sealed class Db : IAsyncDisposable
{
    public static Task<Db> OpenAsync(string filePath, CancellationToken ct) => throw new NotImplementedException();
    public IObservedStore Observed => throw new NotImplementedException();
    public IBaseStore Base => throw new NotImplementedException();
    public IPairStore Pairs => throw new NotImplementedException();
    public ValueTask DisposeAsync() => throw new NotImplementedException();
}
