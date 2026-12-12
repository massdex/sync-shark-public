using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

internal static class UpdateTests
{
    // Reopen the actual on-disk store and bin. This is not an APK replacement test.
    internal static async Task Reopen(Context context)
    {
        const string id = "pair", leaf = "saved";
        byte[] bytes = Guid.NewGuid().ToByteArray();
        await using var host = new TestHost(context);
        using var before = new TestStorage.BinContext(context, host.Disk.State);
        await host.Open(); await host.Add(id);
        var pair = host.Definition(id);
        NetworkPolicy.SetMobileData(before, false);
        File.WriteAllBytes(Path.Combine(pair.LocalRoot, leaf), bytes);
        var files = host.Disk.Files;
        await files.Recycle(pair, leaf, files.Read(pair, leaf)!, default);
        await host.Stop();
        using var after = new TestStorage.BinContext(context, host.Disk.State);
        await host.Open();
        var reopened = host.Definition(id);
        Check.Require(reopened.LocalRoot == pair.LocalRoot && reopened.RemoteRoot == pair.RemoteRoot && reopened.ConnectionId == pair.ConnectionId, nameof(TestHost.Definition));
        Check.Require(!NetworkPolicy.AllowsMobileData(after), nameof(NetworkPolicy.AllowsMobileData));
        var bin = Path.Combine(FolderAccess.DataRoot(after), ResourceNames.RootBinFolder);
        Check.Require((await host.Disk.Files.Bin.SizeAsync(default)) == bytes.Length && File.ReadAllBytes(Directory.EnumerateFiles(bin, leaf, SearchOption.AllDirectories).Single()).SequenceEqual(bytes), nameof(PrivateBin.SizeAsync));
        await host.Start();
        await host.Call("bin.empty", new { preview = true });
        Check.Require(await files.Bin.SizeAsync(default) == bytes.Length, "Preview removed a retained file");
        await host.Call("bin.empty", new { preview = false });
        Check.Require(await files.Bin.SizeAsync(default) == 0 && !Directory.EnumerateFiles(bin, leaf, SearchOption.AllDirectories).Any(), "Confirmed empty retained the file");
    }
}
