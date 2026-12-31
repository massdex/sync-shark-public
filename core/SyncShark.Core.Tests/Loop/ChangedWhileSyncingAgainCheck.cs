using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Something in a folder that syncs again is renamed or deleted once the scan has ended and before it was compared: the other side follows, whatever was chosen for files on one side.</summary>
internal static class ChangedWhileSyncingAgainCheck
{
    private const string Folder = "A", File = "A/f", Inner = "A/d", InnerFile = "A/d/g", Other = "A/x";

    public static Task Run() => Check.All([.. Cases(), .. OtherKinds(), .. LosingKinds(), .. LosingFolders(), .. LosingFiles(), .. ChoicesDecide(), new(nameof(NewBesideLeftOut), NewBesideLeftOut), new(nameof(NeverSyncedWithLeftOut), NeverSyncedWithLeftOut), new(nameof(BothChangedToo), BothChangedToo), new(nameof(BeforeTheScanEnds), BeforeTheScanEnds), new(nameof(UnequalStaysOut), UnequalStaysOut), new(nameof(Cost), Cost)]);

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
        await Become(f, onPc, folder: onPc);
        if (refused) f.cloud.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 0, 1, FaultKind.RateLimited));
        else
        {
            var settings = SettingsParser.Load();
            var actor = new Actor(f.pair, () => new(f.db.Pairs.Find(f.pair.Id)!), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, settings, new RepairChecks.Log(), TimeProvider.System, () => { });
            var step = Decider.For(new DecideInput(f.Row(File)!, range, DateTimeOffset.UtcNow, null, false, null, f.cloud.Clock, settings.CaseRenameSuffix, false));
            Check.Require(step.Op == (onPc ? Op.DeleteRemote : Op.Download) && await actor.RunAsync([step], false, default), $"{step.Op} was not held while the journal is behind");
        }
        await f.Settled();
        Check.Require(f.cloud.Faults.PendingCount == 0, "Dropbox was never asked while it was busy");
        await RequireKind(f, folder: onPc);
    }

    private static async Task Become(SyncedPair f, bool onPc, bool folder)
    {
        if (!onPc)
        {
            f.cloud.User.Delete("/Parent/" + File);
            if (folder) f.cloud.User.CreateFolder("/Parent/" + File); else f.cloud.User.Create("/Parent/" + File, [2]);
            await f.ObserveDropbox();
            return;
        }
        if (folder) { System.IO.File.Delete(f.At(File)); Directory.CreateDirectory(f.At(File)); }
        else { Directory.Delete(f.At(File)); System.IO.File.WriteAllBytes(f.At(File), [2]); }
        await f.Observe(f.Seen(File));
    }

    private static async Task RequireKind(SyncedPair f, bool folder) =>
        Check.Require(Directory.Exists(f.At(File)) == folder && System.IO.File.Exists(f.At(File)) != folder && (await f.InDropbox(File))?.IsFolder == folder && await f.InDropbox(Other) != null,
            $"The side that did not change won: PC={f.Seen(File).Facts}, Dropbox={await f.InDropbox(File)}; {string.Join(", ", f.sent)}");

    private static IEnumerable<Check> LosingKinds() =>
        from at in new[] { (OnPc: true, Folder: true, Closed: false), (OnPc: true, Folder: true, Closed: true), (OnPc: true, Folder: false, Closed: false), (OnPc: false, Folder: true, Closed: false), (OnPc: false, Folder: false, Closed: false) }
        select new Check($"Match exactly, the losing side makes a {(at.Folder ? "folder of a file" : "file of a folder")} {(at.OnPc ? "on the PC" : "in Dropbox")}, app closed {at.Closed}", () => LosingKind(at.OnPc, at.Folder, at.Closed));

    // The winning side's old copy goes first. What the losing side has made is then on one side only, but it is no item that the choice removes.
    private static async Task LosingKind(bool onPc, bool folder, bool closed)
    {
        await using var f = await SyncedPair.Synced(folder ? File : File + "/", Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.MatchExactly, onPc ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins));
        await Become(f, onPc, folder);
        if (closed)
        {
            // Dropbox confirms the deletion and is busy for the new folder; the app ends before the next try.
            await f.HoldClock();
            f.cloud.Faults.Add(new(nameof(IRemoteWriter.CreateFoldersAsync), 0, 1, FaultKind.RateLimited));
            await f.BusyTurns();
            await f.RequireSent(["DeleteRemote " + File], Other);
            await f.Reopen();
            await f.NamedWaitPasses(File);
        }
        await f.Settled();
        await RequireKind(f, folder);
    }

    private static IEnumerable<Check> LosingFolders() =>
        from at in new (OneSidePolicy? Again, bool Scanned)[] { (null, false), (OneSidePolicy.RespectDeletes, false), (OneSidePolicy.RespectDeletes, true), (OneSidePolicy.KeepEverything, true) }
        from edited in new bool?[] { false, true, null }
        where edited != null || at.Again == null || at.Scanned
        from apart in new[] { false, true }
        select new Check($"Dropbox makes a file of a folder with {Which(edited)} file on the PC, {(at.Again == null ? "ordinary sync" : $"syncs again with {at.Again}, after the scan {at.Scanned}")}, bin takes folders apart {apart}", () => LosingFolder(at.Again, at.Scanned, edited, apart));

    private static string Which(bool? edited) => edited switch { null => "no changed", true => "an edited", false => "a new" };

    // Dropbox's file stands on the PC, and all the folder held there is in the bin, also what never reached Dropbox.
    private static async Task LosingFolder(OneSidePolicy? again, bool scanned, bool? edited, bool apart)
    {
        await using var f = await SyncedPair.Synced(InnerFile, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        if (apart) f.Files = new TestDoubles.BinInOtherStorage(f.Files);
        var range = again is { } choice ? await MovedIntoRangeCheck.SyncAgain(f, Folder, choice) : null;
        if (scanned) await MovedIntoRangeCheck.Listed(f, range!);
        var unsent = edited == false ? Inner + "/new" : InnerFile;
        if (edited != null) System.IO.File.WriteAllBytes(f.At(unsent), [2, 3]);
        f.cloud.User.Delete("/Parent/" + Inner); f.cloud.User.Create("/Parent/" + Inner, [4]);
        if (range != null && !scanned) await MovedIntoRangeCheck.Listed(f, range); else { await f.Observe(f.Seen(unsent)); await f.ObserveDropbox(); }
        await f.Turns();
        var sent = string.Join(", ", f.sent);
        Check.Require(System.IO.File.Exists(f.At(Inner)) && System.IO.File.ReadAllBytes(f.At(Inner)) is [4] && await f.InDropbox(Inner) is { IsFolder: false, Size: 1 },
            $"Dropbox's file does not stand on both sides: PC={f.Seen(Inner).Facts}, Dropbox={await f.InDropbox(Inner)}, notice {f.Row(Inner)?.LastError}; {sent}");
        var bin = new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).ToArray();
        foreach (var bytes in edited switch { true => new byte[][] { [2, 3] }, false => [[2, 3], [1]], null => [[1]] })
            Check.Require(bin.Contains(SyncShark.Cases.Tests.Convergence.VersionLedger.Id(bytes)), $"The bin lacks the file of {bytes.Length} bytes; {sent}");
        Check.Require(f.Row(Inner)?.LastError == (edited == null ? null : nameof(TextKey.InfoTieRemoteWon)), "The notice does not tell what happened: " + f.Row(Inner)?.LastError);
    }

    private static IEnumerable<Check> LosingFiles() =>
        from at in new (OneSidePolicy? Again, FirstRunPolicy Differs)[] { (null, FirstRunPolicy.NewestWins), (OneSidePolicy.RespectDeletes, FirstRunPolicy.NewestWins), (OneSidePolicy.KeepEverything, FirstRunPolicy.NewestWins), (OneSidePolicy.RespectDeletes, FirstRunPolicy.DropboxWins), (OneSidePolicy.KeepEverything, FirstRunPolicy.DropboxWins) }
        from edited in new bool?[] { false, true, null }
        from closed in new[] { false, true }
        where !closed || edited == false
        select new Check($"the PC makes a file of a folder with {Which(edited)} file in Dropbox, {(at.Again == null ? "ordinary sync" : $"syncs again with {at.Again} {at.Differs}")}, app closed {closed}", () => LosingFile(at.Again, at.Differs, edited, closed));

    // Dropbox's folder stands on both sides with all it holds, and the PC's file is in the bin. With nothing new in the folder the PC's change is carried out.
    private static async Task LosingFile(OneSidePolicy? again, FirstRunPolicy differs, bool? edited, bool closed)
    {
        await using var f = await SyncedPair.Synced(InnerFile, Inner + "/sub/h", Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        if (again is { } choice) await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, choice, differs));
        await FileForFolder(f, edited);
        await f.Turns();
        if (closed) await f.Reopen();
        // A file that comes down can make the folders above it itself: the PC side tells that, as the journal does.
        await Check.Within("nothing is due", async ct =>
        {
            do { ct.ThrowIfCancellationRequested(); await f.Observe(f.Seen(Inner), f.Seen(Inner + "/sub")); await f.Turns(); await Task.Yield(); } while (await f.db.Observed.NextDueAsync(f.pair.Id, ct) is not (null or long.MaxValue));
        }, default, () => string.Join(", ", f.sent));
        var sent = string.Join(", ", f.sent); var notice = f.Row(Inner)?.LastError;
        if (edited == null)
        {
            Check.Require(System.IO.File.Exists(f.At(Inner)) && await f.InDropbox(Inner) is { IsFolder: false, Size: 2 } && notice == null, $"The PC's file does not stand on both sides without a notice: Dropbox={await f.InDropbox(Inner)}, notice {notice}; {sent}");
            return;
        }
        byte[] synced = [1], changed = [4, 5, 6];
        var held = new Dictionary<string, byte[]> { [InnerFile] = synced, [Inner + "/sub/h"] = synced, [edited == true ? InnerFile : Inner + "/new"] = changed };
        foreach (var (path, bytes) in held)
            Check.Require(System.IO.File.Exists(f.At(path)) && System.IO.File.ReadAllBytes(f.At(path)).SequenceEqual(bytes) && (await f.InDropbox(path))?.Size == bytes.Length, $"{path} of Dropbox's folder is not on both sides; {sent}");
        Check.Require(!f.sent.Any(s => s.StartsWith("DeleteRemote ", StringComparison.Ordinal)), "Something of Dropbox's folder was deleted there: " + sent);
        Check.Require(new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Contains(SyncShark.Cases.Tests.Convergence.VersionLedger.Id([2, 3])), "The PC's file is not in the bin; " + sent);
        Check.Require(notice == nameof(TextKey.InfoTieRemoteWon), "The notice does not tell what happened: " + notice);
    }

    private static async Task FileForFolder(SyncedPair f, bool? edited)
    {
        if (edited == true) f.cloud.User.Edit("/Parent/" + InnerFile, [4, 5, 6]); else if (edited == false) f.cloud.User.Create("/Parent/" + Inner + "/new", [4, 5, 6]);
        Directory.Delete(f.At(Inner), true); System.IO.File.WriteAllBytes(f.At(Inner), [2, 3]);
        await f.Observe(new LocalSeen(Inner, null)); await f.Observe(f.Seen(Inner)); await f.ObserveDropbox();
    }

    private static IEnumerable<Check> ChoicesDecide() =>
        from choice in new[] { (OneSidePolicy.KeepEverything, FirstRunPolicy.LocalWins), (OneSidePolicy.CopyOnly, FirstRunPolicy.LocalWins), (OneSidePolicy.CopyOnly, FirstRunPolicy.DropboxWins) }
        select new Check($"{choice.Item1} {choice.Item2}, the PC makes a file of a folder with a new file in Dropbox", () => ChoiceDecides(choice.Item1, choice.Item2));

    // Without its record the choice would decide the folder, which was made for what the scan found: the PC's file and Dropbox's folder with its new file
    // stay, with the notice, and are tried again for as long as both have the name. Only the file that was synced before follows its deletion.
    private static async Task ChoiceDecides(OneSidePolicy oneSide, FirstRunPolicy differs)
    {
        await using var f = await SyncedPair.Synced(InnerFile, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, oneSide, differs));
        await FileForFolder(f, edited: false);
        await Check.Within("the synced file was deleted in Dropbox and the folder tried once more after that", async ct =>
        {
            int? tries = null;
            do
            {
                ct.ThrowIfCancellationRequested(); await f.Turns(); await Task.Yield();
                if (tries == null && await f.InDropbox(InnerFile) == null) tries = f.Row(Inner)?.Tries;
            } while (tries == null || f.Row(Inner)?.Tries == tries);
        }, default, () => string.Join(", ", f.sent));
        await f.RequireSent(["DeleteRemote " + InnerFile], Inner, Inner + "/new");
        Check.Require(System.IO.File.Exists(f.At(Inner)) && System.IO.File.ReadAllBytes(f.At(Inner)) is [2, 3] && f.Row(Inner) is { Base: not null, LastError: nameof(TextKey.FailKindDiffers) }, "The PC's file did not stay with its notice: " + f.Row(Inner)?.LastError);
    }

    // Dropbox makes a file of a folder with a left-out item, and Match exactly would remove what only the PC has. What was synced goes to the bin; a
    // file saved after the scan was never in Dropbox and stays, also in a subfolder.
    private static async Task NewBesideLeftOut()
    {
        const string leftOut = Inner + "/out", nested = Inner + "/sub/h"; string[] saved = [Inner + "/new", Inner + "/sub/new"];
        await using var f = await SyncedPair.Synced(InnerFile, nested, leftOut, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.MatchExactly, FirstRunPolicy.DropboxWins));
        await f.Exclude(leftOut);
        foreach (var path in saved) System.IO.File.WriteAllBytes(f.At(path), [2, 3]);
        f.cloud.User.Delete("/Parent/" + Inner); f.cloud.User.Create("/Parent/" + Inner, [4]);
        await f.Observe([.. saved.Select(f.Seen)]); await f.ObserveDropbox();
        await f.HoldClock(); // What stays waits and is tried again for as long as both have the name.
        await f.Turns();
        await f.RequireSent(["DeleteLocal " + InnerFile, "DeleteLocal " + nested], Inner, Other);
        foreach (var path in (string[])[.. saved, leftOut]) Check.Require(System.IO.File.Exists(f.At(path)), "Gone from the PC: " + path);
    }

    // A first sync finds a folder with a left-out item here and a file of its name in Dropbox: both wait, and what else is in the folder stays.
    private static async Task NeverSyncedWithLeftOut()
    {
        const string leftOut = Inner + "/out", sub = Inner + "/sub"; string[] onlyHere = [Inner + "/new", sub + "/new"];
        await using var f = await SyncedPair.Synced(Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await f.Range(FirstRunPolicy.DropboxWins, OneSidePolicy.KeepEverything);
        await f.Exclude(leftOut);
        Directory.CreateDirectory(f.At(sub));
        foreach (var path in (string[])[.. onlyHere, leftOut]) System.IO.File.WriteAllBytes(f.At(path), [2, 3]);
        f.cloud.User.Create("/Parent/" + Inner, [4]);
        await f.Observe([f.Seen(Inner), f.Seen(sub), .. onlyHere.Select(f.Seen)]); await f.ObserveDropbox();
        await f.HoldClock();
        await f.Turns();
        await f.RequireSent([], Inner, Other);
        foreach (var path in (string[])[.. onlyHere, leftOut]) Check.Require(System.IO.File.Exists(f.At(path)), "Gone from the PC: " + path);
        Check.Require(f.Row(Inner)?.LastError == nameof(TextKey.FailKindDiffers), "The notice of the folder is " + f.Row(Inner)?.LastError);
    }

    // The winning side edits the file that becomes a folder on the losing side: one of the two versions wins on both sides, and its notice stays.
    private static async Task BothChangedToo()
    {
        await using var f = await SyncedPair.Synced(File, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, Folder, OneSidePolicy.MatchExactly, FirstRunPolicy.LocalWins));
        System.IO.File.WriteAllBytes(f.At(File), [2, 3]); await f.Observe(f.Seen(File));
        await Become(f, onPc: false, folder: true);
        await f.Settled();
        await RequireKind(f, folder: true);
        Check.Require(f.Row(File)?.LastError == nameof(TextKey.InfoTieRemoteWon), "The notice of the version that won is gone: " + f.Row(File)?.LastError);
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
