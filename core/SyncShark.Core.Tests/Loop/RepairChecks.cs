using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Loop;

internal static class RepairChecks
{
    internal sealed class Log(Action<string>? receive = null) : ILog { public void Line(string text) => receive?.Invoke(text); }
    internal static async Task<PairDef> Bound(string root, FakeDropbox account)
    {
        account.User.CreateFolder("/Parent");
        var ids = await SyncShark.Host.Host.ReadRootsAsync(root, "/Parent", account, default);
        return new("pair", "Pair", true, root, "/Parent", account.Provider, "account", new([], []), FirstRunPolicy.NewestWins, true, ids, null);
    }

    public static async Task Run()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var root = dir.CreateSubdirectory("pc").FullName;
            var account = new FakeDropbox(TimeProvider.System);
            var pair = await Bound(root, account); var log = new Log();
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log);
            var scope = new PathScope(pair, new DriveInfo(Path.GetPathRoot(root)!).DriveType);
            account.User.CreateFolder("/Parent/listed"); Directory.CreateDirectory(Path.Combine(root, "walked"));
            var saved = new RemoteFacts(true, "id:absent", null, null, 0, 0);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new("missing", saved)], null, default);
            account.Faults.Add(new(nameof(account.ListAsync), 0, 1, FaultKind.ListingFailed));
            var r = await Repair.RunAsync(pair, scope, volume, db.Observed, account, false, null, log, default);
            Check.Require(r.LocalComplete && !r.RemoteComplete, "Incomplete list was treated as complete or discarded a complete walk");
            var due = await db.Observed.TakeDueAsync(pair.Id, 0, int.MaxValue, default);
            Check.Require(due.Rows.Any(x => x.Path == "missing" && x.Remote == saved) && due.Rows.Any(x => x.Path == "walked" && x.Local?.IsFolder == true), "Partial Repair lost known facts");
            r = await Repair.RunAsync(pair, scope, volume, db.Observed, account, false, null, log, default);
            Check.Require(r.LocalComplete && r.RemoteComplete && await db.Observed.LocalCursorAsync(pair.Id, default) == null && await db.Observed.RemoteCursorAsync(pair.Id, default) == null, "Repair wrote a feed cursor");
            var again = await Repair.RunAsync(pair, scope, volume, db.Observed, account, false, null, log, default);
            Check.Require(again.MarkedDirty == 0, "Unchanged Repair dirtied rows");
            var docs = Directory.CreateDirectory(Path.Combine(root, "Docs"));
            File.WriteAllText(Path.Combine(docs.FullName, "Report.txt"), "fixture");
            const string rel = "Docs/Report.txt";
            var ranged = await Repair.RunAsync(pair, scope, volume, db.Observed, account, false, PathNames.Key(rel), log, default);
            var row = (await db.Observed.TakeDueAsync(pair.Id, 0, int.MaxValue, default)).Rows.Single(x => x.Key == PathNames.Key(rel));
            Check.Require(ranged.LocalComplete && row.Path == rel && row.LocalName == "Report.txt", "Range Repair recorded the key instead of the on-disk path");
            await FailedWalkEndsRepair(pair, db, account);
        }
        finally { dir.Delete(true); }
    }

    private static async Task FailedWalkEndsRepair(PairDef pair, Db db, FakeDropbox account)
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var log = new Log(lines.Enqueue);
        // The pair's bound roots are valid; only the local journal-head read has no volume.
        await using var volume = new VolumeFeed(string.Empty, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, () => (account, account), SettingsParser.Load(), log, new TestDoubles.FakeTimeProvider());
        using var stop = new CancellationTokenSource();
        var run = loop.RunAsync(stop.Token);
        try
        {
            while (loop.Status is not {LastRepairEnd: not null, Phase: PairPhase.Observing})
            {
                if (run.IsCompleted) await run;
                await Task.Yield();
            }
            var records = lines.Select(line => line.Split(LogLine.FieldSeparator)).ToArray();
            var repair = records.Where(r => r[0] == "Stage" && r[1] == nameof(TextKey.StageRepair)).ToArray();
            Check.Require(repair.Length == 2 && repair[0][2] == "" && repair[1][2] == repair[0][2] &&
                repair[0][^1] == LogLine.InProgressOutcome && repair[1][^1] == LogLine.EndedOutcome &&
                repair[1][3].Contains("; local=0; remote=1;", StringComparison.Ordinal) && records.All(r => r[0] != "Failed"),
                "A failed walk must end the Repair with local=0, without a pair-stop record");
        }
        finally { stop.Cancel(); try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) {} }
    }

}
