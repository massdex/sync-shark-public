using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Android.Systems;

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
        throw LocalErrors.RootFailure(path, TextKey.LocalRootMissing, missing);
    }

    internal static void CheckRoot(PairDef pair)
    {
        var current = RootIdentity(pair.LocalRoot);
        if (pair.Roots is not {} id) throw new ChangedUnderneathException(pair.LocalRoot);
        if (current != (id.VolumeSerial, id.LocalRootFileId))
            // Writers still need the changed-underneath signal, including at upload EOF.
            throw LocalErrors.RootFailure(pair.LocalRoot, TextKey.FailRootChanged);
    }

    internal static long MtimeTicks(long seconds, long nanoseconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).UtcTicks + nanoseconds / TimeSpan.NanosecondsPerTick;

    /// <summary>Reads identity, size and modification time; only a missing path means absence.</summary>
    public static LocalFacts? Read(PairDef pair, string path) => !RelativePaths.IsRespelled(path) ? LookupComposed(pair, path).Facts :
        ResolveRange(pair, PathNames.Key(path), out _) is { } name ? Read(Path.Combine(pair.LocalRoot, name)) : null; // No device holds the recorded spelling.

    // Null when the name cannot be read: that is no evidence of absence.
    internal static bool? IsGone(PairDef pair, string path)
    {
        try { return Read(pair, path) == null; }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { return null; }
    }

    // An inotify name can be distinct from both its composed and decomposed spellings.
    internal static LocalSeen Lookup(PairDef pair, string path) =>
        Read(Path.Combine(pair.LocalRoot, path)) is { } facts ? new(path, facts) : LookupComposed(pair, path, missed: path);

    private static LocalSeen LookupComposed(PairDef pair, string path, string? missed = null)
    {
        path = PathNames.Composed(path);
        var facts = path == missed ? null : Read(Path.Combine(pair.LocalRoot, path));
        if (facts != null || System.Text.Ascii.IsValid(path)) return new(path, facts);
        return PathNames.Resolve(pair.LocalRoot, path, Read, static name => LocalWrites.CheckedParts(name)) ??
            throw new IOException(Text.Get(TextKey.FailChanged, (TextArg.Path, path))); // Proved neither there nor gone: the callers keep what is known.
    }

    internal static LocalFacts? Read(string fullPath)
    {
        if (!StatxMetadata.TryRead(fullPath, out var stat)) return null;
        if (OsConstants.S_ISDIR(stat.Mode)) return new(true, stat.Inode, 0, 0);
        if (!OsConstants.S_ISREG(stat.Mode)) return LocalFacts.Unread(false, OsConstants.S_ISLNK(stat.Mode) ? TextKey.SkipLink : TextKey.SkipSpecial);
        stat.RequireFileData(fullPath);
        return new(false, stat.Inode, stat.Length, MtimeTicks(stat.Modified, stat.ModifiedNanos));
    }

    internal static LocalSeen? RangeRoot(PairDef pair, string requested, PathScope scope)
    {
        CheckRoot(pair);
        var path = ResolveRange(pair, PathNames.Key(requested), out bool folder);
        LocalFacts? facts;
        try
        {
            facts = path == null ? null : Read(Path.Combine(pair.LocalRoot, path));
        }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { facts = LocalFacts.Unread(folder); }
        CheckRoot(pair);
        path = RelativePaths.StoredPath(path ?? requested);
        return scope.Hides(path, null, facts?.IsFolder) ? null : new(path, facts);
    }

    // Range keys are folded, not the spelling that must be recorded and uploaded.
    private static string? ResolveRange(PairDef pair, string key, out bool folder)
    {
        folder = true;
        var parent = string.Empty;
        foreach (var segment in key.Split('/'))
        {
            if (!folder) return null;
            var entry = Match(Path.Combine(pair.LocalRoot, parent), segment);
            if (entry == null) return null;
            (var name, folder) = entry.Value;
            parent = PathNames.Child(parent, name);
        }
        return parent;
    }

    // The spelling on the device of a folder recorded under one that no device can hold. When it cannot be found, its listing fails.
    private static string OnDevice(PairDef pair, string path)
    {
        if (!RelativePaths.IsRespelled(path)) return path;
        try { return ResolveRange(pair, PathNames.Key(path), out _) ?? path; }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { return path; }
    }

    // What a folder lists, each name with its kind. A DirectoryInfo looks up every name too, so one refused look-up ends its whole listing.
    internal static FileSystemEnumerable<(string Name, bool IsFolder)> Items(string folder) => new(folder,
        static (ref FileSystemEntry entry) => (entry.FileName.ToString(), entry.IsDirectory), new() { AttributesToSkip = default, IgnoreInaccessible = false });

    private static (string Name, bool IsFolder)? Match(string parent, string key)
    {
        foreach (var entry in Items(parent))
            if (PathNames.Key(RelativePaths.StoredPath(entry.Name)) == key) return entry;
        return null;
    }

    /// <summary>Walks the range in batches. <paramref name="named"/> gives the name an item now has, from its folder, name and facts;
    /// <paramref name="unlisted"/> takes each folder that cannot be listed, with the reason.</summary>
    internal static async IAsyncEnumerable<WalkBatch> Walk(PairDef pair, PathScope scope, LocalSeen? range, Func<string, string, LocalFacts, CancellationToken, Task<string>> named,
        Func<string, bool> watch, int batchSize, [EnumeratorCancellation] CancellationToken ct, bool exact = false,
        Action<string, Exception>? unlisted = null)
    {
        CheckRoot(pair);
        var start = OnDevice(pair, range?.Path ?? string.Empty);
        var rows = new List<LocalSeen>();
        await foreach (var row in Entries(pair, scope, start, range?.Facts?.FileId ?? 0, start, exact, named, watch, unlisted, ct))
        {
            rows.Add(row);
            if (rows.Count == batchSize) { yield return new(rows, []); rows = []; }
        }
        if (rows.Count != 0) yield return new(rows, []);
        CheckRoot(pair);
    }

    private static async IAsyncEnumerable<LocalSeen> Entries(PairDef pair, PathScope scope, string folder, long id, string start,
        bool exact, Func<string, string, LocalFacts, CancellationToken, Task<string>> named, Func<string, bool> watch,
        Action<string, Exception>? unlisted, [EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = Path.Combine(pair.LocalRoot, folder);
        IEnumerator<(string Name, bool IsFolder)>? iterator = null;
        TextKey? refusal = null;
        try { iterator = Items(full).GetEnumerator(); }
        catch (Exception e) when ((exact || folder != start) && LocalErrors.IsManagedIoFailure(e)) { unlisted?.Invoke(folder, e); }
        using var entries = iterator;
        // Without a watch nothing would report a later change, so the folder stays unread until it can be watched.
        try { if (entries != null && !watch(folder)) iterator = null; }
        catch (ItemFailedException e) { (iterator, refusal) = (null, e.Cause); }
        if (entries != null && iterator != null)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try { if (!entries.MoveNext()) break; }
                catch (Exception e) when ((exact || folder != start) && LocalErrors.IsManagedIoFailure(e))
                { iterator = null; unlisted?.Invoke(folder, e); break; }
                var entry = entries.Current;
                if (StageNames.IsStage(entry.Name)) continue;
                LocalFacts? facts;
                try { facts = Read(Path.Combine(full, entry.Name)); }
                catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { facts = LocalFacts.Unread(entry.IsFolder); }
                if (facts == null) continue;
                var path = PathNames.Child(folder, await named(folder, entry.Name, facts, ct).ConfigureAwait(false));
                // An ignore rule takes a backslash for a separator. In the recorded spelling, by which the item is decided, it is none.
                if (scope.Hides(path, null, facts.IsFolder) && scope.Hides(RelativePaths.StoredPath(path), null, facts.IsFolder)) continue;
                yield return new(path, facts);
                if (facts.IsFolder && facts.Size >= 0 && !scope.IsRuleRoot(PathNames.Key(path)))
                    await foreach (var child in Entries(pair, scope, path, facts.FileId, start, exact, named, watch, unlisted, ct).ConfigureAwait(false)) yield return child;
            }
        }
        if (iterator == null) yield return new(folder, LocalFacts.Unread(true, refusal, id));
    }
}
