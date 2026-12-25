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
    public static Task Run() => Check.All(
        new(nameof(BatchReply), BatchReply),
        new(nameof(Groups), Groups),
        new(nameof(OptionalFields), OptionalFields),
        new(nameof(RowActions), RowActions),
        new(nameof(DerivedAndRefusedRows), DerivedAndRefusedRows),
        new(nameof(NoticeGuard), NoticeGuard),
        new(nameof(MuteItems), MuteItems),
        new(nameof(Batches), Batches),
        new(nameof(PairNotice), PairNotice),
        new(nameof(IndexPlans), IndexPlans));

    // Two paused pairs: A holds visible, ignored and rule-hidden rows; B holds an unknown reason, a refused removal, a derived reason and a top-level name.
    private sealed class Listed(HostContractChecks.Fixture host, HostChecks.Probe probe, PairDef a, PairDef b) : IAsyncDisposable
    {
        private readonly HostApi api = new(host.Host, host.Commands);

        internal static async Task<Listed> Open()
        {
            HostChecks.Probe? probe = null;
            var f = new HostContractChecks.Fixture(cloud => probe = new(cloud));
            await f.Start();
            var a = await f.AddPaused("A"); var db = f.Host.Store!;
            await NoticeRenameChecks.Seed(db, a, [("a/1", nameof(TextKey.FailLocalInUse), false), ("a/2", nameof(TextKey.FailLocalInUse), false), ("b/3", nameof(TextKey.FailLocalInUse), false),
                ("n", nameof(TextKey.FailNameForbidden), false), ("x/4", nameof(TextKey.FailLocalInUse), false), ("c/5", nameof(TextKey.FailLocalInUse), false)]);
            await db.Pairs.IgnoreAsync(a.Id, "c/5", default);
            await db.Pairs.SetRulesAsync(a.Id, r => r with { Exclusions = [new("x")] }, default);
            var b = await f.AddPaused("B");
            await NoticeRenameChecks.Seed(db, b, [("u", "SomethingNew", false), ("r", null, false), ("d", null, false), ("A:", nameof(TextKey.FailLocalInUse), false)], "r", "d");
            var refused = db.Pairs.Find(b.Id, PathNames.Key("r"))!;
            await db.Base.RecordAsync(b.Id, [new(refused, RecordKind.Failed, refused.Local, refused.Remote, null, RecycleRefusal.Note(b, refused, "content"), long.MaxValue)], default);
            await db.Pairs.SetRulesAsync(b.Id, r => r with { Exclusions = [new("d", Kept.Remote)] }, default);
            return new(f, probe!, a, b);
        }

        internal void Deconstruct(out HostContractChecks.Fixture f, out HostApi calls, out Db db, out PairDef first, out PairDef second) =>
            (f, calls, db, first, second) = (host, api, host.Host.Store!, a, b);

        internal async Task<ItemInfo[]> List(object input) => [.. ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", input)).Items];
        /// <summary>Presses Retry on one notice of a pair that runs, before anything else happens to it.</summary>
        internal Task<ApiResult> Retry(string id, object input) => probe.BeforeFirstTurn(host, id, () => api.Call("item.retry", input));
        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    private static async Task BatchReply()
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
    }

    // Counts per reason come from the index, the rule-hidden row not counted; one reason's rows are paged in key order.
    private static async Task Groups()
    {
        await using var n = await Listed.Open(); var (_, api, _, a, _) = n;
        var groups = await n.List(new { pair = a.Id, view = "notices", groupBy = "reason" });
        Check.Require(groups.Select(g => (g.Path, g.Code, g.Count)).SequenceEqual([(null, nameof(TextKey.FailLocalInUse), 3L), (null, nameof(TextKey.FailNameForbidden), 1L)]),
            "Group by reason did not count each visible reason once: " + string.Join(",", groups.Select(g => $"{g.Code}={g.Count}")));
        var hidden = await n.List(new { pair = a.Id, view = "ignored", groupBy = "reason" });
        Check.Require(hidden is [{ Code: nameof(TextKey.FailLocalInUse), Count: 1, Actions: ["restore"] }], "The Ignored view did not count its own rows");
        string[] Paths(ItemInfo[] rows) => [.. rows.Select(r => r.Path!)];
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse) })) is ["a/1", "a/2", "b/3"], "A group did not list its rows in key order");
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse), after = PathNames.Key("a/1") })) is ["a/2", "b/3"], "A group page did not start after its key");
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "notices", groupBy = "reason", group = nameof(TextKey.FailLocalInUse), search = "b" })) is ["b/3"], "Search did not filter the group by path");
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "notices" })) is ["a/1", "a/2", "b/3", "n"], "The flat listing changed");
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "notices", search = "b" })) is ["b/3"], "Search did not filter the flat listing by path");
        Check.Require(Paths(await n.List(new { pair = a.Id, view = "ignored", search = "c" })) is ["c/5"], "Search did not filter the Ignored listing by path");
        foreach (var bad in new object[] { new { pair = a.Id, view = "notices", groupBy = "folder" }, new { pair = a.Id, view = "notices", group = "x" },
            new { pair = a.Id, view = "folderKept", path = "x", search = "x" }, new { pair = a.Id, view = "folderKept", path = "x", groupBy = "reason" } })
            Check.Require((await api.Call("item.list", bad)).Status == ApiResult.Invalid, "An unknown or partial grouping was accepted");
    }

    // Unset optional fields are left out of the frame: an older host rejects unknown fields, and flat rows stay as they were.
    private static Task OptionalFields()
    {
        foreach (var unset in new object[] { new ItemList("pair", ItemList.Notices), new ItemPath("pair", "a/1"), new SetIgnored("pair", "a/1", true), new ItemInfo("a/1") })
            Check.Require(JsonSerializer.SerializeToElement(unset, ApiWire.Json).EnumerateObject().All(p => p.Name is not ("groupBy" or "group" or "search" or "notice" or "count" or "mute" or "detail" or "isFolder")),
                "An unset optional field was sent: " + JsonSerializer.Serialize(unset, ApiWire.Json));
        return Task.CompletedTask;
    }

    // Actions come from the host table on rows and group rows alike.
    private static async Task RowActions()
    {
        await using var n = await Listed.Open(); var (_, _, _, a, _) = n;
        var groups = await n.List(new { pair = a.Id, view = "notices", groupBy = "reason" });
        Check.Require(groups[0].Actions is ["retry", "exclude", "ignore"] && groups[1].Actions is ["rename", "swap", "keepDropboxOnly", "ignore"], "Group rows did not carry their reason's actions");
        var rows = await n.List(new { pair = a.Id, view = "notices" });
        Check.Require(rows.Single(r => r.Path == "n").Actions is ["rename", "swap", "keepDropboxOnly", "ignore", "mute"] && rows.Single(r => r.Path == "a/1").Actions is ["retry", "exclude", "ignore", "mute"], "Rows did not carry their reason's actions");
        Check.Require((await n.List(new { pair = a.Id, view = "ignored" })).Single().Actions is ["restore"], "An ignored row did not offer Restore only");
    }

    private static async Task DerivedAndRefusedRows()
    {
        await using var n = await Listed.Open(); var (_, _, db, _, b) = n;
        var bGroups = await n.List(new { pair = b.Id, view = "notices", groupBy = "reason" });
        var bRows = await n.List(new { pair = b.Id, view = "notices" });
        Check.Require(bGroups.Single(g => g.Code == "SomethingNew").Actions is ["retry", "ignore"], "An unknown reason lost the default actions");
        Check.Require(bRows.Single(r => r.Path == "r").Actions is ["retry", "exclude", "ignore", "deleteRefusedVersion", "mute"] &&
            bGroups.Single(g => g.Code == nameof(TextKey.RecycleUnavailable)).Actions is ["retry", "exclude", "ignore"], "Permanently delete left its row or reached the group row");
        Check.Require(bRows.Single(r => r.Path == "d").Actions is ["syncAgain", "keepNotSynced", "mute"] && bGroups.Single(g => g.Code == nameof(TextKey.InfoAppearedOnPc)) is { Count: 1, Actions: ["syncAgain", "keepNotSynced"] },
            "A derived reason did not list its Save actions or was not counted");
        await db.Pairs.SetPairErrorAsync(b.Id, nameof(TextKey.FailRootUnbound), default);
        bGroups = await n.List(new { pair = b.Id, view = "notices", groupBy = "reason" });
        var flat = await n.List(new { pair = b.Id, view = "notices" });
        // The pair notice is listed once, first in the flat list; in the summaries its reason counts, without an action.
        Check.Require(flat[0] is { Path: null, Count: null, Actions: [] } && flat.Skip(1).All(r => r.Path != null) && bGroups.All(g => g.Count != null && (g.Code == nameof(TextKey.FailRootUnbound) ? g is { Count: 1, Actions: null } : g.Actions!.Length != 0)),
            "The pair row listed actions, was not listed once first, or has an action in the summaries");
    }

    // Notice acts on the stored path only while the row still holds that reason and visibility.
    private static async Task NoticeGuard()
    {
        await using var n = await Listed.Open(); var (_, api, db, a, b) = n;
        var top = new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailLocalInUse) };
        Check.Require((await n.Retry(b.Id, new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailNameForbidden) })).Status == ApiResult.Absent &&
            !Due(db, b.Id, "A:"), "A Retry for another reason changed the row");
        Check.Require((await n.Retry(b.Id, top)).Status == ApiResult.Ok && Due(db, b.Id, "A:"), "A top-level stored path was not retried");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok, "A top-level stored path was not ignored");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = true, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Absent &&
            (await n.Retry(b.Id, top)).Status == ApiResult.Absent, "An action for a visible notice acted on an ignored row");
        Check.Require((await api.Call("item.setIgnored", new { pair = b.Id, path = "A:", ignored = false, notice = nameof(TextKey.FailLocalInUse) })).Status == ApiResult.Ok &&
            (await n.List(new { pair = b.Id, view = "notices" })).Any(r => r.Path == "A:"), "A top-level stored path was not restored");
        Check.Require((await api.Call("item.retry", new { pair = b.Id, path = "A:" })).Status == ApiResult.Invalid &&
            (await n.Retry(a.Id, new { pair = a.Id, path = "a/1" })).Status == ApiResult.Ok, "A call without Notice changed meaning");
    }

    private static async Task MuteItems()
    {
        await using var n = await Listed.Open(); var (f, api, db, a, b) = n;
        var marker = nameof(TextKey.MutedItem);
        var folderPair = await f.AddPaused("Folder");
        await NoticeRenameChecks.Seed(db,folderPair,[("Folder",nameof(TextKey.FailLocalInUse),true),("Folder/child",nameof(TextKey.FailLocalInUse),false)]);
        var folderRows = await n.List(new ItemList(folderPair.Id,ItemList.Notices));
        Check.Require(folderRows is [{IsFolder:true},{IsFolder:false}] && await db.Pairs.IgnoreAsync(folderPair.Id,"Folder",default,mute:true) &&
            (await n.List(new ItemList(folderPair.Id,ItemList.Notices))) is [{Path:"Folder/child"}],"Folder action changed a descendant or lost its kind");
        var alreadyIgnored = new SetIgnored(a.Id,"c/5",false,Mute:true);
        Check.Require((await api.Call("item.setIgnored",alreadyIgnored)).IsOk() &&
            (await n.List(new ItemList(a.Id,ItemList.Ignored))) is [{Code:nameof(TextKey.MutedItem)}] &&
            (await api.Call("item.setIgnored",alreadyIgnored with {Mute=false,Notice=marker})).IsOk() &&
            (await n.List(new ItemList(a.Id,ItemList.Ignored))) is [{Code:nameof(TextKey.FailLocalInUse)}],"Restore erased a separate ordinary Ignore");
        Check.Require((await api.Call("item.setIgnored",alreadyIgnored with {Path="x/4"})).IsOk() &&
            (await n.List(new ItemList(a.Id,ItemList.Ignored,Search:"X"))) is [{Path:"x/4",Code:nameof(TextKey.MutedItem)}] &&
            (await api.Call("item.setIgnored",alreadyIgnored with {Path="x/4",Mute=false,Notice=marker})).IsOk(),"Scope hid an item's Restore");
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        Check.Require((await n.Retry(b.Id, new { pair = b.Id, path = "A:", notice = nameof(TextKey.FailLocalInUse) })).IsOk(), "Setup: the row was not due");
        var mute = new SetIgnored(b.Id, "a:", false, "stale", Mute:true);
        Check.Require((await api.Call("item.setIgnored", mute)).IsOk() && (await api.Call("item.setIgnored", mute)).IsOk() &&
            (await api.Call("item.setIgnored", mute with {Path="missing"})).Status == ApiResult.Absent && Due(db,b.Id,"A:"), "Mute depended on the issue or changed retry");
        Check.Require(RunLogChecks.ProcessLines(f.Folder.FullName).Count(line=>line.Contains("mute "+b.Id) && line.Contains("a:") && line.EndsWith("\tok",StringComparison.Ordinal))==2,
            "Mute did not log its own action, pair, path and result once per call");
        Check.Require((await api.Call("item.setIgnored",mute with {Path="d"})).IsOk() &&
            (await n.List(new ItemList(b.Id,ItemList.Ignored,GroupBy:ItemList.ByReason))) is [{Count:2, Text:"Always ignored", Actions:["restore"]}], "Mute summary");
        var request = new ItemList(b.Id,ItemList.Ignored,GroupBy:ItemList.ByReason,Group:marker);
        Check.Require((await n.List(request with {After=PathNames.Key("a:"),Search="D"})) is [{Path:"d", Attempts:null, NextRetryMs:null, Version:null, Detail:null}] &&
            (await n.List(request with {View=ItemList.Notices})).Length==0 && (await n.List(request with {Pair=a.Id})).Length==0, "Marker escaped its pair, cursor or view");
        Check.Require(ApiExchange.Required<NoticeActionResult>(await api.Call("item.setIgnored",request)).Counts[NoticeActionResult.Done]==2 &&
            (await n.List(request)).Length==0 && (await n.List(new ItemList(b.Id,ItemList.Notices))).Any(r=>r.Path=="d"), "Restore all missed the derived item");
    }

    // The notice of the pair itself is in the summary by reason and in its reason's list, as the bell counts it, and never in a group preview.
    private static async Task PairNotice()
    {
        await using var n = await Listed.Open(); var (f, api, db, a, _) = n;
        const string own = nameof(TextKey.FailRootChanged), shared = nameof(TextKey.FailLocalInUse);
        var summary = new ItemList(a.Id, ItemList.Notices, GroupBy: ItemList.ByReason);
        async Task<long> Count(string reason) => (await n.List(summary)).SingleOrDefault(g => g.Code == reason)?.Count ?? 0;
        var before = await Count(shared);
        await db.Pairs.SetPairErrorAsync(a.Id, own, default);
        Check.Require((await n.List(summary)).Single(g => g.Code == own) is { Count: 1, Actions: null }
            && ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(a.Id))).Notices == (await n.List(summary)).Sum(g => g.Count),
            "The summary by reason left out the pair's own notice");
        Check.Require((await n.List(summary with { Group = own })) is [{ Path: null, Code: own, Count: null }]
            && (await n.List(summary with { Search = "a" })).All(g => g.Code != own)
            && (await n.List(summary with { View = ItemList.Ignored })).All(g => g.Code != own), "The pair's own notice was not listed once, by its reason only");
        await db.Pairs.SetPairErrorAsync(a.Id, shared, default);
        var rows = await n.List(summary with { Group = shared });
        Check.Require(await Count(shared) == before + 1 && rows.Length == before + 1 && rows[0].Path == null && rows.Skip(1).All(r => r.Path != null),
            "A reason the pair shares with items lost one of them");
        var preview = await api.Call("pair.setExclusion", new SetExclusion(a.Id, [], true, ItemList.ByReason, shared, FolderStateChange.NotSynced));
        Check.Require(preview.IsOk(), $"A group preview took the pair's own notice for an item: {preview.Status} {preview.Reason}");
    }

    private static async Task Batches()
    {
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new(cloud));
        await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        var pair = await f.AddPaused("Batches"); var db = f.Host.Store!; var size = f.Host.Settings.StoragePageSize;
        const string reason = nameof(TextKey.FailLocalInUse), last = "\U00010000", boundary = "\uE000match/i\u0307";
        await NoticeRenameChecks.Seed(db, pair, [.. Enumerable.Range(1, size - 1).Select(i => ("match/" + i, (string?)reason, false)),
            (boundary, reason, false), (last, reason, false), ("excluded/file", reason, false), ("other", nameof(TextKey.FailNameForbidden), false)]);
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { Exclusions = [new("excluded")] }, default);
        await db.Pairs.SetPairErrorAsync(pair.Id, reason, default);
        var query = new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: reason);
        var generation = f.Host.Changes.Generation; var providers = f.Providers;
        async Task<NoticeActionResult> Apply(string method, ItemList page, int matches)
        {
            var result = ApiExchange.Required<NoticeActionResult>(await api.Call(method, page));
            Check.Require(result.Counts.GetValueOrDefault(NoticeActionResult.Done) == matches && result.Counts.Values.Sum() == matches &&
                result.FirstNotDone == null && f.Host.Changes.Generation == ++generation, "Wrong outcomes or not one publication per accepted notice page");
            return result;
        }
        // Retry needs the running pair, which announces changes of its own.
        async Task<NoticeActionResult> Retried(ItemList page, int matches)
        {
            var result = ApiExchange.Required<NoticeActionResult>(await probe!.BeforeFirstTurn(f, pair.Id, () => api.Call("item.retry", page)));
            generation = f.Host.Changes.Generation;
            Check.Require(result.Counts.GetValueOrDefault(NoticeActionResult.Done) == matches && result.Counts.Values.Sum() == matches && result.FirstNotDone == null, "Wrong outcomes of a Retry page");
            return result;
        }
        foreach (var invalid in new[] { "i\u0307", "BAD//PATH" })
            Check.Require((await api.Call("item.retry", query with { After = invalid })).Status == ApiResult.Invalid, "Accepted an invalid notice cursor");
        var first = await Retried(query, size);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, size + 1, default).Batch.Rows;
        Check.Require(first.Next == PathNames.Key(boundary) && due.Count == size && due.Any(r => r.Path == boundary) && due.All(r => r.Path != last),
            "Retry consumed its lookahead or returned the wrong key");
        Check.Require((await Retried(query with { After = first.Next }, 1)).Next == null &&
            DueBatch.Read(db, pair.Id, long.MaxValue - 1, size + 1, default).Batch.Rows.Count == size + 1, "Retry repeated visible rows or used UTF-16 cursor order");
        var exact = query with { Search = "MATCH" };
        var commits = 0;
        await TraceOpened(sql => { if (sql.StartsWith("COMMIT", StringComparison.OrdinalIgnoreCase)) commits++; }, async () => {
            Check.Require((await Apply("item.setIgnored", exact, size)).Next == null && commits == 1, "Exact page needed another request or wrote more than once");
            Check.Require((await Apply("item.setIgnored", exact, 0)).Next == null && commits == 1, "Empty page committed or had a continuation");
        });
        Check.Require(db.Pairs.VisibleNotice(pair.Id, last) != null && db.Pairs.VisibleNotice(pair.Id, "other") != null &&
            db.Pairs.VisibleNotice(pair.Id, "excluded/file") != null && db.Pairs.Find(pair.Id)!.LastError == reason, "Batch crossed its search, reason, exclusion or item boundary");
        await Apply("item.setIgnored", exact with { View = ItemList.Ignored }, size);
        var hidden = await Apply("item.setIgnored", query, size);
        Check.Require(hidden.Next == first.Next && (await Apply("item.setIgnored", query with { After = hidden.Next }, 1)).Next == null &&
            db.Pairs.VisibleNotice(pair.Id, last) == null && f.Providers == providers && f.Host.Loop(pair.Id) == null, "Hide skipped a row, contacted a provider or launched a runner");
    }

    private static async Task IndexPlans()
    {
        await using var n = await Listed.Open(); var (_, _, db, a, _) = n;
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

    private static bool Due(Db db, string pair, string path) =>
        DueBatch.Read(db, pair, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 100, default).Batch.Rows.Any(r => r.Path == path);
}
