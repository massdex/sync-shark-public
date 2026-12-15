#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Android.Systems;
using SyncShark.Core.Contracts;

namespace SyncShark.Android.Storage;

/// <summary>Reads Android directory identities and streams local observations without reading file contents.</summary>
public static class LocalInventory
{
    /// <summary>The primary volume and directory inode recorded by the shared pair binding.</summary>
    public static (long Volume, string FileId) RootIdentity(string path)
    {
        var volume = FolderAccess.RequireAvailable(path);
        if (StatxMetadata.TryRead(path, out var stat) && OsConstants.S_ISDIR(stat.Mode))
            return (volume, stat.Inode.ToString(CultureInfo.InvariantCulture));
        var missing = new DirectoryNotFoundException(path);
        throw new ChangedUnderneathException(path, new ItemFailedException(path, LocalErrors.RootReadCause(missing)!.Value, missing));
    }

    internal static void CheckRoot(PairDef pair)
    {
        var current = RootIdentity(pair.LocalRoot);
        if (pair.Roots is not {} id) throw new ChangedUnderneathException(pair.LocalRoot);
        if (current != (id.VolumeSerial, id.LocalRootFileId))
            // Writers still need the changed-underneath signal, including at upload EOF.
            throw new ChangedUnderneathException(pair.LocalRoot, new ItemFailedException(pair.LocalRoot, TextKey.FailRootChanged, null));
    }

    internal static long MtimeTicks(long seconds, long nanoseconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).UtcTicks + nanoseconds / TimeSpan.NanosecondsPerTick;

    /// <summary>Reads identity, size and modification time; only a missing path means absence.</summary>
    public static LocalFacts? Read(PairDef pair, string path) => Read(Path.Combine(pair.LocalRoot,path));

    internal static LocalFacts? Read(string fullPath)
    {
        if (!StatxMetadata.TryRead(fullPath, out var stat)) return null;
        if (OsConstants.S_ISDIR(stat.Mode)) return new(true, stat.Inode, 0, 0);
        if (!OsConstants.S_ISREG(stat.Mode)) return LocalFacts.Unread(false);
        stat.RequireFileData();
        return new(false, stat.Inode, stat.Length, MtimeTicks(stat.Modified, stat.ModifiedNanos));
    }

    internal static LocalSeen? RangeRoot(PairDef pair, string key, PathScope scope)
    {
        CheckRoot(pair);
        var path = ResolveRange(pair, key, out bool folder);
        LocalFacts? facts;
        try
        {
            facts = path == null ? null : Read(pair, path);
        }
        catch (ErrnoException) { facts = LocalFacts.Unread(folder); }
        CheckRoot(pair);
        return path == null || facts == null || scope.Hides(path, null, facts.IsFolder) ? null : new(path, facts);
    }

    // Range keys are folded, not the spelling that must be recorded and uploaded.
    private static string? ResolveRange(PairDef pair, string key, out bool folder)
    {
        folder = true;
        var parent = string.Empty;
        foreach (var segment in key.Split('/'))
        {
            if (!folder) return null;
            string? name = null;
            foreach (var entry in new DirectoryInfo(Path.Combine(pair.LocalRoot, parent)).EnumerateFileSystemInfos())
                if (PathNames.Same(entry.Name, segment)) { name = entry.Name; folder = entry is DirectoryInfo; break; }
            if (name == null) return null;
            parent = PathNames.Child(parent, name);
        }
        return parent;
    }

    internal static async IAsyncEnumerable<WalkBatch> Walk(PairDef pair, PathScope scope, string? range,
        Action<string> watch, int batchSize, [EnumeratorCancellation] CancellationToken ct, bool exact = false)
    {
        await Task.CompletedTask;
        CheckRoot(pair);
        var start = string.IsNullOrEmpty(range) ? string.Empty : exact ? range : ResolveRange(pair, range, out _) ?? throw new ChangedUnderneathException(range);
        var rows = new List<LocalSeen>();
        foreach (var row in Entries(pair, scope, start, start, exact, watch, ct))
        {
            rows.Add(row);
            if (rows.Count == batchSize) { yield return new(rows, []); rows = []; }
        }
        if (rows.Count != 0) yield return new(rows, []);
        CheckRoot(pair);
    }

    private static IEnumerable<LocalSeen> Entries(PairDef pair, PathScope scope, string folder, string start,
        bool exact, Action<string> watch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Path.Combine(pair.LocalRoot, folder);
        IEnumerator<FileSystemInfo>? iterator = null;
        try { iterator = new DirectoryInfo(full).EnumerateFileSystemInfos().GetEnumerator(); }
        catch (Exception e) when ((exact || folder != start) && LocalErrors.IsManagedIoFailure(e)) { }
        using var entries = iterator;
        if (entries != null)
        {
            watch(folder);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try { if (!entries.MoveNext()) break; }
                catch (Exception e) when ((exact || folder != start) && LocalErrors.IsManagedIoFailure(e))
                { iterator = null; break; }
                var entry = entries.Current;
                var name = entry.Name;
                if (StageNames.IsStage(name)) continue;
                var path = PathNames.Child(folder, name);
                LocalFacts? facts;
                try { facts = Read(pair, path); }
                catch (ErrnoException) { facts = LocalFacts.Unread(entry is DirectoryInfo); }
                if (facts == null || scope.Hides(path, null, facts.IsFolder)) continue;
                yield return new(path, facts);
                if (facts.IsFolder && facts.Size >= 0 && !scope.IsRuleRoot(PathNames.Key(path)))
                    foreach (var child in Entries(pair, scope, path, start, exact, watch, ct)) yield return child;
            }
        }
        if (iterator == null) yield return new(folder, LocalFacts.Unread(true));
    }
}
