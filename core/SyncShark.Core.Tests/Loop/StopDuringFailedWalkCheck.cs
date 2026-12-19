using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A stop that meets a failed first walk ends the loop as cancelled, whichever comes first.</summary>
internal static class StopDuringFailedWalkCheck
{
    public static async Task Run()
    {
        await Case(stopFirst: false);
        await Case(stopFirst: true);
    }

    // stopFirst: the stop lands before the walk's read fails. Otherwise it lands when the incomplete Repair logs its End, before the failed read is raised.
    private static async Task Case(bool stopFirst)
    {
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(clock); var pair = await RepairChecks.Bound(root, cloud);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var stopped = false;
        void Stop() { stopped = true; stop.Cancel(); }
        var log = new RepairChecks.Log(line => {
            if (!stopFirst && !stopped && line.Split(LogLine.FieldSeparator) is ["Stage", nameof(TextKey.StageRepair), _, _, LogLine.EndedOutcome]) Stop();
        });
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log), db.Observed, _ => { }, stopFirst ? Stop : null);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => (cloud, cloud), SettingsParser.Load(), log, clock);
        Exception? ended = null;
        try { await loop.RunAsync(stop.Token); } catch (Exception e) { ended = e; }
        Check.Require(stopped && volume.Walks == 1, $"The stop did not meet the failed first walk (stop first: {stopFirst})");
        Check.Require(ended is OperationCanceledException, $"A stop during a failed first walk ended with {ended?.GetType().Name ?? "no exception"} (stop first: {stopFirst}): {ended?.Message}");
    }
}
