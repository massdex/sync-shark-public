using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>Notice state actions: one Preview, one Confirm of the previewed rows, admitted only while each row still holds its notice.</summary>
internal static class NoticeStateActionChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        var instance = ((HostInfo)(await Send("host.get", new { }, null)).Value!).Instance;
        Task<ApiResult> Send(string method, object input, string? id) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input), id)), default);
        Task<ApiResult> Save(object input) => Send("pair.setExclusion", input, instance);
        async Task<FolderStateOutcome[]> Preview(object input)
        {
            var reply = await Save(input);
            return reply.Value is Page<FolderStateOutcome> { Next: null } page ? [.. page.Items] : throw new InvalidDataException("Preview did not reply one page of outcome rows: " + reply.Status + " " + reply.Reason);
        }
        async Task<NoticeActionResult> Confirm(object input) =>
            (await Save(input)).Value as NoticeActionResult ?? throw new InvalidDataException("Confirm did not reply a notice action result");
        const string inUse = nameof(TextKey.FailLocalInUse), names = nameof(TextKey.FailNameForbidden);

        var delete = NoticeOffer.DeleteRefusedVersion;
        var refusal = new ItemInfo("file", Actions: [delete], Version: "");
        Check.Require(!NoticeOffer.Row(refusal, false, delete) && !NoticeOffer.Row(refusal with { Version = null }, false, delete)
            && !NoticeOffer.Row(refusal with { Version = "v", Path = "" }, false, delete), "Delete requires both a path and a version");

        // Case 6: the preview shows A and B; A's notice clears and C starts failing; Confirm changes B only and counts A as changed.
        var a = await f.AddPaused("A");
        var db = f.Host.Store!;
        await Seed(db, a, [("a", inUse, false), ("b", inUse, false)]);
        var shown = await Preview(new { id = a.Id, rows = Array.Empty<object>(), preview = true, groupBy = "reason", group = inUse, state = "both" });
        Check.Require(shown.Select(o => (o.Path, o.Outcome)).SequenceEqual([("a", FolderStateOutcome.StopSync), ("b", FolderStateOutcome.StopSync)]), "The whole-group preview did not show each row's outcome");
        Check.Require(db.Pairs.Find(a.Id)!.Rules.Exclusions.Count == 0, "Preview wrote a rule");
        var cleared = db.Pairs.Find(a.Id, PathNames.Key("a"))!;
        await db.Base.RecordAsync(a.Id, [new(cleared, RecordKind.Failed, cleared.Local, cleared.Remote, null, null, long.MaxValue)], default);
        Check.Require(db.Pairs.Find(a.Id, PathNames.Key("a"))!.LastError == null, "Setup: A's notice did not clear");
        await Seed(db, a, [("c", inUse, false)]);
        Check.Require(await db.Pairs.IgnoreAsync(a.Id,"b",default,mute:true), "Mute after state preview");
        var done = await Confirm(new { id = a.Id, rows = shown.Select(o => new { path = o.Path, state = "both", notice = inUse, outcome = o.Outcome }) });
        Check.Require(done.Counts.OrderBy(c => c.Key).SequenceEqual([new(NoticeActionResult.Changed, 1L), new(NoticeActionResult.Done, 1L)]) && done.FirstNotDone == NoticeActionResult.Changed,
            "Confirm did not count B done and A changed");
        Check.Require(db.Pairs.Find(a.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual(["b"]), "Confirm changed a row other than B");
        Check.Require(db.Pairs.Find(a.Id, PathNames.Key("c"))!.LastError == inUse, "Confirm touched C");

        await Seed(db, a, [("sibling", inUse, false)]);
        var hidden = await Preview(new { id = a.Id, rows = new[] { "sibling", "c" }.Select(path => new { path, state = "both", notice = inUse }), preview = true });
        Check.Require(hidden.Select(o => o.Outcome).SequenceEqual([FolderStateOutcome.StopSync, FolderStateOutcome.StopSync]), "Preview did not offer the visible notice");
        Check.Require((await Send("item.setIgnored", new { pair = a.Id, path = "c", ignored = true, notice = inUse }, instance)).Status == ApiResult.Ok
            && db.Pairs.VisibleNotice(a.Id, "c") == null && db.Pairs.Find(a.Id, PathNames.Key("c"))!.LastError == inUse, "Ignore must hide the notice without clearing its reason");
        var ignored = await Confirm(new { id = a.Id, rows = hidden.Select(o => new { path = o.Path, state = "both", notice = inUse, outcome = o.Outcome }) });
        Check.Require(ignored.Counts[NoticeActionResult.Changed] == 1 && ignored.Counts[NoticeActionResult.Done] == 1
            && db.Pairs.Find(a.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual(["b", "sibling"]),
            "Confirm excluded an item after its notice was hidden");

        // Case 7: Keep in Dropbox only writes the rule with no pending removal where the item has no PC side, and refuses one with a PC side.
        var b = await f.AddPaused("B");
        await Seed(db, b, [("n", names, false), ("A:", names, false), ("m", names, true)]);
        var kept = await Preview(new { id = b.Id, rows = new[] { "n", "A:", "m" }.Select(p => new { path = p, state = "dropbox", notice = names }), preview = true });
        Check.Require(kept.Select(o => (o.Path,o.Outcome)).SequenceEqual([("n",FolderStateOutcome.None), ("A:",FolderStateOutcome.None), ("m",NoticeActionResult.OnPc)]), "Preview did not refuse the row with a PC side");
        var keptDone = await Confirm(new { id = b.Id, rows = kept.Select(row => new { path = row.Path, state = "dropbox", notice = names, outcome = row.Outcome }) });
        Check.Require(keptDone.Counts[NoticeActionResult.Done] == 2 && keptDone.Counts[NoticeActionResult.OnPc] == 1 && keptDone.FirstNotDone == NoticeActionResult.OnPc,
            "Confirm did not keep two rows in Dropbox only and refuse the one on this PC");
        var rules = db.Pairs.Find(b.Id)!.Rules;
        Check.Require(rules.Exclusions.Select(e => (e.Path, e.Kept)).SequenceEqual([("n", Kept.Remote), ("A:", Kept.Remote)]) && rules.Removals.Count == 0,
            "Keep in Dropbox only did not write the rule without a removal, or changed the row on this PC");
        var left = new List<string?>();
        await foreach (var n in db.Pairs.NoticesAsync(b.Id, default)) left.Add(n.Path);
        Check.Require(left.SequenceEqual(["m"]), "The Save did not remove the kept notices: " + string.Join(",", left));

        // Case 8: a row whose planned outcome is not the previewed one is skipped and counted; the reply holds no rules and does not grow with the rows.
        var c = await f.AddPaused("C");
        await Seed(db, c, [("x", inUse, false), ("y", inUse, false), ("z", inUse, false)]);
        async Task<ApiResult> Stale(params string[] paths) => await Save(new { id = c.Id, rows = paths.Select(p => new { path = p, state = "both", notice = inUse, outcome = FolderStateOutcome.RemovePc }) });
        var one = await Stale("x");
        Check.Require(one.Value is NoticeActionResult r && r.FirstNotDone == NoticeActionResult.Changed && r.Counts.Single().Value == 1 && db.Pairs.Find(c.Id)!.Rules.Exclusions.Count == 0,
            "A row with another planned outcome was saved");
        var three = await Stale("x", "y", "z");
        int Size(ApiResult reply) => ApiWire.Frame(PipeFrame.Result, reply).Length;
        Check.Require(Size(one) == Size(three) && !JsonSerializer.Serialize(three.Value, ApiWire.Json).Contains("rules", StringComparison.OrdinalIgnoreCase),
            "The Confirm reply carried the rules or grew with the rows");
        var tree = await Save(new { id = c.Id, rows = new[] { new { path = "x", state = "both" } } });
        Check.Require(tree.Value is FolderStates { Rules.Exclusions.Count: 1 }, "A tree Save without Notice did not reply its folder states with the rules");
        Check.Require((await Save(new { id = c.Id, rows = new[] { new { path = "y", state = "both", notice = inUse } } })).Status == ApiResult.Invalid,
            "A Confirm without the previewed outcome was accepted");

        // Case 9: a notice row never offers or accepts Only on this PC, so a stale Confirm cannot download before its notice is checked.
        var offered = await Preview(new { id = c.Id, rows = new[] { new { path = "z", state = "both", notice = inUse } }, preview = true });
        Check.Require(!offered.Single().Reachable.Contains(FolderStateChange.PcOnly), "The notice row offered Only on this PC");
        Check.Require((await Save(new { id = c.Id, rows = new[] { new { path = "z", state = "pc", notice = inUse, outcome = FolderStateOutcome.RemoveDropbox } } })).Status == ApiResult.Invalid
            && !db.Pairs.Find(c.Id)!.Rules.Exclusions.Any(e => e.Path == "z"), "A notice Confirm of Only on this PC was accepted");

        var z = db.Pairs.Find(c.Id, PathNames.Key("z"))!;
        await db.Base.RecordAsync(c.Id, [new(z, RecordKind.Failed, z.Local, z.Remote, null, names, long.MaxValue)], default);
        var replaced = await Confirm(new { id = c.Id, rows = new[] { new { path = "z", state = "both", notice = inUse, outcome = offered.Single().Outcome } } });
        Check.Require(replaced.FirstNotDone == NoticeActionResult.Changed && db.Pairs.Find(c.Id, z.Key)!.LastError == names,
            "Confirm acted on a different notice at the previewed path");

        var d = await f.AddPaused("D");
        await db.Observed.ApplyLocalAsync(d.Id, [new("d", new(false, 1, 1, 1))], null, default);
        await db.Pairs.SetRulesAsync(d.Id, r => r with { Exclusions = [new("d", Kept.Remote)] }, default);
        const string appeared = nameof(TextKey.InfoAppearedOnPc);
        var appearance = await Preview(new { id = d.Id, rows = new[] { new { path = "d", state = "both", notice = appeared } }, preview = true });
        var wrong = await Confirm(new { id = d.Id, rows = new[] { new { path = "d", state = "both", notice = nameof(TextKey.InfoAppearedInDropbox), outcome = appearance.Single().Outcome } } });
        Check.Require(wrong.FirstNotDone == NoticeActionResult.Changed && db.Pairs.Find(d.Id)!.Rules.Exclusions.Single().Kept == Kept.Remote,
            "Confirm admitted an appearance on the opposite side");
        var accepted = await Confirm(new { id = d.Id, rows = new[] { new { path = "d", state = "both", notice = appeared, outcome = appearance.Single().Outcome } } });
        Check.Require(accepted.Counts[NoticeActionResult.Done] == 1 && db.Pairs.Find(d.Id)!.Rules.Exclusions.Single().Kept == Kept.Both,
            "Confirm lost a derived appearance without a stored error");
    }

    // Each row is observed on one side, then given its note and left waiting for observation.
    private static async Task Seed(Db db, PairDef pair, (string Path, string Note, bool Local)[] rows)
    {
        await db.Observed.ApplyRemoteAsync(pair.Id, [.. rows.Where(r => !r.Local).Select(r => new RemoteSeen(r.Path, new(false, "id:" + r.Path, "rev", "hash", 1, 1)))], null, default);
        await db.Observed.ApplyLocalAsync(pair.Id, [.. rows.Where(r => r.Local).Select((r, i) => new LocalSeen(r.Path, new(false, i + 1, 1, 1)))], null, default);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, 100, default).Batch.Rows.Where(row => rows.Any(r => r.Path == row.Path));
        await db.Base.RecordAsync(pair.Id, [.. due.Select(row => new Recorded(row, RecordKind.Failed, row.Local, row.Remote, null, rows.Single(r => r.Path == row.Path).Note, long.MaxValue))], default);
    }
}
