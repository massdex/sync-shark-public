#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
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

    internal async Task<(string Entry, string Path)?> KeepAsync(PairDef pair, string path, LocalFacts expected, CancellationToken ct, string? selected = null)
    {
        await custody.WaitAsync(ct);
        try
        {
            var item = selected == null ? LocalWrites.Target(pair, path) : default;
            var entry = Directory.CreateDirectory(Path.Combine(root, ResourceNames.NewId()));
            ct.ThrowIfCancellationRequested();
            if (selected != null) item = LocalWrites.Target(pair, selected, exact: true);
            var leaf = PathNames.Name(item.Path);
            await KeepItem(pair, item, expected, Path.Combine(entry.FullName, leaf), ct);
            return (entry.Name, leaf);
        }
        catch (Exception e) when (LocalWrites.FullVolume(e)) { throw new InsufficientSpaceException(e); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or global::Android.Systems.ErrnoException)
        { throw new ItemFailedException(path, TextKey.RecycleFailed, e); }
        finally { custody.Release(); }
    }

    private static async Task KeepItem(PairDef pair, (string Path, LocalFacts? Facts) item, LocalFacts facts, string copy, CancellationToken ct)
    {
        var path = item.Path;
        LocalWrites.Check(item, path, facts);
        var full = Path.Combine(pair.LocalRoot, path);
        if (facts.IsFolder)
        {
            Directory.CreateDirectory(copy);
            foreach (var child in Directory.GetFileSystemEntries(full))
            {
                // Child reads validate ancestor types, not their inodes. Stop if a replacement folder now owns this name.
                LocalWrites.Check(pair, path, facts);
                var name = Path.GetFileName(child);
                var relative = PathNames.Child(path, name);
                var childItem = LocalWrites.Target(pair, relative, exact: true);
                var childFacts = childItem.Facts ?? throw new ChangedUnderneathException(relative);
                ct.ThrowIfCancellationRequested();
                await KeepItem(pair, childItem, childFacts, Path.Combine(copy, name), ct);
            }
            LocalWrites.Check(pair, path, facts);
            Directory.Delete(full, recursive: false);
            return;
        }
        await KeepFile(pair, path, facts, full, copy, ct);
    }

    private static async Task KeepFile(PairDef pair, string path, LocalFacts facts, string full, string copy, CancellationToken ct)
    {
        var stamp = UploadSource.Stamp(full);
        using (var input = UploadSource.Open(full, facts, () => LocalWrites.Check(pair, path, facts)))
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
        LocalWrites.Check(pair, path, facts);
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

    internal async Task<LocalReadStream?> OpenAsync((string Entry, string Path) copy, CancellationToken ct)
    {
        if (copy.Entry.Length != ResourceNames.IdLength || !Guid.TryParseExact(copy.Entry, ResourceNames.IdFormat, out _)) return null;
        await custody.WaitAsync(ct);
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
            return LocalInventory.Read(path) is { IsFolder: false, Size: >= 0 } ? new LocalReadStream(File.OpenRead(path)) : null;
        }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is ArgumentException or global::Android.Systems.ErrnoException) { return null; }
        finally { custody.Release(); }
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

    internal Task<IReadOnlySet<string>> EmptyAsync(CancellationToken ct) => ClearAsync(null, ct);
    internal Task<IReadOnlySet<string>> TrimAsync(TimeProvider clock, CancellationToken ct) => ClearAsync(clock.GetUtcNow().UtcDateTime.AddDays(-retentionDays), ct);

    private async Task<IReadOnlySet<string>> ClearAsync(DateTime? cutoff, CancellationToken ct)
    {
        await custody.WaitAsync(ct);
        try
        {
            var retained = new HashSet<string>();
            if (!Directory.Exists(root)) return retained;
            foreach (var entry in Directory.GetDirectories(root))
            {
                ct.ThrowIfCancellationRequested();
                if (cutoff == null || Directory.GetLastWriteTimeUtc(entry) < cutoff) Directory.Delete(entry, recursive: true);
                else retained.Add(Path.GetFileName(entry));
            }
            return retained;
        }
        finally { custody.Release(); }
    }
}
