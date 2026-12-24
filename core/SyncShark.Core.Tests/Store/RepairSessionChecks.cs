using SQLitePCL;
using SyncShark.Core.Store;
using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>What a Repair session stages and merges inside its range.</summary>
internal static class RepairSessionChecks
{
    internal static async Task Repair(Db db, string p)
    {
        var l = new LocalFacts(false, 2, 20, 200);
        await Local(db, p, "range/missing", l);
        await Local(db, p, "range/unread/child", l);
        await Local(db, p, "elsewhere", l);
        using var c = db.Connect();
        await using var repair = ((ObservedStore)db.Observed).OpenRepair(c, p, false, PathNames.Key("range"));
        await repair.AddLocalAsync([new("range/unread", LocalFacts.Unread(true))], default);
        var prepares = 0; // SQLite authorizes an INSERT when compiling it, not on each execution.
        strdelegate_authorizer count = (_, action, table, _, database, _) =>
        {
            if (action == raw.SQLITE_INSERT && database == "temp" && table == "seen_local")
                prepares++;
            return raw.SQLITE_OK;
        };
        Check.Require(raw.sqlite3_set_authorizer(c.Connection.Handle!, count, null) == raw.SQLITE_OK, "Cannot count staging prepares");
        var next = new LocalFacts(false, 3, 30, 300);
        await repair.AddLocalAsync([new("range/skipped", LocalFacts.Unread(false, TextKey.SkipLink)), new("range/clean", l)], default);
        Check.Require(prepares == 1, "Local staging recompiled the insert within a batch");
        await repair.AddLocalAsync([new("range/next", next), new("range/last", l)], default);
        Check.Require(prepares == 2, "Local staging did not prepare once per batch");
        await repair.MergeAsync(false, false, default);
        Check.Require((await Row(db, p, "range/missing"))?.Local == l, "Incomplete side inferred absence");
        await repair.MergeAsync(true, false, default);
        Check.Require(await Row(db, p, "range/clean") is { Local: { } clean, LastError: null } && clean == l &&
            (await Row(db, p, "range/next"))?.Local == next && (await Row(db, p, "range/last"))?.Local == l, "Staging reused another row's facts or notice");
        Check.Require((await NoticeFor(db,p,"range/skipped")) is { Error: nameof(TextKey.FailSkipped), Argument: {} why } && why == Text.Get(TextKey.SkipLink,(TextArg.Path,"range/skipped")) && (await Row(db,p,"range/unread"))?.LastError == nameof(TextKey.FailLocalUnreadable), "Repair lost the unread reason");
        Check.Require((await Row(db, p, "range/missing"))?.Local == null && (await Row(db, p, "range/unread/child"))?.Local == l && (await Row(db, p, "elsewhere"))?.Local == l, "Range or unread boundary crossed");
        var stale = (await Row(db,p,"range/skipped"))!;
        await Remote(db,p,stale.Path,new RemoteFacts(false,"id",null,null,-1,0));
        Check.Require((await Row(db,p,stale.Path))?.LastError == stale.LastError,"A remote observation hid the local skip reason");
        stale = (await Row(db,p,stale.Path))!;
        await Local(db,p,stale.Path,l);
        await db.Base.RecordAsync(p,[new(stale,RecordKind.Failed,stale.Local,null,null,stale.LastError,long.MaxValue)],default);
        Check.Require((await Row(db,p,stale.Path)) is { LastError: null, Local: {} good } && good == l, "A stale skip re-parked a good observation");
        var current = (await Row(db,p,stale.Path))!;
        await db.Base.RecordAsync(p,[new(current,RecordKind.Failed,l,current.Remote,null,nameof(TextKey.FailSkipped),long.MaxValue)],default);
        await Local(db,p,stale.Path,l);
        Check.Require((await Row(db,p,stale.Path))?.LastError == null,"An identical good observation retained a legacy skip");
    }

    internal static async Task RangeEvidence(Db db, PairDef pair)
    {
        var p = pair.Id;
        var local = new LocalFacts(false, 17, 2, 3);
        var remote = new RemoteFacts(false, "id", "rev", "hash", 2, 3);
        foreach (var path in new[] { "Café/file", "café/second" })
        {
            var decomposed = path.Normalize(System.Text.NormalizationForm.FormD);
            if (path.EndsWith("file")) await Remote(db, p, path, remote);
            await Local(db, p, decomposed, local);
            await Remote(db, p, path, remote);
            Check.Require(await Row(db, p, path) is { } row && row.Local == local && row.Remote == remote && row.Path == path, "Feed order split a composed key");
            await Local(db, p, decomposed, null);
            Check.Require((await Row(db, p, path))?.Local == null, "Decomposed deletion missed the row");
        }
        foreach (var folder in new[] { false, true })
        {
            var prefix = folder ? "unknown/folder" : "unknown/file";
            var child = prefix + "/child";
            await Local(db, p, child, local); await Remote(db, p, child, remote);
            await using var pass = await db.Observed.OpenRepairAsync(p, false, PathNames.Key(prefix), default);
            await pass.AddLocalAsync([new(prefix, LocalFacts.Unread(folder))], default);
            await pass.AddRemoteAsync([new(prefix, remote with { IsFolder = folder, Size = -1 })], default);
            await pass.MergeAsync(true, true, default);
            Check.Require(await Row(db, p, child) is { } kept && kept.Local == local && kept.Remote == remote &&
                await Row(db, p, prefix) is { Local.Size: -1, Remote.Size: -1 }, "An unread ancestor retired known children");
        }
        await Remote(db, p, "export/child", remote);
        await using var export = await db.Observed.OpenRepairAsync(p, false, PathNames.Key("export"), default);
        await export.AddRemoteAsync([new("export", remote with { Size = RemoteFacts.NonDownloadable })], default);
        await export.MergeAsync(false, true, default);
        Check.Require((await Row(db, p, "export/child"))?.Remote == null, "Export-only was treated as unread");
    }
}
