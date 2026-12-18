using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Host;

/// <summary>Notices grouped by reason with host counts and paging, the host action table, and the Notice guard on Retry and Ignore.</summary>
internal static class NoticeGroupChecks
{
    public static async Task Run()
    {
        var page = new ItemList("pair", ItemList.Notices, "previous");
        var confirmed = NoticeActionResult.Of([NoticeActionResult.Done]) with { Next = "next" };
        foreach (var (input,reply,accepted) in new (object,ApiResult,bool)[] {
            (page,new(ApiResult.Ok,confirmed),true), (page,new(ApiResult.Ok,JsonSerializer.SerializeToElement(confirmed,ApiWire.Json)),true),
            (page,new(ApiResult.Ok,confirmed with { Next = page.After }),false), (page,new(ApiResult.Ok,confirmed with { Next = "" }),false),
            (page,new(ApiResult.Ok,confirmed with { Counts = new Dictionary<string,long>() }),false),
            (page,new(ApiResult.Ok,confirmed with { Counts = new Dictionary<string,long> { [NoticeActionResult.Done] = -1 } }),false),
            (page,new(ApiResult.Ok,JsonSerializer.SerializeToElement(false)),false), (page,new(ApiResult.Ok),false),
            (page,new(ApiResult.Stale,confirmed),false), (page,new(ApiResult.Unknown),false), (new object(),new(ApiResult.Ok,confirmed),false)
        }) {
            var logs = new List<string>();
            var (result,stop) = await NoticePreview.Batch(NoticeOffer.Retry,input,()=>Task.FromResult(reply),r=>r.Status,logs.Add);
            Check.Require((result != null) == accepted && (stop == null) == accepted && logs.Count == 1 &&
                !logs[0].Contains(page.After!) && !logs[0].Contains(confirmed.Next!), "Unconfirmed batch advanced or disclosed a cursor");
        }
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        async Task<ItemInfo[]> List(object input) =>
            [.. ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", input)).Items];
        var a = await f.AddPaused("A");
        var db = f.Host.Store!;
        await Seed(db, a, [("a/1", nameof(TextKey.FailLocalInUse), false), ("a/2", nameof(TextKey.FailLocalInUse), false), ("b/3", nameof(TextKey.FailLocalInUse), false),
            ("n", nameof(TextKey.FailNameForbidden), false), ("x/4", nameof(TextKey.FailLocalInUse), false), ("c/5", nameof(TextKey.FailLocalInUse), false)]);
        await db.Pairs.IgnoreAsync(a.Id, "c/5", default);
        await db.Pairs.SetRulesAsync(a.Id, r => r with { Exclusions = [new("x")] }, default);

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
            Check.Require(JsonSerializer.SerializeToElement(unset, ApiWire.Json).EnumerateObject().All(p => p.Name is not ("groupBy" or "group" or "search" or "notice" or "count" or "mute" or "detail" or "isFolder")),
                "An unset optional field was sent: " + JsonSerializer.Serialize(unset, ApiWire.Json));
        foreach (var bad in new object[] { new { pair = a.Id, view = "notices", groupBy = "folder" }, new { pair = a.Id, view = "notices", group = "x" },
            new { pair = a.Id, view = "folderKept", path = "x", search = "x" }, new { pair = a.Id, view = "folderKept", path = "x", groupBy = "reason" } })
            Check.Require((await api.Call("item.list", bad)).Status == ApiResult.Invalid, "An unknown or partial grouping was accepted");

        // Case 3: actions come from the host table on rows and group rows alike.
        Check.Require(groups[0].Actions is ["retry", "exclude", "ignore"] && groups[1].Actions is ["rename", "swap", "keepDropboxOnly", "ignore"], "Group rows did not carry their reason's actions");
        var rows = await List(new { pair = a.Id, view = "notices" });
        Check.Require(rows.Single(r => r.Path == "n").Actions is ["rename", "swap", "keepDropboxOnly", "ignore", "mute"] && rows.Single(r => r.Path == "a/1").Actions is ["retry", "exclude", "ignore", "mute"], "Rows did not carry their reason's actions");
        Check.Require((await List(new { pair = a.Id, view = "ignored" })).Single().Actions is ["restore"], "An ignored row did not offer Restore only");

        var b = await f.AddPaused("B");
        await Seed(db, b, [("u", "SomethingNew", false), ("r", null, true), ("d", null, true), ("A:", nameof(TextKey.FailLocalInUse), false)]);
        var refused = db.Pairs.Find(b.Id, PathNames.Key("r"))!;
        await db.Base.RecordAsync(b.Id, [new(refused, RecordKind.Failed, refused.Local, refused.Remote, null, RecycleRefusal.Note(b, refused, "content"), long.MaxValue)], default);
        await db.Pairs.SetRulesAsync(b.Id, r => r with { Exclusions = [new("d", Kept.Remote)] }, default);
        var bGroups = await List(new { pair = b.Id, view = "notices", groupBy = "reason" });
        var bRows = await List(new { pair = b.Id, view = "notices" });
        Check.Require(bGroups.Single(g => g.Code == "SomethingNew").Actions is ["retry", "ignore"], "An unknown reason lost the default actions");
        Check.Require(bRows.Single(r => r.Path == "r").Actions is ["retry", "exclude", "ignore", "deleteRefusedVersion", "mute"] &&
            bGroups.Single(g => g.Code == nameof(TextKey.RecycleUnavailable)).Actions is ["retry", "exclude", "ignore"], "Permanently delete left its row or reached the group row");
        Check.Require(bRows.Single(r => r.Path == "d").Actions is ["syncAgain", "keepNotSynced", "mute"] && bGroups.Single(g => g.Code == nameof(TextKey.InfoAppearedOnPc)) is { Count: 1, Actions: ["syncAgain", "keepNotSynced"] },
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
        Check.Require((await api.Call("item.retry", new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailNameForbidden) })).Status == ApiResult.Absent &&
            !Due(db, b.Id, "A:"), "A Retry for another reason changed the row");
        Check.Require((await api.Call("item.retry", top)).Status == ApiResult.Ok && Due(db, b.Id, "A:"), "A top-level stored path was not retried");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok, "A top-level stored path was not ignored");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Absent &&
            (await api.Call("item.retry", top)).Status == ApiResult.Absent, "An action for a visible notice acted on an ignored row");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = false, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok &&
            (await List(new { pair = b.Id, view = "notices" })).Any(r => r.Path == "A:"), "A top-level stored path was not restored");
        Check.Require((await api.Call("item.retry", new { pair = b.Id, path = "A:" })).Status == ApiResult.Invalid &&
            (await api.Call("item.retry", new { pair = a.Id, path = "a/1" })).Status == ApiResult.Ok, "A call without Notice changed meaning");

        await MuteItems(f, api, db, a, b, List);
        await Batches(f, api);

        using var c = db.Connect();
        foreach (var key in new[] { SqlKey.NoticeReasonPage, SqlKey.NoticeCounts, SqlKey.IgnoredNotices })
        {
            using var plan = c.Cmd(key, ("p", a.Id), ("ignored", false), ("reason", "x"), ("after", null), ("search", null));
            plan.CommandText = "EXPLAIN QUERY PLAN " + plan.CommandText;
            using var r = plan.ExecuteReader();
            var steps = new List<string>();
            while (r.Read()) steps.Add(r.GetString(3));
            Check.Require(steps.Any(s=>s.Contains("INDEX item_notice_reason (pair_id=? AND ignored=?", StringComparison.Ordinal)) &&
                steps.Any(s=>s.Contains("INDEX item_notices_muted (pair_id=?", StringComparison.Ordinal)), key + " lost an index seek: " + string.Join("; ",steps));
        }
    }

    private static async Task MuteItems(HostContractChecks.Fixture f, HostApi api, Db db, PairDef a, PairDef b, Func<object,Task<ItemInfo[]>> List)
    {
        var marker = nameof(TextKey.MutedItem);
        var folderPair = await f.AddPaused("Folder");
        await NoticeRenameChecks.Seed(db,folderPair,[("Folder",nameof(TextKey.FailLocalInUse),true),("Folder/child",nameof(TextKey.FailLocalInUse),false)]);
        var folderRows = await List(new ItemList(folderPair.Id,ItemList.Notices));
        Check.Require(folderRows is [{IsFolder:true},{IsFolder:false}] && await db.Pairs.IgnoreAsync(folderPair.Id,"Folder",default,mute:true) &&
            (await List(new ItemList(folderPair.Id,ItemList.Notices))) is [{Path:"Folder/child"}],"Folder action changed a descendant or lost its kind");
        var alreadyIgnored = new SetIgnored(a.Id,"c/5",false,Mute:true);
        Check.Require((await api.Call("item.setIgnored",alreadyIgnored)).IsOk() &&
            (await List(new ItemList(a.Id,ItemList.Ignored))) is [{Code:nameof(TextKey.MutedItem)}] &&
            (await api.Call("item.setIgnored",alreadyIgnored with {Mute=false,Notice=marker})).IsOk() &&
            (await List(new ItemList(a.Id,ItemList.Ignored))) is [{Code:nameof(TextKey.FailLocalInUse)}],"Restore erased a separate ordinary Ignore");
        Check.Require((await api.Call("item.setIgnored",alreadyIgnored with {Path="x/4"})).IsOk() &&
            (await List(new ItemList(a.Id,ItemList.Ignored,Search:"X"))) is [{Path:"x/4",Code:nameof(TextKey.MutedItem)}] &&
            (await api.Call("item.setIgnored",alreadyIgnored with {Path="x/4",Mute=false,Notice=marker})).IsOk(),"Scope hid an item's Restore");
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var mute = new SetIgnored(b.Id, "a:", false, "stale", Mute:true);
        Check.Require((await api.Call("item.setIgnored", mute)).IsOk() && (await api.Call("item.setIgnored", mute)).IsOk() &&
            (await api.Call("item.setIgnored", mute with {Path="missing"})).Status == ApiResult.Absent && Due(db,b.Id,"A:"), "Mute depended on the issue or changed retry");
        Check.Require(RunLogChecks.ProcessLines(f.Folder.FullName).Count(line=>line.Contains("mute "+b.Id) && line.Contains("a:") && line.EndsWith("\tok",StringComparison.Ordinal))==2,
            "Mute did not log its own action, pair, path and result once per call");
        Check.Require((await api.Call("item.setIgnored",mute with {Path="d"})).IsOk() &&
            (await List(new ItemList(b.Id,ItemList.Ignored,GroupBy:ItemList.ByReason))) is [{Count:2, Text:"Always ignored", Actions:["restore"]}], "Mute summary");
        var request = new ItemList(b.Id,ItemList.Ignored,GroupBy:ItemList.ByReason,Group:marker);
        Check.Require((await List(request with {After=PathNames.Key("a:"),Search="D"})) is [{Path:"d", Attempts:null, NextRetryMs:null, Version:null, Detail:null}] &&
            (await List(request with {View=ItemList.Notices})).Length==0 && (await List(request with {Pair=a.Id})).Length==0, "Marker escaped its pair, cursor or view");
        Check.Require(ApiExchange.Required<NoticeActionResult>(await api.Call("item.setIgnored",request)).Counts[NoticeActionResult.Done]==2 &&
            (await List(request)).Length==0 && (await List(new ItemList(b.Id,ItemList.Notices))).Any(r=>r.Path=="d"), "Restore all missed the derived item");
    }

    private static async Task Batches(HostContractChecks.Fixture f, HostApi api)
    {
        var pair = await f.AddPaused("Batches"); var db = f.Host.Store!; var size = f.Host.Settings.StoragePageSize;
        const string reason = nameof(TextKey.FailLocalInUse), last = "\U00010000", boundary = "\uE000match/i\u0307";
        await Seed(db, pair, [.. Enumerable.Range(1, size - 1).Select(i => ("match/" + i, (string?)reason, false)),
            (boundary, reason, false), (last, reason, false), ("excluded/file", reason, false), ("other", nameof(TextKey.FailNameForbidden), false)]);
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { Exclusions = [new("excluded")] }, default);
        await db.Pairs.SetPairErrorAsync(pair.Id, reason, default);
        var query = new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: reason);
        var generation = f.Host.Generation; var providers = f.Providers;
        async Task<NoticeActionResult> Apply(string method, ItemList page, int matches)
        {
            var result = ApiExchange.Required<NoticeActionResult>(await api.Call(method, page));
            Check.Require(result.Counts.GetValueOrDefault(NoticeActionResult.Done) == matches && result.Counts.Values.Sum() == matches &&
                result.FirstNotDone == null && f.Host.Generation == ++generation, "Wrong outcomes or not one publication per accepted notice page");
            return result;
        }
        foreach (var invalid in new[] { "i\u0307", "BAD//PATH" })
            Check.Require((await api.Call("item.retry", query with { After = invalid })).Status == ApiResult.Invalid, "Accepted an invalid notice cursor");
        var first = await Apply("item.retry", query, size);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, size + 1, default).Batch.Rows;
        Check.Require(first.Next == PathNames.Key(boundary) && due.Count == size && due.Any(r => r.Path == boundary) && due.All(r => r.Path != last),
            "Retry consumed its lookahead or returned the wrong key");
        Check.Require((await Apply("item.retry", query with { After = first.Next }, 1)).Next == null &&
            DueBatch.Read(db, pair.Id, long.MaxValue - 1, size + 1, default).Batch.Rows.Count == size + 1, "Retry repeated visible rows or used UTF-16 cursor order");
        var exact = query with { Search = "MATCH" };
        var commits = 0;
        Statement capture = (_, sql) => { if (sql.StartsWith("COMMIT", StringComparison.OrdinalIgnoreCase)) commits++; };
        OpenHook open = (handle, _, _) => { sqlite3_trace(handle, capture, 0); return 0; };
        Check.Require(sqlite3_auto_extension(open) == 0, "Could not trace the batch");
        try {
            Check.Require((await Apply("item.setIgnored", exact, size)).Next == null && commits == 1, "Exact page needed another request or wrote more than once");
            Check.Require((await Apply("item.setIgnored", exact, 0)).Next == null && commits == 1, "Empty page committed or had a continuation");
        } finally { sqlite3_cancel_auto_extension(open); GC.KeepAlive(capture); }
        Check.Require(db.Pairs.VisibleNotice(pair.Id, last) != null && db.Pairs.VisibleNotice(pair.Id, "other") != null &&
            db.Pairs.VisibleNotice(pair.Id, "excluded/file") != null && db.Pairs.Find(pair.Id)!.LastError == reason, "Batch crossed its search, reason, exclusion or item boundary");
        await Apply("item.setIgnored", exact with { View = ItemList.Ignored }, size);
        var hidden = await Apply("item.setIgnored", query, size);
        Check.Require(hidden.Next == first.Next && (await Apply("item.setIgnored", query with { After = hidden.Next }, 1)).Next == null &&
            db.Pairs.VisibleNotice(pair.Id, last) == null && f.Providers == providers && f.Host.Loop(pair.Id) == null, "Hide skipped a row, contacted a provider or launched a runner");
    }

    // Each row is observed on one side, then given its note (left due when null) and left waiting for observation.
    private static async Task Seed(Db db, PairDef pair, (string Path, string? Note, bool Local)[] rows)
    {
        await db.Observed.ApplyRemoteAsync(pair.Id, [.. rows.Where(r => !r.Local).Select(r => new RemoteSeen(r.Path, new(false, "id:" + r.Path, "rev", "hash", 1, 1)))], null, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [.. rows.Where(r => r.Local).Select((r, i) => new LocalSeen(r.Path, new(false, i + 1, 1, 1)))], null, default);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, rows.Length, default).Batch.Rows;
        var notes = rows.ToDictionary(r => r.Path, r => r.Note);
        await db.Base.RecordAsync(pair.Id, [.. due.Where(row => notes[row.Path] != null).Select(row => new Recorded(row, RecordKind.Failed, row.Local, row.Remote, null, notes[row.Path], long.MaxValue))], default);
    }

    private static bool Due(Db db, string pair, string path) =>
        DueBatch.Read(db, pair, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 100, default).Batch.Rows.Any(r => r.Path == path);
}
