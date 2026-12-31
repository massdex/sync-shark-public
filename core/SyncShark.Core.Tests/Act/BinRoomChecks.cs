using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SyncShark.Core.Tests.Act;

/// <summary>On a full disk the bin gives up its oldest entries for a download, only as many as needed, and nothing when all would not be enough.</summary>
internal static class BinRoomChecks
{
    public static async Task Run()
    {
        await OnlyWhatIsReleased();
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
        await db.Pairs.AddAsync(pair, default);
        await Check.All(
            new("Place: a file open without delete sharing keeps the bin and gets its notice", () => BlockedReplacement(true)),
            new("Place: a file arriving at the vacant target keeps the bin", () => BlockedReplacement(false)));
        // Windows asks for an online-only file: the complete stage and the file itself need room.
        Check.Require(await Fetch(10) == null, "A fetch did not get the room the bin can give");
        Require("A fetch took more or less than the next oldest entry", newest, filling);
        var downloads = provider.Downloads;
        Check.Require(await Fetch(1000) is InsufficientSpaceException && provider.Downloads == downloads, "A fetch without room was not refused before its download");
        Require("Entries were taken for a fetch that cannot fit", newest, filling);

        async Task BlockedReplacement(bool inUse)
        {
            var name = inUse ? "open" : "arrival";
            var path = Path.Combine(pair.LocalRoot, name);
            byte[] original = [1];
            File.WriteAllBytes(path, original);
            if (inUse) await db.Observed.ApplyLocalAsync(pair.Id, [new(name, files.Read(pair, name))], null, default);
            // The same room the fetch needs: the next oldest entry would be spent.
            var body = new byte[20];
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, new(false, name, "rev", Hash(body.Length), body.Length, 1))], null, default);
            var row = db.Pairs.Find(pair.Id, PathNames.Key(name))!;
            using var held = inUse ? File.OpenRead(path) : null;
            var read = false;
            using var stream = new GatedBody(body, () => read = true);
            provider.Open = (_, _) => Task.FromResult<Stream>(stream);
            try { await actor.RunAsync([new(Op.Download, row)], true, default); }
            finally { provider.Open = null; }
            Require("A blocked replacement spent an older copy", middle, newest, filling);
            Check.Require(!stream.CanRead && !read && File.ReadAllBytes(path).SequenceEqual(original) &&
                !Directory.EnumerateFiles(pair.LocalRoot).Any(p => StageNames.IsStage(Path.GetFileName(p))), "A refused replacement kept a body or changed the target");
            if (inUse) Check.Require(db.Pairs.VisibleNotice(pair.Id, name)?.LastError == nameof(TextKey.RecycleFailed), "Missing in-use notice");
            else Check.Require(db.Pairs.Find(pair.Id, row.Key) is { Base: null, Tries: > 0 }, "The new arrival was not left for another look");
        }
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

    // Four files in the bin give nothing back: one has another name outside it, one is a sparse file without content, one is being read, one is
    // held open although it may be deleted. They do not count as room, so no other version is deleted for a download that still would not fit, and
    // they stay for one that does. The read-only file gives room like the copy that has no other name.
    private static async Task OnlyWhatIsReleased()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        string bin = pc.At("recovery"), outside = pc.At("outside");
        const int disk = 175;
        // Each file counts once, whatever number of names it has, and the sparse one takes up nothing.
        ILocalFiles files = new LocalWrites { RecoveryRoot = bin, FreeSpace = () => (disk - Directory.EnumerateFiles(bin, "*", SearchOption.AllDirectories)
            .Append(outside).Where(file => Path.GetFileName(file) != "sparse").DistinctBy(file => LocalStat.Read(file)!.FileId).Sum(file => new FileInfo(file).Length), 1) };
        string At(string name) => Path.Combine(pair.LocalRoot, name);
        File.WriteAllBytes(At("linked"), new byte[50]);
        IdentityPathsChecks.Link(outside, At("linked"));
        using (var sparse = File.Create(At("sparse")))
        {
            const uint SetSparse = 0x900C4; // winioctl.h FSCTL_SET_SPARSE
            Check.Require(DeviceIoControl(sparse.SafeFileHandle, SetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero), "The fixture made no sparse file");
            sparse.SetLength(1 << 20);
        }
        File.WriteAllBytes(At("read-only"), new byte[40]);
        File.WriteAllBytes(At("in use"), new byte[30]);
        File.WriteAllBytes(At("only copy"), new byte[10]);
        File.WriteAllBytes(At("held open"), new byte[30]);
        var entries = new List<string>();
        foreach (var name in new[] { "linked", "sparse", "read-only", "in use", "only copy", "held open" })
        {
            entries.Add(Path.Combine(bin, (await files.Recycle(pair, name, files.Read(pair, name)!, default))!.Value.Entry));
            Directory.SetLastWriteTimeUtc(entries[^1], DateTime.UtcNow.AddDays(entries.Count - 9));
        }
        var readOnly = Path.Combine(entries[2], "read-only");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        using var reading = File.OpenRead(Path.Combine(entries[3], "in use"));
        using var sharing = new FileStream(Path.Combine(entries[5], "held open"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            // 15 bytes are free, and the read-only file and the only copy give back 40 and 10.
            try
            {
                await Download("too-large", 70);
                throw new InvalidDataException("A download larger than the room was placed");
            }
            catch (ItemFailedException e) when (e.Cause == TextKey.FailLocalNoSpace) { }
            Check.Require(entries.All(Directory.Exists), "An entry was deleted for a download that does not fit without it either");
            await Download("fits", 60);
            Check.Require(entries.Where(Directory.Exists).SequenceEqual(entries.Where((_, i) => i != 2 && i != 4)), "Not only the entries that give room were deleted");
        }
        finally { if (File.Exists(readOnly)) File.SetAttributes(readOnly, FileAttributes.Normal); }

        async Task Download(string name, int size)
        {
            using var hash = new SyncShark.Dropbox.ContentHash(); hash.Append(new byte[size]);
            using var verify = new SyncShark.Dropbox.ContentHash();
            await files.Place(pair, name, new(false, "id", "rev", hash.Finish(), size, 1), null, new MemoryStream(new byte[size]), verify, () => Task.FromResult(true), default);
        }
    }

    [DllImport("kernel32", SetLastError = true)] private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inputBytes, IntPtr output, uint outputBytes, out uint returned, IntPtr overlapped);
}
