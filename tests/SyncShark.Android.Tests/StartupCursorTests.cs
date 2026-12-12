
namespace SyncShark.Android.Tests;

/// <summary>A cold local walk must consume remote changes from the saved cursor, not list Dropbox again.</summary>
internal static class StartupCursorTests
{
    internal static async Task Run(TestHost world, string loss)
    {
        const string id = "pair";
        string[] leaves = ["first", "second"];
        Directory.CreateDirectory(world.Parent);
        foreach (var leaf in leaves) File.WriteAllText(Path.Combine(world.Parent, leaf), leaf);
        await world.Open();
        await world.Add(id);
        await world.Start(); await world.Settle(); await world.Stop(); await world.Open();
        var pair = world.Definition(id);
        var cloud = world.Accounts[id];
        var before = cloud.Snapshot(pair.RemoteRoot);
        Check.Require(before.Entries.Length == leaves.Length && await world.Store.Observed.RemoteCursorAsync(id, default) == before.Cursor, "Unsettled baseline");
        if (loss == "cursor")
        {
            cloud.Faults.Add(new(nameof(IRemoteReader.ListAsync), 0, 1, FaultKind.ListingFailed));
            cloud.User.Create(pair.RemoteRoot + "/arrived", [7]);
            File.WriteAllText(Path.Combine(world.Parent, "offline"), "offline");
        }
        else
        {
            await world.Stop();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            cloud.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.LostBeforeWrite));
            int ends() => world.RepairCount(LogLine.EndedOutcome);
            int baseline = ends();
            await world.Open(observer => new InterruptedWalk(observer, (batch, _) => {
                var seen = batch.Seen.Single().Path;
                if (loss == "root" && !Directory.Exists(world.Parent + ".old")) { Directory.Move(world.Parent, world.Parent + ".old"); Directory.CreateDirectory(world.Parent); }
                observed.TrySetResult(seen);
                throw loss == "permission" ? new UnauthorizedAccessException() : new IOException(loss);
            }));
            await world.Start();
            var seen = await observed.Task.WaitAsync(timeout.Token);
            string missing = leaves.Single(n => n != seen);
            while (ends() == baseline) { timeout.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
            await world.Stop(); await world.Open();
            Check.Require(world.Store.Pairs.Find(id, PathNames.Key(missing))?.Local != null, "Incomplete walk committed a false absence");
            if (loss == "root")
            {
                baseline = ends();
                await world.Start();
                while (ends() == baseline && world.Definition(id).LastError == null) { timeout.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
                Check.Require(world.Store.Pairs.Find(id, PathNames.Key(missing))?.Local != null, "Replacement root erased known facts");
                await world.Stop(); Directory.Delete(world.Parent); Directory.Move(world.Parent + ".old", world.Parent); await world.Open();
            }
        }
        await world.Start(); await world.Settle();
        Check.Require(cloud.Faults.PendingCount == 1 && before.Entries.All(e => cloud.Snapshot(pair.RemoteRoot).Entries.Contains(e)), "Remote version changed or forbidden call executed");
        if (loss == "cursor") Check.Require(File.ReadAllBytes(Path.Combine(world.Parent, "arrived")).SequenceEqual(new byte[] { 7 }) &&
            (await cloud.ReadOneAsync(pair.RemoteRoot + "/offline", default)).Facts != null, "Startup failed to reconcile offline changes");
    }
    // Stop at an actual Android walk batch; inject permission/volume failures at the public observer boundary.
    internal sealed class InterruptedWalk(ILocalObserver inner, Func<WalkBatch, CancellationToken, Task> interrupt, Func<Task>? afterDispose = null) : ILocalObserver
    {
        public bool WalksEveryStart => inner.WalksEveryStart;
        public JournalPosition Head() => inner.Head();
        public bool CaughtUp(string id, JournalPosition head) => inner.CaughtUp(id, head);
        public Task ReachedAsync(string id, JournalPosition head) => inner.ReachedAsync(id, head);
        public Task<Func<bool>> AttachAsync(PairDef p, Func<PathScope> s, JournalPosition j, Action changed, Action<string, int?, long?> repair, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null) =>
            inner.AttachAsync(p, s, j, changed, repair, ct, owned, reconcile);
        public void Detach(string id) => inner.Detach(id);
        public Task RunAsync(CancellationToken ct) => inner.RunAsync(ct);
        public LocalSeen? ReadRangeRoot(PairDef p, string range, bool owned, PathScope s, Action<string,long,bool>? reconcile) => inner.ReadRangeRoot(p, range, owned, s, reconcile);
        public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef p, PathScope s, string? range, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            await foreach (var batch in inner.WalkAsync(p, s, range, ct, owned, reconcile))
            {
                // Interrupt after one observed row without changing the production queue's event limit.
                if (batch.Seen.Count == 0) { yield return batch; continue; }
                var first = new WalkBatch([batch.Seen[0]], []);
                yield return first;
                await interrupt(first, ct);
                if (batch.Seen.Count > 1 || batch.Unread.Count != 0)
                    yield return new(batch.Seen.Skip(1).ToArray(), batch.Unread);
            }
        }
        public async ValueTask DisposeAsync() { await inner.DisposeAsync(); if (afterDispose != null) await afterDispose(); }
    }
}
