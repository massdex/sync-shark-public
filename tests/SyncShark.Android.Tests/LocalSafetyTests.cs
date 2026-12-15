using SyncShark.Android.Storage;
using SyncShark.Dropbox;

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
        try { await files.Place(pair, name, remote, expected, body, hash, () => Task.FromResult(true), default); throw new InvalidDataException("Unexpected placement: " + scenario); }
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
        var row = observer.ReadRangeRoot(pair, PathNames.Key(exact), false, scope, null);
        Check.Require(row?.Path == exact && row.Facts is { IsFolder: false } &&
            observer.ReadRangeRoot(pair, PathNames.Key(exact + "/child"), false, scope, null) == null, nameof(CheckSpelling));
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
            var key = PathNames.Key(lookup ? path + "/child" : path);
            try
            {
                var row = observer.ReadRangeRoot(pair, key, false, new(pair, DriveType.Fixed), null);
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
