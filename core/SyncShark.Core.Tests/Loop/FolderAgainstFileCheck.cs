using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder that only this device has loses to a file of its name in Dropbox. While the bin refuses something in it the folder stays with its notice; then all of it is in the bin.</summary>
internal static class FolderAgainstFileCheck
{
    private const string Item = "item", Free = Item + "/free", Held = Item + "/sub/held";

    public static Task Run() => Check.All([new("an ordinary change", () => BinRefuses(null)), new("the folder syncs again", () => BinRefuses(Item))]);

    private static async Task BinRefuses(string? syncsAgain)
    {
        byte[] free = Guid.NewGuid().ToByteArray(), held = Guid.NewGuid().ToByteArray(), dropbox = [3];
        await using var f = await PressedRetryCheck.Pressed.Open(p =>
        {
            Directory.CreateDirectory(p.At(Item + "/sub")); File.WriteAllBytes(p.At(Free), free); File.WriteAllBytes(p.At(Held), held);
            p.cloud.User.Create("/Parent/" + Item, dropbox);
        }, syncsAgain);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [.. new[] { Item, Free, Item + "/sub", Held }.Select(f.Seen)], null, default);
        await f.FromDropbox(Item, facts => facts);
        bool Kept(string path, byte[] bytes) => File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(bytes);
        bool InBin(byte[] bytes) => new RecycleBinReader().RecoveredVersions(PcUser.Bin).Contains(VersionLedger.Id(bytes));
        using (File.Open(f.At(Held), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await f.Comes("the bin refused the folder", () => f.Row(Item)?.LastError == nameof(TextKey.RecycleFailed));
            Check.Require(Kept(Held, held) && (Kept(Free, free) || InBin(free)), "A version was lost while the bin refused the folder");
        }
        await f.Comes("Dropbox's file took the folder's place", () => f.Row(Item)?.Base != null && Kept(Item, dropbox)); // Recorded first: until then the file can still be open.
        Check.Require(InBin(free) && InBin(held), "A file of the folder is not in the bin");
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later")); // By then the journal has told the placed file, too.
        // The notice names no bin entry, so it does not offer this device's version.
        Check.Require(f.Row(Item)!.LastError == nameof(TextKey.InfoTieRemoteWon), "The notice of the folder is " + f.Row(Item)!.LastError);
    }
}
