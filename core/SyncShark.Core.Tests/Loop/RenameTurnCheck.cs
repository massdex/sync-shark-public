using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Renames in Dropbox of names Windows cannot use: the Actor's records and effect gate, and the rename turn of a running pair.</summary>
internal static class RenameTurnCheck
{
    private const string Names = nameof(TextKey.FailNameForbidden);

    public static async Task Run()
    {
        await Records();
        await Turn();
        await Automatic();
    }

    // Case 15 (records): Done records no note change and no baseline and waits for observation; Changed and a gated target write nothing.
    private static async Task Records()
    {
        using var pc = new PcUser();
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
        await using var db = await Db.OpenAsync(pc.At("records.db"), default); await db.Pairs.AddAsync(pair, default);
        string[] paths = ["x:.txt", "y?.txt", "z*.txt", "w:.txt"];
        foreach (var path in paths) cloud.User.Create("/Parent/" + path, [1]);
        async Task<RemoteFacts?> At(string p) => (await cloud.ReadOneAsync("/Parent/" + p, default)).Facts;
        var seen = new List<RemoteSeen>();
        foreach (var path in paths) seen.Add(new(path, (await At(path))!));
        await db.Observed.ApplyRemoteAsync(pair.Id, seen, null, default);
        var rows = (await db.Observed.TakeDueAsync(pair.Id, long.MaxValue - 1, 10, default)).Rows;
        await db.Base.RecordAsync(pair.Id, [.. rows.Select(r => new Recorded(r, RecordKind.Failed, r.Local, r.Remote, null, Names, 1))], default);
        ItemRow Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path))!;
        var scope = new PathScope(pair with { Rules = pair.Rules with { Exclusions = [new("w:.txt", Kept.Remote)] } }, DriveType.Fixed);
        var actor = new Actor(pair, () => scope, db.Observed, db.Base, new LocalWrites(), cloud, cloud, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { });
        cloud.Faults.Add(new(nameof(FakeDropbox.MoveAsync), 1, 1, FaultKind.Changed));
        var outcomes = await actor.RenameAsync([.. paths.Select(p => new Step(Op.RenameRemote, Row(p), PathNames.WindowsName(p, "_")))], default);
        Check.Require(outcomes.SequenceEqual([RenameOutcome.Done, RenameOutcome.Changed, RenameOutcome.Done, RenameOutcome.Changed]),
            "The outcomes were " + string.Join(",", outcomes));
        var due = (await db.Observed.TakeDueAsync(pair.Id, 2, 10, default)).Rows.Select(r => r.Path).ToArray();
        Check.Require(due.SequenceEqual(["w:.txt", "y?.txt"]), "Done did not wait for observation, or another outcome wrote its row: " + string.Join(",", due));
        Check.Require(paths.All(p => Row(p) is { Base: null, LastError: Names }), "A rename changed a note or wrote a baseline");
        Check.Require(Row("y?.txt").Tries == 1 && Row("w:.txt").Tries == 1, "A rename that was not done counted a try");
        foreach (var (path, renamed) in new[] { ("x:.txt", true), ("y?.txt", false), ("z*.txt", true), ("w:.txt", false) })
            Check.Require(await At(PathNames.WindowsName(path, "_")) != null == renamed && await At(path) != null != renamed,
                $"{path} was {(renamed ? "not " : "")}renamed in Dropbox");
    }

    // Case 15 (turn) and case 13 (provider clash): a running pair renames after the feed caught up; the feed then brings the new name to this PC.
    private static async Task Turn()
    {
        var clock = new TestDoubles.FakeTimeProvider();
        using var pc = new PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = await RepairChecks.Bound(root, cloud);
        cloud.User.CreateFolder("/Parent/f:"); cloud.User.Create("/Parent/f:/c.txt", [1]);
        cloud.User.Create("/Parent/q:.txt", [2]); cloud.User.Create("/Parent/i:.txt", [3]); cloud.User.Create("/Parent/r:.txt", [4]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("turn.db"), ct, clock); await db.Pairs.AddAsync(pair, ct);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, new LocalWrites(), () => (cloud, cloud), SettingsParser.Load(), log, clock);
        var pump = volume.RunAsync(ct); var running = loop.RunAsync(ct);
        async Task Until(Func<bool> done) {
            while (!done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; if (pump.IsCompleted) await pump; await Task.Yield(); }
        }
        bool Quiet() => loop.Status.Phase == PairPhase.Idle && DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, ct).Batch.Rows.Count == 0;
        Rename Asked(string notice) { var row = db.Pairs.VisibleNotice(pair.Id, notice)!; return RenameChecks.Resolve(row.Path, row.LastError, k => db.Pairs.Find(pair.Id, k))!; }
        try {
            await Until(() => new[] { "f:", "q:.txt", "i:.txt", "r:.txt" }.All(p => db.Pairs.VisibleNotice(pair.Id, p) != null) && Quiet());
            // Created inside the move, so the records do not hold it.
            string? taken = null;
            cloud.BeforeMove = from => { if (from.EndsWith("q:.txt", StringComparison.Ordinal)) { cloud.BeforeMove = null; taken = cloud.User.Create("/Parent/q_.txt", [9]).Hash; } };
            Rename[] asked = [Asked("f:"), Asked("q:.txt"), Asked("i:.txt"), Asked("r:.txt") with { Id = "id:other" }];
            await db.Pairs.IgnoreAsync(pair.Id, "i:.txt", ct); // ignored after its preview
            var outcomes = await loop.RenameAsync(asked, ct);
            Check.Require(outcomes is [RenameOutcome.Done, RenameOutcome.Changed, RenameOutcome.Changed, RenameOutcome.Changed], "The turn's outcomes were " + string.Join(",", outcomes ?? []));
            await Until(() => File.Exists(pc.At("pair/f_/c.txt")) && Quiet());
            Check.Require(File.ReadAllBytes(pc.At("pair/f_/c.txt")) is [1] && db.Pairs.VisibleNotice(pair.Id, "f:") == null,
                "The renamed folder did not reach this PC, or its notice stayed");
            async Task<RemoteFacts?> At(string p) => (await cloud.ReadOneAsync("/Parent/" + p, ct)).Facts;
            Check.Require(taken != null && (await At("q_.txt"))?.Hash == taken && await At("q:.txt") != null && db.Pairs.VisibleNotice(pair.Id, "q:.txt") != null,
                "A move onto an item the records did not hold overwrote it or cleared the notice");
            Check.Require(await At("i:.txt") != null && await At("r:.txt") != null && await At("r_.txt") == null,
                "An ignored notice or a replaced target was renamed");
        } finally {
            stop.Cancel();
            try { await Task.WhenAll(running, pump); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }

    // Case 16: with the setting on, the turn renames each names notice it records through the same checks; the pair's choice overrides the app's.
    private static async Task Automatic()
    {
        var clock = new TestDoubles.FakeTimeProvider();
        using var pc = new PcUser(clock);
        var root = Directory.CreateDirectory(pc.At("pair")).FullName;
        var cloud = new FakeDropbox(TimeProvider.System);
        var pair = await RepairChecks.Bound(root, cloud);
        cloud.User.Create("/Parent/o:.txt", [1]); cloud.User.Create("/Parent/c:.txt", [2]); cloud.User.Create("/Parent/s.txt", [3]);
        File.WriteAllBytes(pc.At("pair/s.txt"), [3]); File.WriteAllBytes(pc.At("pair/c_.txt"), [4]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90)); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("auto.db"), ct, clock); await db.Pairs.AddAsync(pair, ct);
        var app = false; var failures = 0;
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Failed\tRecord\tc:.txt\t", StringComparison.Ordinal)) Interlocked.Increment(ref failures); });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, new LocalWrites(), () => (cloud, cloud), SettingsParser.Load(), log, clock, fixNamesApp: () => Volatile.Read(ref app));
        var pump = volume.RunAsync(ct); var running = loop.RunAsync(ct);
        async Task Until(Func<bool> done) {
            while (!done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; if (pump.IsCompleted) await pump; await Task.Yield(); }
        }
        bool Quiet() => loop.Status.Phase == PairPhase.Idle && DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, ct).Batch.Rows.Count == 0;
        async Task Choose(bool? fix) { await db.Pairs.SetRulesAsync(pair.Id, db.Pairs.Find(pair.Id)!.Rules with { FixWindowsNames = fix }, ct); }
        async Task<RemoteFacts?> At(string p) => (await cloud.ReadOneAsync("/Parent/" + p, ct)).Facts;
        try {
            await Until(() => db.Pairs.VisibleNotice(pair.Id, "o:.txt") != null && db.Pairs.VisibleNotice(pair.Id, "c:.txt") != null &&
                db.Pairs.Find(pair.Id, PathNames.Key("s.txt"))?.Base != null && Quiet());
            // Pair Off overrides app On: a paired Dropbox rename to an unusable name stays a notice.
            await Choose(false); Volatile.Write(ref app, true);
            cloud.User.Move("/Parent/s.txt", "/Parent/s:.txt");
            await Until(() => db.Pairs.VisibleNotice(pair.Id, "s.txt") != null && Quiet());
            Check.Require(await At("s:.txt") != null && await At("o:.txt") != null, "A pair set Off renamed in Dropbox");
            // Off to As in Settings with app On: the existing name notices are made due and renamed through the manual route.
            await Choose(null); var before = failures; await db.Pairs.NameNoticesDueAsync(pair.Id, ct); loop.Wake();
            await Until(() => File.Exists(pc.At("pair/o_.txt")) && File.Exists(pc.At("pair/s_.txt")) && !File.Exists(pc.At("pair/s.txt")) && Quiet());
            Check.Require(File.ReadAllBytes(pc.At("pair/s_.txt")) is [3] && db.Pairs.VisibleNotice(pair.Id, "s.txt") == null && db.Pairs.VisibleNotice(pair.Id, "o:.txt") == null,
                "The automatic renames did not complete on this PC");
            Check.Require(await At("c:.txt") != null && File.ReadAllBytes(pc.At("pair/c_.txt")) is [4] && db.Pairs.VisibleNotice(pair.Id, "c:.txt") != null && failures == before + 1,
                $"A clash with a recorded PC-only file was renamed, lost its notice or looped ({failures - before} failures)");
            // App Off, pair On: a new unusable name is renamed by the pair's own choice.
            Volatile.Write(ref app, false); await Choose(true);
            cloud.User.Create("/Parent/p:.txt", [5]);
            await Until(() => File.Exists(pc.At("pair/p_.txt")) && Quiet());
            Check.Require(await At("p:.txt") == null, "A pair set On did not rename while the app setting was off");
        } finally {
            stop.Cancel();
            try { await Task.WhenAll(running, pump); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
