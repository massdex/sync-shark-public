using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>While Windows cannot report where the change journal ends, Dropbox changes still reach the PC, a Dropbox delete waits,
/// and the pair says why it is waiting. The waiting delete goes on once the end can be read; a missing root still stops the pair.</summary>
internal static class UnreadableJournalEndCheck
{
    private sealed class EndlessJournal(JournalPosition end) : IVolumeJournal
    {
        internal volatile bool Down = true;
        public (ulong, JournalPosition) Retained(string root) => Down ? throw UsnJournal.Failure(NtfsUsnPageStatus.Unavailable, null) : (0UL, end);
        public Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? to, int bytes, CancellationToken ct) =>
            throw new InvalidOperationException("The reader is not started");
    }

    public static async Task Run()
    {
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
        var cloud = new FakeDropbox(clock);
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
        var path = Path.Combine(pair.LocalRoot, "item"); File.WriteAllBytes(path, [1]);
        var local = LocalStat.Read(path)!;
        var remote = cloud.User.Create(pair.RemoteRoot + "/item", [1]);
        var end = new JournalPosition(9, 100); var journal = new EndlessJournal(end);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct, clock);
        await db.Pairs.AddAsync(pair, ct);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("item", local)], end, ct);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", remote)], cloud.Snapshot(pair.RemoteRoot).Cursor, ct);
        await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, PathNames.Key("item"))!, RecordKind.Synced, local, remote, null, null, 0)], ct);
        var log = PairLoopChecks.RepairLog(out var repairs);
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log, journal);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
        var running = loop.RunAsync(ct);
        // The volume's reader never runs: the loop alone must keep going and ask for the end again.
        var until = RepairChecks.Until(Task.Delay(Timeout.Infinite, ct), running, ct);
        bool Kept() => cloud.Snapshot(pair.RemoteRoot).Entries.Any(e => e.Path.EndsWith("/item", StringComparison.Ordinal));
        try
        {
            cloud.User.Create(pair.RemoteRoot + "/new", [2]);
            await until(() => db.Pairs.Find(pair.Id, PathNames.Key("new"))?.Base != null && loop.Activity?.Kind == PairActivityKind.WaitForRetry &&
                loop.Status.Phase != PairPhase.Acting);
            Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, "new")).SequenceEqual(new byte[] { 2 }), "The Dropbox file did not arrive");
            Check.Require(loop.Activity?.WaitReason == UsnJournal.Failure(NtfsUsnPageStatus.Unavailable, null).Message &&
                loop.Status is { ObservationAttached: true, Phase: PairPhase.Observing }, "An unreadable journal end must be shown, not reported as up to date");

            File.Delete(path);
            await db.Observed.ApplyLocalAsync(pair.Id, [new("item", null)], null, ct);
            loop.Signal();
            await until(() => loop.Activity is { Kind: PairActivityKind.WaitForObservations, ReadSide: Side.Local });
            Check.Require(Kept(), "A Dropbox delete ran while the journal end was unknown");
            journal.Down = false;
            await until(() => { clock.AdvanceToNextTimer(); return !Kept(); });
            await until(() => loop.Status.Phase == PairPhase.Idle);
            Check.Require(repairs.IsEmpty && db.Pairs.RepairOwed(pair.Id) == null, "An unreadable journal end started a Repair");

            journal.Down = true;
            Directory.Move(pair.LocalRoot, pc.At("away"));
            loop.Signal();
            await until(() => db.Pairs.Find(pair.Id)?.LastError == nameof(TextKey.LocalRootMissing));
        }
        finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } }
    }
}
