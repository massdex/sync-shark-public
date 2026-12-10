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
        var expected = files.Read(pair, name)!;
        if (scenario == "changed upload")
        {
            using var source = files.Source(pair, name, expected);
            Check.Require(source.ReadByte() == old[0], scenario);
            File.Move(target, target + ".original");
            File.WriteAllBytes(target, arrival);
            try { await source.CopyToAsync(Stream.Null); throw new InvalidDataException("Accepted changed upload"); }
            catch (IOException) when (source.Failure is ChangedUnderneathException) { return; }
        }
        if (scenario == "full bin")
        {
            var full = Path.Combine(context.NoBackupFilesDir!.AbsolutePath, "full-bin-fixture");
            Check.Require(Directory.Exists(full) && new Java.IO.File(full).UsableSpace == 0, "Missing isolated full-bin mount");
            files = new LocalWrites(new TestStorage.BinContext(context, full), SettingsParser.Load());
        }
        if (scenario == "failed bin copy") File.WriteAllText(Path.Combine(disk.State, ResourceNames.RootBinFolder), "not a directory");
        using var body = new GatedBody(replacement, () => {
            if (scenario == "occupied target") { File.Move(target, target + ".displaced"); File.WriteAllBytes(target, arrival); }
        });
        using var digest = new ContentHash();
        digest.Append(replacement);
        var remote = new RemoteFacts(false, "item", "revision", digest.Finish(), replacement.Length, 0);
        using var hash = new ContentHash();
        try { await files.Place(pair, name, remote, expected, body, hash, () => Task.FromResult(true), default); throw new InvalidDataException("Unexpected placement: " + scenario); }
        catch (ChangedUnderneathException) when (scenario == "occupied target") { }
        catch (InsufficientSpaceException e) when (scenario == "full bin") { RequireBinFailure(e); }
        catch (ItemFailedException e) when (scenario == "failed bin copy" && e.Cause == TextKey.RecycleFailed) { RequireBinFailure(e); }
        Check.Require(File.ReadAllBytes(target).SequenceEqual(scenario == "occupied target" ? arrival : old), scenario);
    }
    // The same space error from staging would not exercise custody of the original.
    private static void RequireBinFailure(Exception error) => Check.Require(
        error.StackTrace?.Contains(typeof(PrivateBin).FullName!, StringComparison.Ordinal) == true, error.ToString());
}
