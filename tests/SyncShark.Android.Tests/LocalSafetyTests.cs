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
            case "unreadable range item": await LocalNameTests.CheckRange(disk, pair, lookup: false); return;
            case "unreadable range parent": await LocalNameTests.CheckRange(disk, pair, lookup: true); return;
        }
        var expected = files.Read(pair, name)!;
        if (scenario == "changed upload")
        {
            using var source = files.Source(pair, name, expected);
            Check.Require(source.ReadByte() == old[0], scenario);
            File.Move(target, target + ".original"); File.WriteAllBytes(target, arrival);
            try { await source.CopyToAsync(Stream.Null); throw new InvalidDataException("Accepted changed upload"); }
            catch (IOException) when (source.Failure is ChangedUnderneathException) { return; }
        }
        await CheckPlacement(disk, context, scenario, pair, name, expected, old, replacement, arrival);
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
        using var hash = new ContentHash();
        var lines = new List<string>();
        if (scenario == "place recycle log")
            files = new LocalWrites(new TestStorage.BinContext(context, disk.State), SettingsParser.Load(), new PollLog(lines.Add));
        try
        {
            await files.Place(pair, name, Remote(replacement), expected, body, hash, () => Task.FromResult(true), default);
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

    // A link that leads to the expected file is not that file, and an open file stays the one that was opened when its name goes to another.
    private static void CheckLink(TestStorage disk, byte[] old, byte[] arrival)
    {
        var file = Path.Combine(disk.State, "file");
        var link = Path.Combine(disk.State, "link");
        File.WriteAllBytes(file, old);
        File.CreateSymbolicLink(link, file);
        var facts = LocalInventory.Read(file);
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
        await using var observer = new ChangeObserver(null!, SettingsParser.Load() with { StoreBatchRows = 1 }, disk.Files);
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
