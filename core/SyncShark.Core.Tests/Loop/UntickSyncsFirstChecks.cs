using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Host;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;
using static SyncShark.Core.Tests.Loop.ExclusionLoopChecks;

namespace SyncShark.Core.Tests.Loop;

/// <summary>An unticked folder that is not in sync: it syncs first, and then the other copy goes. Sizes are 3 bytes before an edit and 4 after it. Each case runs
/// with the PC and with Dropbox as the emptied side.</summary>
internal static class UntickSyncsFirstChecks
{
    private static readonly byte[] Newer = [4, 5, 6, 7];

    public static Task Run() => Check.All([.. new Func<Task>[] { InSync, EditOnEitherSide, EditDuringTheCheck, OpenFile, OpenSharedFile, NewOpenFile, OpenInDeletedFolder, NewInDeletedFolder,
        FileThatCannotSync, AfterRestart, NewPair, AnotherFolder, Above, OtherCopyAbsent, MissingOnEmptiedSide, FolderAboveDeleted, OnlineOnly }.Select(check => new Check(check.Method.Name, check))]);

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

    private static Task EditOnEitherSide() => UntickChecks.BothWays(async c =>
    {
        await c.Start("E/edit.txt", "E/same.txt", "K/edit.txt", "K/same.txt");
        c.Hold();
        c.Change(true, "E/edit.txt", Newer); await c.Seen(true, "E/edit.txt", 4);
        c.Change(false, "K/edit.txt", Newer); await c.Seen(false, "K/edit.txt", 4);
        await c.Save("E", "K");
        Check.Require(Pair(c.F, c.Id).Rules is { Exclusions.Count: 0, Removals: [{ Started: false }, { Started: false }] }, c.State + ": a folder with an unsent edit does not wait");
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
        await HostWaits.FromPair(c.F.Host, c.Id, "the start asks Dropbox", Entered(c.Reader));
        c.Change(c.PcEmptied, "F/edit.txt", Newer); await c.Seen(c.PcEmptied, "F/edit.txt", 4);
        c.Waits("F");
        gate.SetResult();
        await c.LeftOut("F", "G");
        await c.Require("F/edit.txt", null, 4); await c.Require("F/same.txt", null, 3);
        static async Task<bool> Entered(GatedReader reader) { await reader.ProbeEntered.Task; return true; }
    });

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
        using (var held = new FileStream(c.OnPc(file), FileMode.OpenOrCreate, FileAccess.ReadWrite, Shared))
        {
            held.Write(Newer); held.Flush(true);
            c.Change(false, "F", null);
            await Until(() => !File.Exists(c.OnPc("F/same.txt")), "the other files of the deleted folder go");
            await LaterFile(c);
            Check.Require(File.Exists(c.OnPc(file)) && new FileInfo(c.OnPc(file)).Length == Newer.Length, "The open file went with its folder");
            Check.Require(!await InDropbox(c.F, $"/{UntickChecks.Case.Name}/{file}"), "The file was uploaded before it was closed");
        }
        await Until(async () => await InDropbox(c.F, $"/{UntickChecks.Case.Name}/{file}") && Idle(c.F, c.Id), "the closed file is in Dropbox");
        await c.Require(file, 4, 4); await c.Require("F/same.txt", null, null);
        using var there = c.F.Cloud.OpenRevision(c.KeptCopy(file)); using var bytes = new MemoryStream(); await there.CopyToAsync(bytes);
        Check.Require(File.ReadAllBytes(c.OnPc(file)).SequenceEqual(Newer) && bytes.ToArray().SequenceEqual(Newer), "The PC or Dropbox has other content than the closed file");
    });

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

    // The first sync runs with the choices of the pair, also with Match exactly in favour of the emptied side: outside the folder the loser's file goes,
    // inside it nothing goes on the side that keeps it.
    private static Task NewPair() => UntickChecks.BothWays(async c =>
    {
        foreach (var oneSide in new[] { FolderStateChange.Keep, FolderStateChange.Match })
        {
            if (c.Id != "") { await c.F.Host.Remove(c.Id, null, default); Directory.Delete(c.OnPc(""), true); c.F.Cloud.User.Delete("/" + UntickChecks.Case.Name); }
            var match = oneSide == FolderStateChange.Match;
            await c.New(oneSide, c.PcEmptied ? OptionKeys.PcValue : OptionKeys.DropboxValue, ["F/both.txt", "F/emptied.txt", "both.txt"], ["F/both.txt", "F/kept.txt", "both.txt", "loser.txt"]);
            await Until(() => Pair(c.F, c.Id).FirstSyncDone, c.State + ": the first sync");
            await c.LeftOut("F");
            await c.Require("F/both.txt", null, 3); await c.Require("F/emptied.txt", null, 3); await c.Require("F/kept.txt", null, 3); await c.Require("both.txt", 3, 3);
            await c.Require("loser.txt", match ? null : 3, match ? null : 3);
        }
    });

    private static Task AnotherFolder() => UntickChecks.BothWays(async c =>
    {
        await c.Start("F/dropbox.txt", "F/both.txt");
        var before = c.OnPc("F/both.txt"); var other = c.F.Folder.CreateSubdirectory("Other").FullName;
        Directory.CreateDirectory(Path.Combine(other, "F")); foreach (var name in new[] { "both.txt", "pc.txt" }) File.WriteAllBytes(Path.Combine(other, "F", name), Bytes);
        await c.Move(other);
        await Until(() => Pair(c.F, c.Id).FirstSyncDone, c.State + ": the first sync");
        await c.LeftOut("F");
        foreach (var name in new[] { "dropbox.txt", "both.txt", "pc.txt" }) await c.Require("F/" + name, null, 3);
        Check.Require(File.Exists(before), c.State + ": the folder the pair left was changed");
    });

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

    // The folder is new on the side that keeps it: it goes across and is taken off there again.
    private static Task OtherCopyAbsent() => UntickChecks.BothWays(async c =>
    {
        await c.Start("x.txt");
        c.Hold();
        c.Change(false, "F/new.txt", Bytes); await c.Seen(false, "F/new.txt", 3);
        await c.Save("F");
        c.Waits("F");
        c.Release();
        await c.LeftOut("F");
        await c.Require("F/new.txt", null, 3);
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
