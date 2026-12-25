using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pair with its store, its fake Dropbox account, its loop and its change journal, which a check can stop and start again.</summary>
internal abstract class RunningPair : IAsyncDisposable
{
    internal readonly FakeTimeProvider clock = new();
    protected readonly Convergence.PcUser pc;
    protected CancellationTokenSource stop = new();
    protected Task running = Task.CompletedTask, pump = Task.CompletedTask;
    protected RepairChecks.Log log = null!;
    internal PairDef pair = null!; internal Db db = null!; internal FakeDropbox cloud = null!; internal VolumeFeed volume = null!;
    internal PairLoop Loop = null!;

    protected RunningPair() => pc = new(clock);

    /// <summary>The loop of this check over the volume that was just made.</summary>
    protected abstract PairLoop NewLoop();

    /// <summary>Gives back what the check took away on the disk, before its folder is deleted.</summary>
    protected virtual void Restore() { }

    protected void Build()
    {
        volume = new(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        Loop = NewLoop();
    }

    /// <summary>The app is closed and started again from what is stored.</summary>
    internal async Task Restart()
    {
        await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); await volume.DisposeAsync(); stop.Dispose();
        stop = new(); running = pump = Task.CompletedTask; Build();
    }

    public async ValueTask DisposeAsync()
    {
        try { await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); }
        finally { Restore(); await volume.DisposeAsync(); await db.DisposeAsync(); stop.Dispose(); pc.Dispose(); }
    }
}
