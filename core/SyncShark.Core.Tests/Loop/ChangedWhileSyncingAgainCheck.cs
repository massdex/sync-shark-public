using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Something in a folder that syncs again is renamed or deleted once the scan has ended and before it was compared: the other side follows, whatever was chosen for files on one side.</summary>
internal static class ChangedWhileSyncingAgainCheck
{
    private const string Folder = "A", File = "A/f", Inner = "A/d", InnerFile = "A/d/g", Other = "A/x";

    public static Task Run() => Check.All([.. Cases(), .. OtherKinds(), new(nameof(BeforeTheScanEnds), BeforeTheScanEnds), new(nameof(UnequalStaysOut), UnequalStaysOut), new(nameof(Cost), Cost)]);

    private static IEnumerable<Check> Cases() =>
        from choice in new[] { (OneSidePolicy.KeepEverything, FirstRunPolicy.NewestWins), (OneSidePolicy.RespectDeletes, FirstRunPolicy.NewestWins), (OneSidePolicy.MatchExactly, FirstRunPolicy.LocalWins), (OneSidePolicy.MatchExactly, FirstRunPolicy.DropboxWins) }
        from folder in new[] { false, true }
        from renamed in new[] { true, false }
        from onPc in new[] { true, false }
        from closed in new[] { false, true }
        select new Check($"{choice.Item1} {choice.Item2}, {(folder ? "folder" : "file")} {(renamed ? "renamed" : "deleted")} {(onPc ? "on the PC" : "in Dropbox")}, app closed {closed}",
            () => Changed(choice.Item1, choice.Item2, folder, renamed, onPc, closed));

    private static async Task Changed(OneSidePolicy oneSide, FirstRunPolicy differs, bool folder, bool renamed, bool onPc, bool closed)
    {
        await using var f = await SyncedPair.Synced(File, InnerFile, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var old = folder ? Inner : File; var now = renamed ? "A/new" : null;
        var kept = (await f.InDropbox(folder ? InnerFile : File))!;
        await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, oneSide, differs));
        await Change(f, old, now, onPc);
        if (closed) await f.Reopen();
        await f.Settled();
        await f.RequireSent([(renamed, onPc) switch { (true, true) => "MoveRemote A/new", (true, false) => "MoveLocal A/new", (false, true) => "DeleteRemote " + old, _ => "DeleteLocal " + old }], Other);
        Check.Require(!Path.Exists(f.At(old)) && await f.InDropbox(old) == null && System.IO.File.Exists(f.At(Other)), "The old name came back");
        if (renamed) Check.Require((await f.InDropbox(folder ? now + "/g" : now!))?.Id == kept.Id && System.IO.File.Exists(f.At(folder ? now + "/g" : now!)), "The renamed item is not on both sides with its history");
        else if (!onPc) Check.Require(new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Contains(SyncShark.Cases.Tests.Convergence.VersionLedger.Id([1])), "The deleted file is not in the recovery bin");
    }

    private static async Task Change(SyncedPair f, string old, string? now, bool onPc)
    {
        if (!onPc)
        {
            if (now != null) f.cloud.User.Move("/Parent/" + old, "/Parent/" + now); else f.cloud.User.Delete("/Parent/" + old);
            await f.ObserveDropbox();
            return;
        }
        var folder = Directory.Exists(f.At(old));
        if (now != null) Directory.Move(f.At(old), f.At(now)); else if (folder) Directory.Delete(f.At(old), true); else System.IO.File.Delete(f.At(old));
        await f.Observe([new(old, null), .. now == null ? [] : folder ? new[] { f.Seen(now), f.Seen(now + "/g") } : [f.Seen(now)]]);
    }

    private static IEnumerable<Check> OtherKinds() =>
        from delay in new[] { (OnPc: true, Refused: false), (OnPc: false, Refused: false), (OnPc: true, Refused: true) }
        select new Check($"another kind {(delay.OnPc ? "on the PC" : "in Dropbox")}, {(delay.Refused ? "refused by Dropbox" : "held for the journal")}", () => OtherKind(delay.OnPc, delay.Refused));

    // An item becomes a folder instead of a file on the PC, or a file instead of a folder in Dropbox, and the turn cannot clear its place on the other
    // side yet. The next turns still know which side changed, although the side that did not change wins the first sync.
    private static async Task OtherKind(bool onPc, bool refused)
    {
        await using var f = await SyncedPair.Synced(onPc ? File : File + "/", Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var range = await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.KeepEverything, onPc ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins);
        await MovedIntoRangeCheck.Listed(f, range);
        if (onPc) { System.IO.File.Delete(f.At(File)); Directory.CreateDirectory(f.At(File)); await f.Observe(f.Seen(File)); }
        else { f.cloud.User.Delete("/Parent/" + File); f.cloud.User.Create("/Parent/" + File, [2]); await f.ObserveDropbox(); }
        if (refused) f.cloud.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.RateLimited));
        else
        {
            var settings = SettingsParser.Load();
            var actor = new Actor(f.pair, () => new(f.db.Pairs.Find(f.pair.Id)!), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, settings, new RepairChecks.Log(), TimeProvider.System, () => { });
            var step = Decider.For(new DecideInput(f.Row(File)!, range, DateTimeOffset.UtcNow, null, false, null, f.cloud.Clock, settings.CaseRenameSuffix, false));
            Check.Require(step.Op == (onPc ? Op.DeleteRemote : Op.Download) && await actor.RunAsync([step], false, default), $"{step.Op} was not held while the journal is behind");
        }
        await f.Settled();
        Check.Require(Directory.Exists(f.At(File)) == onPc && System.IO.File.Exists(f.At(File)) != onPc && (await f.InDropbox(File))?.IsFolder == onPc && await f.InDropbox(Other) != null,
            $"The side that did not change won: PC={f.Seen(File).Facts}, Dropbox={await f.InDropbox(File)}; {string.Join(", ", f.sent)}");
    }

    // What the scan already found changed is decided by the choice for files on one side: Keep Everything brings both back.
    private static async Task BeforeTheScanEnds()
    {
        await using var f = await SyncedPair.Synced(File, InnerFile, Other);
        var range = await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.KeepEverything);
        await Change(f, File, "A/new", true); await Change(f, Inner, null, true);
        await MovedIntoRangeCheck.Listed(f, range);
        await f.Settled();
        await f.RequireSent(["Download " + File, "Upload A/new", "CreateLocalFolder " + Inner, "Download " + InnerFile], File, InnerFile, "A/new");
    }

    // The two copies differ and were never compared: the deletion of one says nothing about the other version, which stays and comes back.
    private static async Task UnequalStaysOut()
    {
        await using var f = await SyncedPair.Synced(File, Other);
        var range = await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.KeepEverything);
        f.cloud.User.Edit("/Parent/" + File, [2, 3]);
        await MovedIntoRangeCheck.Listed(f, range);
        await Change(f, File, null, true);
        await f.Settled();
        await f.RequireSent(["Download " + File], File);
    }

    // The statements of a turn with changed files outside and inside a folder that syncs again and was scanned.
    private static async Task Cost()
    {
        var steps = new List<string>();
        foreach (var renamed in new[] { false, true })
            foreach (var inside in new[] { false, true })
                foreach (var files in new[] { 50, 500 })
                {
                    int statements = 0, listed = 0;
                    await TraceOpened(_ => Interlocked.Increment(ref statements), async () =>
                    {
                        await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, files).Select(i => "B/" + i), .. Enumerable.Range(0, files).Select(i => "A/" + i)]);
                        var range = await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.RespectDeletes);
                        Interlocked.Exchange(ref statements, 0);
                        await MovedIntoRangeCheck.Listed(f, range);
                        listed = Interlocked.Exchange(ref statements, 0);
                        await f.Turns();
                        var at = inside ? "A/" : "B/";
                        foreach (var i in Enumerable.Range(0, files)) if (renamed) System.IO.File.Move(f.At(at + i), f.At(at + "n" + i)); else System.IO.File.WriteAllBytes(f.At(at + i), [2, 3]);
                        await f.Observe([.. Enumerable.Range(0, files).SelectMany(i => renamed ? new LocalSeen[] { new(at + i, null), f.Seen(at + "n" + i) } : [f.Seen(at + i)])]);
                        f.sent.Clear(); Interlocked.Exchange(ref statements, 0);
                        await f.Turns();
                        Console.WriteLine($"{files} files {(renamed ? "renamed" : "edited")} {(inside ? "inside" : "outside")} the folder: {f.sent.Count} sent, {Volatile.Read(ref statements)} statements; scan of the folder {listed}");
                        if (f.sent.Count != files) steps.Add($"{files}: {f.sent.Count}");
                    });
                }
        Check.Require(steps.Count == 0, "Not every change was one step: " + string.Join(", ", steps));
    }
}
