using SyncShark.Android.Storage;
using SyncShark.Dropbox;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;

namespace SyncShark.Android.Tests;

internal static class LocalSafetyTests
{
    internal static async Task Run(TestStorage disk, Context context, string scenario)
    {
        var files = disk.Files;
        var pair = disk.Pair("pair", disk.Root, "/pair", new([], []), "root", "ns");
        const string name = "item";
        var target = Path.Combine(disk.Root, name);
        byte[] old = [3, 1], replacement = [2, 7], arrival = [4, 9];
        File.WriteAllBytes(target, old);
        switch (scenario)
        {
            case "component bytes": LocalNameTests.CheckComponentBytes(files); return;
            case "link for a file": CheckLink(disk, old, arrival); return;
            case "stage custody": await CheckStageCustody(disk, pair, old, arrival); return;
            case "bin makes room": await PrivateBinTests.CheckBinRoom(context, pair, name, old, replacement); return;
            case "download larger than the bin": await PrivateBinTests.CheckOversized(disk, pair, name, old); return;
            case "failed keep leaves no entry": await PrivateBinTests.CheckEmptyEntry(disk, pair, name); return;
            case "restore makes no room from itself": await PrivateBinTests.CheckRestoreRoom(context, disk, pair, old); return;
            case "refused version": await PrivateBinTests.CheckRefusedVersion(disk, pair, name, old, arrival); return;
            case "loss ends the walk": await CheckLostWalk(disk, pair); return;
            case "cut-off capitals rename": await LocalNameTests.CheckCapitals(disk, pair); return;
            case "long capitals rename": await LocalNameTests.CheckLongCapitals(disk, pair); return;
            case "range spelling":
                await LocalNameTests.CheckSpelling(disk, pair, target);
                return;
            case "range with a refused name": await CheckRefusedRange(disk, pair); return;
            case "replaced stage":
                using (var apart = new TestStorage(context)) await Run(apart, context, "edited stage");
                break;
            case "unreadable range item": await LocalNameTests.CheckRange(disk, pair, lookup: false); return;
            case "unreadable range parent": await LocalNameTests.CheckRange(disk, pair, lookup: true); return;
        }
        var expected = files.Read(pair, name)!;
        if (scenario == "changed upload")
        {
            foreach (var written in new[] { false, true }) await CheckOpenings(files, pair, name, old, arrival, written);
            foreach (var begun in new[] { false, true }) await CheckEditWhileOpen(files, pair, name, old, arrival, begun);
            File.WriteAllBytes(target, old);
            expected = files.Read(pair, name)!;
            using var source = files.Source(pair, name, expected);
            Check.Require(source.ReadByte() == old[0], scenario);
            File.Move(target, target + ".original"); File.WriteAllBytes(target, arrival);
            try { await source.CopyToAsync(Stream.Null); throw new InvalidDataException("Accepted changed upload"); }
            catch (IOException) when (source.Failure is ChangedUnderneathException) { return; }
        }
        await CheckPlacement(disk, context, scenario, pair, name, expected, old, replacement, arrival);
        if (scenario == "occupied target") await CheckRenamedParent(files, pair, old, replacement);
    }

    private static async Task CheckRenamedParent(LocalWrites files, PairDef pair, byte[] old, byte[] replacement)
    {
        const string folder = "before", path = folder + "/item";
        var before = Path.Combine(pair.LocalRoot, folder);
        var after = Path.Combine(pair.LocalRoot, "after");
        using var first = new MemoryStream(old);
        using var hash = new ContentHash();
        var placed = await StageLimit.Run("place in a missing folder", token => files.Place(pair, path, Remote(old), null, first, hash, () => Task.FromResult(true), token));
        Directory.Move(before, after);
        using var edit = new MemoryStream(replacement);
        using var digest = new ContentHash();
        try
        {
            await StageLimit.Run("replace under a renamed folder", token => files.Place(pair, path, Remote(replacement), placed.Facts, edit, digest, () => Task.FromResult(true), token));
            throw new InvalidDataException("Accepted a replacement at the old name");
        }
        catch (ChangedUnderneathException) { }
        Check.Require(!Directory.Exists(before), "A replacement brought back the renamed folder");
        Check.Require(edit.Position == 0 && File.ReadAllBytes(Path.Combine(after, Path.GetFileName(path))).SequenceEqual(old),
            "A replacement read the edit or changed the file in the renamed folder");
    }

    private static async Task CheckPlacement(TestStorage disk, Context context, string scenario, PairDef pair, string name,
        LocalFacts expected, byte[] old, byte[] replacement, byte[] arrival)
    {
        var files = disk.Files;
        var target = Path.Combine(pair.LocalRoot, name);
        if (scenario == "full bin") files = new LocalWrites(new TestStorage.BinContext(context, FullBin(context)), SettingsParser.Load());
        if (scenario == "failed bin copy") File.WriteAllText(Path.Combine(disk.State, ResourceNames.RootBinFolder), "not a directory");
        string? replacedStage = null;
        using var body = new GatedBody(replacement, () => {
            if (scenario == "replaced stage") {
                replacedStage = Directory.GetFiles(disk.Root).Single(p => StageNames.IsStage(Path.GetFileName(p), pair.Id));
                File.Move(replacedStage, replacedStage + ".original"); File.WriteAllBytes(replacedStage, arrival);
            }
            if (scenario == "occupied target") { File.Move(target, target + ".displaced"); File.WriteAllBytes(target, arrival); }
        });
        // The bytes of the stage are checked by now. Another app writes into the same file, which keeps its name, its number and its size.
        Task<bool> Replacing()
        {
            if (scenario == "edited stage")
            {
                replacedStage = Directory.GetFiles(disk.Root).Single(p => StageNames.IsStage(Path.GetFileName(p), pair.Id));
                using var other = new Java.IO.RandomAccessFile(replacedStage, "rw"); // Takes no lock, as another app would not.
                other.Write(arrival);
                other.Close();
            }
            return Task.FromResult(true);
        }
        using var hash = new ContentHash();
        var lines = new List<string>();
        if (scenario == "place recycle log")
            files = new LocalWrites(new TestStorage.BinContext(context, disk.State), SettingsParser.Load(), new PollLog(lines.Add));
        try
        {
            await StageLimit.Run(scenario, token => files.Place(pair, name, Remote(replacement), expected, body, hash, Replacing, token));
            if (scenario != "place recycle log") throw new InvalidDataException("Unexpected placement: " + scenario);
            Check.Require(lines.Single() == LogLine.Of("Issue", nameof(ILocalFiles.Recycle), name, pair.Id, nameof(Outcome.Done)), scenario);
            return;
        }
        catch (ChangedUnderneathException) when (scenario == "occupied target") { }
        catch (ChangedUnderneathException) when (replacedStage != null) {
            Check.Require(File.ReadAllBytes(replacedStage).SequenceEqual(arrival) && (File.Exists(target) && File.ReadAllBytes(target).SequenceEqual(old) ||
                Directory.EnumerateFiles(disk.State, name, SearchOption.AllDirectories).Any(f => File.ReadAllBytes(f).SequenceEqual(old))), scenario);
            return;
        }
        catch (InsufficientSpaceException e) when (scenario == "full bin") { RequireBinFailure(e); }
        catch (ItemFailedException e) when (scenario == "failed bin copy" && e.Cause == TextKey.RecycleFailed) { RequireBinFailure(e); }
        Check.Require(File.ReadAllBytes(target).SequenceEqual(scenario == "occupied target" ? arrival : old), scenario);
    }

    // Another app writes between two openings of one upload, keeps the size and sets the old time back. Without the time at which the file system noted
    // the change, two versions would be joined into one file. A file that is only read between them goes on.
    private static async Task CheckOpenings(LocalWrites files, PairDef pair, string name, byte[] old, byte[] arrival, bool written)
    {
        var path = Path.Combine(pair.LocalRoot, name);
        var expected = files.Read(pair, name)!;
        using var source = new LocalReadStream(() => files.Source(pair, name, expected), expected.Size);
        Check.Require(source.ReadByte() == old[0], "The first opening did not read the file");
        source.Release();
        if (written) await EditUnseen(path, arrival);
        else Check.Require(File.ReadAllBytes(path).SequenceEqual(old), "The file was not free to be read");
        Check.Require(files.Read(pair, name) == expected, "The change shows in the facts, so this proves nothing");
        try { Check.Require(source.ReadByte() == old[1] && !written, "Two versions were read as one file"); }
        catch (IOException) when (written && source.Failure is ChangedUnderneathException) { }
    }

    // The edit falls between the opening and the first byte, or after that byte. Only the time at which the file system noted it tells.
    private static async Task CheckEditWhileOpen(LocalWrites files, PairDef pair, string name, byte[] old, byte[] arrival, bool begun)
    {
        var path = Path.Combine(pair.LocalRoot, name);
        File.WriteAllBytes(path, old);
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch); // A time that can be set back exactly.
        var expected = files.Read(pair, name)!;
        using var source = files.Source(pair, name, expected);
        if (begun) Check.Require(source.ReadByte() == old[0], "The opening moved the position");
        await EditUnseen(path, arrival);
        Check.Require(files.Read(pair, name) == expected, "The edit shows in the facts, so this proves nothing");
        try { source.CopyTo(Stream.Null); throw new InvalidDataException($"Accepted an edit of the open file: begun={begun}"); }
        catch (IOException) when (source.Failure is ChangedUnderneathException) { }
    }

    /// <summary>Another app writes as many bytes into the same file, which may be open, and sets the old time back.</summary>
    internal static Task EditUnseen(string path, byte[] bytes)
    {
        var (time, first) = (File.GetLastWriteTimeUtc(path), StatxMetadata.Stamp(path));
        // The clock of the file system moves in steps; the write must fall into a later one than the file itself.
        return StageLimit.Run("a later step of the file system's clock", token => Task.Run(() => {
            do
            {
                token.ThrowIfCancellationRequested();
                using var other = new Java.IO.RandomAccessFile(path, "rw"); // Takes no lock, as another app would not.
                other.Write(bytes);
                other.Close();
                File.SetLastWriteTimeUtc(path, time);
            } while (StatxMetadata.Stamp(path) is var now && (now.Changed, now.ChangedNs) == (first.Changed, first.ChangedNs));
        }, token));
    }

    // A link that leads to the expected file is not that file, and an open file stays the one that was opened when its name goes to another.
    private static void CheckLink(TestStorage disk, byte[] old, byte[] arrival)
    {
        var file = Path.Combine(disk.State, "file");
        var link = Path.Combine(disk.State, "link");
        File.WriteAllBytes(file, old);
        File.CreateSymbolicLink(link, file);
        var facts = LocalInventory.Read(file);
        Check.Require(LocalInventory.Read(link) == LocalFacts.Unread(false, TextKey.SkipLink) && File.ReadAllBytes(file).SequenceEqual(old) && LocalInventory.Read(file) == facts,
            "A link is left out as a link, and its file stays as it is");
        var shortcut = Path.Combine(disk.State, "file.lnk");
        File.WriteAllBytes(shortcut, old);
        Check.Require(LocalInventory.Read(shortcut) is { IsFolder: false } plain && plain.Size == old.Length, "A file named like a Windows shortcut is no link");
        try { using var followed = UploadSource.Open(link, facts, () => { }); throw new InvalidDataException("A link passed for its file"); }
        catch (ChangedUnderneathException) { }
        using var opened = UploadSource.Open(file, facts, () => { });
        File.Move(file, file + ".original");
        File.WriteAllBytes(file, arrival);
        try { opened.CopyTo(Stream.Null); throw new InvalidDataException("Accepted a file that replaced the open one"); }
        catch (IOException) when (opened.Failure is ChangedUnderneathException) { }
    }

    private static async Task CheckStageCustody(TestStorage disk, PairDef pair, byte[] old, byte[] arrival)
    {
        var own = StageNames.For(pair);
        var other = StageNames.For(pair with { Id = "other" });
        File.WriteAllBytes(own, old);
        File.WriteAllBytes(other, arrival);
        var roots = pair.Roots!;
        foreach (var stale in new[] { roots with { VolumeSerial = roots.VolumeSerial ^ 1 }, roots with { LocalRootFileId = roots.LocalRootFileId + "0" } })
        {
            var changed = pair with { Roots = stale };
            await SyncShark.Core.Act.StageSweep.RecycleAsync(disk.Files, changed, default);
            Check.Require(File.ReadAllBytes(own).SequenceEqual(old), "Sweep touched a stage under a changed root");
            await using ILocalObserver observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
            try
            {
                await foreach (var _ in observer.WalkAsync(changed, new(changed, DriveType.Fixed), null, default))
                    throw new InvalidDataException("Walk used a changed root");
                throw new InvalidDataException("Walk accepted a changed root");
            }
            catch (ChangedUnderneathException e) when (e.InnerException is ItemFailedException { Cause: TextKey.FailRootChanged }) { }
        }
        await SyncShark.Core.Act.StageSweep.RecycleAsync(disk.Files, pair, default);
        var kept = Directory.GetFiles(Path.Combine(disk.State, ResourceNames.RootBinFolder), Path.GetFileName(own), SearchOption.AllDirectories).Single();
        Check.Require(!File.Exists(own) && File.ReadAllBytes(kept).SequenceEqual(old) && File.ReadAllBytes(other).SequenceEqual(arrival), nameof(CheckStageCustody));
    }

    // One pending path is the bound here, so the arrival loses the observation, and the walk ends when it next watches a folder.
    private static async Task CheckLostWalk(TestStorage disk, PairDef pair)
    {
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "folder"));
        var lines = new List<string>();
        await using var observer = new ChangeObserver(null!, SettingsParser.Load() with { StoreBatchRows = 1 }, disk.Files, new PollLog(lines.Add));
        string? lost = null;
        observer.ObservationLost += (_, reason, _) => lost = reason;
        var arrived = false;
        try
        {
            await foreach (var batch in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default))
                if (!arrived && batch.Seen.Any(s => s.Path == "folder"))
                {
                    File.WriteAllText(Path.Combine(pair.LocalRoot, "arrival"), "arrival");
                    arrived = true;
                }
        }
        catch (IOException e) when (arrived && e.Message == nameof(ChangeObserver.ObservationLost))
        {
            Check.Require(lost == nameof(PairObservation.Pending), "The walk ended for another loss: " + lost);
            Check.Require(lines.SequenceEqual([LogLine.Of("Stage", nameof(ChangeObserver.ObservationLost), "", pair.Id + " watcher", nameof(PairObservation.Pending))]), "The log does not say once why the observation was lost");
            return;
        }
        throw new InvalidDataException(arrived ? "The walk went on after its observation was lost" : "The walk never reached the folder");
    }

    // Sync again asks for the recorded spelling of a name with a backslash, which is not the one on the phone.
    private static async Task CheckRefusedRange(TestStorage disk, PairDef pair)
    {
        const string file = @"x\y", folder = @"a\b", child = folder + "/item";
        string At(string path) => Path.Combine(pair.LocalRoot, path);
        Directory.CreateDirectory(At(folder));
        foreach (var name in new[] { file, child }) File.WriteAllText(At(name), name);
        // The walk of one folder asks the store for the unread folders beside it.
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, default);
        await using ILocalObserver observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        var scope = new PathScope(pair, DriveType.Fixed);
        LocalSeen? Asked(string name) => observer.ReadRangeRoot(pair, RelativePaths.StoredPath(name), false, scope, null);
        foreach (var name in new[] { file, folder, child })
            Check.Require(LocalInventory.Read(At(name)) is { } facts && Asked(name) == new LocalSeen(RelativePaths.StoredPath(name), facts), "Sync again did not find " + name);
        Check.Require(Asked(@"gone\y") == new LocalSeen(RelativePaths.StoredPath(@"gone\y"), null), "Sync again found a name that is not there");
        var seen = new List<LocalSeen>();
        await foreach (var batch in observer.WalkAsync(pair, scope, Asked(folder), default)) seen.AddRange(batch.Seen);
        Check.Require(seen.Single() == new LocalSeen(child, LocalInventory.Read(At(child))), "Sync again did not read what the folder holds");
        // On Android a backslash is part of a name: a pair of a folder whose name holds one syncs its items, and a pair inside the reserved folder syncs nothing.
        var holding = new PathScope(new("pair", "Pair", "/storage/Sync Shark Activity\\notes", "/Parent", "provider", "account", new([], []), null, null), DriveType.Fixed);
        Check.Require(!holding.Excludes("item", null, false) && !holding.Hides("item", null, false), "A pair of the device folder with a backslash in its name syncs nothing");
        var reserved = new PathScope(new("pair", "Pair", "/storage/Sync Shark Activity/a", "/Parent", "provider", "account", new([], []), null, null), DriveType.Fixed);
        Check.Require(reserved.Excludes("item", null, false) && reserved.Hides("item", null, false), "A pair of the device folder below the reserved folder syncs its items");
    }

    internal static RemoteFacts Remote(byte[] bytes)
    {
        using var digest = new ContentHash();
        digest.Append(bytes);
        return new(false, "item", "revision", digest.Finish(), bytes.Length, 0);
    }

    internal static string FullBin(Context context)
    {
        var full = Path.Combine(context.NoBackupFilesDir!.AbsolutePath, "full-bin-fixture");
        Check.Require(Directory.Exists(full) && new Java.IO.File(full).UsableSpace == 0, "Missing isolated full-bin mount");
        return full;
    }

    internal static async Task FailedListing(Context context)
    {
        await using var world = new TestHost(context);
        const string id = "pair", folder = "excluded", missing = folder + "/missing";
        var pair = await world.OpenExcluded(id, folder);
        // A non-directory blocks the parent listing. Neither the adapter nor Save may infer an empty side.
        File.WriteAllText(Path.Combine(pair.LocalRoot, folder), folder);
        Check.Require(((ILocalFiles)world.Disk.Files).ResolveFolder(pair, missing) == null, "Failed parent classified as absent");
        await world.Call("pair.setExclusion", new SetExclusion(id, [new(missing + "/chosen", FolderStateChange.Synced)]), ApiResult.Refused);
        Check.Require(world.Definition(id).Rules.Exclusions.SequenceEqual(pair.Rules.Exclusions), "Failed listing rewrote exclusions");
    }

    // The same space error from staging would not exercise custody of the original.
    private static void RequireBinFailure(Exception error) => Check.Require(
        error.StackTrace?.Contains(typeof(PrivateBin).FullName!, StringComparison.Ordinal) == true, error.ToString());
}
