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
        await Case(folder: false, ":", "?");
        await Case(folder: true, ":", "?");
        await Case(folder: false, "\t", "\n");
        await Case(folder: true, "\u0001", "\t");
        await FolderCoverage("new", covered: false);
        await FolderCoverage("new", covered: true);
        await FolderCoverage("bad?", covered: false);
    }

    private static async Task FolderCoverage(string target, bool covered)
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var files = PcUser.Device(); var settings = SettingsParser.Load(); var clock = TimeProvider.System;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds)); var ct = stop.Token;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"),ct); await db.Pairs.AddAsync(pair,ct);
        Directory.CreateDirectory(pc.At("pair/old")); File.WriteAllBytes(pc.At("pair/old/child"),[42]);
        var folder = cloud.User.CreateFolder("/Parent/old"); var item = cloud.User.Create("/Parent/old/child",[42]);
        var effects = new List<string>();
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Effect\t",StringComparison.Ordinal)) effects.Add(line.Split('\t')[1]); });
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!,db.Observed,log);
        var loop = new PairLoop(pair,db,volume,files,_ => (cloud,cloud),settings,log,clock);
        var actor = new Actor(pair,()=>new(pair),db.Observed,db.Base,files,cloud,cloud,settings,log,clock,()=>throw new InvalidOperationException());
        ItemRow? Row(string name) => db.Pairs.Find(pair.Id,PathNames.Key(name));
        await db.Observed.ApplyLocalAsync(pair.Id,[new("old",LocalStat.Read(pc.At("pair/old"))),new("old/child",LocalStat.Read(pc.At("pair/old/child")))],null,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("old",folder),new("old/child",item)],null,ct);
        await actor.RunAsync([new(Op.Record,Row("old")!),new(Op.Record,Row("old/child")!)],true,ct);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("old",null),new(target,folder)],null,ct);
        if (covered) await db.Observed.ApplyRemoteAsync(pair.Id,[new(target + "/child",item)],null,ct);
        var batch = DueBatch.Read(db,pair.Id,db.NowMs,int.MaxValue,ct).Batch;
        Check.Require(batch.Moves.Any(m => m.From.Path == "old" && m.To.Path == target),"Folder move fixture was not paired");
        var feed = new RemoteFeed.RemoteFeed(pair,()=>batch.Scope,cloud,db.Observed);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = feed.RunAsync(cloud.Snapshot(pair.RemoteRoot).Cursor,()=>ready.TrySetResult(),ct);
        try {
            await ready.Task.WaitAsync(ct);
            await BatchPlanner.Turn(loop,actor,batch,cloud,feed,true,false,clock.GetUtcNow(),db,settings,log,new(),ct);
            if (target == "bad?") Check.Require(Row("old")?.LastError == $"{nameof(TextKey.FailNameForbidden)}\t{target}" && File.Exists(pc.At("pair/old/child")),"Coverage gap deleted the source of a refused move");
            else if (covered) TreeCompare.Multiset([nameof(Op.MoveLocal)],effects,"Fully observed folder move");
            else TreeCompare.Multiset([nameof(Op.CreateLocalFolder),nameof(Op.DeleteLocal)],effects,"Unobserved child must prevent a whole move");
        } finally { stop.Cancel(); try { await running; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { } }
    }

    private static async Task Case(bool folder, string firstMark, string secondMark)
    {
        string Named(string mark) => folder ? $"a/f{mark}" : $"a/x{mark}.txt";
        string Content(string path) => folder ? path + "/c.txt" : path;
        string old = Named(""), first = Named(firstMark), second = Named(secondMark), fixedName = Named("_");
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
        async Task Refused(string from, string to, int expected)
        {
            cloud.User.Move("/Parent/" + from, "/Parent/" + to);
            await until(() => Volatile.Read(ref failures) > expected || Volatile.Read(ref failures) == expected && RepairChecks.Quiet(loop, db, pair, ct));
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
            await until(() => db.Pairs.Find(pair.Id, PathNames.Key(Content(old)))?.Base != null && db.Pairs.VisibleNotice(pair.Id, unrelated) != null && RepairChecks.Quiet(loop, db, pair, ct));
            effects.Clear();
            await Refused(old, first, 1);
            await Refused(first, second, 2);
            cloud.User.Move("/Parent/" + second, "/Parent/" + fixedName);
            await until(() => File.Exists(pc.At("pair/" + Content(fixedName))) && RepairChecks.Quiet(loop, db, pair, ct));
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
