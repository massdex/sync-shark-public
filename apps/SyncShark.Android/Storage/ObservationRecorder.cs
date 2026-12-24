#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

internal static class ObservationRecorder
{
    internal static async Task ApplyAsync(IObservedStore store, int batchRows, PairDef pair, PathScope scope, (string Path, bool Arrival)[] paths,
        JournalPosition end, LocalWrites writes, Func<string, bool> watch, CancellationToken ct, ObservationTrace? trace = null)
    {
        var seen = new List<(LocalSeen Row, bool Arrival)>(paths.Length);
        var unplaced = false; // A folder arrived whose facts are refused: it may be any folder that is gone.
        foreach (var (path, arrival) in paths)
        {
            ct.ThrowIfCancellationRequested();
            LocalSeen row;
            try { row = LocalInventory.Lookup(pair, path); }
            catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) // Unread: one notice for the item, not a lost observer.
            {
                row = await Refused(store, pair.Id, path, arrival, ct).ConfigureAwait(false);
                unplaced |= arrival;
            }
            if (!scope.Hides(RelativePaths.StoredPath(row.Path), null, row.Facts?.IsFolder)) seen.Add((row, arrival));
        }
        // The app's own capitals-only rename in flight: neither its temporary name nor the absence of the spelling it leaves is a change.
        // Its second rename is, and it comes as a notification of its own.
        var renaming = new HashSet<string>();
        foreach (var (row, _) in seen)
            if (await OwnRename(store, writes, pair, row.Path, row.Facts, ct).ConfigureAwait(false) is { } final)
                renaming.UnionWith([PathNames.Key(row.Path), PathNames.Key(PathNames.Folder(row.Path) + final)]);
        seen.RemoveAll(s => renaming.Contains(PathNames.Key(s.Row.Path)));
        var rows = new List<LocalSeen>(seen.Count);
        var listings = new List<(LocalSeen Row, bool Unread)>();
        foreach (var (row, arrival) in await WithHeld(store, batchRows, pair, scope, seen, unplaced, writes, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            rows.Add(row);
            if (row.Facts is not { IsFolder: true, Size: >= 0 } || scope.IsRuleRoot(PathNames.Key(row.Path))) continue;
            var unread = await Known(store, pair.Id, row.Path, ct).ConfigureAwait(false) is { Size: < 0 } || arrival &&
                (await store.PathsByLocalIdAsync(pair.Id, [row.Facts.FileId], ct).ConfigureAwait(false))[row.Facts.FileId].Any(name => !PathNames.Same(name, RelativePaths.StoredPath(row.Path)));
            if (arrival || unread) listings.Add((row, unread));
            if (unread) rows[^1] = row with { Facts = LocalFacts.Unread(true, listedId: row.Facts.FileId) };
        }
        foreach (var (row, unread) in listings)
        {
            // Store all folders before their children, so the store can carry a renamed exclusion and clear what another folder held here. One that
            // was unread or renamed is unread, with its number, until its listing has succeeded, so nothing it held counts as deleted.
            await CommitChanges(store, pair, scope, rows, null, trace, ct).ConfigureAwait(false);
            rows.Clear();
            if (unread) rows.Add(row);
            if (await RecordContents(store, batchRows, pair, scope, row, writes, watch, ct, trace).ConfigureAwait(false) is { } left) rows.AddRange(left);
            else rows.Remove(row);
        }
        await CommitChanges(store, pair, scope, rows, end, trace, ct).ConfigureAwait(false);
    }

    // What is gone is not always deleted: beside an unplaced folder no folder is, nor is what now stands in an unread folder. The gone names
    // come first and the held ones next, because a folder's deletion also clears the names below it.
    private static async Task<List<(LocalSeen Row, bool Arrival)>> WithHeld(IObservedStore store, int batchRows, PairDef pair, PathScope scope,
        List<(LocalSeen Row, bool Arrival)> seen, bool unplaced, LocalWrites writes, CancellationToken ct)
    {
        var gone = new List<(LocalSeen Row, bool Arrival)>();
        foreach (var item in seen.Where(s => s.Row.Facts == null))
            gone.Add(unplaced && await Known(store, pair.Id, item.Row.Path, ct).ConfigureAwait(false) is { IsFolder: true } folder
                ? (Unproven(item.Row.Path, folder), item.Arrival) : item);
        if (gone.Count == 0) return seen;
        var held = new List<(LocalSeen Row, bool Arrival)>();
        var unread = await store.UnreadFoldersAsync(pair.Id, ct).ConfigureAwait(false);
        await foreach (var name in MovedIntoUnread(store, batchRows, pair, scope, unread, writes, ct).ConfigureAwait(false)) held.Add((name, false));
        var names = held.Select(h => h.Row.Path).ToHashSet(PathNames.Comparer);
        return [.. gone.Where(g => !names.Contains(RelativePaths.StoredPath(g.Row.Path))), .. held, .. seen.Where(s => s.Row.Facts != null)];
    }

    /// <summary>The names the store knows for what now stands in these unread folders, as unread rows: it was moved there, not deleted, and its
    /// old name waits until the folder is read. Looks at everything in the folders, and at nothing when there are none.</summary>
    internal static async IAsyncEnumerable<LocalSeen> MovedIntoUnread(IObservedStore store, int batchRows, PairDef pair, PathScope scope,
        IReadOnlyList<string> folders, LocalWrites writes, [EnumeratorCancellation] CancellationToken ct)
    {
        // An unread or held folder already keeps what is below it. One that is gone keeps nothing: it can stand in another of these folders.
        folders = [.. folders.Where(f => IsGone(pair, f) != true)];
        var kept = folders.Select(f => PathNames.Key(RelativePaths.StoredPath(f))).ToHashSet();
        foreach (var folder in folders)
            await foreach (var batch in LocalInventory.Walk(pair, scope, new(folder, LocalFacts.Unread(true)), Names(store, writes, pair), static _ => true, batchRows, ct, exact: true).ConfigureAwait(false))
                foreach (var name in await LeftNames(store, pair, scope, batch.Seen, kept, ct, held: true).ConfigureAwait(false))
                    yield return name;
    }

    /// <summary>The walked rows, each folder without a number carrying the one the store knows for its place.</summary>
    internal static async Task<IReadOnlyList<LocalSeen>> Identified(IObservedStore store, string id, IReadOnlyList<LocalSeen> rows, CancellationToken ct)
    {
        if (!rows.Any(IsUnplaced)) return rows;
        var known = new List<LocalSeen>(rows.Count);
        foreach (var row in rows) known.Add(IsUnplaced(row) ? await Refused(store, id, row.Path, true, ct).ConfigureAwait(false) : row);
        return known;
    }

    /// <summary>Whether this is a folder whose facts are refused and whose number nobody knows.</summary>
    internal static bool IsUnplaced(LocalSeen row) => row.Facts is { IsFolder: true, Size: < 0, FileId: 0 };

    /// <summary>The stored folders below start that are gone from the device, as unread rows: beside an unplaced folder none of them is a
    /// proven deletion. Reads every stored row below start, so only a walk that found an unplaced folder asks for it.</summary>
    internal static async IAsyncEnumerable<LocalSeen> UnprovenFolders(IObservedStore store, PairDef pair, string start, [EnumeratorCancellation] CancellationToken ct)
    {
        string? held = null;
        await foreach (var row in store.SubtreeAsync(pair.Id, PathNames.Key(start), ct).ConfigureAwait(false))
        {
            // A held folder already keeps what is below it.
            if (row.Local is not { IsFolder: true } folder || held != null && PathNames.IsUnderKey(row.Key, held) || IsGone(pair, row.Path) != true) continue;
            held = row.Key;
            yield return Unproven(row.Path, folder);
        }
    }

    private static LocalSeen Unproven(string path, LocalFacts folder) => new(path, LocalFacts.Unread(true, listedId: folder.FileId));

    // What the store holds for an item seen on the device, whose name there can differ from the recorded spelling.
    private static Task<LocalFacts?> Known(IObservedStore store, string id, string path, CancellationToken ct) => store.LocalAsync(id, RelativePaths.StoredPath(path), ct);

    private static async Task<LocalSeen> Refused(IObservedStore store, string id, string path, bool folder, CancellationToken ct) =>
        await Known(store, id, path, ct).ConfigureAwait(false) is { IsFolder: true } known ? Unproven(path, known) : new(path, LocalFacts.Unread(folder));

    /// <summary>For a walk: the name an item now has. The app's own cut-off capitals-only rename gets its final name; every other item keeps its own.</summary>
    internal static Func<string, string, LocalFacts, CancellationToken, Task<string>> Names(IObservedStore store, LocalWrites writes, PairDef pair) =>
        async (folder, name, facts, ct) => await OwnRename(store, writes, pair, PathNames.Child(folder, name), facts, ct).ConfigureAwait(false) is { } final
            ? writes.FinishRename(pair, folder, name, final) : name;

    // The Dropbox spelling when the item at path is the app's own capitals-only rename, stopped at its temporary name with that spelling free;
    // otherwise null, whatever the name ends with. The store tells it from what it holds for the item's number in the same folder: the
    // spelling Dropbox has there gives exactly this temporary name. Only names with the ending cost a lookup.
    private static async Task<string?> OwnRename(IObservedStore store, LocalWrites writes, PairDef pair, string path, LocalFacts? facts, CancellationToken ct)
    {
        var name = PathNames.Name(path);
        if (facts is not { Size: >= 0, FileId: not 0 } || !writes.IsHopName(name)) return null;
        var folder = PathNames.Folder(path);
        foreach (var stored in (await store.PathsByLocalIdAsync(pair.Id, [facts.FileId], ct).ConfigureAwait(false))[facts.FileId])
        {
            if (PathNames.Key(PathNames.Folder(stored)) != PathNames.Key(folder)) continue;
            var key = PathNames.Key(stored);
            await foreach (var row in store.SubtreeAsync(pair.Id, key, ct).ConfigureAwait(false))
            {
                if (row.Key == key && row.RemoteName is { } final && writes.HopName(final) == name && IsGone(pair, folder + final) == true) return final;
                break;
            }
        }
        return null;
    }

    // Null when the name cannot be read: that is no evidence of absence.
    private static bool? IsGone(PairDef pair, string path)
    {
        try { return LocalInventory.Read(pair, path) == null; }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { return null; }
    }

    // An arrival can be the only notification, and an item's old name may have been held. Place the already-known names
    // of each item from this pair in the same transaction.
    private static async Task CommitChanges(IObservedStore store, PairDef pair, PathScope scope, List<LocalSeen> rows, JournalPosition? end, ObservationTrace? trace, CancellationToken ct)
    {
        rows.AddRange(await LeftNames(store, pair, scope, rows, [], ct).ConfigureAwait(false));
        LocalInventory.CheckRoot(pair);
        await Commit(store, pair.Id, rows, end, "watcher", trace, ct).ConfigureAwait(false);
    }

    // The other names the store knows for these items where nothing stands now, without what lies below a covered name; adds each to the covered
    // ones. The inode locates a name to read, never proves a deletion: a name that cannot be read is unread, as every name is when the items are
    // held. It keeps the item's number, so the item's next change reads the name again.
    private static async Task<List<LocalSeen>> LeftNames(IObservedStore store, PairDef pair, PathScope scope, IReadOnlyList<LocalSeen> rows,
        HashSet<string> covered, CancellationToken ct, bool held = false)
    {
        var left = new List<LocalSeen>();
        var items = rows.Where(r => r.Facts is { Size: >= 0, FileId: not 0 }).Select(r => r.Facts!).DistinctBy(f => f.FileId).ToDictionary(f => f.FileId);
        if (items.Count == 0) return left;
        var known = await store.PathsByLocalIdAsync(pair.Id, items.Keys.ToArray(), ct).ConfigureAwait(false);
        var named = rows.Select(r => RelativePaths.StoredPath(r.Path)).ToHashSet(PathNames.Comparer);
        foreach (var (key, path, item) in known.SelectMany(g => g.Select(path => (Key: PathNames.Key(path), path, items[g.Key]))).OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!named.Add(path) || PathNames.Ancestors(key).Any(covered.Contains) || scope.Hides(path, null, item.IsFolder)) continue;
            var gone = IsGone(pair, path);
            if (gone != false && covered.Add(key)) left.Add(new(path, held || gone == null ? LocalFacts.Unread(item.IsFolder) with { FileId = item.FileId } : null));
        }
        return left;
    }

    private static async Task Commit(IObservedStore store, string id, IReadOnlyList<LocalSeen> rows, JournalPosition? cursor, string source, ObservationTrace? trace, CancellationToken ct)
    {
        await store.ApplyLocalAsync(id, rows, cursor, ct).ConfigureAwait(false);
        if (trace?.Enabled == true) foreach (var row in rows) trace.Line("Recorded", row.Path, source, row.Facts == null ? "Absent" : "Present");
    }

    // The names that what the folder holds has left, for the write that makes the folder readable. Null when the folder itself could not be
    // listed: only then does its walk report the folder.
    private static async Task<List<LocalSeen>?> RecordContents(IObservedStore store, int batchRows, PairDef pair, PathScope scope, LocalSeen folder, LocalWrites writes, Func<string, bool> watch, CancellationToken ct, ObservationTrace? trace)
    {
        var listed = true;
        var left = new List<LocalSeen>();
        var covered = new HashSet<string>();
        await foreach (var batch in LocalInventory.Walk(pair, scope, folder, Names(store, writes, pair), watch, batchRows, ct, exact: true))
        {
            await Commit(store, pair.Id, await Identified(store, pair.Id, batch.Seen, ct).ConfigureAwait(false), null, "walk", trace, ct).ConfigureAwait(false);
            left.AddRange(await LeftNames(store, pair, scope, batch.Seen, covered, ct).ConfigureAwait(false));
            listed &= !batch.Seen.Any(r => r.Path == folder.Path);
        }
        return listed ? left : null;
    }
}
