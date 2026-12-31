using SyncShark.Android.Storage;
using static SyncShark.Core.Store.AppSettingsEdits;

namespace SyncShark.Android.Tests;

internal static class UpdateTests
{
    // Reopen the actual on-disk store and bin. This is not an APK replacement test.
    internal static async Task Reopen(Context context)
    {
        const string id = "pair", leaf = "saved";
        byte[] bytes = Guid.NewGuid().ToByteArray();
        await using var host = new TestHost(context);
        await host.Open(); await host.Add(id);
        var pair = host.Definition(id);
        await host.Store.SetAppSettingsAsync(false, null, null, null, default, mobileData: false);
        File.WriteAllBytes(Path.Combine(pair.LocalRoot, leaf), bytes);
        var files = host.Disk.Files;
        var retained = (await files.Recycle(pair, leaf, files.Read(pair, leaf)!, default))!.Value;
        using var hash = new SyncShark.Dropbox.ContentHash(); hash.Append(bytes);
        var source = new RemoteFacts(false,"file","rev",hash.Finish(),bytes.Length,1);
        Task<(LocalFacts Facts, string? Kept)?> Restore(RemoteFacts version) => files.TryRestore(pair, "restored", version, null, retained,
            () => new SyncShark.Dropbox.ContentHash(), () => throw new InvalidOperationException(), default);
        Check.Require(await Restore(source with { Hash="different" }) == null && !File.Exists(Path.Combine(pair.LocalRoot,"restored")), "Corrupt copy installed");
        Check.Require(await Restore(source) != null && File.ReadAllBytes(Path.Combine(pair.LocalRoot,"restored")).SequenceEqual(bytes), "Private copy did not install");
        await host.Stop();
        using var after = new TestStorage.BinContext(context, host.Disk.State);
        await host.Open();
        var reopened = host.Definition(id);
        Check.Require(reopened.LocalRoot == pair.LocalRoot && reopened.RemoteRoot == pair.RemoteRoot && reopened.ConnectionId == pair.ConnectionId, nameof(TestHost.Definition));
        Check.Require(host.Store.AppSettings.MobileData == false, nameof(AppSettings.MobileData));
        var bin = Path.Combine(FolderAccess.DataRoot(after), ResourceNames.RootBinFolder);
        Check.Require((await host.Disk.Files.Bin.SizeAsync(default)) == bytes.Length && File.ReadAllBytes(Directory.EnumerateFiles(bin, leaf, SearchOption.AllDirectories).Single()).SequenceEqual(bytes), nameof(PrivateBin.SizeAsync));
        await host.Start();
        Check.Require(Screens.ScreenHost.Value<PrivateBinSize[]>(await host.Call("bin.empty", new { preview = true })).Single().Bytes == bytes.Length, "Host size differs from private bytes");
        Check.Require(await files.Bin.SizeAsync(default) == bytes.Length, "Preview removed a retained file");
        await host.Call("bin.empty", new { preview = false });
        Check.Require(await files.Bin.SizeAsync(default) == 0 && !Directory.EnumerateFiles(bin, leaf, SearchOption.AllDirectories).Any(), "Confirmed empty retained the file");
        await host.Stop();
        // A directory with a nested child and a sibling exercises postorder removal and the private copy layout.
        var tree = Path.Combine(pair.LocalRoot, "subtree");
        var nested = Directory.CreateDirectory(Path.Combine(tree, leaf));
        File.WriteAllBytes(Path.Combine(nested.FullName, leaf), bytes);
        File.WriteAllBytes(Path.Combine(tree, id), bytes);
        await files.Recycle(pair, Path.GetFileName(tree), files.Read(pair, Path.GetFileName(tree))!, default);
        var copy = Directory.EnumerateDirectories(bin, Path.GetFileName(tree), SearchOption.AllDirectories).Single();
        Check.Require(!Directory.Exists(tree) && File.ReadAllBytes(Path.Combine(copy, leaf, leaf)).SequenceEqual(bytes) &&
            File.ReadAllBytes(Path.Combine(copy, id)).SequenceEqual(bytes), nameof(LocalWrites.Recycle));
        const string decomposed = "Cafe\u0301";
        Directory.CreateDirectory(Path.Combine(tree, decomposed));
        File.WriteAllBytes(Path.Combine(tree, decomposed, leaf), bytes);
        var folder = (await files.Recycle(pair, Path.GetFileName(tree), files.Read(pair, Path.GetFileName(tree))!, default))!.Value;
        var hint = (folder.Entry, PathNames.Child(PathNames.Child(folder.Path, PathNames.Composed(decomposed)), leaf));
        Check.Require(await files.TryRestore(pair,"nested",source,null,hint,() => new SyncShark.Dropbox.ContentHash(),
            () => throw new InvalidOperationException(),default) != null && File.ReadAllBytes(Path.Combine(pair.LocalRoot,"nested")).SequenceEqual(bytes),
            "A composed hint missed the retained device spelling");
        await Interrupted(files, pair, bin, bytes);
        await InterruptedFolders(files, pair, bin, bytes);
    }

    private static async Task Interrupted(LocalWrites files, PairDef pair, string bin, byte[] bytes)
    {
        const string name = "interrupted";
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, name));
        File.WriteAllBytes(Path.Combine(folder.FullName, "one"), bytes);
        File.WriteAllBytes(Path.Combine(folder.FullName, "two"), bytes);
        // Lock the last enumerated sibling without changing directory order. The first must already be in custody when copying the second fails.
        var siblings = Directory.GetFiles(folder.FullName);
        using (File.Open(siblings[1], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try { await files.Recycle(pair, name, files.Read(pair, name)!, default); throw new InvalidDataException("Expected locked sibling to interrupt recycle"); }
            catch (ItemFailedException e) when (e.Cause == TextKey.RecycleFailed) { }
        }
        var kept = Directory.EnumerateDirectories(bin, name, SearchOption.AllDirectories).Single();
        Check.Require(!File.Exists(siblings[0]) && File.ReadAllBytes(Path.Combine(kept, Path.GetFileName(siblings[0]))).SequenceEqual(bytes) &&
            File.ReadAllBytes(siblings[1]).SequenceEqual(bytes), nameof(Interrupted));
    }

    // An empty folder that is already in the bin has no other copy left when a later sibling fails.
    private static async Task InterruptedFolders(LocalWrites files, PairDef pair, string bin, byte[] bytes)
    {
        const string name = "folders";
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, name));
        foreach (var child in new[] { "one", "two" }) folder.CreateSubdirectory(child);
        var siblings = Directory.GetFileSystemEntries(folder.FullName);
        var locked = Path.Combine(siblings[1], "locked");
        File.WriteAllBytes(locked, bytes);
        async Task Refused()
        {
            using var held = File.Open(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            try { await files.Recycle(pair, name, files.Read(pair, name)!, default); throw new InvalidDataException("Expected the locked file to interrupt recycle"); }
            catch (ItemFailedException e) when (e.Cause == TextKey.RecycleFailed) { }
        }

        await Refused();
        Check.Require(!Directory.Exists(siblings[0]) && Directory.Exists(siblings[1]), "The recycle did not stop between the two folders");
        var kept = Directory.EnumerateDirectories(bin, name, SearchOption.AllDirectories).SingleOrDefault();
        Check.Require(kept != null && Directory.Exists(Path.Combine(kept, Path.GetFileName(siblings[0]))), "A failed recycle lost the empty folder it had already moved");
        Check.Require(!Directory.Exists(Path.Combine(kept!, Path.GetFileName(siblings[1]))), "The bin holds a folder that never left its place");
        // Now the first thing to move fails, so there is nothing to keep.
        var entries = Directory.GetDirectories(bin).Length;
        await Refused();
        Check.Require(Directory.GetDirectories(bin).Length == entries && File.ReadAllBytes(locked).SequenceEqual(bytes), "A recycle that moved nothing left a bin entry or changed the file");
    }
}
