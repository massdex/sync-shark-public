using SyncShark.Android.Storage;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>A cold local walk must consume remote changes from the saved cursor, not list Dropbox again.</summary>
internal static class StartupCursorTests
{
    internal static async Task Remount(TestHost world)
    {
        const string id = "pair", leaf = "original";
        await world.Open();
        await world.Add(id);
        File.WriteAllText(Path.Combine(world.Parent, leaf), leaf);
        await world.Start(); await world.Settle(); await world.Stop();
        int providers = 0;
        Task Open() => world.Open(provider: account => {
            Interlocked.Increment(ref providers);
            return (world.Accounts[account], world.Accounts[account]);
        });
        await Open();
        var pair = world.Definition(id);
        var roots = pair.Roots!;
        using var stat = global::Android.Systems.Os.Lstat(world.Parent)!;
        var legacy = roots with { VolumeSerial = stat.StDev ^ 1 };
        var baseline = world.Store.Pairs.Find(id, PathNames.Key(leaf))!.Base;
        var cursor = await world.Store.Observed.RemoteCursorAsync(id, default);
        var cloud = world.Accounts[id];
        cloud.Faults.Add(new(nameof(IRemoteReader.ListAsync), 0, 1, FaultKind.ListingFailed));
        foreach (var saved in new[] { legacy with { LocalRootFileId = roots.LocalRootFileId + "0" },
            roots with { LocalRootFileId = roots.LocalRootFileId + "0" }, roots with { VolumeSerial = roots.VolumeSerial ^ 1 }, legacy, roots })
        {
            await world.Store.Pairs.AcceptRootsAsync(pair, saved, null, default);
            await world.Start();
            var match = saved == legacy || saved == roots;
            if (match) await world.Settle();
            else await WaitForRootChange(world, id);
            await world.Stop();
            Check.Require(Interlocked.Exchange(ref providers, 0) == (match ? 1 : 0), "Provider constructed before proving the saved root");
            await Open();
            var stored = world.Definition(id);
            Check.Require(match ? stored.Roots == roots && roots.VolumeSerial < 0 && stored.LastError == null :
                stored.Roots == saved && stored.LastError == nameof(TextKey.RootLocalIdentityChanged), "Wrong root after remount");
            Check.Require(baseline != null && world.Store.Pairs.Find(id, PathNames.Key(leaf))?.Base == baseline &&
                cursor != null && await world.Store.Observed.RemoteCursorAsync(id, default) == cursor && cloud.Faults.PendingCount == 1,
                "Root check reset the agreement or relisted Dropbox");
        }
        await NoticeAtAttachment(world, id);
    }

    // Lose observation from the clear notification itself, before the first remote cursor or batch.
    private static async Task NoticeAtAttachment(TestHost world, string id)
    {
        foreach (var prior in new[] { nameof(TextKey.LocalRootMissing), nameof(TextKey.RootLocalAccessDenied) })
            await LoseAfterClear(world, id, prior);
    }

    private static async Task LoseAfterClear(TestHost world, string id, string prior)
    {
        const string missing = nameof(TextKey.LocalRootMissing);
        var clock = new FakeTimeProvider(); var cloud = world.Accounts[id]; var settings = SettingsParser.Load();
        await world.Store.Pairs.SetPairErrorAsync(id, prior, default);
        await using var observer = new InterruptedWalk(new ChangeObserver(world.Store.Observed, settings, world.Disk.Files), (_, _) => Task.CompletedTask);
        var cleared = false; var restored = false;
        var loop = new PairLoop(world.Definition(id), world.Store, observer, world.Disk.Files, _ => (cloud, cloud), settings, world, clock,
            statusChanged: () => {
                var error = world.Definition(id).LastError;
                if (!cleared && error == null)
                {
                    cleared = true;
                    observer.Lose!(missing, null);
                }
                else if (cleared && error == missing) restored = true;
            });
        using var stop = new CancellationTokenSource();
        var running = loop.RunAsync(stop.Token);
        try
        {
            await StageLimit.Run("second loss before first batch", async ct => {
                while (!running.IsCompleted && loop.Activity?.Kind != PairActivityKind.WaitForRetry && loop.Status.Phase != PairPhase.Idle)
                {
                    ct.ThrowIfCancellationRequested(); await Task.Yield();
                }
                Check.Require(cleared && restored && world.Definition(id).LastError == missing, "A stale snapshot suppressed the next missing notice");
            });
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }

    private static Task WaitForRootChange(TestHost world, string id, TextKey expected = TextKey.RootLocalIdentityChanged) => StageLimit.Run("root change", async ct => {
        while (world.Definition(id).LastError == null) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
        Check.Require(world.Definition(id).LastError == expected.ToString(), "Expected a typed root refusal");
    });

    internal static async Task RootDeparture(TestHost world, string change, bool stopped)
    {
        const string id = "pair", leaf = "original";
        await world.Open(); await world.Add(id);
        if (change != "delete") File.WriteAllText(Path.Combine(world.Parent, leaf), leaf);
        await world.Start(); await world.Settle();
        var key = PathNames.Key(leaf);
        var item = world.Store.Pairs.Find(id, key);
        var local = await world.Store.Observed.LocalCursorAsync(id, default);
        var remote = await world.Store.Observed.RemoteCursorAsync(id, default);
        int walks = world.RepairCount(LogLine.InProgressOutcome);
        Check.Require(walks > 0 && local != null && remote != null && (change == "delete" || item is { Local: not null, Remote: not null, Base: not null }), "Unsettled root fixture");
        if (stopped) await world.Stop();
        void Depart()
        {
            if (change == "delete")
            {
                // Allocate while the original still exists so its inode cannot be reused.
                Directory.CreateDirectory(world.Parent + ".replacement");
                Directory.Delete(world.Parent);
            }
            else Directory.Move(world.Parent, world.Parent + ".old");
            if (change == "replace") Directory.CreateDirectory(world.Parent);
        }
        if (!stopped && change == "replace")
        {
            // Replace during a real drain so the self-event cannot see the gap between move and mkdir.
            const string trigger = "trigger";
            var observed = LogLine.Of("Stage", "Observed", trigger, id + " watcher", "MovedTo");
            world.Observer!.SetTrace(world.Definition(id), new(id, new ObserverMoveTests.PollLog(line => {
                if (line == observed) Depart();
            }), SettingsParser.Load().StoreBatchRows));
            var source = Path.Combine(world.Disk.Root, trigger);
            File.WriteAllText(source, trigger);
            File.Move(source, Path.Combine(world.Parent, trigger));
        }
        else Depart();
        if (stopped)
        {
            await world.Open(provider: account => {
                Check.Require(File.Exists(Path.Combine(world.Parent, leaf)), "A stopped root reached the provider");
                return (world.Accounts[account], world.Accounts[account]);
            });
            await world.Start();
        }
        async Task CheckNotice(TextKey expected)
        {
            var pair = ScreenHost.Value<PairInfo>(await world.Call("pair.get", new PairId(id)));
            var page = ScreenHost.Value<Page<ItemInfo>>(await world.Call(ScreenHost.Method(nameof(ItemList)), new NoticeFilter().Page(id, false, null, null)));
            var notice = page.Items.Single();
            var actions = new NoticeActions(null!, new Notices(null!)).Offered(new(pair, notice));
            Check.Require(pair.Notices == 1 && notice.Code == expected.ToString() && (expected == TextKey.RootLocalIdentityChanged
                ? actions.Select(a => a.Word).SequenceEqual([OptionKeys.KeepValue, OptionKeys.FirstSyncValue])
                : actions.Length == 0), "Wrong root notice or choices");
        }
        var expected = change == "replace" ? TextKey.RootLocalIdentityChanged : TextKey.LocalRootMissing;
        await WaitForRootChange(world, id, expected);
        await CheckNotice(expected);
        Check.Require((change != "replace" || stopped || world.RepairCount(LogLine.InProgressOutcome) == walks) && world.Store.Pairs.Find(id, key) == item &&
            await world.Store.Observed.LocalCursorAsync(id, default) == local && await world.Store.Observed.RemoteCursorAsync(id, default) == remote,
            "Root departure reopened Repair or changed observations or cursors");
        if (change is "move" or "replace")
        {
            if (change == "replace") Directory.Move(world.Parent, world.Parent + ".substitute");
            Directory.Move(world.Parent + ".old", world.Parent);
            var cloud = world.Accounts[id];
            cloud.User.Create(world.Definition(id).RemoteRoot + "/arrived", [7]);
            var path = Path.Combine(world.Parent, "arrived");
            await StageLimit.Run("restored root resumes", async ct => {
                var arrived = PathNames.Key("arrived");
                while (world.Store.Pairs.Find(id, arrived)?.Base == null)
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Yield();
                }
                Check.Require(world.Definition(id).LastError == null &&
                    ScreenHost.Value<PairInfo>(await world.Call("pair.get", new PairId(id))).Notices == 0, "Original returned with a stale root notice");
                Check.Require(File.ReadAllBytes(path).SequenceEqual(new byte[] { 7 }), "Resumed sync lost the remote change");
            });
        }
        else if (change == "delete")
        {
            var saved = world.Definition(id).Roots;
            Directory.Move(world.Parent + ".replacement", world.Parent);
            await StageLimit.Run("recreated root needs confirmation", async ct => {
                while (world.Definition(id).LastError == nameof(TextKey.LocalRootMissing)) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            Check.Require(world.Definition(id).Roots == saved, "Recreated root accepted without confirmation");
            await CheckNotice(TextKey.RootLocalIdentityChanged);
        }
    }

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
                await world.Start();
                await WaitForRootChange(world, id);
                Check.Require(world.Store.Pairs.Find(id, PathNames.Key(missing))?.Local != null, "Replacement root erased known facts");
                await world.Stop(); Directory.Delete(world.Parent); Directory.Move(world.Parent + ".old", world.Parent); await world.Open();
                await world.Store.Pairs.AcceptRootsAsync(pair, pair.Roots!, null, default);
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
        internal Action<string, int?>? Lose { get; private set; }
        public Task<Func<bool>> AttachAsync(PairDef p, Func<PathScope> s, JournalPosition j, Action changed, Action<string, int?> repair, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            Lose = repair;
            return inner.AttachAsync(p, s, j, changed, repair, ct, owned, reconcile);
        }
        public void Detach(string id) => inner.Detach(id);
        public Task RunAsync(CancellationToken ct) => inner.RunAsync(ct);
        public LocalSeen? ReadRangeRoot(PairDef p, string path, bool owned, PathScope s, Action<string,long,bool>? reconcile) => inner.ReadRangeRoot(p, path, owned, s, reconcile);
        public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef p, PathScope s, LocalSeen? rangeRoot, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
        {
            await foreach (var batch in inner.WalkAsync(p, s, rangeRoot, ct, owned, reconcile))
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
