using Android.App;
using SyncShark.Android.Storage;
using SyncShark.Dropbox;

namespace SyncShark.Android.Tests;

/// <summary>What the private bin gives up, keeps and leaves behind.</summary>
internal static class PrivateBinTests
{
    private static readonly DateTime written = new(2020, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);

    // The full-bin fixture holds one page, so the replaced version fits only after the oldest entry went.
    internal static async Task CheckBinRoom(Context context, PairDef pair, string name, byte[] old, byte[] replacement)
    {
        using var full = new FullBin(context, new byte[old.Length + 1]);
        var newer = full.Add();
        full.Oldest.LastWriteTimeUtc = DateTime.UnixEpoch;
        var files = full.Files;
        full.RequireFull();
        var expected = files.Read(pair, name)!;
        using (var refused = new MemoryStream(replacement))
        using (var digest = new ContentHash())
        {
            var different = expected with { FileId = expected.FileId ^ 1 };
            try
            {
                await StageLimit.Run("changed target", token => files.Place(pair, name, LocalSafetyTests.Remote(replacement), different, refused, digest, () => Task.FromResult(true), token));
                throw new InvalidDataException("Replaced a different file");
            }
            catch (ChangedUnderneathException) { }
            Check.Require(File.Exists(Path.Combine(full.Oldest.FullName, full.Version.Path)) && Directory.Exists(newer.FullName), "A changed target cost a bin entry");
            Check.Require(refused.Position == 0, "Read the download for a changed target");
        }
        using var body = new MemoryStream(replacement);
        using var hash = new ContentHash();
        await StageLimit.Run("the file is placed", token => files.Place(pair, name, LocalSafetyTests.Remote(replacement), expected, body, hash, () => Task.FromResult(true), token));
        Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, name)).SequenceEqual(replacement) && !Directory.Exists(full.Oldest.FullName) && Directory.Exists(newer.FullName) &&
            File.ReadAllBytes(Directory.GetFiles(full.Bin, name, SearchOption.AllDirectories).Single()).SequenceEqual(old), "The bin did not make room for the replaced version from its oldest entry alone");
    }

    // Nothing in the bin is given up for a download that would not fit anyway.
    internal static async Task CheckOversized(TestStorage disk, PairDef pair, string name, byte[] old)
    {
        const string deleted = "deleted";
        File.WriteAllBytes(Path.Combine(pair.LocalRoot, deleted), old);
        await StageLimit.Run("the bin takes the file", token => disk.Files.Recycle(pair, deleted, disk.Files.Read(pair, deleted)!, token));
        using var hash = new ContentHash();
        try
        {
            await StageLimit.Run("the file is placed", token => disk.Files.Place(pair, name, LocalSafetyTests.Remote(old) with { Size = long.MaxValue / 2 }, disk.Files.Read(pair, name), Stream.Null, hash, () => Task.FromResult(true), token));
            throw new InvalidDataException("Accepted a download larger than the volume");
        }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailLocalNoSpace) { }
        Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, name)).SequenceEqual(old) && await StageLimit.Run("the size of the bin", token => disk.Files.Bin.SizeAsync(token)) == old.Length,
            "An impossible download changed the file or emptied the bin");
    }

    // A restore that cannot fit is no restore: the normal download follows, and its own copy stays in the bin.
    internal static async Task CheckRestoreRoom(Context context, TestStorage disk, PairDef pair, byte[] old)
    {
        const string deleted = "deleted", restored = "restored";
        File.WriteAllBytes(Path.Combine(pair.LocalRoot, deleted), old);
        var copy = (await StageLimit.Run("the bin takes the file", token => disk.Files.Recycle(pair, deleted, disk.Files.Read(pair, deleted)!, token)))!.Value;
        var huge = LocalSafetyTests.Remote(old) with { Size = long.MaxValue / 2 };
        Check.Require(await StageLimit.Run("restore without room", token => disk.Files.TryRestore(pair, restored, huge, null, copy, () => new ContentHash(), () => Task.FromResult(true), token)) == null &&
            !File.Exists(Path.Combine(pair.LocalRoot, restored)) && await StageLimit.Run("the bin after a restore without room", token => disk.Files.Bin.SizeAsync(token)) == old.Length, "A restore that cannot fit did not hand over to the download");

        // The full-bin fixture holds one page, taken by the copy being read. Deleting that open file frees nothing, and the other entry,
        // sparse, frees nothing either: there is no room to make, so nothing may go.
        using (var full = new FullBin(context, old))
        {
            var (files, source, other) = (full.Files, full.Oldest, full.Add());
            using (var sparse = new FileStream(Path.Combine(other.FullName, "sparse"), FileMode.CreateNew)) sparse.SetLength(1);
            full.RequireFull();
            using var body = (await StageLimit.Run("the kept version opens", token => files.Bin.OpenAsync(full.Version, true, token)))?.Body ?? throw new InvalidDataException("The copy did not open");
            Check.Require(!await StageLimit.Run("the bin makes room", token => files.Bin.MakeRoomAsync(full.Folder, old.Length, token, reading: source.Name)) &&
                Directory.Exists(source.FullName) && Directory.Exists(other.FullName), "Making room for a restore counted or deleted its own open copy");
        }
        await StageLimit.Run(nameof(CheckReadWhileFull), token => CheckReadWhileFull(context, pair, old, token));
        await StageLimit.Run(nameof(CheckKeptTime), token => CheckKeptTime(disk, pair, old, token));
        await StageLimit.Run(nameof(CheckKeptVersion), token => CheckKeptVersion(disk, pair, old, token));
    }

    // While one work reads the oldest version out of a full bin, another one needs room. It may take that version only once it has been read:
    // a bin that gives it up earlier frees nothing, because the file is still open.
    private static async Task CheckReadWhileFull(Context context, PairDef pair, byte[] old, CancellationToken ct)
    {
        const string restored = "read beside another work";
        using var full = new FullBin(context, old);
        full.RequireFull();
        Task<bool>? other = null;
        var waited = false;
        IContentHash Reading() => new WatchedHash(() =>
        {
            // One byte less than the version holds: the bin gives room only when it holds more than is asked for.
            other ??= full.Files.Bin.MakeRoomAsync(full.Folder, old.Length - 1, ct);
            waited = !other.IsCompleted && File.Exists(Path.Combine(full.Bin, full.Version.Entry, full.Version.Path));
        });
        var used = await full.Files.TryRestore(pair, restored, LocalSafetyTests.Remote(old), null, full.Version, Reading, () => Task.FromResult(true), ct);
        Check.Require(waited && used != null && File.ReadAllBytes(Path.Combine(pair.LocalRoot, restored)).SequenceEqual(old), "Another work took the version that was being read, or it did not come back");
        Check.Require(await other! && !Directory.Exists(full.Oldest.FullName), "The waiting work got no room after the version was read");
    }

    /// <summary>A bin on the full volume, which has room for one page: the file that fills it becomes the oldest version, with these bytes, and is put back at the end.</summary>
    private sealed class FullBin : IDisposable
    {
        private const string Fill = "fill";
        internal string Folder { get; }
        internal string Bin { get; }
        internal LocalWrites Files { get; }
        internal DirectoryInfo Oldest { get; }
        internal (string Entry, string Path) Version => (Oldest.Name, Fill);

        internal FullBin(Context context, byte[] oldest)
        {
            Folder = LocalSafetyTests.FullBin(context);
            Bin = Path.Combine(Folder, ResourceNames.RootBinFolder);
            Files = new(new TestStorage.BinContext(context, Folder), SettingsParser.Load());
            Oldest = Add();
            var version = Path.Combine(Oldest.FullName, Fill);
            File.Move(Path.Combine(Folder, Fill), version);
            File.WriteAllBytes(version, oldest);
        }

        internal DirectoryInfo Add() => Directory.CreateDirectory(Path.Combine(Bin, ResourceNames.NewId()));
        internal void RequireFull() => Check.Require(new Java.IO.File(Folder).UsableSpace == 0, "The fixture is not full");
        public void Dispose() { Directory.Delete(Bin, true); File.WriteAllText(Path.Combine(Folder, Fill), "x"); }
    }

    /// <summary>The digest of Dropbox; <paramref name="reading"/> is what happens while the version is read.</summary>
    private sealed class WatchedHash(Action reading) : IContentHash
    {
        private readonly ContentHash digest = new();
        public void Append(ReadOnlySpan<byte> bytes) { reading(); digest.Append(bytes); }
        public string Finish() => digest.Finish();
        public void Dispose() => digest.Dispose();
    }

    // A version known by its entry alone comes back with its bytes and its time, or nothing has moved.
    private static async Task CheckKeptVersion(TestStorage disk, PairDef pair, byte[] mine, CancellationToken ct)
    {
        const string name = "kept";
        byte[] theirs = [.. mine, 1], later = [.. theirs, 1];
        var present = Path.Combine(pair.LocalRoot, name);
        var bin = Path.Combine(disk.State, ResourceNames.RootBinFolder);
        var replaced = false;
        string At(string entry) => Path.Combine(bin, entry, name);
        bool Holds(string path, byte[] bytes) => File.ReadAllBytes(path).SequenceEqual(bytes);
        async Task<(string Entry, string Path)> Keep()
        {
            File.WriteAllBytes(present, mine);
            File.SetLastWriteTimeUtc(present, written);
            var copy = (await disk.Files.Recycle(pair, name, disk.Files.Read(pair, name)!, ct))!.Value;
            File.WriteAllBytes(present, theirs);
            replaced = false;
            return copy;
        }
        Task<(LocalFacts Facts, string? Kept)?> Use((string Entry, string Path) copy, LocalFacts expected, Action? meanwhile = null) =>
            disk.Files.TryRestore(pair, name, null, expected, copy, null, () => {
                replaced = true;
                meanwhile?.Invoke();
                return Task.FromResult(true);
            }, ct);
        void Unmoved(byte[] bytes, int entries, string outcome) => Check.Require(Holds(present, bytes) && Directory.GetDirectories(bin).Length == entries &&
            !Directory.EnumerateFiles(pair.LocalRoot).Any(f => StageNames.IsStage(Path.GetFileName(f))), outcome);

        var copy = await Keep();
        // What stands in the way goes into the same bin next, a folder too, so the version that was read must have let go of it.
        var free = false;
        var used = await Use(copy, disk.Files.Read(pair, name)!, () => free = disk.Files.Bin.SizeAsync(ct).IsCompleted) ?? throw new InvalidDataException("The kept version was not given back");
        Check.Require(free, "The bin was still held when the present file was to go into it");
        Check.Require(Holds(present, mine) && File.GetLastWriteTimeUtc(present) == written && used.Facts == disk.Files.Read(pair, name), "The kept version came back with other bytes or another time");
        Check.Require(replaced && used.Kept is { } entry && entry != copy.Entry && Holds(At(entry), theirs), "The returned entry does not hold the file that stood there");

        async Task Unusable(Action<string> spoil, string outcome)
        {
            var copy = await Keep();
            spoil(At(copy.Entry));
            var entries = Directory.GetDirectories(bin).Length;
            Check.Require(await Use(copy, disk.Files.Read(pair, name)!) == null && !replaced, outcome);
            Unmoved(theirs, entries, outcome);
        }
        await Unusable(file => Directory.Delete(Path.GetDirectoryName(file)!, true), "A missing entry moved something");
        await Unusable(File.Delete, "An empty entry moved something");
        await Unusable(file => File.SetUnixFileMode(file, UnixFileMode.None), "An unreadable copy moved something");

        // Without known facts only the end of the read can tell that the copy changed.
        copy = await Keep();
        using (var body = (await disk.Files.Bin.OpenAsync(copy, false, ct))!.Value.Body)
        {
            File.Move(At(copy.Entry), At(copy.Entry) + ".original");
            File.WriteAllBytes(At(copy.Entry), later);
            try { await body.CopyToAsync(Stream.Null, ct); throw new InvalidDataException("Accepted a copy that changed while it was read"); }
            catch (IOException) when (body.Failure is ChangedUnderneathException) { }
        }

        // The present file changes before the restore, or after its last look at it.
        foreach (var late in new[] { false, true })
        {
            copy = await Keep();
            var expected = disk.Files.Read(pair, name)!;
            var entries = Directory.GetDirectories(bin).Length;
            void Change() => File.WriteAllBytes(present, later);
            if (!late) Change();
            try { await Use(copy, expected, late ? Change : null); throw new InvalidDataException("Replaced a file that had changed"); }
            catch (ChangedUnderneathException) { }
            Check.Require(replaced == late && Holds(At(copy.Entry), mine), "A changed file cost the kept version");
            Unmoved(later, entries, "A changed file did not stay");
        }

        // As large as the whole volume, but sparse: no emptied bin makes room for it. The entry is there, so this is no missing copy.
        copy = await Keep();
        using (var large = new FileStream(At(copy.Entry), FileMode.Open)) large.SetLength(new Java.IO.File(pair.LocalRoot).TotalSpace);
        var all = Directory.GetDirectories(bin).Length;
        try { await Use(copy, disk.Files.Read(pair, name)!); throw new InvalidDataException("Gave back a version larger than the free space"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailLocalNoSpace) { }
        Check.Require(!replaced && File.Exists(At(copy.Entry)), "A version without room left the bin or made the present file leave");
        Unmoved(theirs, all, "A version without room moved something");
    }

    // The time of a version is its own; when it came into the bin is the time of its entry.
    private static async Task CheckKeptTime(TestStorage disk, PairDef pair, byte[] old, CancellationToken ct)
    {
        const string name = "timed";
        var file = Path.Combine(pair.LocalRoot, name);
        File.WriteAllBytes(file, old);
        File.SetLastWriteTimeUtc(file, written);
        var copy = (await disk.Files.Recycle(pair, name, disk.Files.Read(pair, name)!, ct))!.Value;
        var entry = Path.Combine(disk.State, ResourceNames.RootBinFolder, copy.Entry);
        Check.Require(File.GetLastWriteTimeUtc(Path.Combine(entry, copy.Path)) == written, "The copy in the bin lost the time of its version");
        Check.Require(Directory.GetLastWriteTimeUtc(entry) > written, "The entry took the time of its version, so its days in the bin are counted wrong");
    }

    // A refusal names the kept version, so the user can confirm exactly that one; without the confirmation, or with another version there, nothing goes.
    internal static async Task CheckRefusedVersion(TestStorage disk, PairDef pair, string name, byte[] old, byte[] other)
    {
        var file = Path.Combine(pair.LocalRoot, name);
        File.WriteAllText(Path.Combine(disk.State, ResourceNames.RootBinFolder), "not a directory");
        var seen = disk.Files.Read(pair, name)!;
        string? content = null;
        try { await StageLimit.Run("the bin takes the file", token => disk.Files.Recycle(pair, name, seen, token, () => new ContentHash())); }
        catch (ItemFailedException e) when (e.Cause == TextKey.RecycleUnavailable) { content = e.RefusedHash; }
        Check.Require(content == LocalSafetyTests.Remote(old).Hash && File.ReadAllBytes(file).SequenceEqual(old), "The refusal did not name the version it kept");
        async Task Delete(LocalFacts version, Func<Action, Task> confirm)
        {
            using var hash = new ContentHash();
            await StageLimit.Run("the refused version is deleted", token => disk.Files.DeleteVersionAsync(pair, name, version, content!, hash, confirm, token));
        }
        async Task Refused(LocalFacts version, Func<Action, Task> confirm, string outcome)
        {
            try { await Delete(version, confirm); throw new InvalidDataException(outcome); }
            catch (ChangedUnderneathException) { }
        }
        Task Confirm(Action delete) { delete(); return Task.CompletedTask; }

        await Delete(seen, _ => Task.CompletedTask);
        Check.Require(File.ReadAllBytes(file).SequenceEqual(old), "Deleted without the confirmation");
        var saved = File.GetLastWriteTimeUtc(file);
        File.WriteAllBytes(file, other);
        File.SetLastWriteTimeUtc(file, saved);
        await Refused(disk.Files.Read(pair, name)!, Confirm, "Deleted other content under the same size and time");
        File.WriteAllBytes(file, old);
        File.SetLastWriteTimeUtc(file, written); // A time that can be set back exactly.
        await Refused(disk.Files.Read(pair, name)!, async delete => {
            await LocalSafetyTests.EditUnseen(file, other);
            await Confirm(delete);
        }, "Deleted an edit made during the confirmation under the same size and time");
        Check.Require(File.ReadAllBytes(file).SequenceEqual(other), "The edit did not stay");
        File.WriteAllBytes(file, old);
        await Refused(disk.Files.Read(pair, name)!, delete => {
            File.Move(file, file + ".original");
            File.WriteAllBytes(file, other);
            return Confirm(delete);
        }, "Deleted a file that arrived during the confirmation");
        Check.Require(File.ReadAllBytes(file).SequenceEqual(other), "The later file did not stay");
        File.Delete(file);
        File.Move(file + ".original", file);
        content = content!.ToUpperInvariant(); // The letter case of a hash says nothing about the content.
        await Delete(disk.Files.Read(pair, name)!, Confirm);
        Check.Require(!File.Exists(file) && !Directory.EnumerateFiles(pair.LocalRoot).Any(), "The confirmed version was not deleted");
    }

    // The phone's own system changes details of a file below shared storage, not its bytes. The file goes at the first try, into the bin or confirmed for good.
    // The report says whether the first read of a witness, which is touched with the file, changed the time of change it shows. A read of the file itself would spoil the case.
    internal static async Task TouchedBelow(Instrumentation runner, Action<string> report)
    {
        const string name = "touched", beside = "witness";
        byte[] content = [3, 1];
        using var disk = new TestStorage(new SharedStorage(runner.TargetContext!));
        var pair = disk.Pair("pair", disk.Root, "/pair", new([], []), "root", "ns");
        string file = Path.Combine(disk.Root, name), witness = Path.Combine(disk.Root, beside);
        foreach (var confirmed in new[] { false, true })
        {
            File.WriteAllBytes(file, content);
            File.WriteAllBytes(witness, content);
            var seen = disk.Files.Read(pair, name)!;
            await SharedStorage.ExecuteLower(runner, disk.Root, $"for f in {name} {beside}; do before=$(stat -c %z $f) && chmod 660 $f && test \"$before\" != \"$(stat -c %z $f)\" || exit 1; done");
            Check.Require(disk.Files.Read(pair, name) == seen, "The touch shows in the facts, so this proves nothing");
            using (var opened = File.OpenRead(witness))
            {
                var shown = StatxMetadata.Stamp(witness);
                UploadSource.ReadOneByte(opened.SafeFileHandle);
                var now = StatxMetadata.Stamp(witness);
                report($"{nameof(TouchedBelow)} confirmed={confirmed}: " + ((now.Changed, now.ChangedNs) != (shown.Changed, shown.ChangedNs) ? "changed by the first read" : "not changed by the first read"));
            }
            using var hash = new ContentHash();
            if (confirmed) await StageLimit.Run("the touched version is deleted", token => disk.Files.DeleteVersionAsync(pair, name, seen, LocalSafetyTests.Remote(content).Hash!, hash,
                delete => { delete(); return Task.CompletedTask; }, token));
            else await StageLimit.Run("the bin takes the touched file", token => disk.Files.Recycle(pair, name, seen, token, () => new ContentHash()));
            Check.Require(!File.Exists(file) && File.ReadAllBytes(Directory.GetFiles(Path.Combine(disk.State, ResourceNames.RootBinFolder), name, SearchOption.AllDirectories).Single()).SequenceEqual(content),
                $"The touched file stayed, or the bin does not hold it once: confirmed={confirmed}");
        }
    }

    internal static async Task CheckEmptyEntry(TestStorage disk, PairDef pair, string name)
    {
        var seen = disk.Files.Read(pair, name)!;
        try { await StageLimit.Run("the bin takes the file", token => disk.Files.Recycle(pair, name, seen with { Size = seen.Size + 1 }, token)); throw new InvalidDataException("Recycled a changed file"); }
        catch (ChangedUnderneathException) { }
        Check.Require(Directory.GetDirectories(Path.Combine(disk.State, ResourceNames.RootBinFolder)).Length == 0, "A failed keep left an empty bin entry");
        await StageLimit.Run(nameof(CheckLateArrival), token => CheckLateArrival(disk, pair, name, token));
    }

    // The removal of an empty folder waits for the bin, and a file comes into the folder meanwhile. A bin that then goes into the folder takes the file.
    private static async Task CheckLateArrival(TestStorage disk, PairDef pair, string name, CancellationToken ct)
    {
        const string folder = "emptied";
        string full = Path.Combine(pair.LocalRoot, folder), late = Path.Combine(full, "late"), bin = Path.Combine(disk.State, ResourceNames.RootBinFolder);
        var copy = (await disk.Files.Recycle(pair, name, disk.Files.Read(pair, name)!, ct))!.Value;
        Directory.CreateDirectory(full);
        var seen = disk.Files.Read(pair, folder)!;
        Task removal;
        using (var reading = (await disk.Files.Bin.OpenAsync(copy, false, ct))?.Body ?? throw new InvalidDataException("The copy did not open"))
        {
            removal = disk.Files.RecycleEmptied(pair, folder, seen, ct);
            Check.Require(!removal.IsCompleted, "The removal did not wait for the bin");
            File.WriteAllText(late, name);
        }
        try { await removal; throw new InvalidDataException("Removed a folder that was no longer empty"); }
        catch (ChangedUnderneathException) { }
        Check.Require(File.ReadAllText(late) == name && Directory.GetDirectories(bin).Length == 1, "The late file did not stay, or the failed removal left an entry");
        File.Delete(late);
        await disk.Files.RecycleEmptied(pair, folder, seen, ct);
        Check.Require(!Directory.Exists(full), "The empty folder stayed");
    }
}
