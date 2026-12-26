namespace SyncShark.Host;

internal sealed class HostProviders(Func<string, Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)>> providerFor)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)>>> accounts = new();
    internal async Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)> ProviderAsync(string account, CancellationToken ct)
    {
        var entry = accounts.GetOrAdd(account, static (id, create) => new(() => Task.Run(() => create(id))), providerFor);
        try {
            var result = await entry.Value.WaitAsync(ct).ConfigureAwait(false);
            if (accounts.TryGetValue(account, out var current) && current == entry) return result;
            throw new KeyNotFoundException(Text.Get(TextKey.AccountMissing)); // Detached while verifying this account.
        } catch when (entry.Value.IsFaulted || entry.Value.IsCanceled) {
            accounts.TryRemove(new(account, entry));
            throw;
        }
    }
    internal Func<CancellationToken,ValueTask<(IRemoteReader Reader, IRemoteWriter Writer)>> ObserverProvider(string account)
    {
        IRemoteReader? source = null, observer = null;
        var observerGate = new object();
        return async ct => {
            var (reader, writer, _) = await ProviderAsync(account, ct).ConfigureAwait(false);
            lock (observerGate) {
                if (source != reader) {
                    source = reader;
                    observer = reader.ForObserver();
                }
                return (observer!, writer);
            }
        };
    }
    internal bool StillBound(PairDef pair,IRemoteReader reader) => accounts.TryGetValue(pair.ConnectionId,out var p) && p.IsValueCreated && p.Value.IsCompletedSuccessfully && ReferenceEquals(reader,p.Value.Result.Reader);
    internal void Detach(string connectionId) => accounts.TryRemove(connectionId, out _);
}
