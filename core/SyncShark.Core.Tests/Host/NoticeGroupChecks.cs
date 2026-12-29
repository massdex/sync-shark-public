using System.Text.Json;
using Microsoft.Data.Sqlite;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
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
        new(nameof(AccountReport), AccountReport),
        new(nameof(ReportDuringChange), ReportDuringChange),
        new(nameof(CancelledListing), CancelledListing),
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

    // The report counts and shows what the listing shows, with one page for all pairs of the account together.
    private static async Task AccountReport()
    {
        await using var n = await Listed.Open(); var (f, api, db, _, b) = n;
        var away = await f.AddPaused("Away", "other");
        await NoticeRenameChecks.Seed(db, away, [("theirs", nameof(TextKey.FailLocalInUse), false)]);
        var quiet = await f.AddPaused("Quiet", id: "0000");
        await db.Pairs.SetPairErrorAsync(b.Id, nameof(TextKey.FailRootUnbound), default);
        await db.Pairs.IgnoreAsync(b.Id, "u", default, mute: true);
        var pairs = (await db.Pairs.ListAsync(default)).Where(pair => pair.ConnectionId == "account").OrderBy(pair => pair.Id, StringComparer.Ordinal).ToArray();
        List<(string Pair, string? Path, string Code)> listed = [];
        foreach (var pair in pairs) listed.AddRange((await n.List(new { pair = pair.Id, view = "notices" })).Select(row => (pair.Id, row.Path, row.Code!)));
        Check.Require(pairs.Length == 3 && listed.Count == 8 && listed.Contains((b.Id, "d", nameof(TextKey.InfoAppearedOnPc))), "Setup: " + string.Join(", ", listed));
        for (var limit = 0; limit <= listed.Count + 1; limit++)
        {
            var report = db.Notices.Report("account", limit, default);
            Check.Require(report.Select(row => row.Pair.Id).SequenceEqual(pairs.Select(pair => pair.Id)) && report[0].Pair.Id == quiet.Id, "The report does not hold the account's pairs in the order of their IDs");
            Check.Require(report.SelectMany(row => row.First.Select(notice => (notice.PairId, notice.Path, notice.Error))).SequenceEqual(listed.Take(limit)), $"The first {limit} notices are not those of the listing");
            foreach (var row in report)
                Check.Require(row.Total == ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(row.Pair.Id))).Notices, $"{row.Pair.Name} has {row.Total} open notices with a limit of {limit}");
        }
        await db.Pairs.SetPairErrorAsync(quiet.Id, nameof(TextKey.LocalRootMissing) + "\t" + quiet.LocalRoot, default);
        Check.Require(db.Notices.Report("account", 1, default)[0] is { Total: 1, First: [{ Path: null, Error: nameof(TextKey.LocalRootMissing) }] }, "The only notice of a pair, its own, is not in the report");
        Check.Require(db.Notices.Report("nobody", 1, default).Count == 0, "An account without pairs has some");
    }

    // A pair gets a new name and moves to another account after the report has read the pairs and before it reads the notices.
    private static async Task ReportDuringChange()
    {
        await using var n = await Listed.Open(); var (_, _, db, a, b) = n;
        var last = db.Pairs.Find(string.CompareOrdinal(a.Id, b.Id) > 0 ? a.Id : b.Id)!;
        static string Text(IReadOnlyList<(PairDef Pair, long Total, IReadOnlyList<Notice> First)> report) =>
            string.Join("; ", report.Select(row => $"{row.Pair.Id} {row.Pair.Name} {row.Total}: {string.Join(", ", row.First.Select(notice => notice.Path + " " + notice.Error))}"));
        var before = Text(db.Notices.Report("account", 100, default));
        var moved = false; var during = "";
        await TraceOpened(sql =>
        {
            if (moved || !sql.Contains(" FROM notice ", StringComparison.Ordinal)) return;
            moved = true;
            var target = last with { Name = "Moved", ConnectionId = "other", Rules = last.Rules with { Exclusions = [] } };
            db.Pairs.AcceptRootsAsync(target, last.Roots!, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), default).GetAwaiter().GetResult();
        }, () => { during = Text(db.Notices.Report("account", 100, default)); return Task.CompletedTask; });
        Check.Require(moved && during == before, $"The report mixed two states: {during} instead of {before}");
        Check.Require(!Text(db.Notices.Report("account", 100, default)).Contains(last.Id) && Text(db.Notices.Report("other", 100, default)) == last.Id + " Moved 0: ", "The moved pair took something of its old account along");
    }

    // A cancelled listing ends before its statement runs and at each step of the reading, the last one included, also when no notice is stored.
    private static async Task CancelledListing()
    {
        await using var n = await Listed.Open(); var (f, _, db, a, _) = n;
        var empty = await f.AddPaused("Empty", "other");
        var derived = await f.AddPaused("Derived");
        await NoticeRenameChecks.Seed(db, derived, [("d", null, false)], "d");
        await db.Pairs.SetRulesAsync(derived.Id, r => r with { Exclusions = [new("d", Kept.Remote)] }, default);
        Check.Require(await db.Notices.NoticesAsync(derived.Id, default).ToArrayAsync() is [{ Path: "d" }] && !await db.Notices.NoticesAsync(empty.Id, default).AnyAsync(), "Setup: the pairs without a stored notice list something else");
        // Cancelled before the listing starts for a negative number, when its statement starts for zero, else after that many notices.
        async Task Ends(string what, int after, Func<CancellationToken, Action, Task> read)
        {
            using var stop = new CancellationTokenSource();
            if (after < 0) stop.Cancel();
            int seen = 0, statements = 0; var ended = false;
            await TraceOpened(sql =>
            {
                if (!sql.Contains(" FROM notice ", StringComparison.Ordinal)) return;
                statements++;
                if (after == 0) stop.Cancel();
            }, async () =>
            {
                try { await read(stop.Token, () => { if (++seen == after) stop.Cancel(); }); }
                catch (OperationCanceledException) { ended = true; }
            });
            Check.Require(ended && seen == Math.Max(after, 0) && statements == (after < 0 ? 0 : 1), $"{what}, cancelled at {after}: {(ended ? "ended" : "went on")} after {seen} notices and {statements} statements");
        }
        foreach (var (pair, stored) in new[] { (empty, 0), (derived, 0), (a, 4) })
            for (var after = -1; after <= stored; after++)
            {
                await Ends(pair.Name, after, async (ct, row) => { await foreach (var _ in db.Notices.NoticesAsync(pair.Id, ct)) row(); });
                await Ends(pair.Name + " by its enumeration", after, async (ct, row) => { await foreach (var _ in db.Notices.NoticesAsync(pair.Id, default).WithCancellation(ct)) row(); });
            }
        await Ends("The report", 0, (ct, _) => { db.Notices.Report("other", 1, ct); return Task.CompletedTask; });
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
        // Retry needs the running pair, whose start and pause announce changes of their own.
        async Task<NoticeActionResult> Retried(ItemList page, int matches)
        {
            var result = await probe!.BeforeFirstTurn(f, pair.Id, () => { generation = f.Host.Changes.Generation; return Apply("item.retry", page, matches); }, started: true);
            generation = f.Host.Changes.Generation;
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
            var steps = Harness.SqlTrace.Plan(plan);
            Check.Require(steps.Any(s=>s.Contains("INDEX item_notice_reason (pair_id=? AND ignored=?", StringComparison.Ordinal)) &&
                steps.Any(s=>s.Contains("INDEX item_notices_muted (pair_id=?", StringComparison.Ordinal)), key + " lost an index seek: " + string.Join("; ",steps));
            if (key == SqlKey.NoticeCounts)
                Check.Require(steps.Any(s=>s.Contains("SEARCH m USING COVERING INDEX item_notices_muted (pair_id=? AND key=?)", StringComparison.Ordinal)),
                    "NoticeCounts did not check muted notices through the covering key index: " + string.Join("; ",steps));
            using var program = c.Cmd(key, ("p", a.Id), ("ignored", false), ("reason", "x"), ("after", null), ("search", null));
            Check.Require(ReadsItems(program) == (key != SqlKey.NoticeCounts), key == SqlKey.NoticeCounts ? "NoticeCounts reads the notices' own rows" : key + " no longer shows what a read row looks like");
        }
    }

    // Whether the statement takes a value from a row of the item table itself, not only from its indexes. A query plan does not tell.
    private static bool ReadsItems(SqliteCommand command)
    {
        using var table = command.Connection!.CreateCommand();
        table.CommandText = "SELECT rootpage FROM sqlite_schema WHERE name='item'";
        var root = (long)table.ExecuteScalar()!;
        command.CommandText = "EXPLAIN " + command.CommandText;
        using var steps = command.ExecuteReader();
        var items = new HashSet<long>(); var reads = false;
        while (steps.Read())
        {
            var (step, cursor) = (steps.GetString(1), steps.GetInt64(2));
            if (step == "OpenRead" && steps.GetInt64(3) == root) items.Add(cursor);
            reads |= step == "Column" && items.Contains(cursor);
        }
        return reads;
    }

    private static bool Due(Db db, string pair, string path) =>
        DueBatch.Read(db, pair, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 100, default).Batch.Rows.Any(r => r.Path == path);
}
