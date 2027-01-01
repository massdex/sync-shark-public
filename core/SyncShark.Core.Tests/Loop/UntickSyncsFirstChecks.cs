using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Host;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;
using static SyncShark.Core.Tests.Loop.ExclusionLoopChecks;
using Told = SyncShark.Core.Tests.Loop.BusyPairEndCheck.Told;

namespace SyncShark.Core.Tests.Loop;

/// <summary>An unticked folder that is not in sync: it syncs first, and then the other copy goes. Sizes are 3 bytes before an edit and 4 after it. Each case runs
/// with the PC and with Dropbox as the emptied side.</summary>
internal static class UntickSyncsFirstChecks
{
    private static readonly byte[] Newer = [4, 5, 6, 7];

    public static Task Run() => Check.All([.. new Func<Task>[] { InSync, ToldWhileItLeaves, EditOnEitherSide, EditDuringTheCheck, OpenFile, OpenSharedFile, NewOpenFile, OpenInDeletedFolder, NewInDeletedFolder, ClosedBeforeItIsRead,
        FileThatCannotSync, AfterRestart, StaysAwayOverARestart, ComesWhenTickedAgain, NewPair, AnotherFolder, Above, OtherSideOneFolderHigher, TickedAgainUnderOpenFirstSync, TickedAgainOverOpenInner, OtherCopyAbsent, PlacedInSpite,
        RenamedWhileWaiting, LeftAsideComesBack, OneStepBesideNewFile, MissingOnEmptiedSide, FolderAboveDeleted, OnlineOnly }.Select(check => new Check(check.Method.Name, check))]);

    // In sync: the rule and the removal are there with the Save. One check at Dropbox, one removal.
    private static Task InSync() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/same.txt");
        var probes = c.Reader.Calls[PairLoopChecks.Reader.OneShotContinue];
        await c.Save("F");
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions: [{ Path: "F" }] } rules && rules.Removals.All(r => r.Started), c.State + ": a folder in sync waits");
        await c.LeftOut("F");
        await c.Require("F/same.txt", null, 3);
        Check.Require(c.Reader.Calls[PairLoopChecks.Reader.OneShotContinue] == probes + 1, c.State + ": the removal started twice");
    });

    // While the folder leaves, the running pair says so.
    private static Task ToldWhileItLeaves() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/a.txt", "F/b.txt");
        c.Reader.ProbeFails = true; // The removal goes item by item, and the last file waits at the gate.
        await c.Pause(true);
        await c.Save("F");
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Reader.ReadGate = ($"/{UntickChecks.Case.Name}/F/a.txt", last);
        await c.Pause(false);
        await c.Reader.ReadEntered.Task.WaitAsync(Check.HangLimit);
        var shown = c.F.Host.Loop(c.Id)?.Activity;
        last.SetResult();
        Check.Require(shown is { Kind: PairActivityKind.Delete, WritePath: "F", IsFolder: true, Reason: "Folder selection changed" } && shown.WriteSide == (c.PcEmptied ? Side.Local : Side.Remote),
            $"{c.State}: while the folder leaves the pair says {shown}, {shown?.Reason}");
        await c.LeftOut("F");
    });

    private static Task EditOnEitherSide() => UntickChecks.BothWays(async c =>
    {
        await c.Start("E/edit.txt", "E/same.txt", "K/edit.txt", "K/same.txt");
        c.Hold();
        c.Change(true, "E/edit.txt", Newer); await c.Seen(true, "E/edit.txt", 4);
        c.Change(false, "K/edit.txt", Newer); await c.Seen(false, "K/edit.txt", 4);
        await c.Save("E", "K");
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions.Count: 0, Removals: [{ Started: false }, { Started: false }] }, c.State + ": a folder with an unsent edit does not wait");
        Check.Require(c.F.Host.Loop(c.Id)?.Activity is { Kind: not PairActivityKind.Delete }, c.State + ": a folder that only waits is told as leaving");
        c.Release();
        await c.Removed();
        foreach (var folder in new[] { "E", "K" })
        {
            await c.Require(folder + "/edit.txt", null, 4); await c.Require(folder + "/same.txt", null, 3);
            Check.Require(Row(c.F, c.Id, folder)?.LastError == null, $"{c.State}: {folder} is reported: {Row(c.F, c.Id, folder)?.LastError}");
        }
    });

    // The folder is in sync when it is looked at; while Dropbox is asked the user edits a file on the PC. The edit is synced before anything goes.
    private static Task EditDuringTheCheck() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/edit.txt", "F/same.txt", "G/x.txt");
        await ExclusionLoopChecks.Save(c.F, c.Id, "G", FolderStateChange.NotSynced);
        Check.Require(c.Reader.Calls[PairLoopChecks.Reader.OneShotContinue] == 1, "Setup: the first check was not the Save's");
        var gate = c.Reader.SecondProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await c.Pause(true);
        await c.Save("F");
        c.Waits("F");
        await c.Pause(false);
        await StartAsks(c);
        c.Change(c.PcEmptied, "F/edit.txt", Newer); await c.Seen(c.PcEmptied, "F/edit.txt", 4);
        c.Waits("F");
        gate.SetResult();
        await c.LeftOut("F", "G");
        await c.Require("F/edit.txt", null, 4); await c.Require("F/same.txt", null, 3);
    });

    // The start of the removal waits at its question to Dropbox.
    private static Task StartAsks(UntickChecks.Case c)
    {
        return HostWaits.FromPair(c.F.Host, c.Id, "the start asks Dropbox", Entered());
        async Task<bool> Entered()
        {
            await c.Reader.ProbeEntered.Task;
            return true;
        }
    }

    // The user saved a PC file, and the program still has it open, locked or, as editors do, shared for reading, writing and deleting.
    private static async Task OpenFile() { await StillOpen("F/open.txt", FileShare.None); await EditForOpenFile(); }
    private static Task OpenSharedFile() => StillOpen("F/open.txt", Shared);
    // The program began the file and has not closed it: it was never in Dropbox.
    private static Task NewOpenFile() => StillOpen("F/new.txt", Shared);

    // A Dropbox edit cannot replace a PC file that is open in a program: the ordinary retry goes on, and the folder waits for it.
    private static Task EditForOpenFile() => UntickChecks.BothWays(async c =>
    {
        if (c.PcEmptied) return;
        await c.Start("F/open.txt", "F/same.txt");
        using (new FileStream(c.OnPc("F/open.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            c.Change(true, "F/open.txt", Newer);
            await Until(() => Row(c.F, c.Id, "F/open.txt")?.LastError == nameof(TextKey.RecycleFailed), c.State + ": the open file fails");
            await c.Save("F");
            await Until(() => Row(c.F, c.Id, "F/open.txt")?.Tries > 1, c.State + ": the open file is tried again");
            c.Waits("F");
        }
        await c.LeftOut("F");
        await c.Require("F/open.txt", null, 4); await c.Require("F/same.txt", null, 3);
        Check.Require(Row(c.F, c.Id, "F")?.LastError == null, c.State + ": a file that synced after all is reported");
    });

    private const FileShare Shared = FileShare.ReadWrite | FileShare.Delete;

    // The content of a file counts once it is closed, so the untick does not wait for one that is still open. Taken off the PC, the folder leaves that file there with
    // its newest content and reports it, also after the close; everything else goes, and Dropbox keeps what it had. The side that is kept has it all.
    private static Task StillOpen(string file, FileShare share) => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/open.txt", "F/same.txt");
        long? before = file == "F/open.txt" ? Bytes.Length : null;
        string?[] Copies() => [c.KeptCopy("F/same.txt"), c.PcEmptied && before == null ? null : c.KeptCopy(file)];
        async Task Ended(string?[] kept)
        {
            await c.LeftOut("F");
            await c.Require(file, c.PcEmptied ? 4 : null, c.PcEmptied ? before : 4); await c.Require("F/same.txt", null, 3);
            if (c.PcEmptied) c.Reported("F"); else Check.Require(Row(c.F, c.Id, "F")?.LastError == null, c.State + ": the kept folder is reported");
            Check.Require(Copies().SequenceEqual(kept), c.State + ": a kept copy was replaced");
        }
        string?[] kept;
        using (var held = new FileStream(c.OnPc(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, share))
        {
            held.Write(Newer); held.Flush(true);
            kept = Copies();
            await c.Save("F");
            await Ended(kept);
            var read = new byte[Newer.Length + 1]; held.Position = 0; // A locked file can be read only through its own handle.
            Check.Require(read.AsSpan(0, held.ReadAtLeast(read, read.Length, false)).SequenceEqual(Newer), c.State + ": the open file lost its content");
        }
        await LaterFile(c); // The close has been read too.
        await Ended(kept);
        Check.Require(File.ReadAllBytes(c.OnPc(file)).SequenceEqual(Newer), c.State + ": the PC lost the newest content");
    });

    // Once a file that was written last has synced, everything before it has been read.
    private static async Task LaterFile(UntickChecks.Case c)
    {
        File.WriteAllBytes(c.OnPc("later.txt"), Bytes);
        await Until(() => InDropbox(c.F, $"/{UntickChecks.Case.Name}/later.txt"), c.State + ": a later file syncs");
    }

    private static Task OpenInDeletedFolder() => DeletedInDropbox("F/open.txt");
    private static Task NewInDeletedFolder() => DeletedInDropbox("F/new.txt");

    // The folder is deleted in Dropbox instead: a PC file that was saved or begun before and is still open stays, and Dropbox has it only once it is closed.
    private static Task DeletedInDropbox(string file) => UntickChecks.BothWays(async c =>
    {
        if (!c.PcEmptied) return;
        await c.Start("F/open.txt", "F/same.txt");
        var bin = Convergence.PcUser.Bin;
        int InBin() => new Convergence.RecycleBinReader().RecoveredVersions(bin).Count(v => v == SyncShark.Cases.Tests.Convergence.VersionLedger.Id(Newer));
        var inBinBefore = InBin();
        using (var held = new FileStream(c.OnPc(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, Shared))
        {
            held.Write(Newer); held.Flush(true);
            c.Change(false, "F", null);
            await Until(() => !File.Exists(c.OnPc("F/same.txt")), "the other files of the deleted folder go");
            await LaterFile(c);
            Check.Require(File.Exists(c.OnPc(file)) && new FileInfo(c.OnPc(file)).Length == Newer.Length, "The open file went with its folder");
            Check.Require(!await InDropbox(c.F, $"/{UntickChecks.Case.Name}/{file}"), "The file was uploaded before it was closed");
        }
        // Both ends are right: the closed file goes to Dropbox, or the folder went as a whole to the recovery bin with its newest bytes before the close was read.
        await Until(async () => (await InDropbox(c.F, $"/{UntickChecks.Case.Name}/{file}") || !File.Exists(c.OnPc(file)) && InBin() > inBinBefore) && Idle(c.F, c.Id), "the closed file is in Dropbox or its folder went whole to the recovery bin");
        await c.Require("F/same.txt", null, null);
        if (File.Exists(c.OnPc(file)))
        {
            await c.Require(file, 4, 4);
            using var there = c.F.Cloud.OpenRevision(c.KeptCopy(file)); using var bytes = new MemoryStream(); await there.CopyToAsync(bytes);
            Check.Require(File.ReadAllBytes(c.OnPc(file)).SequenceEqual(Newer) && bytes.ToArray().SequenceEqual(Newer), "The PC or Dropbox has other content than the closed file");
        }
        else
        {
            await c.Require(file, null, null);
            Check.Require(!Directory.Exists(c.OnPc("F")) && InBin() > inBinBefore,
                "The file is neither uploaded with its folder on the PC nor in the recovery bin with its newest bytes");
        }
    });

    // The deleted folder is due again when its file is closed already and the reader has not come up to the close: the folder waits for the reader, and the file goes to Dropbox.
    private static async Task ClosedBeforeItIsRead()
    {
        foreach (var file in new[] { "F/open.txt", "F/new.txt" })
        {
            TaskCompletionSource? hold = null; JournalPosition? end = null; VolumeFeed? volume = null; var waits = 0; var asked = false;
            using ManualResetEventSlim turn = new(true), arrived = new(); // While turn is closed, the pair's next turn stands before it uses an end of the journal: a new one, or the one from before its wait.
            await using var f = new HostContractChecks.Fixture(observe: (root, store) =>
            {
                volume = HostContractChecks.Fixture.Observe(root, Told.Of<IObservedStore>(store, (name, args, real) => name == nameof(IObservedStore.PathsByLocalIdAsync) && Volatile.Read(ref hold) is { } page
                    ? Told.After<ILookup<long, string>>(page.Task, real, (CancellationToken)args[2]!) : real()));
                return Told.Of<ILocalObserver>(volume, (name, _, real) =>
                {
                    if (name == nameof(ILocalObserver.ReachedAsync)) Interlocked.Increment(ref waits);
                    // A turn that waits for its own end and looks again goes on; it began before.
                    if ((name == nameof(ILocalObserver.Head) || name == nameof(ILocalObserver.CaughtUp) && !asked) && !turn.IsSet) { arrived.Set(); turn.Wait(Check.HangLimit); }
                    asked = name is nameof(ILocalObserver.Head) or nameof(ILocalObserver.ReachedAsync) || name != nameof(ILocalObserver.CaughtUp) && asked;
                    var answer = real();
                    if (name == nameof(ILocalObserver.Head)) Volatile.Write(ref end, (JournalPosition)answer!);
                    return answer;
                });
            });
            await f.Start();
            var (pair, pc) = await Synced(f, "Unread", "F/open.txt", "F/same.txt"); var path = Path.Combine(pc, file);
            await HostWaits.Idle(f.Host, pair.Id);
            using (var held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, Shared))
            {
                held.Write(Newer); held.Flush(true);
                f.Cloud.User.Delete("/Unread/F");
                await Until(() => !File.Exists(Path.Combine(pc, "F/same.txt")), "the other files of the deleted folder go");
                await Until(() => Idle(f, pair.Id) && volume!.CaughtUp(pair.Id, Volatile.Read(ref end)!), "the pair waits for the next try of the folder");
                // The file is closed between two tries, so the next one begins after it.
                turn.Reset(); await Until(() => arrived.IsSet, "the pair comes to its next turn");
                Volatile.Write(ref hold, new(TaskCreationOptions.RunContinuationsAsynchronously)); Volatile.Write(ref waits, 0);
            }
            turn.Set();
            await Until(() => !File.Exists(path) || Volatile.Read(ref waits) != 0, "the folder is tried again");
            var stayed = File.Exists(path);
            var read = hold!; Volatile.Write(ref hold, null); read.SetResult();
            Check.Require(stayed, file + " went with its folder before its close was read");
            await Until(async () => await InDropbox(f, "/Unread/" + file) && Idle(f, pair.Id), file + " is in Dropbox");
            Check.Require(File.ReadAllBytes(path).SequenceEqual(Newer), file + " has other content than when it was closed");
        }
    }

    // A name Windows cannot use is never tried again, so the folder does not wait for it. The file stays in Dropbox, the rest goes.
    private static Task FileThatCannotSync() => UntickChecks.BothWays(async c =>
    {
        const string unusable = "F/bad?.txt";
        await c.Start("F/same.txt");
        c.F.Cloud.User.Create($"/{UntickChecks.Case.Name}/{unusable}", Newer);
        await Until(() => SavedNotice.Read(Row(c.F, c.Id, unusable)?.LastError).Reason == nameof(TextKey.FailNameForbidden), c.State + ": the name is reported");
        await c.Save("F");
        await c.LeftOut("F");
        await c.Require("F/same.txt", null, 3);
        Check.Require((await c.F.Cloud.ReadOneAsync($"/{UntickChecks.Case.Name}/{unusable}", default)).Facts != null, c.State + ": the only copy went");
        Check.Require(Row(c.F, c.Id, "F")?.LastError == (c.PcEmptied ? null : nameof(TextKey.FailRemovalLeftItems)), c.State + ": the file that stayed is not reported, or one that belongs there is");
    });

    private static Task AfterRestart() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/edit.txt", "F/same.txt");
        c.Hold();
        c.Change(true, "F/edit.txt", Newer); await c.Seen(true, "F/edit.txt", 4);
        await c.Save("F");
        await c.F.Restart();
        c.Waits("F");
        c.Release();
        await c.LeftOut("F");
        await c.Require("F/edit.txt", null, 4); await c.Require("F/same.txt", null, 3);
    });

    private static Task StaysAwayOverARestart() => WaitsOverARestart(tickedAgain: false);
    private static Task ComesWhenTickedAgain() => WaitsOverARestart(tickedAgain: true);

    // One file cannot sync for now, so the folder waits. What only the kept side has in it stays away all that time, and comes once the folder is ticked again.
    private static Task WaitsOverARestart(bool tickedAgain) => UntickChecks.BothWays(async c =>
    {
        const string alone = "F/alone.txt";
        await c.Start("F/open.txt", "F/same.txt");
        using (await CannotSync(c, "F/open.txt"))
        {
            await c.Pause(true);
            c.Change(false, alone, Bytes);
            await c.Save("F");
            await c.Pause(false);
            await c.Seen(false, alone, 3);
            await StaysAway();
            await c.F.Restart();
            await StaysAway();
            if (tickedAgain) await ExclusionLoopChecks.Save(c.F, c.Id, "F", FolderStateChange.Synced);
        }
        if (tickedAgain) await Until(() => Pair(c.F, c.Id).Rules is { Exclusions.Count: 0, Removals.Count: 0 } && Row(c.F, c.Id, alone)?.Base != null && Row(c.F, c.Id, "F/open.txt")?.LastError == null && Idle(c.F, c.Id), c.State + ": the folder syncs again");
        else await c.LeftOut("F");
        await c.Require(alone, tickedAgain ? 3 : null, 3);
        await c.Require("F/open.txt", tickedAgain ? 4 : null, 4);
        await c.Require("F/same.txt", tickedAgain ? 3 : null, 3);
        Check.Require(c.Crossed(true, alone) == tickedAgain, $"{c.State}: ticked again {tickedAgain}, and the file went across {!tickedAgain}");

        async Task StaysAway()
        {
            var tries = Row(c.F, c.Id, "F/open.txt")!.Tries;
            await Until(() => Row(c.F, c.Id, "F/open.txt")!.Tries > tries, c.State + ": the open file is tried again");
            c.Waits("F");
            await c.Require(alone, null, 3);
        }
    });

    // A PC file that a program holds cannot take its Dropbox edit: it is tried again until the program lets go.
    private static async Task<IDisposable> CannotSync(UntickChecks.Case c, string file)
    {
        var held = new FileStream(c.OnPc(file), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        c.F.Cloud.User.Edit($"/{UntickChecks.Case.Name}/{file}", Newer);
        await Until(() => Row(c.F, c.Id, file)?.LastError == nameof(TextKey.RecycleFailed), $"{c.State}: {file} cannot sync");
        return held;
    }

    // The first sync runs with the choices of the pair, also with Match exactly in favour of the emptied side: outside the folder the loser's file goes,
    // inside it nothing goes on the side that keeps it.
    private static Task NewPair() => UntickChecks.BothWays(async c =>
    {
        foreach (var oneSide in new[] { FolderStateChange.Keep, FolderStateChange.Match })
        {
            var match = oneSide == FolderStateChange.Match; var own = OwnContents();
            await c.New(oneSide, c.PcEmptied ? OptionKeys.PcValue : OptionKeys.DropboxValue, ["F/both.txt", "F/emptied.txt", "both.txt"], ["F/both.txt", "F/kept.txt", "both.txt", "loser.txt"], own);
            // The Dropbox revisions the first sync replaces, or the removal takes out of Dropbox.
            (string Path, byte[] Bytes)[] changed = c.PcEmptied
                ? [("F/both.txt", own(false, "F/both.txt")), ("both.txt", own(false, "both.txt"))]
                : [("F/both.txt", own(true, "F/both.txt")), ("F/emptied.txt", own(true, "F/emptied.txt"))];
            var revisions = changed.Select(item => (item.Path, item.Bytes, Revision: RecordedRevision(c, item.Path, item.Bytes))).ToArray();
            await Until(() => Pair(c.F, c.Id).FirstSyncDone, c.State + ": the first sync");
            await c.LeftOut("F");
            await c.Require("F/both.txt", null, 16); await c.Require("F/emptied.txt", null, 16); await c.Require("F/kept.txt", null, 16); await c.Require("both.txt", 16, 16);
            await c.Require("loser.txt", match ? null : 16, match ? null : 16);
            foreach (var path in new[] { "F/both.txt", "F/emptied.txt", "both.txt" }) await c.Holds(path, own(true, path));
            Check.Require(c.Crossed(false, "F/emptied.txt") && !c.Crossed(true, "F/kept.txt"), $"{c.State}, {oneSide}: what only the kept side had went across, or what only the emptied side had did not");
            await c.Holds("F/kept.txt", own(false, "F/kept.txt")); if (!match) await c.Holds("loser.txt", own(false, "loser.txt"));
            // The PC's copies of F, or, where F stays on the PC, the PC's versions that lost.
            await RecoverableAndGone(c, c.PcEmptied ? [("F/both.txt", own(true, "F/both.txt")), ("F/emptied.txt", own(true, "F/emptied.txt"))]
                : [("F/both.txt", own(false, "F/both.txt")), ("both.txt", own(false, "both.txt")), .. match ? new[] { ("loser.txt", own(false, "loser.txt")) } : []], revisions);
        }
    });

    private static Task AnotherFolder() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/dropbox.txt", "F/both.txt");
        var own = OwnContents();
        var before = c.OnPc("F/both.txt");
        var other = c.F.Folder.CreateSubdirectory("Other").FullName;
        var replaced = c.F.Cloud.Snapshot($"/{UntickChecks.Case.Name}/F").Entries.Single(e => PathNames.Same(e.Path, $"/{UntickChecks.Case.Name}/F/both.txt")).Facts!.Rev!;
        var edited = c.F.Cloud.User.Edit($"/{UntickChecks.Case.Name}/F/dropbox.txt", own(true, "dropbox.txt"));
        Directory.CreateDirectory(Path.Combine(other, "F")); foreach (var name in new[] { "both.txt", "pc.txt" }) File.WriteAllBytes(Path.Combine(other, "F", name), own(true, name));
        // Only the side that keeps the folder has this one. Until the pair gets the other folder it goes on syncing the first one, this edit too.
        await Until(() => Row(c.F, c.Id, "F/dropbox.txt")?.Local?.Size == 16 && Idle(c.F, c.Id), c.State + ": the edit is synced with the first folder");
        var alone = c.PcEmptied ? "F/dropbox.txt" : "F/pc.txt";
        var crossings = c.Crossings(true, alone);
        await c.Move(other);
        await Until(() => Pair(c.F, c.Id).FirstSyncDone, c.State + ": the first sync");
        // What the removal takes out of Dropbox, by the revision recorded before it goes, and what the first sync replaced.
        (string Path, byte[] Bytes, string Revision)[] recovered = c.PcEmptied
            ? [("F/both.txt", Bytes, replaced)]
            : [
                ("F/dropbox.txt", own(true, "dropbox.txt"), edited.Rev!),
                ("F/both.txt", own(true, "both.txt"), RecordedRevision(c, "F/both.txt", own(true, "both.txt"))),
                ("F/both.txt", Bytes, replaced),
            ];
        await c.LeftOut("F");
        foreach (var (name, size) in new[] { ("dropbox.txt", 16), ("both.txt", 16), ("pc.txt", 16) }) await c.Require("F/" + name, null, size);
        Check.Require(File.Exists(before), c.State + ": the folder the pair left was changed");
        Check.Require(c.Crossings(true, alone) == crossings, $"{c.State}: {alone} went across to be removed again");
        foreach (var name in new[] { "both.txt", "pc.txt", "dropbox.txt" }) await c.Holds("F/" + name, own(true, name));
        await RecoverableAndGone(c, c.PcEmptied ? [("F/both.txt", own(true, "both.txt")), ("F/pc.txt", own(true, "pc.txt"))] : [], recovered);
    });

    // A content for each file and each side, all of one size.
    private static Func<bool, string, byte[]> OwnContents()
    {
        var contents = new Dictionary<(bool, string), byte[]>();
        return (emptied, path) =>
        {
            if (!contents.TryGetValue((emptied, path), out var bytes)) contents.Add((emptied, path), bytes = Guid.NewGuid().ToByteArray());
            return bytes;
        };
    }

    // The Dropbox revision recorded before an effect still reads back its old bytes afterwards.
    private static string RecordedRevision(UntickChecks.Case c, string path, byte[] bytes)
    {
        foreach (var facts in c.F.Cloud.History)
        {
            using var stream = c.F.Cloud.OpenRevision(facts.Rev!);
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            if (copy.ToArray().SequenceEqual(bytes)) return facts.Rev!;
        }
        throw new InvalidDataException($"{c.State}: the Dropbox revision of {path} before its change is not retained");
    }

    // What went from the PC is in the recovery bin; the account of these checks deletes as Dropbox does, with its history. What the kept side gets in the folder later does not come.
    private static async Task RecoverableAndGone(UntickChecks.Case c, (string Path, byte[] Bytes)[] gone, (string Path, byte[] Bytes, string Revision)[] recovered)
    {
        var bin = new Convergence.RecycleBinReader().RecoveredVersions(Convergence.PcUser.Bin).ToLookup(id => id);
        foreach (var (path, bytes) in gone) Check.Require(bin[SyncShark.Cases.Tests.Convergence.VersionLedger.Id(bytes)].Count() == 1, $"{c.State}: {path} is in the recovery bin {bin[SyncShark.Cases.Tests.Convergence.VersionLedger.Id(bytes)].Count()} times, not once");
        foreach (var (path, bytes, revision) in recovered)
        {
            using var stream = c.F.Cloud.OpenRevision(revision);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            Check.Require(copy.ToArray().SequenceEqual(bytes), $"{c.State}: the old Dropbox revision of {path} was lost");
        }
        c.Change(false, "F/later.txt", Newer); c.Change(false, "later.txt", Newer);
        await c.Seen(true, "later.txt", 4);
        await Until(() => Idle(c.F, c.Id), c.State + ": the later files are synced");
        await c.Require("later.txt", 4, 4); await c.Require("F/later.txt", null, 4);
    }

    // A folder above is stopped: the question names the untick below it, and that is gone.
    private static Task Above() => UntickChecks.BothWays(async c =>
    {
        await c.Start("P/F/a.txt");
        await c.Pause(true);
        await c.Save("P/F");
        var asked = await new FolderStatesSave(c.F.Host).SaveFolders(Pair(c.F, c.Id), [new("P", FolderStateChange.NotSynced)], true, default);
        Check.Require(asked.Rows.Single().Replaced.SequenceEqual(["P/F"]), c.State + ": the question does not name the untick it ends");
        await ExclusionLoopChecks.Save(c.F, c.Id, "P", FolderStateChange.NotSynced);
        await c.Pause(false); await HostWaits.Idle(c.F.Host, c.Id);
        Check.Require(Pair(c.F, c.Id).Rules is { Removals.Count: 0, Exclusions: [{ Path: "P", Kept: Kept.Both }] }, c.State + ": the untick below was not ended");
        await c.Require("P/F/a.txt", 3, 3);
    });

    // The folder waits to leave one side when a folder above it is to leave the other one: what the first side never had goes there first.
    private static Task OtherSideOneFolderHigher() => UntickChecks.BothWays(async c =>
    {
        const string alone = "P/F/alone.txt";
        await c.Start("P/a.txt", "P/F/b.txt", "G/x.txt");
        await ExclusionLoopChecks.Save(c.F, c.Id, "G", FolderStateChange.NotSynced);
        var gate = c.Reader.SecondProbe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await c.Pause(true);
        c.Change(false, alone, Bytes);
        await c.Save("P/F");
        await c.Pause(false);
        await StartAsks(c);
        await c.Seen(false, alone, 3);
        c.Waits("P/F");
        await c.Require(alone, null, 3);
        c.Reader.SecondProbe = null;
        await ExclusionLoopChecks.Save(c.F, c.Id, "P", c.PcEmptied ? FolderStateChange.PcOnly : FolderStateChange.DropboxOnly);
        gate.SetResult();
        await c.Removed();
        foreach (var file in new[] { alone, "P/F/b.txt", "P/a.txt" }) await c.Require(file, 3, null);
        Check.Require(Pair(c.F, c.Id).Rules.Exclusions.Single(e => e.Path != "G") == new Exclusion("P", c.PcEmptied ? Kept.Local : Kept.Remote), c.State + ": the folder above is not left out");
    });

    // The first sync of the pair is open, and its choices would take what only the kept side has. Ticked again before its removal, the folder loses nothing.
    // Each choice is a run of its own in each direction, so one failing hides neither the other choice nor the other side.
    private static Task TickedAgainUnderOpenFirstSync() => Check.All(
        new Check(FolderStateChange.Match, () => TickedAgainUnderOpenFirstSync(FolderStateChange.Match)),
        new Check(FolderStateChange.Respect, () => TickedAgainUnderOpenFirstSync(FolderStateChange.Respect)));

    // Every failure of the body names its choice beside the side the run is for.
    private static Task TickedAgainUnderOpenFirstSync(string oneSide) => UntickChecks.BothWays(async c =>
    {
        try
        {
            await TickedAgainUnderOpenFirstSync(c, oneSide);
        }
        catch (Exception error)
        {
            throw new InvalidDataException($"{oneSide}: {error.Message}", error);
        }
    });

    private static async Task TickedAgainUnderOpenFirstSync(UntickChecks.Case c, string oneSide)
    {
        const string alone = "F/alone.txt";
        var respect = oneSide == FolderStateChange.Respect;
        if (respect && c.PcEmptied) return; // Only Dropbox tells what was deleted there.
        if (respect) c.F.Cloud.Clock = (TimeSpan.Zero, TimeSpan.Zero); // Without the time at Dropbox no file counts as deleted after its last change.
        var own = OwnContents();
        await c.New(oneSide, c.PcEmptied ? OptionKeys.PcValue : OptionKeys.DropboxValue, ["F/both.txt"], ["F/both.txt", alone], (emptied, path) =>
        {
            if (path == alone && respect)
            {
                c.F.Cloud.User.Create($"/{UntickChecks.Case.Name}/{alone}", own(emptied, path));
                c.F.Cloud.User.Delete($"/{UntickChecks.Case.Name}/{alone}");
            }
            if (path == alone) c.Hold();
            return own(emptied, path);
        });
        await c.UnderWay();
        Check.Require(Pair(c.F, c.Id).Rules.FirstSyncs is [{ Path: "", Scanned: true }], $"{c.State}, {oneSide}: the first sync is not open");
        c.Waits("F");
        await c.Require(alone, null, 16);
        var before = c.KeptCopy(alone);
        await ExclusionLoopChecks.Save(c.F, c.Id, "F", FolderStateChange.Synced);
        c.Release();
        await Until(() => Pair(c.F, c.Id).Rules is { FirstSyncs.Count: 0, Removals.Count: 0 } && Idle(c.F, c.Id), $"{c.State}, {oneSide}: the first sync ends");
        await c.Require(alone, 16, 16);
        await c.Require("F/both.txt", 16, 16);
        Check.Require(c.KeptCopy(alone) == before, $"{c.State}, {oneSide}: the kept file was replaced");
    }

    // A folder kept on one side and ticked again before its removal starts keeps everything, also in a folder inside it whose own first sync is
    // still open: a file only the kept side has is on both sides afterwards with its content, and nothing of it is deleted.
    private static Task TickedAgainOverOpenInner() => UntickChecks.BothWays(async c =>
    {
        var content = new byte[] { 4, 5, 6, (byte)(c.PcEmptied ? 8 : 9) };
        await c.Start("P/F/same.txt");
        await ExclusionLoopChecks.Save(c.F, c.Id, "P/F", FolderStateChange.NotSynced);
        c.Change(false, "P/F/x.txt", content);
        await c.Pause(true);
        var winner = c.PcEmptied ? OptionKeys.PcValue : OptionKeys.DropboxValue;
        await ExclusionLoopChecks.Save(c.F, c.Id, "P/F", FolderStateChange.Synced, winner, FolderStateChange.Match);
        await c.Save("P");
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions.Count: 0, Removals: [{ Started: false } waiting] } before && waiting.Path == "P" && before.FirstSyncs.Any(r => r.Path == "P/F"),
            c.State + ": P does not wait or the open first sync of P/F is gone");
        var kept = c.KeptCopy("P/F/x.txt");
        await ExclusionLoopChecks.Save(c.F, c.Id, "P", FolderStateChange.Synced);
        await c.Pause(false);
        await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Idle(c.F, c.Id), c.State + ": the ticked folder settles");
        await c.Require("P/F/x.txt", content.Length, content.Length);
        Check.Require(File.Exists(c.OnPc("P/F/x.txt")) && File.ReadAllBytes(c.OnPc("P/F/x.txt")).SequenceEqual(content), c.State + ": P/F/x.txt does not hold its content on the PC");
        var seen = (await c.F.Cloud.ReadOneAsync($"/{UntickChecks.Case.Name}/P/F/x.txt", default)).Facts;
        byte[]? remote = null;
        if (seen != null)
        {
            await using var stream = c.F.Cloud.OpenRevision(seen.Rev!);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy);
            remote = copy.ToArray();
        }
        Check.Require(remote?.SequenceEqual(content) == true, c.State + $": P/F/x.txt does not hold its content in Dropbox: {(remote?.Length.ToString() ?? "nothing")} bytes");
        Check.Require(c.KeptCopy("P/F/x.txt") == kept, c.State + ": the kept copy of P/F/x.txt was replaced");
        Check.Require(!new Convergence.RecycleBinReader().RecoveredVersions(Convergence.PcUser.Bin).Contains(SyncShark.Cases.Tests.Convergence.VersionLedger.Id(content)),
            c.State + ": P/F/x.txt went to the recovery bin");
        Check.Require(!c.F.Cloud.Snapshot("/" + UntickChecks.Case.Name, includeDeleted: true).Entries.Any(e => PathNames.Same(e.Path, $"/{UntickChecks.Case.Name}/P/F/x.txt") && e.Facts == null),
            c.State + ": Dropbox recorded a deletion of P/F/x.txt");
    });

    // The folder is new on the side that keeps it, and its file is under way when the folder is unticked: the file is not placed on the other side.
    private static Task OtherCopyAbsent() => UntickChecks.BothWays(async c =>
    {
        await c.Start("x.txt");
        c.Hold();
        c.Change(false, "F/new.txt", Bytes);
        await c.UnderWay();
        await c.Save("F");
        c.Waits("F");
        c.Release();
        await c.LeftOut("F");
        await c.Require("F/new.txt", null, 3);
        Check.Require(c.Crossed(false, "x.txt") != c.Crossed(true, "x.txt") && !c.Crossed(true, "F/new.txt"), c.State + ": the file went across after the untick");
    });

    // Its content is being read already when the folder is unticked: it is still placed, and then it leaves with the folder.
    private static Task PlacedInSpite() => UntickChecks.BothWays(async c =>
    {
        if (!c.PcEmptied) return;
        await c.Start("x.txt");
        using ManualResetEventSlim reading = new(), goOn = new();
        c.F.Cloud.DuringDownload = () =>
        {
            c.F.Cloud.DuringDownload = null;
            reading.Set();
            goOn.Wait(Check.HangLimit);
        };
        c.Change(false, "F/new.txt", Bytes);
        await Until(() => reading.IsSet, "the content is being read");
        var before = c.KeptCopy("F/new.txt");
        await c.Save("F");
        c.Waits("F");
        goOn.Set();
        await c.LeftOut("F");
        await c.Require("F/new.txt", null, 3);
        Check.Require(c.Crossed(true, "F/new.txt") && !Directory.Exists(c.OnPc("F")) && c.KeptCopy("F/new.txt") == before, "The file was not placed, its folder stayed on the PC, or the kept file was replaced");
    });

    // A name that Windows cannot use is changed from its notice while the folder waits.
    private static Task RenamedWhileWaiting() => UntickChecks.BothWays(async c =>
    {
        const string unusable = "F/bad?.txt";
        await c.Start("F/open.txt");
        c.F.Cloud.User.Create($"/{UntickChecks.Case.Name}/{unusable}", Newer);
        await Until(() => SavedNotice.Read(Row(c.F, c.Id, unusable)?.LastError).Reason == nameof(TextKey.FailNameForbidden), c.State + ": the name is reported");
        string renamed;
        using (await CannotSync(c, "F/open.txt"))
        {
            await c.Save("F");
            c.Waits("F");
            var row = Row(c.F, c.Id, unusable)!;
            var asked = SyncShark.Core.Decide.RenameChecks.Resolve(row.Path, row.LastError, key => c.F.Host.Store!.Pairs.Find(c.Id, key))!;
            renamed = PathNames.Folder(unusable) + asked.NewName;
            var outcomes = await c.F.Host.Loop(c.Id)!.RenameAsync([asked], default);
            Check.Require(outcomes is [RenameOutcome.Done] && await InDropbox(c.F, $"/{UntickChecks.Case.Name}/{renamed}"), $"{c.State}: the rename was answered with {string.Join(",", outcomes ?? [])}");
            c.Waits("F");
        }
        await c.LeftOut("F");
        await c.Require(renamed, null, 4);
        await c.Require("F/open.txt", null, 4);
        Check.Require(!c.Crossed(true, renamed), c.State + ": the renamed file went across to be removed again");
    });

    // What only the kept side had at the untick is left aside: once the folder is left out nothing waits for it, also after a restart and an edit. Each way
    // that ends, moves, narrows or replaces the rule brings it across, once.
    private static Task LeftAsideComesBack() => UntickChecks.BothWays(async c =>
    {
        string[] folders = ["Again", "Items", "Above/F", "Below", "Old", "Reset"];
        string[] alone = ["Again/alone.txt", "Items/alone.txt", "Items/alone2.txt", "Above/F/alone.txt", "Below/alone.txt", "Below/Sub/alone.txt", "Old/alone.txt", "Reset/alone.txt"];
        await c.Start([.. folders.Select(folder => folder + "/same.txt"), "x.txt"]);
        await c.Pause(true);
        foreach (var file in alone) c.Change(false, file, Bytes);
        await c.Save(folders);
        await c.Pause(false);
        await c.Removed();
        await NothingWaits("after the removal");
        await c.F.Restart();
        c.Change(false, "Again/alone.txt", Newer);
        c.Change(false, "x.txt", Newer);
        await c.Seen(true, "x.txt", 4);
        await NothingWaits("after a restart and an edit");

        await To("Again", FolderStateChange.Synced);
        await Comes("Again/alone.txt", 4);
        await To("Items/alone.txt", FolderStateChange.Synced);
        await Comes("Items/alone.txt", 3);
        await Waits("one of two is ticked", "Items/alone2.txt");
        await To("Items/alone2.txt", FolderStateChange.Synced);
        await Comes("Items/alone2.txt", 3);
        await c.Save("Above");
        await c.Removed();
        await Waits("the folder above left", "Above/F/alone.txt");
        await To("Above", FolderStateChange.Synced);
        await Comes("Above/F/alone.txt", 3);
        await To("Below/Sub", FolderStateChange.NotSynced);
        await To("Below", FolderStateChange.Synced);
        await Comes("Below/alone.txt", 3);
        await Waits("a folder in it stays out", "Below/Sub/alone.txt");
        await To("Below/Sub", FolderStateChange.Synced);
        await Comes("Below/Sub/alone.txt", 3);
        c.F.Cloud.PageSize = 100; // Dropbox tells both names of a renamed folder in one page.
        if (c.PcEmptied) c.F.Cloud.User.Move($"/{UntickChecks.Case.Name}/Old", $"/{UntickChecks.Case.Name}/New");
        else Directory.Move(c.OnPc("Old"), c.OnPc("New"));
        await Until(() => Pair(c.F, c.Id).Rules.Exclusions.Any(e => e.Path == "New") && Idle(c.F, c.Id), c.State + ": the rule follows its folder");
        await Waits("the folder was renamed", "New/alone.txt");
        await To("New", FolderStateChange.Synced);
        await Comes("New/alone.txt", 3);
        var api = new HostApi(c.F.Host, c.F.Commands);
        var reset = await api.Call("pair.acceptRoots", new AcceptRoots(c.Id, OptionKeys.FirstSyncValue, OptionKeys.PcValue, FolderStateChange.Keep));
        Check.Require(reset.IsOk(), $"{c.State}: the pair did not start over: {reset.Status} {reset.ShownReason()}");
        await To("Reset", FolderStateChange.Synced);
        await Comes("Reset/alone.txt", 3);

        Task To(string path, string state) => ExclusionLoopChecks.Save(c.F, c.Id, path, state);
        async Task Comes(string path, int size)
        {
            await Until(() => Pair(c.F, c.Id).Rules.FirstSyncs.Count == 0 && Row(c.F, c.Id, path)?.Base != null && Idle(c.F, c.Id), $"{c.State}: {path} comes across");
            await c.Require(path, size, size);
            Check.Require(c.Crossings(true, path) == 1, $"{c.State}: {path} went across {c.Crossings(true, path)} times");
        }
        async Task NothingWaits(string when)
        {
            await Waits(when, alone);
            foreach (var file in alone) Check.Require(!c.Crossed(true, file), $"{c.State}, {when}: {file} went across");
        }
        async Task Waits(string when, params string[] files)
        {
            await Until(() => Idle(c.F, c.Id), $"{c.State}, {when}: the pair is idle");
            var due = Store.ExclusionStoreChecks.Marked(c.F.Host.Store!, c.Id).Intersect(files).ToArray();
            Check.Require(due.Length == 0, $"{c.State}, {when}: still marked as due are {string.Join(", ", due)}");
        }
    });

    // A folder in sync leaves in one step, also when the side that keeps it has a new file and a new folder in it: nothing of them is in the folder that goes.
    private static Task OneStepBesideNewFile() => UntickChecks.BothWays(async c =>
    {
        string[] files = ["F/a.txt", "F/b.txt", "F/Sub/c.txt"], added = ["F/new.txt", "F/New/d.txt"];
        string[] before;
        using (LogFiles.OpenApp(c.F.Folder.FullName)) // The pair tells there of each step of a removal.
        {
            await c.Start(files);
            await c.Pause(true);
            foreach (var file in added) c.Change(false, file, Bytes);
            before = [.. files.Concat(added).Select(c.KeptCopy)];
            await c.Save("F");
            await c.Pause(false);
            await c.LeftOut("F");
        }
        foreach (var file in files.Concat(added)) await c.Require(file, null, 3);
        Check.Require(files.Concat(added).Select(c.KeptCopy).SequenceEqual(before), c.State + ": a kept file was replaced");
        var steps = RunLogChecks.ProcessLines(c.F.Folder.FullName).Where(line => line.Contains(LogLine.FieldSeparator + nameof(Actor.RemoveAsync) + LogLine.FieldSeparator)).ToArray();
        Check.Require(steps.Length == 1 && steps[0].Contains(LogLine.FieldSeparator + "F" + LogLine.FieldSeparator), $"{c.State}: the folder left in {steps.Length} steps:{Environment.NewLine}{string.Join(Environment.NewLine, steps)}");
    });

    // While the untick waits the user deletes in the folder on the side that is emptied: the kept copies stay the very same.
    private static Task MissingOnEmptiedSide() => UntickChecks.BothWays(async c =>
    {
        string[] files = ["F/a.txt", "F/Sub/b.txt", "F/c.txt"];
        await c.Start(files);
        var before = files.Select(c.KeptCopy).ToArray();
        await c.Pause(true);
        await c.Save("F");
        c.Change(true, "F/a.txt", null); c.Change(true, "F/Sub", null);
        await c.Pause(false);
        await c.LeftOut("F");
        foreach (var file in files) await c.Require(file, null, 3);
        Check.Require(files.Select(c.KeptCopy).SequenceEqual(before), c.State + ": a kept file was replaced");
    });

    // The user deletes a folder above it there: what is not in the unticked folder goes on both sides, the kept copies stay.
    private static Task FolderAboveDeleted() => UntickChecks.BothWays(async c =>
    {
        await c.Start("P/F/a.txt", "P/x.txt");
        await c.Pause(true);
        await c.Save("P/F");
        c.Change(true, "P", null);
        await c.Pause(false);
        await c.LeftOut("P/F");
        await c.Require("P/F/a.txt", null, 3); await c.Require("P/x.txt", null, null);
    });

    // Only the PC keeps the folder, and files in it are only online: one downloads, one fails once, one is marked to free its space while it is still
    // on the PC, and one arrives meanwhile. All of them are on the PC before Dropbox loses its copies.
    private static async Task OnlineOnly()
    {
        if (!PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(UntickSyncsFirstChecks))) return;
        GatedReader? reader = null;
        await using var f = new HostContractChecks.Fixture(cloud => reader ??= new(cloud), registerShellRoots: true);
        await f.Start();
        var pair = await f.Add("Online"); string At(string name) => Path.Combine(pair.LocalRoot, "F", name);
        await Until(() => Pair(f, pair.Id).FirstSyncDone && Idle(f, pair.Id), "the first sync");
        await f.Host.Rules(pair, r => r with { NewFilesOnlineOnly = true }, default);
        foreach (var name in new[] { "cold.txt", "once.txt", "pushed.txt" }) f.Cloud.User.Create("/Online/F/" + name, Bytes);
        bool Cold(string name) => LocalFacts.IsPointer(LocalStat.Read(At(name)));
        await Until(() => Idle(f, pair.Id) && new[] { "cold.txt", "once.txt", "pushed.txt" }.All(Cold), "the files are online-only");
        f.Host.Bindings.Pin(pair, "F/pushed.txt", true);
        await Until(() => Idle(f, pair.Id) && !Cold("pushed.txt"), "one file is on the PC");
        reader!.ReadGate = ("/Online/F/pushed.txt", new(TaskCreationOptions.RunContinuationsAsynchronously));
        f.Host.Bindings.Pin(pair, "F/pushed.txt", false);
        await HostWaits.Until("the file is about to be freed", () => reader.ReadEntered.Task.IsCompleted);
        var hold = reader.DownloadHold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Cloud.Faults.Add(new(nameof(IRemoteReader.DownloadAsync), 0, 1, FaultKind.LostBeforeWrite));
        await ExclusionLoopChecks.Save(f, pair.Id, "F", FolderStateChange.PcOnly);
        Check.Require(Pair(f, pair.Id).Rules is { Exclusions.Count: 0, Removals: [{ Started: false }] } && Cold("cold.txt"), "The Save downloaded, or the folder does not wait");
        f.Cloud.User.Create("/Online/F/arrives.txt", Bytes);
        await Until(() => Row(f, pair.Id, "F/arrives.txt")?.Remote != null, "the new file is seen");
        reader.DownloadHold = null; hold.SetResult(); reader.ReadGate!.Value.Gate.SetResult();
        await Until(() => Pair(f, pair.Id).Rules is { Removals.Count: 0, Exclusions.Count: 1 } && Idle(f, pair.Id), "the removal ends");
        foreach (var name in new[] { "cold.txt", "once.txt", "pushed.txt", "arrives.txt" })
            Check.Require(!Cold(name) && File.ReadAllBytes(At(name)).SequenceEqual(Bytes), name + " is not on the PC");
        Check.Require(!await InDropbox(f, "/Online/F"), "The Dropbox copy stayed");
    }
}
