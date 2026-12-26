using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>Notice state actions: one Preview, one Confirm of the previewed rows, admitted only while each row still holds its notice.</summary>
internal static class NoticeStateActionChecks
{
    private const string InUse = nameof(TextKey.FailLocalInUse), Names = nameof(TextKey.FailNameForbidden);

    public static Task Run() => Check.All(
        new(nameof(DeleteOffer), DeleteOffer),
        new(nameof(ClearedNotice), ClearedNotice),
        new(nameof(HiddenNotice), HiddenNotice),
        new(nameof(DropboxOnly), DropboxOnly),
        new(nameof(StaleOutcome), StaleOutcome),
        new(nameof(ReplacedNotice), ReplacedNotice),
        new(nameof(DerivedNotice), DerivedNotice));

    // One paused pair and the exclusion call the clients send, over the wire frame.
    private sealed class Save(HostContractChecks.Fixture host, PairDef pair) : IAsyncDisposable
    {
        private readonly HostApi api = new(host.Host, host.Commands);
        internal string Id => pair.Id;
        internal Db Db => host.Host.Store!;
        internal IReadOnlyList<Exclusion> Exclusions => Db.Pairs.Find(Id)!.Rules.Exclusions;

        internal static async Task<Save> Open()
        {
            var f = new HostContractChecks.Fixture();
            await f.Start();
            return new(f, await f.AddPaused("A"));
        }

        internal Task Seed((string Path, string? Note, bool Folder)[] rows, params string[] onPc) => NoticeRenameChecks.Seed(Db, pair, rows, onPc);
        internal ItemRow Row(string path) => Db.Pairs.Find(Id, PathNames.Key(path))!;
        internal Task Note(ItemRow row, string? note) => Db.Base.RecordAsync(Id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, note, long.MaxValue)], default);
        internal Task<ApiResult> Send(string method, object input) => api.Call(ApiWire.CallFrame(method, input, api.instance), default);
        internal Task<ApiResult> Call(object input) => Send("pair.setExclusion", input);

        internal async Task<FolderStateOutcome[]> Preview(object input)
        {
            var reply = await Call(input);
            return reply.Value is Page<FolderStateOutcome> { Next: null } page ? [.. page.Items] : throw new InvalidDataException("Preview did not reply one page of outcome rows: " + reply.Status + " " + reply.Reason);
        }

        internal async Task<NoticeActionResult> Confirm(object input) =>
            (await Call(input)).Value as NoticeActionResult ?? throw new InvalidDataException("Confirm did not reply a notice action result");

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    private static Task DeleteOffer()
    {
        var delete = NoticeOffer.DeleteRefusedVersion;
        var refusal = new ItemInfo("file", Actions: [delete], Version: "");
        Check.Require(!NoticeOffer.Row(refusal, false, delete) && !NoticeOffer.Row(refusal with { Version = null }, false, delete)
            && !NoticeOffer.Row(refusal with { Version = "v", Path = "" }, false, delete), "Delete requires both a path and a version");
        return Task.CompletedTask;
    }

    // The preview shows A and B; A's notice clears and C starts failing; Confirm changes B only and counts A as changed.
    private static async Task ClearedNotice()
    {
        await using var s = await Save.Open();
        await s.Seed([("a", InUse, false), ("b", InUse, false)]);
        var shown = await s.Preview(new { id = s.Id, rows = Array.Empty<object>(), preview = true, groupBy = "reason", group = InUse, state = "both" });
        Check.Require(shown.Select(o => (o.Path, o.Outcome)).SequenceEqual([("a", FolderStateOutcome.StopSync), ("b", FolderStateOutcome.StopSync)]), "The whole-group preview did not show each row's outcome");
        Check.Require(s.Exclusions.Count == 0, "Preview wrote a rule");
        await s.Note(s.Row("a"), null);
        Check.Require(s.Row("a").LastError == null, "Setup: A's notice did not clear");
        await s.Seed([("c", InUse, false)]);
        Check.Require(await s.Db.Pairs.IgnoreAsync(s.Id, "b", default, mute: true), "Mute after state preview");
        var done = await s.Confirm(new { id = s.Id, rows = shown.Select(o => new { path = o.Path, state = "both", notice = InUse, outcome = o.Outcome }) });
        Check.Require(done.Counts.OrderBy(c => c.Key).SequenceEqual([new(NoticeActionResult.Changed, 1L), new(NoticeActionResult.Done, 1L)]) && done.FirstNotDone == NoticeActionResult.Changed,
            "Confirm did not count B done and A changed");
        Check.Require(s.Exclusions.Select(e => e.Path).SequenceEqual(["b"]), "Confirm changed a row other than B");
        Check.Require(s.Row("c").LastError == InUse, "Confirm touched C");
    }

    private static async Task HiddenNotice()
    {
        await using var s = await Save.Open();
        await s.Seed([("sibling", InUse, false), ("c", InUse, false)]);
        var shown = await s.Preview(new { id = s.Id, rows = new[] { "sibling", "c" }.Select(path => new { path, state = "both", notice = InUse }), preview = true });
        Check.Require(shown.Select(o => o.Outcome).SequenceEqual([FolderStateOutcome.StopSync, FolderStateOutcome.StopSync]), "Preview did not offer the visible notice");
        Check.Require((await s.Send("item.setIgnored", new { pair = s.Id, path = "c", ignored = true, notice = InUse })).Status == ApiResult.Ok
            && s.Db.Pairs.VisibleNotice(s.Id, "c") == null && s.Row("c").LastError == InUse, "Ignore must hide the notice without clearing its reason");
        var ignored = await s.Confirm(new { id = s.Id, rows = shown.Select(o => new { path = o.Path, state = "both", notice = InUse, outcome = o.Outcome }) });
        Check.Require(ignored.Counts[NoticeActionResult.Changed] == 1 && ignored.Counts[NoticeActionResult.Done] == 1
            && s.Exclusions.Select(e => e.Path).SequenceEqual(["sibling"]), "Confirm excluded an item after its notice was hidden");
    }

    // Keep in Dropbox only is stored for an item that has no PC side and refused for one that has. A paused pair cannot prove that nothing
    // waits, so the rule and the end of the notice come when it runs again.
    private static async Task DropboxOnly()
    {
        await using var s = await Save.Open();
        await s.Seed([("n", Names, false), ("A:", Names, false), ("m", Names, false)], onPc: "m");
        var kept = await s.Preview(new { id = s.Id, rows = new[] { "n", "A:", "m" }.Select(p => new { path = p, state = "dropbox", notice = Names }), preview = true });
        Check.Require(kept.Select(o => (o.Path, o.Outcome, o.Files, o.Bytes)).SequenceEqual([("n", FolderStateOutcome.None, null, null), ("A:", FolderStateOutcome.None, null, null), ("m", NoticeActionResult.OnPc, null, null)]),
            "Preview gave a number for a file that only becomes Dropbox only, or did not refuse the row with a PC side");
        var done = await s.Confirm(new { id = s.Id, rows = kept.Select(row => new { path = row.Path, state = "dropbox", notice = Names, outcome = row.Outcome }) });
        Check.Require(done.Counts[NoticeActionResult.Done] == 2 && done.Counts[NoticeActionResult.OnPc] == 1 && done.FirstNotDone == NoticeActionResult.OnPc,
            "Confirm did not keep two rows in Dropbox only and refuse the one on this PC");
        var rules = s.Db.Pairs.Find(s.Id)!.Rules;
        Check.Require(rules.Exclusions.Count == 0 && rules.Shown.Select(e => (e.Path, e.Kept)).SequenceEqual([("n", Kept.Remote), ("A:", Kept.Remote)]) && rules.Removals.All(r => !r.Started),
            "Keep in Dropbox only was not stored for the start, or changed the row on this PC");
        var left = new List<string?>();
        await foreach (var n in s.Db.Notices.NoticesAsync(s.Id, default)) left.Add(n.Path);
        Check.Require(left.ToHashSet().SetEquals(["n", "A:", "m"]), "The Save hid a notice of an item it has not settled yet: " + string.Join(",", left));
        async Task<(string, string, long?)> Again(string path, string? state) => (await s.Call(new { id = s.Id, rows = new[] { new { path, state } }, preview = true })).Value is FolderStates { Rows: [var o] } ? (o.State, o.Outcome, o.Files) : default;
        Check.Require(await Again("n", null) == (FolderStateChange.DropboxOnly, FolderStateOutcome.None, null) && await Again("n", "both") == (FolderStateChange.NotSynced, FolderStateOutcome.StopSync, null)
            && await Again("m", "dropbox") == (FolderStateChange.DropboxOnly, FolderStateOutcome.RemovePc, 1L),
            "A file that stays Dropbox only, or is left out from there, got a number, or a removal from this PC did not count the PC");
        // Only Dropbox has n and only this PC has m, so a number of the wrong side is 0.
        await s.Db.Pairs.SetRulesAsync(s.Id, r => r with { Exclusions = [new("n")], Removals = [] }, default);
        Check.Require(await Again("n", "synced") == (FolderStateChange.Synced, FolderStateOutcome.SyncAgain, null) && await Again("n", "pc") == (FolderStateChange.PcOnly, FolderStateOutcome.RemoveDropbox, 1L),
            "A file that syncs again got a number, or a removal from Dropbox did not count Dropbox");
        await s.Db.Pairs.SetRulesAsync(s.Id, r => r with { Exclusions = [new("n", Kept.Remote), new("m", Kept.Local)] }, default);
        Check.Require(await Again("n", "synced") == (FolderStateChange.Synced, FolderStateOutcome.CopyToPc, 1L) && await Again("m", "synced") == (FolderStateChange.Synced, FolderStateOutcome.CopyToDropbox, 1L),
            "A copy did not count the side that it reads");
    }

    // A row whose planned outcome is not the previewed one is skipped and counted; the reply holds no rules and does not grow with the rows.
    private static async Task StaleOutcome()
    {
        await using var s = await Save.Open();
        await s.Seed([("x", InUse, false), ("y", InUse, false), ("z", InUse, false)]);
        Task<ApiResult> Stale(params string[] paths) => s.Call(new { id = s.Id, rows = paths.Select(p => new { path = p, state = "both", notice = InUse, outcome = FolderStateOutcome.RemovePc }) });
        var one = await Stale("x");
        Check.Require(one.Value is NoticeActionResult r && r.FirstNotDone == NoticeActionResult.Changed && r.Counts.Single().Value == 1 && s.Exclusions.Count == 0,
            "A row with another planned outcome was saved");
        var three = await Stale("x", "y", "z");
        int Size(ApiResult reply) => ApiWire.Frame(PipeFrame.Result, reply).Length;
        Check.Require(Size(one) == Size(three) && !JsonSerializer.Serialize(three.Value, ApiWire.Json).Contains("rules", StringComparison.OrdinalIgnoreCase),
            "The Confirm reply carried the rules or grew with the rows");
        var tree = await s.Call(new { id = s.Id, rows = new[] { new { path = "x", state = "both" } } });
        Check.Require(tree.Value is FolderStates { Rules.Exclusions.Count: 1 }, "A tree Save without Notice did not reply its folder states with the rules");
        Check.Require((await s.Call(new { id = s.Id, rows = new[] { new { path = "y", state = "both", notice = InUse } } })).Status == ApiResult.Invalid,
            "A Confirm without the previewed outcome was accepted");
    }

    // A notice row never offers or accepts Only on this PC, so a stale Confirm cannot download before its notice is checked.
    private static async Task ReplacedNotice()
    {
        await using var s = await Save.Open();
        await s.Seed([("z", InUse, false)]);
        var offered = await s.Preview(new { id = s.Id, rows = new[] { new { path = "z", state = "both", notice = InUse } }, preview = true });
        Check.Require(!offered.Single().Reachable.Contains(FolderStateChange.PcOnly), "The notice row offered Only on this PC");
        Check.Require((await s.Call(new { id = s.Id, rows = new[] { new { path = "z", state = "pc", notice = InUse, outcome = FolderStateOutcome.RemoveDropbox } } })).Status == ApiResult.Invalid
            && s.Exclusions.Count == 0, "A notice Confirm of Only on this PC was accepted");
        await s.Note(s.Row("z"), Names);
        var replaced = await s.Confirm(new { id = s.Id, rows = new[] { new { path = "z", state = "both", notice = InUse, outcome = offered.Single().Outcome } } });
        Check.Require(replaced.FirstNotDone == NoticeActionResult.Changed && s.Row("z").LastError == Names, "Confirm acted on a different notice at the previewed path");
    }

    private static async Task DerivedNotice()
    {
        await using var s = await Save.Open();
        await s.Seed([("d", null, false)], onPc: "d");
        await s.Db.Pairs.SetRulesAsync(s.Id, r => r with { Exclusions = [new("d", Kept.Remote)] }, default);
        object Row(string notice, string? outcome) => new { path = "d", state = "both", notice, outcome };
        var appeared = nameof(TextKey.InfoAppearedOnPc);
        var shown = (await s.Preview(new { id = s.Id, rows = new[] { new { path = "d", state = "both", notice = appeared } }, preview = true })).Single();
        var wrong = await s.Confirm(new { id = s.Id, rows = new[] { Row(nameof(TextKey.InfoAppearedInDropbox), shown.Outcome) } });
        Check.Require(wrong.FirstNotDone == NoticeActionResult.Changed && s.Exclusions.Single().Kept == Kept.Remote,
            "Confirm admitted an appearance on the opposite side");
        var accepted = await s.Confirm(new { id = s.Id, rows = new[] { Row(appeared, shown.Outcome) } });
        Check.Require(accepted.Counts[NoticeActionResult.Done] == 1 && s.Exclusions.Single().Kept == Kept.Both,
            "Confirm lost a derived appearance without a stored error");
    }
}
