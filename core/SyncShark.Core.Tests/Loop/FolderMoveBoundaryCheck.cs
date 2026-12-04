using System.Reflection;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

internal static class FolderMoveBoundaryCheck
{
    // Pause the actual journal page after its old-name observation commits, before its destination walk.
    public class JournalGate : DispatchProxy
    {
        internal IObservedStore Store = null!;
        internal volatile bool Full;
        internal readonly TaskCompletionSource Tombstone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (Full && method!.Name == nameof(Store.ApplyLocalAsync) && args![1] is IReadOnlyList<LocalSeen> seen && seen.Any(r => r.Path == "next"))
                return Task.FromException(new InsufficientSpaceException(new IOException()));
            var applied = method!.Invoke(Store, args);
            if (method.Name == nameof(Store.ApplyLocalAsync) && args![1] is IReadOnlyList<LocalSeen> rows &&
                rows.Any(r => r.Path == "old" && r.Facts == null)) return Pause((Task)applied!, (CancellationToken)args[3]!);
            return applied;
        }
        private async Task Pause(Task applied, CancellationToken ct)
        {
            await applied; Tombstone.TrySetResult(); await Release.Task.WaitAsync(ct);
        }
    }

    public static async Task Run()
    {
        using var pc = new PcUser();
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = await RepairChecks.Bound(root, cloud);
        byte[] bytes = [42];
        Directory.CreateDirectory(pc.At("pair/old")); File.WriteAllBytes(pc.At("pair/old/child"), bytes);
        cloud.User.CreateFolder(pair.RemoteRoot + "/old");
        var original = cloud.User.Create(pair.RemoteRoot + "/old/child", bytes);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        var observed = DispatchProxy.Create<IObservedStore, JournalGate>();
        var gate = (JournalGate)(object)observed; gate.Store = db.Observed;
        var decision = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var effects = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Effect\t", StringComparison.Ordinal)) effects.Enqueue(line.Split('\t')[1]);
            if (line.StartsWith("Effect\tMoveLocal\t", StringComparison.Ordinal)) gate.Tombstone.Task.WaitAsync(ct).GetAwaiter().GetResult();
            if (gate.Tombstone.Task.IsCompleted && line.StartsWith("Stage\t" + nameof(IObservedStore.PinnedAncestorAsync) + "\t", StringComparison.Ordinal)) decision.TrySetResult();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, observed, log);
        var loop = new PairLoop(pair, db, volume, () => (cloud, cloud), SettingsParser.Load(), log, TimeProvider.System);
        var pump = volume.RunAsync(ct); var running = loop.RunAsync(ct);
        async Task Settle() {
            while (loop.Status.Phase != PairPhase.Idle || await db.Observed.NextDueAsync(pair.Id, ct) != null) {
                ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield();
            }
        }
        try {
            await Settle(); effects.Clear();
            using (LocalNative.Open(pc.At("pair/old"), LocalNative.ReadAttributes, FileShare.ReadWrite)) {
                cloud.User.Move(pair.RemoteRoot + "/old", pair.RemoteRoot + "/new");
                while (db.Pairs.Find(pair.Id, PathNames.Key("old"))?.Tries is not > 0) {
                    ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield();
                }
                long retry = 0;
                await foreach (var dirty in db.Observed.DirtyKeysAsync(pair.Id, ct))
                    if (dirty.Key == PathNames.Key("old")) retry = dirty.NextTryMs;
                var beforeRetry = await db.Observed.TakeDueAsync(pair.Id, retry - 1, 1, ct);
                Check.Require(retry > 0 && beforeRetry.Rows.Count == 0 && beforeRetry.Moves.Count == 0,
                    "A capped turn selected a child or arrival before the refused folder move was due");
            }
            await decision.Task.WaitAsync(ct);
            var path = pair.RemoteRoot + "/new/child";
            Check.Require((await cloud.ReadOneAsync(path, ct)).Facts == original, "Child changed during destination walk");
            gate.Release.TrySetResult(); await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct); await Settle();
            TreeCompare.Multiset([nameof(Op.MoveLocal)], effects, "Folder move effects");
            Check.Require((await cloud.ReadOneAsync(path, ct)).Facts == original, "Folder move replaced child identity or revision");
            TreeEntry[] expected = [new("new", null), new("new/child", bytes)];
            TreeCompare.Equal(expected, TreeCompare.Local(root), "PC after move");
            TreeCompare.Equal(expected, TreeCompare.Remote(cloud, pair.RemoteRoot).Tree, "Dropbox after move");
            File.Move(pc.At("pair/new/child"), pc.At("removed"));
            await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct); await Settle();
            Check.Require((await cloud.ReadOneAsync(path, ct)).Facts == null, "A subsequent genuine deletion was held");
            var lastRepair = loop.Status.LastRepairEnd;
            gate.Full = true; File.WriteAllBytes(pc.At("pair/next"), bytes);
            while (loop.Status.Phase != PairPhase.DiskFull) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/next", ct)).Facts == null, "Failed journal page was published");
            gate.Full = false; await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct); await Settle();
            Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/next", ct)).Facts != null && loop.Status.LastRepairEnd == lastRepair,
                "Journal disk full did not replay the observation and resume without Repair");
        } finally {
            gate.Release.TrySetResult(); stop.Cancel();
            try { await Task.WhenAll(running, pump); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
