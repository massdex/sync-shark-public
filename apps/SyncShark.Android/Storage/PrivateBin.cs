#nullable enable
using System;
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
    // Trim cannot remove a copy between the flush and removal of its original.
    private static readonly SemaphoreSlim custody = new(1, 1);

    internal async Task KeepAsync(LocalWrites files, PairDef pair, string path, LocalFacts expected, CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            var entry = Directory.CreateDirectory(Path.Combine(root, ResourceNames.NewId()));
            await KeepItem(files, pair, path, expected, Path.Combine(entry.FullName, PathNames.Name(path)), ct);
        }
        catch (Exception e) when (LocalWrites.FullVolume(e)) { throw new InsufficientSpaceException(e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or global::Android.Systems.ErrnoException)
        { throw new ItemFailedException(path, TextKey.RecycleFailed, e); }
        finally { custody.Release(); }
    }

    private static async Task KeepItem(LocalWrites files, PairDef pair, string path, LocalFacts facts, string copy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Path.Combine(pair.LocalRoot, path);
        files.Check(pair, path, facts);
        if (facts.IsFolder)
        {
            Directory.CreateDirectory(copy);
            foreach (var child in Directory.EnumerateFileSystemEntries(full))
            {
                // Child reads validate ancestor types, not their inodes. Stop if a replacement folder now owns this name.
                files.Check(pair, path, facts);
                var name = Path.GetFileName(child);
                var relative = PathNames.Child(path, name);
                await KeepItem(files, pair, relative, files.Read(pair, relative) ?? throw new ChangedUnderneathException(relative),
                    Path.Combine(copy, name), ct);
            }
            files.Check(pair, path, facts);
            Directory.Delete(full, recursive: false);
            return;
        }
        await KeepFile(files, pair, path, facts, full, copy, ct);
    }

    private static async Task KeepFile(LocalWrites files, PairDef pair, string path, LocalFacts facts, string full, string copy, CancellationToken ct)
    {
        var stamp = UploadSource.Stamp(full);
        using (var input = files.Source(pair, path, facts))
        {
            using var output = new FileStream(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try {
                await input.CopyToAsync(output, ct);
                output.Flush(true);
                if (output.Length != facts.Size) throw new ChangedUnderneathException(path);
            }
            catch { output.Dispose(); File.Delete(copy); throw; } // Earlier siblings may already be safe only in the bin.
        }
        ct.ThrowIfCancellationRequested();
        files.Check(pair, path, facts);
        if (UploadSource.Stamp(full) != stamp) throw new ChangedUnderneathException(path);
        // Unlink only the entry actually detached, not a fresh save at the original name.
        var held = StageNames.For(pair);
        LocalWrites.MoveFree(full, held);
        var detached = UploadSource.Stamp(held);
        if (detached.Device != stamp.Device || detached.Inode != stamp.Inode || detached.Size != stamp.Size ||
            detached.Modified != stamp.Modified || detached.ModifiedNs != stamp.ModifiedNs)
        {
            LocalWrites.MoveFree(held, full);
            throw new ChangedUnderneathException(path);
        }
        File.Delete(held);
    }

    public async Task<long> SizeAsync(CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(root)) return 0;
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(file =>
            {
                ct.ThrowIfCancellationRequested();
                return new FileInfo(file).Length;
            });
        }
        finally { custody.Release(); }
    }

    internal Task EmptyAsync(CancellationToken ct) => ClearAsync(null, ct);
    internal Task TrimAsync(TimeProvider clock, CancellationToken ct) => ClearAsync(clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays), ct);

    private async Task ClearAsync(DateTime? cutoff, CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            if (!Directory.Exists(root)) return;
            foreach (var entry in Directory.GetDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                if (cutoff == null || Directory.GetLastWriteTimeUtc(entry) < cutoff) Directory.Delete(entry, recursive: true);
            }
        }
        finally { custody.Release(); }
    }
}
