using System.Collections.Concurrent;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Host;
using SyncShark.Core.Tests.Store;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

internal static class RootNoticeChecks
{
    private const string Denied = nameof(TextKey.RootLocalAccessDenied);

    internal static async Task Run()
    {
        await Check.All(new("Full disk", () => MissingRootNotice(true)), new("Refused update", () => MissingRootNotice(false)),
            new(nameof(RestoredDriveNotice), RestoredDriveNotice));
        await JournalResume();
        foreach (var reason in new[] { TextKey.RootLocalIdentityUnavailable, TextKey.RootLocalNetworkUnsupported,
            TextKey.RootLocalFormatUnsupported, TextKey.DriveImagesInsidePair, TextKey.LocalRootMissing, TextKey.RootLocalIdentityChanged, TextKey.RootLocalNoWatchLeft })
            await Attach(reason.ToString(), null);
        await Attach(nameof(TextKey.OnlineOnlyForeignRoot), null, owned: true);
        await Attach(nameof(TextKey.OnlineOnlyForeignRoot), nameof(TextKey.OnlineOnlyForeignRoot));
        await Attach(nameof(TextKey.FailRootChanged), nameof(TextKey.FailRootChanged));
        await Attach(Denied, Denied, unbound: true);
        await Attach(Denied, nameof(TextKey.PairNotSyncing), stale: true);
        await Attach(Denied, null, walk: true);
        await Attach(Denied, null, everyStart: true);
        foreach (var failure in new[] { "walk", "listing", "attach", "cancel", "write" })
            await Interrupted(failure);
        foreach (var (failure, reason) in new (Exception, TextKey)[] { (new UnauthorizedAccessException(), TextKey.RootLocalAccessDenied),
            (new IOException(), TextKey.RootLocalIdentityUnavailable), (new ItemFailedException("root", TextKey.RootLocalNetworkUnsupported, null), TextKey.RootLocalNetworkUnsupported) })
        {
            foreach (var replaced in new[] { null, nameof(TextKey.LocalRootMissing), nameof(TextKey.RootLocalFormatUnsupported) })
                await Unreadable(failure, replaced, reason.ToString());
            foreach (var kept in new[] { nameof(TextKey.FailRootChanged), nameof(TextKey.AccountMoved) })
                await Unreadable(failure, kept, kept);
        }
    }

    private const string RejectNotice = "CREATE TRIGGER fill BEFORE UPDATE OF last_error ON pair BEGIN SELECT RAISE(ABORT,'blocked'); END";

    // The volume of a pair that has been read on both sides and found empty.
    private static async Task<PairLoopChecks.JournalFree> EmptyPair(PairDef pair, FakeDropbox cloud, Db db, ILog log)
    {
        var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
            { WalksEveryStart = false };
        await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        return volume;
    }

    private static Task RestoredDriveNotice() => PairLoopChecks.WithClock(async (clock, _, pair, cloud, db) =>
    {
        var log = PairLoopChecks.RepairLog(out var repairs);
        await using var volume = await EmptyPair(pair, cloud, db, log);
        SettingsFileChecks.Raw(db, RejectNotice);
        var sessions = 0;
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => { sessions++; return new((cloud, cloud)); }, SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var running = loop.RunAsync(stop.Token);
        try
        {
            var until = RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token);
            await until(() => loop.Status.Phase == PairPhase.Idle);
            volume.LoseObservation!(nameof(TextKey.FailDriveRestored), null);
            await until(() => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(!loop.Status.ObservationAttached && db.Pairs.Find(pair.Id)!.LastError == null, "The restored drive did not stop on a refused notice");
            SettingsFileChecks.Raw(db, "DROP TRIGGER fill");
            await until(clock.AdvanceToNextTimer);
            await running.WaitAsync(stop.Token);
            Check.Require(sessions == 1 && repairs.IsEmpty && volume.Walks == 0 && db.Pairs.Find(pair.Id)!.LastError == nameof(TextKey.FailDriveRestored),
                "Retrying the restored drive notice restarted the pair or lost the stop");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    });

    private static Task MissingRootNotice(bool full) => PairLoopChecks.WithClock(async (clock, pc, pair, cloud, db) =>
    {
        var log = PairLoopChecks.RepairLog(out var repairs);
        await using var volume = await EmptyPair(pair, cloud, db, log);
        SettingsFileChecks.Raw(db, full ? FullDiskChecks.FillAtCommit("UPDATE OF last_error ON pair") : RejectNotice);
        Directory.Move(pair.LocalRoot, pc.At("away"));
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var running = Task.CompletedTask;
        try
        {
            var phase = full ? PairPhase.DiskFull : PairPhase.Observing;
            async Task Refused()
            {
                running = loop.RunAsync(stop.Token);
                await RepairChecks.Until("the missing folder notice could not be saved", volume.RunAsync(stop.Token), running, stop.Token,
                    () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
                Check.Require(loop.Status.Phase == phase && db.Pairs.Find(pair.Id)!.LastError == null,
                    $"The refused folder notice was saved or the loop did not report {phase}");
            }
            if (full) await FullDiskChecks.WithoutGrowth(Refused); else await Refused();
            SettingsFileChecks.Raw(db, "DROP TRIGGER fill");
            await RetryMissing(Denied, Denied, phase);
            await RetryMissing(null, nameof(TextKey.LocalRootMissing), PairPhase.Observing);
            Directory.Move(pc.At("away"), pair.LocalRoot);
            cloud.User.Create(pair.RemoteRoot + "/arrived", [7]);
            await PairLoopChecks.Comes(loop, clock, stop, running, "the same loop synced after the folder returned",
                () => loop.Status is { Phase: PairPhase.Idle, ObservationAttached: true });
            Check.Require(repairs.IsEmpty && db.Pairs.Find(pair.Id)!.LastError == null &&
                File.ReadAllBytes(Path.Combine(pair.LocalRoot, "arrived")).SequenceEqual(new byte[] { 7 }), "Folder recovery lost the download or started Repair");
        }
        finally { await RepairChecks.Stopped(running, stop); }

        async Task RetryMissing(string? prior, string expected, PairPhase phase)
        {
            await db.Pairs.SetPairErrorAsync(pair.Id, prior, default);
            var previous = loop.Activity!.RetryAtUtc;
            var until = RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token);
            await until(clock.AdvanceToNextTimer);
            await until(() => loop.Activity?.RetryAtUtc is {} due && due != previous);
            Check.Require(loop.Status.Phase == phase && db.Pairs.Find(pair.Id)!.LastError == expected,
                $"Missing root after {prior}: expected {expected} and {phase}, got {loop.Status.Phase}");
        }
    });

    private sealed class UnreadableRoot(Exception failure) : PortableNames, ILocalFiles
    {
        public new (long Volume, string FileId, DriveType? Type) RootIdentity(string path) => throw failure;
    }

    // The loop alone says why the folder on this device cannot be read, and leaves a notice about Dropbox alone.
    private static async Task Unreadable(Exception failure, string? prior, string expected)
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var db = await RepairChecks.Stored(pc, pair with { LastError = prior });
        var log = new RepairChecks.Log();
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { });
        var loop = new PairLoop(pair, db, volume, new UnreadableRoot(failure), _ => new((cloud, cloud)), SettingsParser.Load(), log, new FakeTimeProvider());
        using var stop = new CancellationTokenSource(Check.HangLimit);
        await Drive(loop, volume, stop, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
        Check.Require(loop.Activity?.Kind == PairActivityKind.WaitForRetry && db.Pairs.Find(pair.Id)!.LastError == expected,
            $"{failure.GetType().Name} after {prior ?? "no notice"} left {db.Pairs.Find(pair.Id)!.LastError ?? "no notice"}, expected {expected}");
    }

    private sealed class RootAccess : PortableNames, ILocalFiles
    {
        internal int Reads;
        public new (long Volume, string FileId, DriveType? Type) RootIdentity(string path)
        {
            Reads++;
            if (Reads == 1) throw new UnauthorizedAccessException();
            var identity = base.RootIdentity(path);
            if (Reads == 2) identity.FileId += "0";
            return identity;
        }
    }

    private static async Task JournalResume()
    {
        await using var host = new HostContractChecks.Fixture(databaseName: "fixture.db");
        await host.Start();
        var initial = await host.AddPaused("Parent");
        var db = host.Host.Store!;
        await db.Pairs.SetRulesAsync(initial.Id, r => r with { FirstSyncs = [], FirstSynced = true, Paused = false }, default);
        await db.Pairs.SetPairErrorAsync(initial.Id, Denied, default);
        var pair = db.Pairs.Find(initial.Id)!;
        var child = Path.Combine(pair.LocalRoot, "child");
        File.WriteAllText(child, "kept");
        var saved = host.Cloud.Snapshot(pair.RemoteRoot).Cursor;
        var clears = new ConcurrentQueue<string>();
        var log = PairLoopChecks.RepairLog(out var repairs, clears);
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
            { WalksEveryStart = false };
        await db.Observed.ApplyLocalAsync(pair.Id, [new("child", LocalStat.Read(child))], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
        var api = new HostApi(host.Host, host.Commands);
        async Task<PairInfo> Info() => ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(pair.Id)));
        Check.Require(await Info() is { Notices: 1, ProblemText: not null }, "Missing saved warning before retry");
        await RetryDenied(pair, db, host.Cloud, volume, log, child, saved);
        Check.Require(await Info() is { Notices: 0, ProblemText: null, Definition.LastError: null } && clears.SequenceEqual([Denied]),
            "Journal resume did not clear exactly the saved denial");
        Check.Require(volume.Walks == 0 && repairs.IsEmpty && db.Pairs.RepairOwed(pair.Id) == null &&
            db.Pairs.Find(pair.Id)!.Roots == pair.Roots && await db.Observed.LocalCursorAsync(pair.Id, default) == volume.Head() &&
            await db.Observed.RemoteCursorAsync(pair.Id, default) == saved, "Journal resume changed binding, cursors or Repair scope");
    }

    private static async Task RetryDenied(PairDef pair, Db db, FakeDropbox cloud, PairLoopChecks.JournalFree volume,
        RepairChecks.Log log, string child, string saved)
    {
        var clock = new FakeTimeProvider();
        var files = new RootAccess();
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var resumed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new PairLoopChecks.Reader(cloud, (cursor, ct) => {
            resumed.TrySetResult(cursor);
            return new TaskCompletionSource<RemotePage>().Task.WaitAsync(ct);
        });
        var loop = new PairLoop(pair, db, volume, files, _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        var running = loop.RunAsync(stop.Token);
        try
        {
            var until = RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token);
            await until(() => loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(files.Reads == 1 && !loop.Status.ObservationAttached && db.Pairs.Find(pair.Id)!.LastError == Denied &&
                db.Pairs.Find(pair.Id, PathNames.Key("child"))?.Local != null && File.ReadAllText(child) == "kept",
                "Denial cleared a warning or treated an observed child as absent");
            var first = loop.Activity!.RetryAtUtc;
            await until(clock.AdvanceToNextTimer);
            await until(() => loop.Activity?.RetryAtUtc is { } next && next != first);
            Check.Require(files.Reads == 2 && db.Pairs.Find(pair.Id)!.LastError == Denied && !resumed.Task.IsCompleted,
                "A substitute root cleared or replaced the denial");
            await until(clock.AdvanceToNextTimer);
            Check.Require(await resumed.Task.WaitAsync(stop.Token) == saved, "Wrong resume cursor");
        }
        finally
        {
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        Check.Require(files.Reads == 3 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
            await loop.SaveRepairAsync(default) == null, "Retry did not continue directly from the saved cursor");
    }

    private static async Task Attach(string prior, string? expected, bool owned = false, bool unbound = false,
        bool stale = false, bool walk = false, bool everyStart = false)
    {
        using var pc = new Convergence.PcUser();
        var (seed, cloud) = await RepairChecks.Bound(pc);
        var pair = seed with { LastError = prior, Roots = unbound ? null : seed.Roots, Rules = seed.Rules with { FirstSynced = true } };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var clears = new ConcurrentQueue<string>();
        var log = PairLoopChecks.RepairLog(out var repairs, clears);
        var pending = false;
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) {
            WalksEveryStart = everyStart,
            Walks = 1,
            Attaching = (_, ct) => {
                pending = db.Pairs.Find(pair.Id)!.LastError == prior && clears.IsEmpty;
                return stale ? db.Pairs.SetPairErrorAsync(pair.Id, expected, ct) : Task.CompletedTask;
            }
        };
        if (!walk) await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        var reader = new PairLoopChecks.Reader(cloud);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log,
            new FakeTimeProvider(), () => owned ? (true, true) : (false, null), (_, _) => Task.CompletedTask);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        await Drive(loop, volume, stop, () => loop.Status.Phase == PairPhase.Idle);
        Check.Require(loop.Status.Phase == PairPhase.Idle && pending && db.Pairs.Find(pair.Id)!.LastError == expected &&
            clears.SequenceEqual(expected == null ? [prior] : Array.Empty<string>()), $"Wrong attachment clear for {prior}, expected {expected}");
        var walks = walk || everyStart ? 1 : 0;
        Check.Require(volume.WholeWalks == walks && repairs.Count == walks && reader.Calls[nameof(reader.ListAsync)] == 0 &&
            reader.Calls[nameof(reader.RootIdAsync)] == 1 && db.Pairs.RepairOwed(pair.Id) == null, "Warning changed scan scope");
    }

    private static async Task Interrupted(string failure)
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var db = await RepairChecks.Stored(pc, pair with { LastError = Denied });
        var clears = new ConcurrentQueue<string>();
        var log = PairLoopChecks.RepairLog(out _, clears);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var attaching = false;
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) {
            Walks = failure == "walk" ? 0 : 1,
            WalksEveryStart = false,
            Attaching = (_, _) => {
                attaching = true;
                if (failure == "attach") throw new IOException();
                if (failure == "cancel") stop.Cancel();
                return Task.CompletedTask;
            }
        };
        if (failure != "walk") await db.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
        if (failure == "listing") cloud.Faults.Add(new(nameof(cloud.ListAsync), 0, 1, FaultKind.ListingFailed));
        else await db.Observed.ApplyRemoteAsync(pair.Id, [], cloud.Snapshot(pair.RemoteRoot).Cursor, default);
        if (failure == "write") SettingsFileChecks.Raw(db, RejectNotice);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, new FakeTimeProvider());
        await Drive(loop, volume, stop, () => loop.Activity?.Kind == PairActivityKind.WaitForRetry || loop.Status.Phase == PairPhase.Idle);
        Check.Require(attaching == (failure is not ("walk" or "listing")) && clears.IsEmpty && db.Pairs.Find(pair.Id)!.LastError == Denied &&
            (failure == "cancel" || loop.Activity?.Kind == PairActivityKind.WaitForRetry), $"Lost denial or retry during {failure}");
        if (failure == "write") Check.Require(await loop.SaveRepairAsync(default) == null && db.Pairs.RepairOwed(pair.Id) == null,
            "A failed warning clear queued Repair");
    }

    private static async Task Drive(PairLoop loop, PairLoopChecks.JournalFree volume, CancellationTokenSource stop, Func<bool> done)
    {
        var running = loop.RunAsync(stop.Token);
        try
        {
            await RepairChecks.Until(volume.RunAsync(stop.Token), running, stop.Token)(done);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally
        {
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
