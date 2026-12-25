using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>A confirmed empty that fails or stops partway reports uncertainty and is never repeated.</summary>
internal static class EmptyBinChecks
{
    private static Task<IReadOnlySet<string>> Nothing => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    public static async Task Run()
    {
        await using (var full = new HostContractChecks.Fixture(wrapLocal: _ => new FullBin { EmptyBin = (_,listed,_) => listed == null ? Nothing : throw new InsufficientSpaceException(new IOException()) })) {
            await full.Start();
            var api = new HostApi(full.Host,full.Commands);
            Check.Require((await api.Call("bin.empty",new EmptyBin(false))).Status == ApiResult.Unknown,
                "A full volume prevented startup or reported a definite Empty result");
        }
        await InterruptedBin(withStore:false);
        await InterruptedBin(withStore:true);
    }

    private sealed class FullBin : PortableNames, ILocalFiles
    {
        Task<IReadOnlySet<string>> ILocalFiles.TrimBinAsync(IEnumerable<string> roots, TimeProvider clock, int days, CancellationToken ct) =>
            throw new InsufficientSpaceException(new IOException());
    }

    private static async Task InterruptedBin(bool withStore)
    {
        using var stop = new CancellationTokenSource();
        var retained = new Queue<string>(["first", "second", "third"]);
        var files = new PortableNames { EmptyBin = (_,listed,ct) => {
            if (listed == null) return Nothing;
            retained.Dequeue();
            if (withStore) throw new IOException();
            stop.Cancel();
            ct.ThrowIfCancellationRequested();
            return Nothing;
        } };
        await using var f = new HostContractChecks.Fixture(wrapLocal: _ => files);
        if (withStore) await using (await Db.OpenAsync(f.PathToStore,default)) { }
        await f.Start();
        var api = new HostApi(f.Host,f.Commands);
        try {
            await api.Call("bin.empty",new EmptyBin(false),new CancellationToken(true));
            throw new InvalidOperationException("Pre-dispatch cancellation was not propagated");
        } catch (OperationCanceledException) { }
        // Make a pair lookup fail in the attached fixture; clearing the device bin must not depend on it.
        using var connection = f.Host.Store?.Connect();
        using var rename = connection?.Connection.CreateCommand();
        if (rename != null) { rename.CommandText = "ALTER TABLE pair RENAME TO unavailable_pair"; rename.ExecuteNonQuery(); }
        try {
            var reply = await api.Call("bin.empty",new EmptyBin(false),stop.Token);
            Check.Require(reply.Status == ApiResult.Unknown && retained.SequenceEqual(["second", "third"]),
                "An interrupted empty must report uncertainty without replaying the clear or reading pairs");
        } finally {
            if (rename != null) { rename.CommandText = "ALTER TABLE unavailable_pair RENAME TO pair"; rename.ExecuteNonQuery(); }
        }
    }
}
