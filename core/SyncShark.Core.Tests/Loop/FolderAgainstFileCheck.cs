using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder that only this device has loses to a file of its name in Dropbox. While the bin refuses something in it the folder stays with its notice; then all of it is in the bin.
/// The folder with the reserved name is not seen: a file of that name is decided as if alone, and cannot take the folder's place.</summary>
internal static class FolderAgainstFileCheck
{
    private const string Item = "item", Free = Item + "/free", Held = Item + "/sub/held";

    // The choices of a first sync; the last one has a file that was deleted in Dropbox after its last change on the PC.
    private static readonly (FirstRunPolicy Differs, OneSidePolicy OneSide, bool DeletedLater)[] Choices =
    [
        (FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, false), (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, false),
        (FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, false), (FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly, false),
        (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, true),
    ];

    public static Task Run() => Check.All([new("an ordinary change", () => BinRefuses(null)), new("the folder syncs again", () => BinRefuses(Item)),
        .. from onPc in new[] { false, true } select new Check($"a file of the reserved name, made on the PC: {onPc}", () => FileOfReservedName(onPc)),
        .. from onPc in new[] { false, true } from c in Choices where onPc || !c.DeletedLater
           select new Check($"a file opposite the reserved folder, on the PC: {onPc}, {c}", () => FileAgainstReservedFolder(onPc, c.Differs, c.OneSide, c.DeletedLater))]);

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

    private static void RequireTrees(SyncedPair f, TreeEntry[] pc, TreeEntry[] dropbox)
    {
        TreeCompare.Equal(pc, PcUser.Local(f.pair.LocalRoot), "PC");
        TreeCompare.Equal(dropbox, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox");
    }

    // A file of the reserved name syncs while the other side has nothing there: when it is new, edited and deleted.
    private static async Task FileOfReservedName(bool onPc)
    {
        string name = IgnoreRule.Reserved.Value;
        await using var f = await SyncedPair.Synced("beside");
        f.Files = PcUser.Device(f.pc.OwnBin);
        var remote = f.pair.RemoteRoot + "/" + name;
        foreach (var bytes in new byte[]?[] { [1, 2], [3, 4, 5], null })
        {
            if (onPc) { if (bytes != null) File.WriteAllBytes(f.At(name), bytes); else File.Delete(f.At(name)); await f.Observe(f.Seen(name)); }
            else
            {
                if (bytes == null) f.cloud.User.Delete(remote); else if (await f.InDropbox(name) == null) f.cloud.User.Create(remote, bytes); else f.cloud.User.Edit(remote, bytes);
                await f.ObserveDropbox();
            }
            await f.Turns();
            TreeEntry[] both = bytes == null ? [new("beside", [1])] : [new("beside", [1]), new(name, bytes)];
            RequireTrees(f, both, both);
        }
    }

    // During a first sync, a file on one side opposite the reserved folder on the other. The file goes when the choice says so. Otherwise its transfer
    // is tried and refused, and stays owed. The folder stays as it is.
    private static async Task FileAgainstReservedFolder(bool fileOnPc, FirstRunPolicy differs, OneSidePolicy oneSide, bool deletedLater)
    {
        string name = IgnoreRule.Reserved.Value, inside = name + "/piece";
        byte[] file = Guid.NewGuid().ToByteArray(), piece = Guid.NewGuid().ToByteArray();
        await using var f = await SyncedPair.Synced("beside");
        f.Files = PcUser.Device(f.pc.OwnBin);
        var sentRequests = OuterMoveFirstCheck.Count(f);
        var reader = new PairLoopChecks.Reader(f.cloud); f.Reader = reader;
        var remote = f.pair.RemoteRoot + "/" + name;
        await f.Range(differs, oneSide);
        RemoteFacts? sent = null;
        if (fileOnPc)
        {
            File.WriteAllBytes(f.At(name), file);
            DeletionRecord? deletion = null;
            if (deletedLater)
            {
                File.SetLastWriteTimeUtc(f.At(name), DateTime.UnixEpoch);
                await f.db.Pairs.BeginFirstSyncAsync(f.pair.Id, "", default);
                f.cloud.User.Create(remote, file); await f.ObserveDropbox();
                f.cloud.User.Delete(remote); await f.ObserveDropbox();
                deletion = await f.cloud.LastDeletionAsync(remote, default);
            }
            f.cloud.User.CreateFolder(remote); f.cloud.User.Create(f.pair.RemoteRoot + "/" + inside, piece);
            if (deletion != null) f.cloud.SeedDeletion(remote, deletion); // The fake account forgets it when the folder takes the name.
            await f.Observe(f.Seen(name));
        }
        else
        {
            Directory.CreateDirectory(f.At(name)); File.WriteAllBytes(f.At(inside), piece);
            sent = f.cloud.User.Create(remote, file);
            await f.Observe(f.Seen(name), f.Seen(inside));
        }
        await f.ObserveDropbox();
        await f.Turns();
        var goes = deletedLater || oneSide == OneSidePolicy.MatchExactly && differs == (fileOnPc ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins);
        TreeEntry[] folderSide = [new("beside", [1]), new(name, null), new(inside, piece)], fileSide = goes ? [new("beside", [1])] : [new("beside", [1]), new(name, file)];
        RequireTrees(f, fileOnPc ? fileSide : folderSide, fileOnPc ? folderSide : fileSide);
        string[] binned = goes && fileOnPc ? [VersionLedger.Id(file)] : [], owed = goes ? [] : [PathNames.Key(name)];
        Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual(binned), "The bin holds something else");
        Check.Require(sent == null || RepairOwedChecks.Bytes(f.cloud, sent)!.SequenceEqual(file), "Dropbox no longer has the version of the file");
        string[] requests = [.. sentRequests.Distinct()], asked = goes == fileOnPc ? [] : [fileOnPc ? nameof(IRemoteWriter.UploadAsync) : nameof(IRemoteWriter.DeleteAsync)];
        // A changed destination can refuse the download before its body is read. Count the request itself.
        var downloads = reader.Calls[nameof(reader.DownloadAsync)];
        Check.Require(requests.SequenceEqual(asked) && downloads > 0 == (!fileOnPc && !goes), $"Dropbox was asked for [{string.Join(", ", requests)}] and {downloads} downloads");
        var due = await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).Where(d => d.NextTryMs < long.MaxValue).Select(d => d.Key).ToArrayAsync();
        Check.Require(due.SequenceEqual(owed) && (goes || f.Row(name) is { Base: null, Tries: > 0, LastError: null }), $"Still owed: [{string.Join(", ", due)}], the file is {f.Row(name)}");
        await f.RequireSent(goes ? [(fileOnPc ? nameof(Op.DeleteLocal) : nameof(Op.DeleteRemote)) + " " + name] : []);
    }
}
