#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Keeps displaced versions in private, no-backup storage. Retention starts at recycling, not the source mtime.</summary>
public sealed class PrivateBin(string dataRoot, int retentionDays)
{
    private readonly string root = Path.Combine(dataRoot, ResourceNames.RootBinFolder);
    // Empty and trim cannot remove a copy between the flush and removal of its original.
    private static readonly SemaphoreSlim custody = new(1, 1);

    internal async Task KeepAsync(LocalWrites files, PairDef pair, string path, LocalFacts expected, CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            if (expected.Size < 0 || files.Read(pair, path) != expected) throw new ChangedUnderneathException(path);
            var entry = Path.Combine(root, ResourceNames.NewId());
            Directory.CreateDirectory(entry);
            var copy = Path.Combine(entry, PathNames.Name(path));
            // Shared storage and NoBackupFilesDir can be different mounts. Finish the entire copy
            // before removing even one source child. Never use a recursive delete on the shared tree.
            var originals = new Dictionary<string, (LocalFacts Facts, long ModifiedNs, long Changed, long ChangedNs)>();
            try { await CopyAsync(files, pair, path, expected, copy, originals, ct); }
            catch { Directory.Delete(entry, recursive: true); throw; }
            RemoveCopied(files, pair, originals, ct);
        }
        catch (Exception e) when (LocalWrites.FullVolume(e)) { throw new InsufficientSpaceException(e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or global::Android.Systems.ErrnoException)
        { throw new ItemFailedException(path, TextKey.RecycleFailed, e); }
        finally { custody.Release(); }
    }

    private static async Task CopyAsync(LocalWrites files, PairDef pair, string path, LocalFacts facts, string copy,
        Dictionary<string, (LocalFacts Facts, long ModifiedNs, long Changed, long ChangedNs)> originals, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Path.Combine(pair.LocalRoot, path);
        if (files.Read(pair, path) != facts || facts.Size < 0) throw new ChangedUnderneathException(path);
        var stamp = UploadSource.Stamp(full);
        originals.Add(path, (facts, stamp.ModifiedNs, stamp.Changed, stamp.ChangedNs));
        if (facts.IsFolder)
        {
            Directory.CreateDirectory(copy);
            foreach (var child in Directory.EnumerateFileSystemEntries(full))
            {
                string name = Path.GetFileName(child), relative = PathNames.Child(path, name);
                await CopyAsync(files, pair, relative, files.Read(pair, relative) ?? throw new ChangedUnderneathException(relative),
                    Path.Combine(copy, name), originals, ct);
            }
        }
        else
        {
            using var input = files.Source(pair, path, facts);
            using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, ct);
            output.Flush(true);
            if (output.Length != facts.Size) throw new ChangedUnderneathException(path);
        }
        if (UploadSource.Stamp(full) != stamp) throw new ChangedUnderneathException(path);
    }

    private static void RemoveCopied(LocalWrites files, PairDef pair,
        Dictionary<string, (LocalFacts Facts, long ModifiedNs, long Changed, long ChangedNs)> originals, CancellationToken ct)
    {
        // Insertion order is parent first. A folder is only ever removed with rmdir (must be empty).
        foreach (var (relative, saved) in originals.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.Combine(pair.LocalRoot, relative);
            if (files.Read(pair, relative) != saved.Facts) throw new ChangedUnderneathException(relative);
            if (saved.Facts.IsFolder) { Directory.Delete(full, recursive: false); continue; }
            var stamp = UploadSource.Stamp(full);
            if ((stamp.ModifiedNs, stamp.Changed, stamp.ChangedNs) != (saved.ModifiedNs, saved.Changed, saved.ChangedNs))
                throw new ChangedUnderneathException(relative);
            // Unlink only the entry actually detached, not a fresh save at the original name.
            var held = StageNames.For(pair);
            LocalWrites.MoveFree(full, held);
            var detached = UploadSource.Stamp(held);
            if (detached.Device != stamp.Device || detached.Inode != stamp.Inode || detached.Size != stamp.Size ||
                detached.Modified != stamp.Modified || detached.ModifiedNs != stamp.ModifiedNs)
            {
                LocalWrites.MoveFree(held, full);
                throw new ChangedUnderneathException(relative);
            }
            File.Delete(held);
        }
    }

    public async Task<long> SizeAsync(CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            long size = 0;
            if (Directory.Exists(root)) foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                size = checked(size + new FileInfo(file).Length);
            }
            return size;
        }
        finally { custody.Release(); }
    }

    public Task EmptyAsync(CancellationToken ct) => ClearAsync(null, ct);
    internal Task TrimAsync(TimeProvider clock, CancellationToken ct) => ClearAsync(clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays), ct);

    private async Task ClearAsync(DateTime? cutoff, CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var entry in Directory.EnumerateDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                if (cutoff == null || Directory.GetLastWriteTimeUtc(entry) < cutoff) Directory.Delete(entry, recursive: true);
            }
        }
        finally { custody.Release(); }
    }
}
