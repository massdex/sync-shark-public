using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using System.Reflection;
using static SyncShark.Core.Tests.Harness.SqlTrace;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;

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
                return method.ReturnType == typeof(Task) ? Task.FromException(new InsufficientSpaceException(new IOException())) : Task.FromException<PathScope>(new InsufficientSpaceException(new IOException()));
            var applied = method!.Invoke(Store, BindingFlags.DoNotWrapExceptions, null, args, null);
            if (method.Name == nameof(Store.ApplyLocalAsync) && args![1] is IReadOnlyList<LocalSeen> rows &&
                rows.Any(r => r.Path == "old" && r.Facts == null)) return applied is Task<PathScope> rules ? Pause(rules, (CancellationToken)args[^1]!) : Pause((Task)applied!, (CancellationToken)args[^1]!);
            return applied;
        }
        private async Task Pause(Task applied, CancellationToken ct)
        {
            await applied; Tombstone.TrySetResult(); await Release.Task.WaitAsync(ct);
        }
        private async Task<PathScope> Pause(Task<PathScope> applied, CancellationToken ct) { await Pause((Task)applied, ct); return await applied; }
    }

    public static async Task Run()
    {
        var clock = new FakeTimeProvider();
        using var pc = new PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc); var root = pair.LocalRoot;
        byte[] bytes = [42];
        Directory.CreateDirectory(pc.At("pair/old")); File.WriteAllBytes(pc.At("pair/old/child"), bytes);
        cloud.User.CreateFolder(pair.RemoteRoot + "/old");
        var original = cloud.User.Create(pair.RemoteRoot + "/old/child", bytes);
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct, clock); await db.Pairs.AddAsync(pair, ct);
        var observed = DispatchProxy.Create<IObservedStore, JournalGate>();
        var gate = (JournalGate)(object)observed; gate.Store = db.Observed;
        var effects = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Effect\t", StringComparison.Ordinal)) effects.Enqueue(line.Split('\t')[1]);
            if (line.StartsWith("Effect\tMoveLocal\t", StringComparison.Ordinal)) gate.Tombstone.Task.WaitAsync(ct).GetAwaiter().GetResult();
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, observed, log);
        var loop = new PairLoop(pair, db, volume, PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
        var pump = volume.RunAsync(ct); var running = loop.RunAsync(ct);
        async Task Settle() {
            while (loop.Status.Phase != PairPhase.Idle || await db.Observed.NextDueAsync(pair.Id, ct) != null) {
                ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield();
            }
        }
        try {
            await Settle(); effects.Clear();
            using (File.OpenRead(pc.At("pair/old/child"))) {
                long retry = 0;
                // SQLite opens a private connection for each read. Trace the real loop, not a repeat of its SQL.
                var deadlines = new System.Collections.Concurrent.ConcurrentQueue<string>();
                await TraceOpened(sql => { if (sql.StartsWith("SELECT min(next_try)", StringComparison.OrdinalIgnoreCase)) deadlines.Enqueue(sql); }, async () => {
                    cloud.User.Move(pair.RemoteRoot + "/old", pair.RemoteRoot + "/new");
                    while (db.Pairs.Find(pair.Id, PathNames.Key("old"))?.Tries is not > 0) {
                        ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield();
                    }
                    await foreach (var dirty in db.Observed.DirtyKeysAsync(pair.Id, ct))
                        if (dirty.Key == PathNames.Key("old")) retry = dirty.NextTryMs;
                    while (loop.Status.Phase != PairPhase.Idle || deadlines.IsEmpty) {
                        ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield();
                    }
                });
                Check.Require(deadlines.All(sql => sql.Contains("next_try>", StringComparison.Ordinal) &&
                    !sql.Contains($"next_try>{long.MinValue}", StringComparison.Ordinal)), "Idle reread waiting children without its batch cutoff");
                var (atRetry, _) = DueBatch.Read(db, pair.Id, retry, 1, ct);
                Check.Require(atRetry.Moves.Any(m => m.From.Key == PathNames.Key("old")), "Folder did not become eligible at its deadline");
                var (beforeRetry, nextDue) = DueBatch.Read(db, pair.Id, retry - 1, 1, ct);
                Check.Require(retry > 0 && beforeRetry.Rows.Count == 0 && beforeRetry.Moves.Count == 0 && nextDue == retry,
                    "A capped turn selected a child or arrival before the refused folder move was due");
            }
            while (!gate.Tombstone.Task.IsCompleted) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; clock.AdvanceToNextTimer(); await Task.Yield(); }
            // A subsequent download is recorded after the delete phase while the destination walk is still blocked.
            cloud.User.Create(pair.RemoteRoot + "/witness", bytes);
            while (db.Pairs.Find(pair.Id, PathNames.Key("witness"))?.Base == null) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            var path = pair.RemoteRoot + "/new/child";
            var moved = (await cloud.ReadOneAsync(path, ct)).Facts!;
            Check.Require(moved.Rev != original.Rev && moved == original with { Rev = moved.Rev }, "Child changed during destination walk");
            gate.Release.TrySetResult(); await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct); await Settle();
            TreeCompare.Multiset([nameof(Op.MoveLocal), nameof(Op.Download)], effects, "Folder move effects");
            Check.Require((await cloud.ReadOneAsync(path, ct)).Facts == moved, "Folder move replaced child identity or revision");
            TreeEntry[] expected = [new("new", null), new("new/child", bytes), new("witness",bytes)];
            TreeCompare.Equal(expected, PcUser.Local(root), "PC after move");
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
