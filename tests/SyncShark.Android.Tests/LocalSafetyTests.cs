using SyncShark.Android.Storage;
using SyncShark.Dropbox;
using SyncShark.Cli.Shared.Api;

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
            case "component bytes": CheckComponentBytes(files); return;
            case "stage custody": await CheckStageCustody(disk, pair, old, arrival); return;
            case "range spelling":
                await CheckSpelling(disk, pair, target);
                return;
            case "unreadable range item": await CheckRange(disk, pair, lookup: false); return;
            case "unreadable range parent": await CheckRange(disk, pair, lookup: true); return;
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
        if (scenario == "full bin")
        {
            var full = Path.Combine(context.NoBackupFilesDir!.AbsolutePath, "full-bin-fixture");
            Check.Require(Directory.Exists(full) && new Java.IO.File(full).UsableSpace == 0, "Missing isolated full-bin mount");
            files = new LocalWrites(new TestStorage.BinContext(context, full), SettingsParser.Load());
        }
        if (scenario == "failed bin copy") File.WriteAllText(Path.Combine(disk.State, ResourceNames.RootBinFolder), "not a directory");
        string? replacedStage = null;
        using var body = new GatedBody(replacement, () => {
            if (scenario == "replaced stage") {
                replacedStage = Directory.GetFiles(disk.Root).Single(p => StageNames.IsStage(Path.GetFileName(p), pair.Id));
                File.Move(replacedStage, replacedStage + ".original"); File.WriteAllBytes(replacedStage, arrival);
            }
            if (scenario == "occupied target") { File.Move(target, target + ".displaced"); File.WriteAllBytes(target, arrival); }
        });
        using var digest = new ContentHash();
        digest.Append(replacement);
        var remote = new RemoteFacts(false, "item", "revision", digest.Finish(), replacement.Length, 0);
        using var hash = new ContentHash();
        var lines = new List<string>();
        if (scenario == "place recycle log")
            files = new LocalWrites(new TestStorage.BinContext(context, disk.State), SettingsParser.Load(), new ObserverMoveTests.PollLog(lines.Add));
        try
        {
            await files.Place(pair, name, remote, expected, body, hash, () => Task.FromResult(true), default);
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
    private static void CheckComponentBytes(LocalWrites files)
    {
        // 127 two-byte characters and one ASCII character fit; the next byte does not.
        var limit = new string('é', 127) + "x";
        files.CheckName("parent/" + limit);
        try { files.CheckName("parent/" + limit + "x"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailNameForbidden) { return; }
        throw new InvalidDataException("Accepted an oversized component");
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

    private static async Task CheckSpelling(TestStorage disk, PairDef pair, string target)
    {
        await using ILocalObserver observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
        const string exact = "MixedCase";
        File.Move(target, Path.Combine(pair.LocalRoot, exact));
        var scope = new PathScope(pair, DriveType.Fixed);
        var row = observer.ReadRangeRoot(pair, "mixedcase", false, scope, null);
        Check.Require(row?.Path == exact && row.Facts is { IsFolder: false } &&
            observer.ReadRangeRoot(pair, exact + "/child", false, scope, null) is { Facts: null } &&
            observer.ReadRangeRoot(pair, "missing", false, scope, null) == new LocalSeen("missing", null), nameof(CheckSpelling));
        const string folder = "i\u0307", child = folder + "/child";
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        File.WriteAllText(Path.Combine(pair.LocalRoot, child), child);
        var selected = observer.ReadRangeRoot(pair, folder, false, scope, null);
        Check.Require(selected is { Path: folder, Facts.IsFolder: true }, "Recomposed a folded key");
        var seen = new List<LocalSeen>();
        await foreach (var batch in observer.WalkAsync(pair, scope, selected, default)) seen.AddRange(batch.Seen);
        Check.Require(seen.Single() == new LocalSeen(child, disk.Files.Read(pair, child)), "Wrong physical child");
        var hidden = new PathScope(pair with { Rules = new([new(folder)], []) }, DriveType.Fixed);
        Check.Require(observer.ReadRangeRoot(pair, child, false, hidden, null) == null, "Hidden child was observed");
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

    internal static async Task SpellingOnDisk(Context context, bool shared)
    {
        using var disk = new TestStorage(context);
        var pair = disk.Pair("pair", disk.Root, "", new([], []), "", "");
        // The private directory is for unbound reads only; the picker never admits it as a root.
        if (!shared) pair = pair with { LocalRoot = Directory.CreateDirectory(Path.Combine(disk.State, "names")).FullName, Roots = null };
        const string physical = "cafe\u0301", composed = "caf\u00e9";
        var file = Path.Combine(pair.LocalRoot, physical);
        File.WriteAllBytes(file, [1]);
        using var original = global::Android.Systems.Os.Lstat(file)!;
        var alias = Path.Combine(pair.LocalRoot, composed);
        var folded = File.Exists(alias);
        if (folded)
        {
            using var same = global::Android.Systems.Os.Lstat(alias)!;
            Check.Require(same.StIno == original.StIno, "Canonical alias opened a different inode");
        }
        Check.Require(Directory.GetFiles(pair.LocalRoot).Single() == file &&
            LocalInventory.Read(pair, composed)?.FileId == original.StIno, "Missing decomposed file");
        // Each Hangul syllable is three UTF-8 bytes, but its three Jamo take nine.
        var longName = new string('\uac01', 30);
        var longFile = Path.Combine(pair.LocalRoot, longName);
        File.WriteAllBytes(longFile, []);
        Check.Require(LocalInventory.Read(pair, longName) is { Size: 0 }, "Valid composed name rejected");
        File.Delete(longFile);
        Check.Require(LocalInventory.Read(pair, longName) == null, "Oversized alternate was probed");
        if (shared) await ReplaceSpelling(disk, pair, composed, folded ? alias : file);
    }

    private static async Task ReplaceSpelling(TestStorage disk, PairDef pair, string path, string target)
    {
        ILocalFiles files = disk.Files;
        var expected = files.Read(pair, path)!;
        using (var input = files.Source(pair, path, expected))
            Check.Require(input.ReadByte() == 1 && input.ReadByte() < 0, "Upload missed decomposed source");
        byte[] bytes = [2, 3];
        using var digest = new ContentHash();
        digest.Append(bytes);
        var remote = new RemoteFacts(false, "id", "rev", digest.Finish(), bytes.Length, 0);
        using var hash = new ContentHash();
        using var body = new MemoryStream(bytes);
        await files.Place(pair, path, remote, expected, body, hash, () => Task.FromResult(true), default);
        Check.Require(Directory.GetFiles(pair.LocalRoot).Length == 1 && File.ReadAllBytes(target).SequenceEqual(bytes) &&
            Directory.EnumerateFiles(disk.State, "*", SearchOption.AllDirectories).Any(f => File.ReadAllBytes(f).SequenceEqual(new byte[] { 1 })),
            "Replacement changed the selected name, created a twin or lost the original");
        const string incoming = "e\u0301", wanted = "\u00e9";
        using var race = new GatedBody(bytes, () => File.WriteAllBytes(Path.Combine(pair.LocalRoot, incoming), [4]));
        using var raceHash = new ContentHash();
        try
        {
            await files.Place(pair, wanted, remote, null, race, raceHash, () => Task.FromResult(true), default);
            throw new InvalidDataException("Accepted a decomposed arrival during download");
        }
        catch (ChangedUnderneathException)
        {
            Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, incoming)).SequenceEqual(new byte[] { 4 }) &&
                Directory.GetFiles(pair.LocalRoot).Length == 2, "Arrival was overwritten or duplicated");
        }
    }

    private static async Task CheckRange(TestStorage disk, PairDef pair, bool lookup)
    {
        // Linux limits.h: a syscall path (including NUL) fits PATH_MAX bytes. Rename a
        // prepared subtree so readdir can list its children but their full paths no longer fit.
        const int pathMax = 4096, nameMax = 255;
        const string leaf = "MixedCase";
        var shortRoot = Directory.CreateDirectory(Path.Combine(disk.Root, "short")).FullName;
        if (lookup) Directory.CreateDirectory(Path.Combine(shortRoot, leaf));
        else File.WriteAllText(Path.Combine(shortRoot, leaf), leaf);
        var parent = disk.Root;
        var remaining = pathMax - leaf.Length - System.Text.Encoding.UTF8.GetByteCount(parent);
        while (remaining > nameMax + 1)
        {
            // Leave room for the final slash and a nonempty name.
            var length = Math.Min(nameMax, remaining - 3);
            parent = Directory.CreateDirectory(Path.Combine(parent, new string('p', length))).FullName;
            remaining -= length + 1;
        }
        var deep = Path.Combine(parent, new string('d', remaining - 1));
        Directory.Move(shortRoot, deep);
        try
        {
            await using ILocalObserver observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
            var path = Path.GetRelativePath(disk.Root, Path.Combine(deep, leaf));
            var requested = lookup ? path + "/child" : path;
            if (lookup) Check.Require(((ILocalFiles)disk.Files).ResolveFolder(pair, requested) == null, "Unproved miss was empty");
            try
            {
                var row = observer.ReadRangeRoot(pair, requested, false, new(pair, DriveType.Fixed), null);
                Check.Require(!lookup && row?.Path == path && row.Facts is { IsFolder: false, Size: -1 }, nameof(CheckRange));
            }
            catch (PathTooLongException) when (lookup) { } // Failed enumeration is not an unreadable row.
        }
        finally { Directory.Move(deep, shortRoot); }
    }

    // The same space error from staging would not exercise custody of the original.
    private static void RequireBinFailure(Exception error) => Check.Require(
        error.StackTrace?.Contains(typeof(PrivateBin).FullName!, StringComparison.Ordinal) == true, error.ToString());
}
