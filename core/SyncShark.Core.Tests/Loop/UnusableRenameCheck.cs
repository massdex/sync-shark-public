using System.Collections.Concurrent;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced item renamed in Dropbox to a name Windows cannot use stays one paired move.</summary>
internal static class UnusableRenameCheck
{
    public static async Task Run()
    {
        var stale = new Rename("stale", nameof(TextKey.FailNameForbidden), "bad?", "id", "good");
        var checkedRows = SyncShark.Core.Decide.RenameChecks.Check([stale], _ => null,
            _ => throw new InvalidOperationException("A dismissed notice read its target"));
        Check.Require(checkedRows.Count==1 && checkedRows[0].Refusal==RenameOutcome.Changed, "A dismissed rename was admitted");
        // Windows must render the earlier released bytes exactly; the phone's words are checked on the device.
        Check.Require(Text.Get(TextKey.FailNameForbidden) == "Windows cannot use this name. Rename it in Dropbox to sync it." &&
            Text.Get(TextKey.FailNameForbiddenRenamed, (TextArg.Path, "a/x:.txt")) ==
                "Renamed in Dropbox to a/x:.txt, a name Windows cannot use. The PC copy keeps its old name until the name is fixed in Dropbox." &&
            Text.Get(TextKey.LocalNameInvalid, (TextArg.Path, "n:"), (TextArg.Message, "m")) ==
                "Could not use n: on this PC: Windows does not allow that name. m", "A name-refusal text changed its device words");
        await Case(folder: false);
        await Case(folder: true);
    }

    private static async Task Case(bool folder)
    {
        string Named(string mark) => folder ? $"a/f{mark}" : $"a/x{mark}.txt";
        string Content(string path) => folder ? path + "/c.txt" : path;
        string old = Named(""), colon = Named(":"), question = Named("?"), fixedName = Named("_");
        var clock = new TestDoubles.FakeTimeProvider();
        using var pc = new PcUser(clock);
        var (pair, cloud) = await RepairChecks.Bound(pc); var root = pair.LocalRoot;
        byte[] bytes = [42];
        Directory.CreateDirectory(pc.At("pair/a")); cloud.User.CreateFolder("/Parent/a");
        if (folder) { Directory.CreateDirectory(pc.At("pair/" + old)); cloud.User.CreateFolder("/Parent/" + old); }
        File.WriteAllBytes(pc.At("pair/" + Content(old)), bytes); cloud.User.Create("/Parent/" + Content(old), bytes);
        const string unrelated = "u:.txt"; cloud.User.Create("/Parent/" + unrelated, bytes); // A Dropbox-only name notice, never a move source.
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct, clock); await db.Pairs.AddAsync(pair, ct);
        var effects = new ConcurrentQueue<string>(); var failures = 0;
        var log = new RepairChecks.Log(line => {
            if (line.StartsWith("Effect\t", StringComparison.Ordinal)) effects.Enqueue(line.Split('\t')[1]);
            if (line.StartsWith($"Failed\tMoveLocal\t{old}\t", StringComparison.Ordinal)) Interlocked.Increment(ref failures);
        });
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
        var (loop, work, until) = RepairChecks.Start(pair, db, volume, cloud, log, clock, ct);
        List<string> Waiting() { using var c = db.Connect(); ObservedStore.Scope(c, pair.Id); return c.Rows(SqlKey.WaitingMoveFolders, r => (string)r["key"], ("p", pair.Id),
            ("now", db.NowMs), ("never", long.MaxValue), ("refused", nameof(TextKey.FailNameForbidden))); }
        bool Quiet() => loop.Status.Phase == PairPhase.Idle && DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, ct).Batch.Rows.Count == 0;
        async Task Refused(string from, string to, int expected)
        {
            cloud.User.Move("/Parent/" + from, "/Parent/" + to);
            await until(() => Volatile.Read(ref failures) > expected || Volatile.Read(ref failures) == expected && Quiet());
            Check.Require(failures == expected, $"The refused move to {to} re-ran instead of waiting for observation ({failures} failures)");
            var row = db.Pairs.Find(pair.Id, PathNames.Key(old));
            Check.Require(row is { Base: not null } && row.LastError == $"{nameof(TextKey.FailNameForbidden)}\t{to}",
                $"The notice on {old} did not name {to}: {row?.LastError}");
            Check.Require(SyncShark.Host.Render.Reason(pair, nameof(TextKey.FailNameForbidden), old, to) ==
                Text.Get(TextKey.FailNameForbiddenRenamed, (TextArg.Path, to)), "The notice text did not name the new Dropbox name");
            Check.Require(File.ReadAllBytes(pc.At("pair/" + Content(old))).SequenceEqual(bytes), "The PC copy did not keep its old name");
            Check.Require(db.Pairs.VisibleNotice(pair.Id, to) == null, "The arrival held a notice");
            Check.Require(db.Pairs.VisibleNotice(pair.Id, unrelated) != null && Waiting().All(k => PathNames.IsSelfOrUnderKey(k, PathNames.Key(old))),
                "Move readiness read a notice that is not a refused move source");
        }
        try {
            await until(() => db.Pairs.Find(pair.Id, PathNames.Key(Content(old)))?.Base != null && db.Pairs.VisibleNotice(pair.Id, unrelated) != null && Quiet());
            effects.Clear();
            await Refused(old, colon, 1);
            await Refused(colon, question, 2);
            cloud.User.Move("/Parent/" + question, "/Parent/" + fixedName);
            await until(() => File.Exists(pc.At("pair/" + Content(fixedName))) && Quiet());
            Check.Require(File.ReadAllBytes(pc.At("pair/" + Content(fixedName))).SequenceEqual(bytes) && !Path.Exists(pc.At("pair/" + old)),
                "A usable name did not complete the PC rename");
            TreeCompare.Multiset([nameof(Op.MoveLocal)], effects, "Effects of a Dropbox rename through two unusable names");
            Check.Require(db.Pairs.Find(pair.Id, PathNames.Key(fixedName)) is { Base: not null, LastError: null } &&
                db.Pairs.VisibleNotice(pair.Id, old) == null && db.Pairs.VisibleNotice(pair.Id, Content(old)) == null &&
                db.Pairs.VisibleNotice(pair.Id, Content(fixedName)) == null,
                "The completed rename kept a notice or lost its baseline");
        } finally {
            stop.Cancel();
            try { await work; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
