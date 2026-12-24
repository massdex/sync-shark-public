using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

/// <summary>On a full disk the bin gives up its oldest entries for a download, only as many as needed, and nothing when all would not be enough.</summary>
internal static class BinRoomChecks
{
    public static async Task Run()
    {
        Check.Require(!BinRoom.Fits((2, 4096), 8192) && BinRoom.Fits((3, 4096), 8192), "A write that needs the last free block counts as fitting");
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var bin = pc.At("recovery");
        long disk = 0;
        // A disk of single bytes that holds only the bin.
        ILocalFiles files = new LocalWrites { RecoveryRoot = bin, FreeSpace = () =>
            (disk - Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length), 1) };
        var provider = new ActorChecks.Provider();
        var started = DateTime.UtcNow;
        var oldest = await Displaced("oldest", 10, 4);
        var middle = await Displaced("middle", 20, 3);
        var newest = await Displaced("newest", 40, 2);
        // An entry that is still being filled is empty; it is never taken, however old it looks.
        var filling = Directory.CreateDirectory(Path.Combine(bin, ResourceNames.NewId())).FullName;
        Directory.SetLastWriteTimeUtc(filling, started.AddDays(-9));

        disk = 75;
        await Download("fits", 4);
        Require("A download that fits took an entry", oldest, middle, newest, filling);
        await Download("needs-one", 12);
        Require("More or other than the oldest entry was taken", middle, newest, filling);
        try
        {
            await Download("too-large", 1000);
            throw new InvalidDataException("A download larger than the disk was placed");
        }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailLocalNoSpace) { }
        Require("Entries were taken although all of them would not be enough", middle, newest, filling);
        Check.Require(Directory.EnumerateFileSystemEntries(pair.LocalRoot).Select(Path.GetFileName).Order().SequenceEqual(["fits", "needs-one"]), "A refused download left a file");

        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        var actor = new Actor(pair, () => new(pair), db.Observed, db.Base, files, provider, provider, SettingsParser.Load(), new Loop.RepairChecks.Log(), TimeProvider.System, () => { });
        // Windows asks for an online-only file: the complete stage and the file itself need room.
        Check.Require(await Fetch(10) == null, "A fetch did not get the room the bin can give");
        Require("A fetch took more or less than the next oldest entry", newest, filling);
        var downloads = provider.Downloads;
        Check.Require(await Fetch(1000) is InsufficientSpaceException && provider.Downloads == downloads, "A fetch without room was not refused before its download");
        Require("Entries were taken for a fetch that cannot fit", newest, filling);

        async Task<string> Displaced(string name, int size, int daysAgo)
        {
            File.WriteAllBytes(Path.Combine(pair.LocalRoot, name), new byte[size]);
            var copy = (await files.Recycle(pair, name, files.Read(pair, name)!, default))!.Value;
            var entry = Path.Combine(bin, copy.Entry);
            Directory.SetLastWriteTimeUtc(entry, started.AddDays(-daysAgo));
            return entry;
        }
        string Hash(int size)
        {
            using var hash = provider.NewHash();
            hash.Append(new byte[size]);
            return hash.Finish();
        }
        async Task Download(string name, int size)
        {
            using var hash = provider.NewHash();
            await files.Place(pair, name, new(false, "id", "rev", Hash(size), size, 1), null, new MemoryStream(new byte[size]), hash, () => Task.FromResult(true), default);
            Check.Require(new FileInfo(Path.Combine(pair.LocalRoot, name)).Length == size, $"{name} was not installed");
        }
        async Task<Exception?> Fetch(int size)
        {
            Exception? failure = null;
            provider.DownloadBytes = new byte[size];
            await actor.TransferAsync("online", ("rev", Hash(size), size), 0, size, (_, _, _, error) => failure = error, default);
            return failure;
        }
        void Require(string message, params string[] entries) =>
            Check.Require(Directory.EnumerateDirectories(bin).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(entries), message);
    }
}
