using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Core.Tests.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Engine-level exclusion scenarios through the real host, pair loop, PC journal and fake Dropbox:
/// blocked folder removal, (5) the fresh caught-up check, (6) end to end, (8) a failing range, (10) an open loser file,
/// (11) a rename, and the cost gate that a failing row never rescans its range.</summary>
internal static class ExclusionLoopChecks
{
    private static readonly byte[] Bytes = [1, 2, 3];

    public static async Task Run()
    {
        await FailingRangeNeverRescans();
        await CaughtUpBeforeKeepingRecords();
        await EndToEnd();
        await OpenLoserAndBlockedFolders();
        await RenameOfNotSyncedFolder();
        await TreeConflictsKeepIgnoredContent();
        await ChildOfPcOnlyFolderAndBrokenSyncMark();
        await OneShotDropboxReadsFailAtOnce();
        await RemovalWithoutCurrentProofGoesItemByItem();
        await ReplacedActionDuringScanScansAgain();
        await UnreadableItemRefusesPcOnly();
        await UnreadConflictChildStays();
    }

    private static async Task Until(Func<Task<bool>> done, string what)
    {
        var end = DateTime.UtcNow.AddSeconds(90);
        while (!await done()) { if (DateTime.UtcNow > end) throw new TimeoutException(what); await Task.Delay(25); }
    }
    private static Task Until(Func<bool> done, string what) => Until(() => Task.FromResult(done()), what);
    private static PairDef Pair(HostContractChecks.Fixture f, string id) => f.Host.Store!.Pairs.Find(id)!;
    private static ItemRow? Row(HostContractChecks.Fixture f, string id, string path) => f.Host.Store!.Pairs.Find(id, PathNames.Key(path));
    private static bool Idle(HostContractChecks.Fixture f, string id) => f.Host.Progress(id)?.Phase == PairPhase.Idle;
    private static Task<FolderStates> Save(HostContractChecks.Fixture f, string id, string path, string state, string? differs = null, string? oneSide = null) =>
        f.Host.SaveFolders(Pair(f, id), [new(path, state, differs, oneSide)], false, default);
    private static async Task<bool> InDropbox(HostContractChecks.Fixture f, string path) => (await f.Cloud.ReadOneAsync(path, default)).Facts != null;
    private static async Task<(PairDef Pair, string Pc)> Synced(HostContractChecks.Fixture f, string name, params string[] files)
    {
        var pair = await f.Add(name);
        foreach (var file in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(pair.LocalRoot, file))!); File.WriteAllBytes(Path.Combine(pair.LocalRoot, file), Bytes); }
        await Until(async () => Pair(f, pair.Id).FirstSyncDone && Idle(f, pair.Id) && (await Task.WhenAll(files.Select(x => InDropbox(f, "/" + name + "/" + x)))).All(b => b), name + " first sync");
        return (pair, pair.LocalRoot);
    }

    // Cost gate (1.13, D7) and a failing row retries alone; neither its range nor the pair is listed again, even after a restart.
    private static async Task FailingRangeNeverRescans()
    {
        PairLoopChecks.Reader? counted = null;
        await using var f = new HostContractChecks.Fixture(cloud => counted ??= new PairLoopChecks.Reader(cloud));
        await f.Start();
        var (pair, pc) = await Synced(f, "Cost", "F/a.txt", "G/a.txt");
        await Save(f, pair.Id, "F", FolderStateChange.NotSynced); await Save(f, pair.Id, "G", FolderStateChange.NotSynced);
        File.WriteAllBytes(Path.Combine(pc, "F/held.txt"), Bytes); File.WriteAllBytes(Path.Combine(pc, "G/new.txt"), Bytes);
        using (var held = new FileStream(Path.Combine(pc, "F/held.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await f.Host.SaveFolders(Pair(f, pair.Id), [new("F", FolderStateChange.Synced, null, FolderStateChange.Keep), new("G", FolderStateChange.Synced, null, FolderStateChange.Keep)], false, default);
            await Until(async () => Pair(f, pair.Id).Rules.FirstSyncs is [{ Path: "F", Scanned: true }] && Row(f, pair.Id, "F/held.txt")?.LastError != null && await InDropbox(f, "/Cost/G/new.txt"),
                "G settles while F keeps failing");
            var lists = counted!.Calls[nameof(IRemoteReader.ListAsync)];
            await f.Restart();
            await Until(() => Idle(f, pair.Id) && Row(f, pair.Id, "F/held.txt")?.Tries > 1, "the failing row retries after a restart");
            Check.Require(counted.Calls[nameof(IRemoteReader.ListAsync)] == lists && Pair(f, pair.Id).Rules.FirstSyncs.Single().Scanned,
                $"A failing row made a rescan: {lists} then {counted.Calls[nameof(IRemoteReader.ListAsync)]} listings");
            Check.Require(!await InDropbox(f, "/Cost/F/held.txt"), "An unreadable PC file was uploaded");
        }
        await Until(async () => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && await InDropbox(f, "/Cost/F/held.txt"), "F settles once the file closes");
        // A second stop and Sync again of the same folder, without a restart, scans again and syncs what was added while not synced.
        await Save(f, pair.Id, "G", FolderStateChange.NotSynced);
        File.WriteAllBytes(Path.Combine(pc, "G/later.txt"), Bytes);
        await Save(f, pair.Id, "G", FolderStateChange.Synced, null, FolderStateChange.Keep);
        await Until(async () => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && await InDropbox(f, "/Cost/G/later.txt"), "a second Sync again of the same folder syncs what was added");
    }

    // S to N keeps clean records only after a fresh caught-up check passes.
    private static async Task CaughtUpBeforeKeepingRecords()
    {
        Func<string, CancellationToken, Task<RemotePage>>? script = null; FakeDropbox? account = null;
        await using var f = new HostContractChecks.Fixture(cloud => new PairLoopChecks.Reader(account = cloud,
            (cursor, ct) => Interlocked.Exchange(ref script, null) is { } s ? s(cursor, ct) : account!.ContinueAsync(cursor, ct)));
        await f.Start();
        string[] tries = ["K1a", "K1b", "K1c", "K1d", "K1e"];
        var (pair, _) = await Synced(f, "Probe", [.. tries.Select(t => t + "/D/a.txt"), "K2/D/a.txt", "K3/D/a.txt"]);
        // The PC journal can still be moving (the store's own writes, a slow runner); a not-caught-up probe rightly clears. Wait for a quiet
        // moment and use a fresh folder for each try: a record kept proves the check passed, and a kept record always needs a passed check.
        var kept = false;
        foreach (var t in tries)
        {
            await Until(() => Idle(f, pair.Id), "idle before the probe");
            await Save(f, pair.Id, t + "/D", FolderStateChange.NotSynced);
            if (kept = Row(f, pair.Id, t + "/D/a.txt")?.Base != null) break;
        }
        Check.Require(kept, "A passed caught-up check must keep the clean record");
        script = (cursor, _) => Task.FromResult(new RemotePage([], cursor, true));
        await Save(f, pair.Id, "K2/D", FolderStateChange.NotSynced);
        Check.Require(Row(f, pair.Id, "K2/D/a.txt")?.Base == null, "A probe page with more entries is not caught up");
        script = (cursor, _) => Task.FromResult(new RemotePage([new("/Probe/K3", null)], cursor, false));
        await Save(f, pair.Id, "K3/D", FolderStateChange.NotSynced);
        Check.Require(Row(f, pair.Id, "K3/D/a.txt")?.Base == null, "A deleted parent on the last page is not caught up");
    }

    // S to P, P to N, the user deletes a file in Dropbox, Sync again with Respect deletes.
    private static async Task EndToEnd()
    {
        await using var f = new HostContractChecks.Fixture(cloud: new FakeDropbox(TimeProvider.System) { ServerOffset = TimeSpan.Zero });
        await f.Start();
        var (pair, pc) = await Synced(f, "Ends", "R/own.txt", "R/keepme.txt");
        await Save(f, pair.Id, "R", FolderStateChange.PcOnly);
        await Until(async () => Pair(f, pair.Id).Rules.Removals.Count == 0 && !await InDropbox(f, "/Ends/R/own.txt"), "removal from Dropbox");
        await Save(f, pair.Id, "R", FolderStateChange.NotSynced);
        f.Cloud.User.CreateFolder("/Ends/R"); f.Cloud.User.Create("/Ends/R/keepme.txt", Bytes); f.Cloud.User.Delete("/Ends/R/keepme.txt");
        await Save(f, pair.Id, "R", FolderStateChange.Synced, "newest", FolderStateChange.Respect);
        await Until(async () => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && Idle(f, pair.Id) && await InDropbox(f, "/Ends/R/own.txt"), "Sync again settles");
        Check.Require(!File.Exists(Path.Combine(pc, "R/keepme.txt")) && File.Exists(Path.Combine(pc, "R/own.txt")),
            "The user's later Dropbox deletion must apply and Sync Shark's own earlier removal must not");
    }

    // and Match exactly, Dropbox wins. An open loser file is not uploaded and goes once closed;
    // a loser folder holding an ignored, an excluded or an unread item keeps that item and itself.
    private static async Task OpenLoserAndBlockedFolders()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Match", "M/a.txt");
        await Save(f, pair.Id, "M", FolderStateChange.NotSynced);
        string P(string x) => Path.Combine(pc, x);
        foreach (var x in new[] { "M/loser.txt", "M/L1/plain.txt", "M/L1/~$lock", "M/L2/plain.txt", "M/L2/ex/inner.txt", "M/L3/plain.txt", "M/L3/denied.txt" })
        { Directory.CreateDirectory(Path.GetDirectoryName(P(x))!); File.WriteAllBytes(P(x), Bytes); }
        await Save(f, pair.Id, "M/L2/ex", FolderStateChange.NotSynced);
        var acl = TestDoubles.AclFixture.Deny(P("M/L3/denied.txt"), TestDoubles.AclFixture.MetadataAccess);
        try
        {
            using (var held = new FileStream(P("M/loser.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Save(f, pair.Id, "M", FolderStateChange.Synced, "dropbox", FolderStateChange.Match);
                await Until(() => !File.Exists(P("M/L1/plain.txt")) && !File.Exists(P("M/L2/plain.txt")) && !File.Exists(P("M/L3/plain.txt")) &&
                    Row(f, pair.Id, "M/loser.txt")?.LastError != null, "loser-only items go except the open file");
                Check.Require(File.Exists(P("M/loser.txt")) && !await InDropbox(f, "/Match/M/loser.txt"), "An open loser file was uploaded or lost");
            }
            await Until(() => !File.Exists(P("M/loser.txt")), "the loser file goes once closed");
            Check.Require(File.Exists(P("M/L1/~$lock")) && File.Exists(P("M/L2/ex/inner.txt")) && File.Exists(P("M/L3/denied.txt")) &&
                Directory.Exists(P("M/L1")) && Directory.Exists(P("M/L2")) && Directory.Exists(P("M/L3")), $"A folder holding an ignored, excluded or unread item was emptied: lock={File.Exists(P("M/L1/~$lock"))} ex={File.Exists(P("M/L2/ex/inner.txt"))} denied={File.Exists(P("M/L3/denied.txt"))}");
            Check.Require(!await InDropbox(f, "/Match/M/L1") && !await InDropbox(f, "/Match/M/loser.txt"), "Match exactly copied loser-only items to the winner");
        }
        finally { TestDoubles.AclFixture.Restore(P("M/L3/denied.txt"), acl); }
    }

    // a Not synced folder renamed on the PC keeps its rule at both names and nothing changes in Dropbox.
    private static async Task RenameOfNotSyncedFolder()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Rename", "Docs/a.txt");
        await Save(f, pair.Id, "Docs", FolderStateChange.NotSynced);
        Directory.Move(Path.Combine(pc, "Docs"), Path.Combine(pc, "Docs2"));
        await Until(() => Pair(f, pair.Id).Rules.Exclusions.Select(e => e.Path).Order().SequenceEqual(["Docs", "Docs2"]) && Idle(f, pair.Id), "the rule follows the rename and stays at the old path");
        Check.Require(await InDropbox(f, "/Rename/Docs/a.txt") && !await InDropbox(f, "/Rename/Docs2"), "A rename of a Not synced folder changed Dropbox");
    }

    // A file-against-folder conflict empties the losing folder item by item and removes it only when it is then empty: an ignored item stays,
    // with the folder and the conflict notice. The same holds for a folder the losing side recorded before.
    private static async Task TreeConflictsKeepIgnoredContent()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Tree", "Z/a.txt", "Y/a.txt", "Z/R/k.txt");
        f.Cloud.User.Create("/Tree/Z/R/~$y", Bytes);
        await Save(f, pair.Id, "Z", FolderStateChange.NotSynced); await Save(f, pair.Id, "Y", FolderStateChange.NotSynced);
        File.WriteAllBytes(Path.Combine(pc, "Z/T"), Bytes);
        f.Cloud.User.CreateFolder("/Tree/Z/T"); f.Cloud.User.Create("/Tree/Z/T/n.txt", Bytes); f.Cloud.User.Create("/Tree/Z/T/~$x", Bytes);
        Directory.Delete(Path.Combine(pc, "Z/R"), true); File.WriteAllBytes(Path.Combine(pc, "Z/R"), Bytes);
        Directory.CreateDirectory(Path.Combine(pc, "Y/U")); File.WriteAllBytes(Path.Combine(pc, "Y/U/n.txt"), Bytes); File.WriteAllBytes(Path.Combine(pc, "Y/U/~$x"), Bytes);
        f.Cloud.User.Create("/Tree/Y/U", Bytes);
        await f.Host.SaveFolders(Pair(f, pair.Id), [new("Z", FolderStateChange.Synced, "pc", FolderStateChange.Keep), new("Y", FolderStateChange.Synced, "dropbox", FolderStateChange.Keep)], false, default);
        await Until(async () => Row(f, pair.Id, "Z/T")?.LastError != null && Row(f, pair.Id, "Z/R")?.LastError != null && Row(f, pair.Id, "Y/U")?.LastError != null &&
            !await InDropbox(f, "/Tree/Z/T/n.txt") && !await InDropbox(f, "/Tree/Z/R/k.txt") && !File.Exists(Path.Combine(pc, "Y/U/n.txt")), "conflict folders emptied item by item and held");
        Check.Require(await InDropbox(f, "/Tree/Z/T/~$x") && await InDropbox(f, "/Tree/Z/R/~$y"), "A winning PC file removed an ignored item in a Dropbox folder");
        Check.Require(File.Exists(Path.Combine(pc, "Y/U/~$x")), "A winning Dropbox file removed an ignored item in a PC folder");
    }

    // Ticking a child of an Only on this PC folder works although Dropbox has no such folder; the folder shows the broken-sync mark once
    // something reappears on the emptied side, and not before.
    private static async Task ChildOfPcOnlyFolderAndBrokenSyncMark()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Kept", "P/child/a.txt", "P/sib/b.txt", "D/c.txt");
        await Save(f, pair.Id, "P", FolderStateChange.PcOnly); await Save(f, pair.Id, "D", FolderStateChange.DropboxOnly);
        await Until(async () => Pair(f, pair.Id).Rules.Removals.Count == 0 && !await InDropbox(f, "/Kept/P") && !Directory.Exists(Path.Combine(pc, "D")) && Idle(f, pair.Id), "both removals");
        await Save(f, pair.Id, "P/child", FolderStateChange.Synced);
        var rules = Pair(f, pair.Id).Rules;
        Check.Require(rules.Exclusions.Any(e => e is { Path: "P/sib", Kept: Kept.Local }) && rules.FirstSyncs.Any(r => r.Path == "P"), "Ticking a child of a PC-only folder did not keep its sibling PC-only");
        var api = new SyncShark.Host.HostApi(f.Host, new SyncShark.Host.Commands(f.Folder.FullName, f.Commands.Api, f.Commands.Credentials));
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, System.Text.Json.JsonSerializer.SerializeToElement(input), instance)), default);
        var hello = (HostInfo)(await Call("host.get", new { })).Value!;
        async Task<bool?> Mark() => ((IEnumerable<FolderChild>)(await Call("folder.children", new { pair = pair.Id, side = SetExclusion.Remote, path = "" }, hello.Instance)).Value!).Single(c => c.Name == "D").NotSynced;
        Check.Require(await Mark() == null, "A plain one-side folder shows the broken-sync mark");
        Directory.CreateDirectory(Path.Combine(pc, "D"));
        await Until(() => Row(f, pair.Id, "D")?.Local != null, "the reappeared folder is observed");
        Check.Require(await Mark() == true, "A one-side folder whose emptied side holds something again lacks the broken-sync mark");
    }

    // One-shot checks call Dropbox once and fail at once instead of waiting out transport errors.
    private static async Task OneShotDropboxReadsFailAtOnce()
    {
        int calls = 0;
        using var web = new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_, _) => { calls++; return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)); }));
        var provider = Dropbox.DropboxProviderChecks.Provider(web);
        bool failed;
        try { await provider.ContinueAsync("cursor", default, retry: false); failed = false; } catch (Exception e) when (e is not InvalidDataException) { failed = true; }
        Check.Require(failed && calls == 1, $"A one-shot continue retried: {calls} calls");
        calls = 0;
        try { await foreach (var _ in provider.ChildrenAsync("/Folder", default, retry: false)) { } failed = false; } catch (Exception e) when (e is not InvalidDataException) { failed = true; }
        Check.Require(failed && calls == 1, $"A one-shot folder listing retried: {calls} calls");
    }

    // A removal confirmed while the folder was Not synced has no current proof of its versions: it goes item by item, so a file changed while
    // hidden stays with the notice instead of going whole.
    private static async Task RemovalWithoutCurrentProofGoesItemByItem()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Proof", "V/same.txt", "V/edited.txt");
        await Save(f, pair.Id, "V", FolderStateChange.NotSynced);
        File.WriteAllBytes(Path.Combine(pc, "V/edited.txt"), [9, 9, 9, 9]);
        await Save(f, pair.Id, "V", FolderStateChange.DropboxOnly);
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0, "the removal pass ends");
        Check.Require(File.Exists(Path.Combine(pc, "V/edited.txt")) && !File.Exists(Path.Combine(pc, "V/same.txt")) && Row(f, pair.Id, "V")?.LastError == nameof(TextKey.FailRemovalLeftItems),
            "A removal without current proof took a file changed while hidden");
    }

    // A Save that replaces a range while its scan is running makes that scan not count: the replacement scans again.
    private static async Task ReplacedActionDuringScanScansAgain()
    {
        GatedReader? gated = null;
        await using var f = new HostContractChecks.Fixture(cloud => gated ??= new GatedReader(cloud));
        await f.Start();
        var (pair, pc) = await Synced(f, "Again", "C/a.txt");
        await Save(f, pair.Id, "C", FolderStateChange.DropboxOnly);
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id), "removal from the PC");
        gated!.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Save(f, pair.Id, "C", FolderStateChange.Synced);
        await Until(() => gated.Waiting, "the copy scan is running");
        await Save(f, pair.Id, "C", FolderStateChange.DropboxOnly);
        await Save(f, pair.Id, "C", FolderStateChange.Synced);
        var before = gated.Lists;
        gated.Gate.SetResult();
        await Until(() => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && File.Exists(Path.Combine(pc, "C/a.txt")), "the replacement settles");
        Check.Require(gated.Lists > before, "A scan that overlapped the replacing Save marked the replacement scanned");
        // A Save of another folder while a scan runs does not cost that scan: it counts, and the folder is listed once.
        await Save(f, pair.Id, "C", FolderStateChange.DropboxOnly);
        await Until(() => Pair(f, pair.Id).Rules.Removals.Count == 0 && Idle(f, pair.Id), "removal from the PC again");
        gated.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Save(f, pair.Id, "C", FolderStateChange.Synced);
        await Until(() => gated.Waiting, "the second copy scan is running");
        var once = gated.Lists;
        Directory.CreateDirectory(Path.Combine(pc, "Other"));
        await Save(f, pair.Id, "Other", FolderStateChange.NotSynced);
        gated.Gate.SetResult();
        await Until(() => Pair(f, pair.Id).Rules.FirstSyncs.Count == 0 && File.Exists(Path.Combine(pc, "C/a.txt")), "the copy settles");
        Check.Require(gated.Lists == once, $"A Save of another folder made a finished scan run again: {once} then {gated.Lists} listings");
    }

    // Holds folder listings at a gate so a scan can be caught while it runs.
    private sealed class GatedReader(FakeDropbox account) : IRemoteReader
    {
        public TaskCompletionSource? Gate;
        public volatile bool Waiting;
        public int Lists;
        public string Provider => account.Provider;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => account.Clock;
        public Task<(string FolderId, string NamespaceId)> RootIdAsync(string root, CancellationToken ct) => account.RootIdAsync(root, ct);
        public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) => account.ReadOneAsync(path, ct);
        public async IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            Interlocked.Increment(ref Lists);
            if (Gate is { } gate) { Waiting = true; await gate.Task.WaitAsync(ct); Waiting = false; }
            await foreach (var page in account.ListAsync(path, deleted, ct)) yield return page;
        }
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) => account.ChildrenAsync(path, ct, retry);
        public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) => account.ContinueAsync(cursor, ct, retry);
        public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => account.WaitForChangeAsync(cursor, ct);
        public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) => account.LastDeletionAsync(path, ct);
        public Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct) => account.DownloadAsync(path, rev, ct);
        public IContentHash NewHash() => account.NewHash();
    }

    // An item under a folder, or the file at the rule path itself, whose metadata cannot be read stops Only on this PC before anything changes.
    private static async Task UnreadableItemRefusesPcOnly()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Unread", "Root.txt", "Fold/x.txt");
        foreach (var (rule, denied) in new[] { ("Root.txt", "Root.txt"), ("Fold", "Fold/x.txt") })
        {
            var rev = (await f.Cloud.ReadOneAsync("/Unread/" + denied, default)).Facts!.Rev;
            var acl = TestDoubles.AclFixture.Deny(Path.Combine(pc, denied), TestDoubles.AclFixture.MetadataAccess);
            bool refused;
            try { await Save(f, pair.Id, rule, FolderStateChange.PcOnly); refused = false; }
            catch (Exception e) when (e is not OperationCanceledException) { refused = true; } // Any failure before the transaction refuses the Save.
            finally { TestDoubles.AclFixture.Restore(Path.Combine(pc, denied), acl); }
            Check.Require(refused && Pair(f, pair.Id).Rules.Exclusions.Count == 0 && Pair(f, pair.Id).Rules.Removals.Count == 0 &&
                (await f.Cloud.ReadOneAsync("/Unread/" + denied, default)).Facts?.Rev == rev, $"An unreadable item under {rule} did not stop Only on this PC");
        }
    }

    // A winning PC file never removes an unread Dropbox item inside the losing folder: unknown is never removable.
    private static async Task UnreadConflictChildStays()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var (pair, pc) = await Synced(f, "Unknown", "Z/a.txt");
        await Save(f, pair.Id, "Z", FolderStateChange.NotSynced);
        File.WriteAllBytes(Path.Combine(pc, "Z/T"), Bytes);
        f.Cloud.User.CreateFolder("/Unknown/Z/T"); f.Cloud.User.Create("/Unknown/Z/T/u.txt", Bytes); f.Cloud.SeedUnreadable("/Unknown/Z/T/u.txt");
        await Save(f, pair.Id, "Z", FolderStateChange.Synced, "pc", FolderStateChange.Keep);
        await Until(() => Row(f, pair.Id, "Z/T")?.LastError != null && Idle(f, pair.Id), "the conflict is held");
        Check.Require(await InDropbox(f, "/Unknown/Z/T/u.txt"), "An unread Dropbox item was deleted for a winning PC file");
    }
}
