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
    }

    // S to N keeps clean records only after a fresh caught-up check passes.
    private static async Task CaughtUpBeforeKeepingRecords()
    {
        Func<string, CancellationToken, Task<RemotePage>>? script = null; FakeDropbox? account = null;
        await using var f = new HostContractChecks.Fixture(cloud => new PairLoopChecks.Reader(account = cloud,
            (cursor, ct) => Interlocked.Exchange(ref script, null) is { } s ? s(cursor, ct) : account!.ContinueAsync(cursor, ct)));
        await f.Start();
        var (pair, _) = await Synced(f, "Probe", "K1/D/a.txt", "K2/D/a.txt", "K3/D/a.txt");
        await Save(f, pair.Id, "K1/D", FolderStateChange.NotSynced);
        Check.Require(Row(f, pair.Id, "K1/D/a.txt")?.Base != null, "A passed caught-up check must keep the clean record");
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
}
