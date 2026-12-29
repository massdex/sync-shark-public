using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Systems;
using SyncShark.Core.Act;
using FileVersion = (long Device, long Inode, long Size, long Modified, long ModifiedNs, long Changed, long ChangedNs);

namespace SyncShark.Android.Storage;

/// <summary>Keeps displaced versions in private, no-backup storage. Retention starts at recycling, not the source mtime.</summary>
public sealed class PrivateBin(string dataRoot, ILog? appLog = null)
{
    private readonly string root = Path.Combine(dataRoot, ResourceNames.RootBinFolder);
    // Trim cannot remove a copy between the flush and removal of its original, and nothing removes a version while it is read.
    private static readonly SemaphoreSlim custody = new(1, 1);

    /// <summary>Lets go of the bin once, when the version read from it is closed.</summary>
    private sealed class Custody : IDisposable
    {
        private int held = 1;
        public void Dispose() { if (Interlocked.Exchange(ref held, 0) == 1) custody.Release(); }
    }

    internal async Task<(string Entry, string Path)?> KeepAsync(PairDef pair, string path, LocalFacts expected, CancellationToken ct, string? selected = null, Func<IContentHash>? newHash = null,
        string? reading = null, bool emptied = false)
    {
        await custody.WaitAsync(ct);
        (string Path, LocalFacts? Facts) item = default;
        try
        {
            if (selected == null) item = LocalWrites.Target(pair, path);
            var entry = Directory.CreateDirectory(Path.Combine(root, ResourceNames.NewId()));
            try
            {
                ct.ThrowIfCancellationRequested();
                if (selected != null) item = LocalWrites.Target(pair, selected, exact: true);
                var leaf = PathNames.Name(item.Path!); // One of the two reads above has set it.
                await KeepItem(pair, item, expected, Path.Combine(entry.FullName, leaf), Kept(reading, entry.FullName), ct, emptied);
                return (entry.Name, leaf);
            }
            catch
            {
                if (!entry.EnumerateFileSystemInfos().Any()) entry.Delete();
                throw;
            }
        }
        catch (Exception e) when (LocalWrites.FullVolume(e)) { throw new InsufficientSpaceException(e); }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e))
        {
            // Only a version that is still there whole can be named, so that the user can confirm to delete exactly that one.
            var content = !expected.IsFolder && newHash != null && (item.Path ?? selected) is { } kept ? await Content(pair, kept, expected, newHash, ct) : null;
            throw new ItemFailedException(path, content == null ? TextKey.RecycleFailed : TextKey.RecycleUnavailable, e, content);
        }
        finally { custody.Release(); }
    }

    private static async Task<string?> Content(PairDef pair, string path, LocalFacts facts, Func<IContentHash> newHash, CancellationToken ct)
    {
        try
        {
            using var source = UploadSource.Open(Path.Combine(pair.LocalRoot, path), facts, () => LocalWrites.Check(pair, path, facts));
            using var hash = newHash();
            return await ContentDigest.Digest(source, hash, null, ct);
        }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e) || e is ChangedUnderneathException) { return null; } // The refusal itself is reported.
    }

    /// <summary>Deletes for good the version with these facts and this content, which the bin refused. <paramref name="confirm"/> gets the
    /// deletion once the content is checked and runs it only while the user's confirmation still holds.</summary>
    internal static async Task DeleteVersionAsync(PairDef pair, string path, LocalFacts expected, string content, IContentHash hash, Func<Action, Task> confirm, CancellationToken ct)
    {
        var item = LocalWrites.Target(pair, path);
        LocalWrites.Check(item, item.Path, expected);
        var full = Path.Combine(pair.LocalRoot, item.Path);
        FileVersion stamp;
        using (var source = UploadSource.Open(full, expected, () => LocalWrites.Check(pair, item.Path, expected)))
        {
            stamp = StatxMetadata.Stamp(full); // The opening has read the file, so this is its true version.
            if (!await ContentDigest.Matches(source, hash, content, ct)) throw new ChangedUnderneathException(path);
        }
        await confirm(() =>
        {
            ct.ThrowIfCancellationRequested();
            Remove(pair, item.Path, expected, full, stamp);
        });
    }

    private async Task KeepItem(PairDef pair, (string Path, LocalFacts? Facts) item, LocalFacts facts, string copy, string[] kept, CancellationToken ct, bool emptied = false)
    {
        var path = item.Path;
        LocalWrites.Check(item, path, facts);
        var full = Path.Combine(pair.LocalRoot, path);
        if (facts.IsFolder)
        {
            var folder = Directory.CreateDirectory(copy);
            try
            {
                foreach (var child in emptied ? [] : Directory.GetFileSystemEntries(full))
                {
                    // Child reads validate ancestor types, not their inodes. Stop if a replacement folder now owns this name.
                    LocalWrites.Check(pair, path, facts);
                    var name = Path.GetFileName(child);
                    var relative = PathNames.Child(path, name);
                    var childItem = LocalWrites.Target(pair, relative, exact: true);
                    var childFacts = childItem.Facts ?? throw new ChangedUnderneathException(relative);
                    ct.ThrowIfCancellationRequested();
                    await KeepItem(pair, childItem, childFacts, Path.Combine(copy, name), kept, ct);
                }
                LocalWrites.Check(pair, path, facts);
                // Only the removal itself can tell that nothing came in after the look.
                try { Directory.Delete(full, recursive: false); }
                catch (IOException e) when (e.HResult == OsConstants.Enotempty) { throw new ChangedUnderneathException(path, e); }
            }
            catch
            {
                // This folder still stands at its place. What its copy holds, an empty folder too, may be safe only here.
                if (!folder.EnumerateFileSystemInfos().Any()) folder.Delete();
                throw;
            }
            return;
        }
        await KeepFile(pair, path, facts, full, copy, kept, ct);
    }

    private async Task KeepFile(PairDef pair, string path, LocalFacts facts, string full, string copy, string[] kept, CancellationToken ct)
    {
        if (!MakeRoom(root, facts.Size, kept, ct)) throw new InsufficientSpaceException(new IOException(path));
        FileVersion stamp;
        using (var input = UploadSource.Open(full, facts, () => LocalWrites.Check(pair, path, facts)))
        {
            stamp = StatxMetadata.Stamp(full); // The opening has read the file, so this is its true version.
            using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try { await CopyVersion(path, input, facts, output, ct); }
            catch { output.Dispose(); File.Delete(copy); throw; } // Earlier siblings may already be safe only in the bin.
        }
        ct.ThrowIfCancellationRequested();
        Remove(pair, path, facts, full, stamp);
    }

    /// <summary>Copies the whole version with these facts, with its own time, and flushes it to the disk.</summary>
    internal static async Task CopyVersion(string path, Stream input, LocalFacts facts, FileStream output, CancellationToken ct)
    {
        await input.CopyToAsync(output, ct);
        output.Flush(); // A later write of buffered bytes would replace the time.
        File.SetLastWriteTimeUtc(output.SafeFileHandle, new DateTime(facts.MtimeTicks, DateTimeKind.Utc));
        output.Flush(true);
        if (output.Length != facts.Size) throw new ChangedUnderneathException(path);
    }

    private static void Remove(PairDef pair, string path, LocalFacts facts, string full, FileVersion stamp)
    {
        LocalWrites.Check(pair, path, facts);
        if (StatxMetadata.Stamp(full) != stamp) throw new ChangedUnderneathException(path);
        // Unlink only the entry actually detached, not a fresh save at the original name.
        var held = StageNames.For(pair);
        LocalWrites.MoveFree(full, held);
        var detached = StatxMetadata.Stamp(held);
        if (detached.Device != stamp.Device || detached.Inode != stamp.Inode || detached.Size != stamp.Size ||
            detached.Modified != stamp.Modified || detached.ModifiedNs != stamp.ModifiedNs)
        {
            LocalWrites.MoveFree(held, full);
            throw new ChangedUnderneathException(path);
        }
        File.Delete(held);
    }

    /// <summary>Opens a kept file, or returns null when it is not usable. A caller without known facts to check the content against
    /// gets a stream whose end refuses a copy that changed while it was read. The open version holds the bin until it is disposed.</summary>
    internal async Task<(LocalReadStream Body, LocalFacts Facts)?> OpenAsync((string Entry, string Path) copy, bool known, CancellationToken ct)
    {
        if (copy.Entry.Length != ResourceNames.IdLength || !Guid.TryParseExact(copy.Entry, ResourceNames.IdFormat, out _)) return null;
        await custody.WaitAsync(ct);
        LocalReadStream? body = null;
        try
        {
            var path = root;
            foreach (var part in PathNames.NormalizeInventoryPath(copy.Path).Split('/').Prepend(copy.Entry))
            {
                if (LocalInventory.Read(path) is not { IsFolder: true, Size: >= 0 }) return null;
                var selected = Path.Combine(path, part);
                path = !global::System.Text.Ascii.IsValid(part) && LocalInventory.Read(selected) == null &&
                    PathNames.Alternate(part, static name => LocalWrites.CheckedParts(name)) is {} other ? Path.Combine(path, other) : selected;
            }
            if (LocalInventory.Read(path) is not { IsFolder: false, Size: >= 0 } facts) return null;
            // With an end check the file is closed at its end, so it is closed before the bin is let go.
            body = known ? new LocalReadStream(File.OpenRead(path), () => { }, new Custody()) : UploadSource.Open(path, facts, () => { }, new Custody());
            return (body, facts);
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ArgumentException or ChangedUnderneathException) { return null; }
        finally { if (body == null) custody.Release(); }
    }

    public async Task<long> SizeAsync(CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            return Size(root, ct);
        }
        catch (DirectoryNotFoundException) when (!Directory.Exists(root)) { return 0; }
        finally { custody.Release(); }
    }

    private static long Size(string folder, CancellationToken ct) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(file =>
    {
        ct.ThrowIfCancellationRequested();
        return new FileInfo(file).Length;
    });

    /// <summary>Deletes the oldest entries until <paramref name="bytes"/> fit on the volume of <paramref name="folder"/>. False when they
    /// would not fit even without the whole bin, which then stays as it is. The entry <paramref name="reading"/> names stays too; its open version already holds the bin.</summary>
    internal async Task<bool> MakeRoomAsync(string folder, long bytes, CancellationToken ct, string? reading = null)
    {
        // A download that fits does not wait for a long copy into the bin.
        if (BinRoom.Fits(Free(folder), bytes)) return true;
        if (reading != null) return MakeRoom(folder, bytes, Kept(reading), ct);
        await custody.WaitAsync(ct);
        try { return MakeRoom(folder, bytes, [], ct); }
        finally { custody.Release(); }
    }

    // The entries that making room must leave: the one being filled, and the one a restore reads from. Deleting a file that is still open
    // frees no space, so that one is not counted either.
    private string[] Kept(string? reading, string? filling = null) =>
        [.. new[] { filling, reading == null ? null : Path.GetFullPath(Path.Combine(root, reading)) }.OfType<string>()];

    private static (long Blocks, long BlockBytes) Free(string folder)
    {
        using var space = new StatFs(folder);
        return (space.AvailableBlocksLong, space.BlockSizeLong);
    }

    // The caller holds custody.
    private bool MakeRoom(string folder, long bytes, string[] kept, CancellationToken ct)
    {
        return BinRoom.Make(bytes, () => Free(folder), OldestFirst, entry => Size(entry.FullName, ct), Delete, ct);

        IReadOnlyList<DirectoryInfo> OldestFirst() => Directory.Exists(root)
            ? new DirectoryInfo(root).GetDirectories().Where(e => !kept.Contains(e.FullName, StringComparer.Ordinal)).OrderBy(e => e.LastWriteTimeUtc).ToArray() : [];
        void Delete(DirectoryInfo entry)
        {
            entry.Delete(recursive: true);
            appLog.Result(nameof(MakeRoom), nameof(Outcome.Done), entry.Name);
        }
    }

    internal Task<IReadOnlySet<string>> TrimAsync(TimeProvider clock, int days, CancellationToken ct) => ClearAsync(AppSettings.TrimCutoff(clock, days), null, ct);

    // Without a cutoff only the listed entries go; without either nothing does. Given a list, returns the removed names, otherwise those still present.
    // The lock means no entry is seen before it is complete.
    internal async Task<IReadOnlySet<string>> ClearAsync(DateTime? cutoff, IReadOnlySet<string>? listed, CancellationToken ct)
    {
        var names = new HashSet<string>();
        await custody.WaitAsync(ct);
        try
        {
            foreach (var entry in Directory.GetDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                var remove = cutoff == null ? listed?.Contains(Path.GetFileName(entry)) == true : Directory.GetLastWriteTimeUtc(entry) < cutoff;
                if (remove) Directory.Delete(entry, recursive: true);
                if (remove == (listed != null)) names.Add(Path.GetFileName(entry));
            }
            return names;
        }
        catch (DirectoryNotFoundException) when (!Directory.Exists(root)) { return names; }
        finally { custody.Release(); }
    }
}
