namespace SyncShark.Host;

internal sealed class HostProviders(Func<string, Task<(IRemoteReader, IRemoteWriter, IAccountFiles?)>> providerFor)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)>>> accounts = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Func<PairDef, (IRemoteReader Reader, IRemoteWriter Writer)>>> drives = new();
    /// <summary>Opens a Google Drive account for its pairs; null where this program offers no Google Drive pair, which is then refused like any other use of the account.</summary>
    internal Func<string, Func<PairDef, (IRemoteReader Reader, IRemoteWriter Writer)>>? DrivesFor { get; set; }
    /// <summary>The pair's own reader and writer. Source is the opened account behind them, for <see cref="StillBound"/>.</summary>
    internal async Task<(IRemoteReader Reader, IRemoteWriter Writer, object Source)> ProviderAsync(PairDef pair, CancellationToken ct)
    {
        if (pair.Provider == PairDef.GoogleDrive && DrivesFor is {} open) {
            // Kept before it is opened, so that a disconnection meanwhile takes it out. A failed opening is not kept.
            var bind = drives.GetOrAdd(pair.ConnectionId, id => new(() => open(id), LazyThreadSafetyMode.PublicationOnly)).Value;
            var drive = bind(pair);
            return (drive.Reader, drive.Writer, bind);
        }
        var (reader, writer, _) = await ProviderAsync(pair.ConnectionId, ct).ConfigureAwait(false);
        return (reader, writer, reader);
    }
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
    // A Drive reader belongs to one selected folder and reads by the pair's ignore rules, so each session takes the pair as it is saved then.
    internal Func<CancellationToken,ValueTask<(IRemoteReader Reader, IRemoteWriter Writer)>> ObserverProvider(PairDef pair, Func<PairDef?> saved) =>
        pair.Provider != PairDef.GoogleDrive ? ObserverProvider(pair.ConnectionId) : async ct => {
            var (reader, writer, _) = await ProviderAsync(saved() ?? pair, ct).ConfigureAwait(false);
            return (reader.ForObserver(), writer);
        };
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
    internal bool StillBound(PairDef pair,object source) => accounts.TryGetValue(pair.ConnectionId,out var p) && p.IsValueCreated && p.Value.IsCompletedSuccessfully && ReferenceEquals(source,p.Value.Result.Reader) ||
        drives.TryGetValue(pair.ConnectionId,out var drive) && drive.IsValueCreated && ReferenceEquals(source,drive.Value);
    internal void Detach(string connectionId)
    {
        accounts.TryRemove(connectionId, out _);
        drives.TryRemove(connectionId, out _);
    }
}
