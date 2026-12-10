using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>Notices grouped by reason with host counts and paging, the host action table, and the Notice guard on Retry and Ignore.</summary>
internal static class NoticeGroupChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        var instance = ((HostInfo)(await Send("host.get", new { }, null)).Value!).Instance;
        Task<ApiResult> Send(string method, object input, string? id) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input), id)), default);
        Task<ApiResult> Call(string method, object input) => Send(method, input, instance);
        async Task<ItemInfo[]> List(object input) =>
            [.. ((Page<ItemInfo>)((await Call("item.list", input)).Value ?? throw new InvalidDataException("item.list failed"))).Items];
        var a = await f.AddPaused("A");
        var db = f.Host.Store!;
        await Seed(db, a, [("a/1", nameof(TextKey.FailLocalInUse), false), ("a/2", nameof(TextKey.FailLocalInUse), false), ("b/3", nameof(TextKey.FailLocalInUse), false),
            ("n", nameof(TextKey.FailNameForbidden), false), ("x/4", nameof(TextKey.FailLocalInUse), false), ("c/5", nameof(TextKey.FailLocalInUse), false)]);
        await db.Pairs.IgnoreAsync(a.Id, "c/5", default);
        await db.Pairs.SetRulesAsync(a.Id, a.Rules with { Exclusions = [new("x")] }, default);

        // Case 2: counts per reason from the index, the rule-hidden row not counted; one reason's rows paged in key order.
        var groups = await List(new { pair = a.Id, view = "notices", groupBy = "reason" });
        Check.Require(groups.Select(g => (g.Path, g.Code, g.Count)).SequenceEqual([(null, nameof(TextKey.FailLocalInUse), 3L), (null, nameof(TextKey.FailNameForbidden), 1L)]),
            "Group by reason did not count each visible reason once: " + string.Join(",", groups.Select(g => $"{g.Code}={g.Count}")));
        var hidden = await List(new { pair = a.Id, view = "ignored", groupBy = "reason" });
        Check.Require(hidden is [{ Code: nameof(TextKey.FailLocalInUse), Count: 1, Actions: ["restore"] }], "The Ignored view did not count its own rows");
        string[] Paths(ItemInfo[] rows) => [.. rows.Select(r => r.Path!)];
        Check.Require(Paths(await List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse) })) is ["a/1", "a/2", "b/3"], "A group did not list its rows in key order");
        Check.Require(Paths(await List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse), after = PathNames.Key("a/1") })) is ["a/2", "b/3"], "A group page did not start after its key");
        Check.Require(Paths(await List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse), search = "b" })) is ["b/3"], "Search did not filter the group by path");
        Check.Require(Paths(await List(new { pair = a.Id, view = "notices" })) is ["a/1", "a/2", "b/3", "n"], "The flat listing changed");
        Check.Require(Paths(await List(new { pair = a.Id, view = "notices", search = "b" })) is ["b/3"], "Search did not filter the flat listing by path");
        Check.Require(Paths(await List(new { pair = a.Id, view = "ignored", search = "c" })) is ["c/5"], "Search did not filter the Ignored listing by path");
        // Unset optional fields are left out of the frame: an older host rejects unknown fields, and flat rows stay as they were.
        foreach (var unset in new object[] { new ItemList(a.Id, ItemList.Notices), new ItemPath(a.Id, "a/1"), new SetIgnored(a.Id, "a/1", true), new ItemInfo("a/1") })
            Check.Require(JsonSerializer.SerializeToElement(unset, ApiWire.Json).EnumerateObject().All(p => p.Name is not ("groupBy" or "group" or "search" or "notice" or "count")),
                "An unset optional field was sent: " + JsonSerializer.Serialize(unset, ApiWire.Json));
        foreach (var bad in new object[] { new { pair = a.Id, view = "notices", groupBy = "folder" }, new { pair = a.Id, view = "notices", group = "x" },
            new { pair = a.Id, view = "folderKept", path = "x", search = "x" }, new { pair = a.Id, view = "folderKept", path = "x", groupBy = "reason" } })
            Check.Require((await Call("item.list", bad)).Status == ApiResult.Invalid, "An unknown or partial grouping was accepted");

        // Case 3: actions come from the host table on rows and group rows alike.
        Check.Require(groups[0].Actions is ["retry", "exclude", "ignore"] && groups[1].Actions is ["rename", "swap", "keepDropboxOnly", "ignore"], "Group rows did not carry their reason's actions");
        var rows = await List(new { pair = a.Id, view = "notices" });
        Check.Require(rows.Single(r => r.Path == "n").Actions is ["rename", "swap", "keepDropboxOnly", "ignore"] && rows.Single(r => r.Path == "a/1").Actions is ["retry", "exclude", "ignore"], "Rows did not carry their reason's actions");
        Check.Require((await List(new { pair = a.Id, view = "ignored" })).Single().Actions is ["restore"], "An ignored row did not offer Restore only");

        var b = await f.AddPaused("B");
        await Seed(db, b, [("u", "SomethingNew", false), ("r", null, true), ("d", null, true), ("A:", nameof(TextKey.FailLocalInUse), false)]);
        var refused = db.Pairs.Find(b.Id, PathNames.Key("r"))!;
        await db.Base.RecordAsync(b.Id, [new(refused, RecordKind.Failed, refused.Local, refused.Remote, null, RecycleRefusal.Note(b, refused, "content"), long.MaxValue)], default);
        await db.Pairs.SetRulesAsync(b.Id, b.Rules with { Exclusions = [new("d", Kept.Remote)] }, default);
        var bGroups = await List(new { pair = b.Id, view = "notices", groupBy = "reason" });
        var bRows = await List(new { pair = b.Id, view = "notices" });
        Check.Require(bGroups.Single(g => g.Code == "SomethingNew").Actions is ["retry", "ignore"], "An unknown reason lost the default actions");
        Check.Require(bRows.Single(r => r.Path == "r").Actions is ["retry", "exclude", "ignore", "deleteRefusedVersion"] &&
            bGroups.Single(g => g.Code == nameof(TextKey.RecycleUnavailable)).Actions is ["retry", "exclude", "ignore"], "Permanently delete left its row or reached the group row");
        Check.Require(bRows.Single(r => r.Path == "d").Actions is ["syncAgain", "keepNotSynced"] && bGroups.Single(g => g.Code == nameof(TextKey.InfoAppearedOnPc)) is { Count: 1, Actions: ["syncAgain", "keepNotSynced"] },
            "A derived reason did not list its Save actions or was not counted");
        await db.Pairs.SetPairErrorAsync(b.Id, nameof(TextKey.FailRootUnbound), default);
        bGroups = await List(new { pair = b.Id, view = "notices", groupBy = "reason" });
        var flat = await List(new { pair = b.Id, view = "notices" });
        // The pair notice is listed once, first in the flat list; the reason summaries count only item rows.
        Check.Require(flat[0] is { Path: null, Count: null, Actions: [] } && flat.Skip(1).All(r => r.Path != null) && bGroups.All(g => g.Count != null && g.Actions!.Length != 0),
            "The pair row listed actions, was not listed once first, or reached the summaries");
        await db.Pairs.SetPairErrorAsync(b.Id, null, default);

        // Case 5: Notice acts on the stored path only while the row still holds that reason and visibility.
        var top = new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailLocalInUse) };
        Check.Require((await Call("item.retry", new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailNameForbidden) })).Status == ApiResult.Absent &&
            !Due(db, b.Id, "A:"), "A Retry for another reason changed the row");
        Check.Require((await Call("item.retry", top)).Status == ApiResult.Ok && Due(db, b.Id, "A:"), "A top-level stored path was not retried");
        Check.Require((await Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok, "A top-level stored path was not ignored");
        Check.Require((await Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Absent &&
            (await Call("item.retry", top)).Status == ApiResult.Absent, "An action for a visible notice acted on an ignored row");
        Check.Require((await Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = false, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok &&
            (await List(new { pair = b.Id, view = "notices" })).Any(r => r.Path == "A:"), "A top-level stored path was not restored");
        Check.Require((await Call("item.retry", new { pair = b.Id, path = "A:" })).Status == ApiResult.Invalid &&
            (await Call("item.retry", new { pair = a.Id, path = "a/1" })).Status == ApiResult.Ok, "A call without Notice changed meaning");

        using var c = db.Connect();
        foreach (var key in new[] { SqlKey.NoticeReasonPage, SqlKey.NoticeCounts, SqlKey.IgnoredNotices })
        {
            using var plan = c.Cmd(key, ("p", a.Id), ("ignored", false), ("reason", "x"), ("after", null), ("search", null));
            plan.CommandText = "EXPLAIN QUERY PLAN " + plan.CommandText;
            using var r = plan.ExecuteReader();
            Check.Require(r.Read() && r.GetString(3).Contains("INDEX item_notice_reason (pair_id=? AND ignored=?", StringComparison.Ordinal), key + " does not seek the notice reason index: " + r.GetString(3));
        }
    }

    // Each row is observed on one side, then given its note (left due when null) and left waiting for observation.
    private static async Task Seed(Db db, PairDef pair, (string Path, string? Note, bool Local)[] rows)
    {
        await db.Observed.ApplyRemoteAsync(pair.Id, [.. rows.Where(r => !r.Local).Select(r => new RemoteSeen(r.Path, new(false, "id:" + r.Path, "rev", "hash", 1, 1)))], null, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [.. rows.Where(r => r.Local).Select((r, i) => new LocalSeen(r.Path, new(false, i + 1, 1, 1)))], null, default);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, rows.Length, default).Batch.Rows;
        await db.Base.RecordAsync(pair.Id, [.. due.Where(row => rows.Single(r => r.Path == row.Path).Note != null).Select(row => new Recorded(row, RecordKind.Failed, row.Local, row.Remote, null, rows.Single(r => r.Path == row.Path).Note, long.MaxValue))], default);
    }

    private static bool Due(Db db, string pair, string path) =>
        DueBatch.Read(db, pair, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 100, default).Batch.Rows.Any(r => r.Path == path);
}
