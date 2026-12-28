using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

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

    public static Task Run() => Check.All([new("Held deletions", () => HeldPage(false)), new("Held folder move", () => HeldPage(true)),
        new(nameof(UnreadEnd), UnreadEnd), new(nameof(ItemsOfHeldFolder), ItemsOfHeldFolder), .. OneTurnEndCheck.Checks]);

    // Two deletions or the two names of a move fill a turn. The download comes due later than both.
    private static Task HeldPage(bool move) => PairLoopChecks.WithClock(async (clock, _, pair, cloud, db) =>
    {
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        var log = PairLoopChecks.RepairLog(out var repairs);
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
            { WalksEveryStart = false, EndUnread = true };
        string[] names = move ? ["old"] : ["first", "second"];
        string Here(string name) => Path.Combine(pair.LocalRoot, name);
        string There(string name) => pair.RemoteRoot + "/" + name;
        foreach (var name in names)
        {
            if (move) Directory.CreateDirectory(Here(name)); else File.WriteAllBytes(Here(name), [1]);
            var local = LocalStat.Read(Here(name))!;
            var remote = move ? cloud.User.CreateFolder(There(name)) : cloud.User.Create(There(name), [1]);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], new(0, 0), ct);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], cloud.HeadCursor(pair.RemoteRoot), ct);
            await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, PathNames.Key(name))!, RecordKind.Synced, local, remote, null, null, 0)], ct);
            if (move) Directory.Move(Here(name), Here("new")); else File.Delete(Here(name));
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, null)], null, ct);
        }
        if (move) await db.Observed.ApplyLocalAsync(pair.Id, [new("new", LocalStat.Read(Here("new")))], null, ct);
        using var tick = clock.CreateTimer(_ => { }, null, TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        clock.AdvanceToNextTimer();
        var later = cloud.User.Create(There("later"), [2]);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("later", later)], cloud.HeadCursor(pair.RemoteRoot), ct);
        var page = DueBatch.Read(db, pair.Id, db.NowMs, cloud.UploadBatchMaximum, ct).Batch;
        Check.Require(page.Rows.Count == cloud.UploadBatchMaximum && page.Rows.All(r => r.Path != "later") && page.Moves.Any() == move,
            "The waiting changes did not fill the first page");
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
        var running = loop.RunAsync(ct);
        try
        {
            var until = RepairChecks.Until(volume.RunAsync(ct), running, ct);
            await until(() => loop.Activity is { Kind: PairActivityKind.WaitForObservations, ReadSide: Side.Local } or { Kind: PairActivityKind.WaitForRetry });
            var before = cloud.Snapshot(pair.RemoteRoot).Entries;
            Check.Require(names.All(name => before.Any(e => e.Path == There(name))) && !before.Any(e => e.Path == There("new")), "A held change ran early");
            Check.Require(File.Exists(Here("later")) && File.ReadAllBytes(Here("later")) is [2], "A held page blocked the later download");
            volume.EndUnread = false;
            await until(() => { clock.AdvanceToNextTimer(); return loop.Status.Phase == PairPhase.Idle && DueBatch.Read(db, pair.Id, db.NowMs, cloud.UploadBatchMaximum, ct) is { Batch.Rows.Count: 0, NextDueMs: null }; });
            var after = cloud.Snapshot(pair.RemoteRoot).Entries;
            Check.Require(repairs.IsEmpty && names.All(name => !after.Any(e => e.Path == There(name))) &&
                (!move || after.Single(e => e.Path == There("new")).Facts!.Id == before.Single(e => e.Path == There("old")).Facts!.Id),
                "The held changes did not finish when the journal returned");
        }
        finally { await RepairChecks.Stopped(running, stop); }
    }, clock => new(clock) { UploadBatchMaximum = 2 });

    // The files of a deleted folder wait with it: each try of the folder is one turn, not one for every file.
    private static async Task ItemsOfHeldFolder()
    {
        const int files = 20, tries = 5;
        var turns = 0;
        await Harness.SqlTrace.TraceOpened(sql => Interlocked.Add(ref turns, RowTurn(sql)), async () =>
        {
            var clock = new FakeTimeProvider(); using var pc = new Convergence.PcUser(clock);
            var cloud = new FakeDropbox(clock);
            var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
            await using var db = await RepairChecks.Stored(pc, pair, clock);
            using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
            var log = new RepairChecks.Log();
            await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { })
                { WalksEveryStart = false, EndUnread = true };
            string[] names = ["P", .. Enumerable.Range(0, files).Select(i => "P/" + i)];
            foreach (var name in names)
            {
                var path = Path.Combine(pair.LocalRoot, name); var folder = name == names[0];
                if (folder) Directory.CreateDirectory(path); else File.WriteAllBytes(path, [1]);
                var remote = folder ? cloud.User.CreateFolder(pair.RemoteRoot + "/" + name) : cloud.User.Create(pair.RemoteRoot + "/" + name, [1]);
                var local = LocalStat.Read(path)!;
                await db.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], new(0, 0), ct);
                await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], cloud.HeadCursor(pair.RemoteRoot), ct);
                await db.Base.RecordAsync(pair.Id, [new(db.Pairs.Find(pair.Id, PathNames.Key(name))!, RecordKind.Synced, local, remote, null, null, 0)], ct);
            }
            Directory.Delete(Path.Combine(pair.LocalRoot, names[0]), true);
            await db.Observed.ApplyLocalAsync(pair.Id, [.. names.Select(name => new LocalSeen(name, null))], null, ct);
            var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((cloud, cloud)), SettingsParser.Load(), log, clock);
            Interlocked.Exchange(ref turns, 0);
            var running = loop.RunAsync(ct);
            try
            {
                var waits = new HashSet<long>();
                while (true)
                {
                    ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running;
                    var rows = await db.Observed.DirtyKeysAsync(pair.Id, ct).ToArrayAsync(ct);
                    if (loop.Activity?.Kind != PairActivityKind.WaitForRetry || rows.Any(r => r.NextTryMs <= db.NowMs)) { await Task.Yield(); continue; }
                    waits.Add(rows.Single(r => r.Key == PathNames.Key(names[0])).NextTryMs);
                    if (waits.Count == tries) break;
                    clock.AdvanceToNextTimer();
                }
                Console.WriteLine($"Turns with {files} files below a held folder deletion, for {tries} tries of the folder: {Volatile.Read(ref turns)}");
                Check.Require(Volatile.Read(ref turns) == tries, $"{tries} tries of the folder took {Volatile.Read(ref turns)} turns");
                Check.Require(cloud.Snapshot(pair.RemoteRoot).Entries.Count(e => e.Path.Contains("/P", StringComparison.Ordinal)) > files, "Something was deleted while the end could not be read");
            }
            finally { await RepairChecks.Stopped(running, stop); }
        });
    }

    /// <summary>What a statement adds to the number of turns that had rows: each turn reads the due rows, and asks for the next try only when there are none.</summary>
    private static int RowTurn(string sql) => sql.Contains(" ORDER BY next_try,(base_exists", StringComparison.Ordinal) ? 1 : sql.StartsWith("SELECT min(next_try)", StringComparison.Ordinal) ? -1 : 0;

    private static async Task UnreadEnd()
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
            await until(() => loop.Activity is { Kind: PairActivityKind.WaitForRetry, WaitReason: not null } &&
                DueBatch.Read(db, pair.Id, db.NowMs, cloud.UploadBatchMaximum, ct).NextDueMs > db.NowMs);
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
