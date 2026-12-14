namespace SyncShark.Host;

internal sealed class HostProviders(Func<string, (IRemoteReader, IRemoteWriter, IAccountFiles?)> providerFor)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)>>> accounts = new();
    internal (IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files) Provider(string account, CancellationToken ct)
    {
        var entry = accounts.GetOrAdd(account, static (id, create) => new(() => Task.Run(() => create(id))), providerFor);
        try {
            var result = entry.Value.WaitAsync(ct).GetAwaiter().GetResult();
            if (accounts.TryGetValue(account, out var current) && current == entry) return result;
            throw new KeyNotFoundException(); // Detached while verifying this account.
        } catch when (entry.Value.IsFaulted || entry.Value.IsCanceled) { accounts.TryRemove(new(account, entry)); throw; }
    }
    internal Func<CancellationToken,(IRemoteReader Reader, IRemoteWriter Writer)> ObserverProvider(string account)
    {
        IRemoteReader? source = null, observer = null;
        var observerGate = new object();
        return ct => {
            var (reader, writer, _) = Provider(account, ct);
            lock (observerGate) {
                if (source != reader) { source = reader; observer = reader is SyncShark.Dropbox.DropboxProvider dbx ? dbx.ForObserver() : reader; }
                return (observer!, writer);
            }
        };
    }
    internal bool StillBound(PairDef pair,IRemoteReader reader) => accounts.TryGetValue(pair.ConnectionId,out var p) && p.IsValueCreated && p.Value.IsCompletedSuccessfully && ReferenceEquals(reader,p.Value.Result.Reader);
    internal void Detach(string connectionId) => accounts.TryRemove(connectionId, out _);
}
