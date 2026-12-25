using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The user takes a folder out while the loop is reading its next batch: once the Save is stored, nothing in the folder is sent, downloaded or deleted.</summary>
internal static class SaveDuringReadCheck
{
    private const string DueStatement = "ORDER BY next_try,(base_exists";

    public static Task Run() => Check.All([new(nameof(FolderStates), FolderStates), new(nameof(Ignores), Ignores)]);

    private static Task FolderStates() => Saved(async (db, loop, pair) =>
    {
        PairRules? saved = null;
        await db.Pairs.SetRulesAsync(pair.Id, r => saved = r with { Exclusions = [new("F")] }, default);
        loop.RulesSaved(saved!);
    });

    private static Task Ignores() => Saved((_, loop, _) => loop.UpdateRulesAsync(r => r with { Ignores = [new(IgnoreRule.KindName.FolderName, "F")] }, default));

    private static async Task Saved(Func<Db, PairLoop, PairDef, Task> save)
    {
        Action? duringRead = null;
        await TraceOpened(sql => { if (sql.Contains(DueStatement, StringComparison.Ordinal)) Interlocked.Exchange(ref duringRead, null)?.Invoke(); }, async () =>
        {
            await using var f = await SyncedPair.Synced("F/gone", "F/left");
            File.Delete(f.At("F/gone")); File.WriteAllBytes(f.At("F/made"), [2]); File.WriteAllBytes(f.At("other"), [3]);
            await f.Observe(f.Seen("F/gone"), f.Seen("F/made"), f.Seen("other"));
            f.cloud.User.Delete("/Parent/F/left"); await f.ObserveDropbox();
            var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect", var op, var path, ..]) lock (f.sent) f.sent.Add(op + " " + path); });
            await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(f.pair.LocalRoot, f.db.Observed, log), f.db.Observed, _ => { }) { Walks = 1, WalksEveryStart = false };
            await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
            await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
            var loop = new PairLoop(f.pair, f.db, volume, PcUser.Device(), _ => new((f.cloud, f.cloud)), SettingsParser.Load(), log, TimeProvider.System);
            using var stop = new CancellationTokenSource();
            var saved = false;
            // The rows of the batch have been chosen by the old rules; the Save ends before the read does.
            Volatile.Write(ref duringRead, () => { Task.Run(() => save(f.db, loop, f.pair)).GetAwaiter().GetResult(); saved = true; });
            var running = loop.RunAsync(stop.Token);
            try { await RepairChecks.Until("the pair settled after the Save", Task.CompletedTask, running, stop.Token, () => saved && RepairChecks.Quiet(loop, f.db, f.pair, stop.Token)); }
            finally { await RepairChecks.Stopped(running, stop); }
            await f.RequireSent(["Upload other"], "F/gone", "other");
            Check.Require(File.Exists(f.At("F/left")) && await f.InDropbox("F/made") == null, "A file of the folder went into the bin, or a new one was sent, after the Save");
        });
    }
}
