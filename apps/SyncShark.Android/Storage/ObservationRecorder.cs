using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>Records what was observed of one pair: a round of changes, or the rows of a walk. A round holds the folders to list whole as unread, looks at
/// everything, writes all moves at once, lists the folders that it found at old names, merges the listings and ends with the position.</summary>
internal sealed class ObservationRecorder(IObservedStore store, int batchRows, PairDef pair, PathScope scope, LocalWrites writes, CancellationToken ct,
    Func<string, bool>? watch = null, Action<string, Exception>? unlisted = null)
{
    // By key: what stands at each old name not written yet, and each moved item at its new one; and all old names found, with the key the item has now.
    private readonly Dictionary<string, LocalSeen> names = [], items = [];
    private readonly Dictionary<string, string> covered = [];
    // The folders to store whole, those at an old name or at the place of a left-out item, which wait for the write of the moves, and the old names that are unproven.
    private readonly Dictionary<string, LocalSeen> whole = [], places = [], held = [];
    private readonly Dictionary<string, IRepairSession> listings = [];
    // The keys of the listed folders, of the items outside them that were asked for, and of the unread folders that were looked through.
    private readonly HashSet<string> listed = [], asked = [], looked = [];
    // Folders to hold before the next listing, reported items without a listing, and what becomes readable in the last write.
    private readonly List<LocalSeen> first = [], rows = [], last = [];
    // The folders met without being read. One without facts may be any folder that is gone.
    private readonly List<string> refused = [];
    private bool unplaced;

    internal static Task ApplyAsync(IObservedStore store, int batchRows, PairDef pair, PathScope scope, (string Path, bool Arrival)[] paths,
        JournalPosition end, LocalWrites writes, Func<string, bool> watch, CancellationToken ct, Action<string, Exception>? unlisted = null) =>
        new ObservationRecorder(store, batchRows, pair, scope, writes, ct, watch, unlisted).Record(paths, end);

    private async Task Record((string Path, bool Arrival)[] paths, JournalPosition end)
    {
        var added = new List<(LocalSeen Folder, bool Stored)>();
        // A folder comes before what is in it, which is listed as part of it.
        foreach (var (row, arrival) in (await Look(paths).ConfigureAwait(false)).OrderBy(s => Key(s.Row), StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(row);
            var folder = row.Facts is { IsFolder: true, Size: >= 0 };
            if (folder && Below(key, listed)) continue;
            var known = folder ? await Known(row).ConfigureAwait(false) : null;
            var same = known is { Size: >= 0 } && known.FileId == row.Facts!.FileId;
            if (!folder || !arrival && known is not { Size: < 0 } || same && scope.IsRuleRoot(key)) rows.Add(row);
            else if (scope.IsRuleRoot(key)) places[key] = row;
            else
            {
                listed.Add(key);
                await Find([row]).ConfigureAwait(false);
                if (items.ContainsKey(key) || known != null && !same) ListLater(row, known);
                else added.Add((row, same));
            }
        }
        await Store([.. added.Select(a => a.Folder), .. first], null).ConfigureAwait(false);
        first.Clear();
        try
        {
            foreach (var (folder, stored) in added) await List(folder, all: false, stored).ConfigureAwait(false);
            await Store(first, null).ConfigureAwait(false);
            do
            {
                foreach (var folder in whole.Values) await List(folder, all: true).ConfigureAwait(false);
                await Publish().ConfigureAwait(false);
            } while (whole.Count != 0);
            // The listed folders become readable, and what one held before and no longer holds is gone, unless it is unread.
            foreach (var (key, name) in held)
                foreach (var folder in PathNames.Ancestors(key))
                    if (listings.TryGetValue(folder, out var listing)) await listing.AddLocalAsync([name], ct).ConfigureAwait(false);
            foreach (var (_, listing) in listings.OrderBy(l => l.Key, StringComparer.Ordinal)) await listing.MergeAsync(true, false, ct).ConfigureAwait(false);
        }
        finally { foreach (var listing in listings.Values) await listing.DisposeAsync().ConfigureAwait(false); }
        // The listing read a listed folder and what stands in it later than this round did.
        rows.RemoveAll(r => (listed.Contains(Key(r)) || Below(Key(r), listed)) && (r.Facts is { Size: >= 0 } || IsGone(pair, r.Path) != true));
        await Store([.. rows, .. held.Values, .. last, .. places.Values], end).ConfigureAwait(false);
    }

    // What stands at the reported names now.
    private async Task<List<(LocalSeen Row, bool Arrival)>> Look((string Path, bool Arrival)[] paths)
    {
        var seen = new List<(LocalSeen Row, bool Arrival)>(paths.Length);
        foreach (var (path, arrival) in paths)
        {
            ct.ThrowIfCancellationRequested();
            LocalSeen row;
            try { row = LocalInventory.Lookup(pair, path); }
            catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) // Unread: one notice for the item, not a lost observer.
            {
                row = await Refused(path, arrival).ConfigureAwait(false);
                unplaced |= arrival;
            }
            if (!scope.Hides(RelativePaths.StoredPath(row.Path), null, row.Facts?.IsFolder)) seen.Add((row, arrival));
        }
        // The app's own capitals-only rename in flight: neither its temporary name nor the absence of the spelling it leaves is a change.
        // Its second rename is, and it comes as a notification of its own.
        var renaming = new HashSet<string>();
        foreach (var (row, _) in seen)
            if (await OwnRename(row.Path, row.Facts).ConfigureAwait(false) is { } final)
                renaming.UnionWith([PathNames.Key(row.Path), PathNames.Key(PathNames.Folder(row.Path) + final)]);
        // Two spellings of one name are one item: what stands there counts, not the spelling that is gone.
        var standing = seen.Where(s => s.Row.Facts != null).Select(s => Key(s.Row)).ToHashSet();
        seen.RemoveAll(s => renaming.Contains(PathNames.Key(s.Row.Path)) || s.Row.Facts == null && standing.Contains(Key(s.Row)));
        return seen;
    }

    // The folder keeps the number the store has for its place, so this ends no name; at a free place it has its own.
    private void ListLater(LocalSeen folder, LocalFacts? known)
    {
        if (whole.TryAdd(Key(folder), folder)) first.Add(new(folder.Path, Unread(known ?? folder.Facts!)));
    }

    // One write has all moves found since the last one: what stands at each old name, and unread with their numbers the moved items, the listed folders and
    // those that wait to be listed. A round that lists nothing leaves its moves to the last write. The folders that waited for this write are listed next.
    private async Task Publish()
    {
        listed.UnionWith(whole.Keys);
        // What stands outside the listed folders, also at an old name just found, can have an old name of its own.
        IReadOnlyList<LocalSeen> next = [.. rows, .. names.Values, .. places.Values];
        while (next.Count != 0)
            next = await Find([.. next.Where(r => r.Facts is { Size: >= 0 } && !listed.Contains(Key(r)) && !Below(Key(r), listed) && asked.Add(Key(r)))]).ConfigureAwait(false);
        // A listing already has what is in its folder, except a folder at the place of a left-out item.
        foreach (var key in places.Keys.Where(k => listed.Contains(k) || Below(k, listings.Keys) && !scope.IsRuleRoot(k)).ToArray()) places.Remove(key);
        // Only a reported absence, a whole listing or another folder at its place can end a name that was not found elsewhere.
        if (listings.Count + places.Count != 0 || rows.Any(r => r.Facts == null))
            await foreach (var name in UnprovenNames([.. listed, .. places.Keys, .. rows.Where(r => r.Facts == null).Select(Key)]).ConfigureAwait(false)) held[Key(name)] = name;
        foreach (var key in names.Keys) held.Remove(key);
        var old = names.Values.Select(n => n.Facts is { IsFolder: true } ? Unread(n) : n).ToArray();
        if (listed.Count + places.Count == 0) { rows.AddRange(old); return; }
        await Store([.. old, .. held.Values, .. whole.Values.Concat(places.Values).Concat(items.Values).Concat(await StillThere().ConfigureAwait(false)).Select(Unread)], null).ConfigureAwait(false);
        // A moved file at an old name is unread now, whether it was reported or not.
        rows.AddRange(old.Where(n => n.Facts is { IsFolder: false }));
        names.Clear();
        items.Clear();
        whole.Clear();
        // A place that is still left out is not listed: it becomes readable in the last write, unless a later write takes its rule away.
        foreach (var (key, folder) in places.Where(p => !scope.CoversKey(Side.Local, p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal))
            if (!Below(key, whole.Keys)) whole[key] = folder;
    }

    // What is left out below a folder that waits for its listing and still has its stored number there. The write that stores the folder names it, or its
    // exclusion would go with the folder that had the name before.
    private async Task<IEnumerable<LocalSeen>> StillThere()
    {
        var found = new List<LocalSeen>();
        foreach (var path in scope.Exclusions.Select(e => e.Path).Where(p => Below(Key(p), whole.Keys) || Below(Key(p), places.Keys)))
        {
            try { if (LocalInventory.Read(pair, path) is { FileId: not 0 } facts) found.Add(new(path, facts)); }
            catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { } // Not known to be there: the listing stores it as unread.
        }
        if (found.Count == 0) return [];
        var stored = await store.PathsByLocalIdAsync(pair.Id, [.. found.Select(item => item.Facts!.FileId)], ct).ConfigureAwait(false);
        return found.Where(item => stored[item.Facts!.FileId].Any(name => PathNames.Same(name, item.Path)));
    }

    /// <summary>The stored names in these places, given by key and read or found gone, that are missing and no proven deletions, as unread rows: folders
    /// gone beside one without facts, and what now stands in an unread folder. That was moved there, and its old name waits until the folder is
    /// read. Looks once at everything in each unread folder, and at nothing when there are none.</summary>
    internal async IAsyncEnumerable<LocalSeen> UnprovenNames(HashSet<string> read)
    {
        if (unplaced)
            foreach (var start in read)
                await foreach (var folder in UnprovenFolders(store, pair, start, ct).ConfigureAwait(false)) yield return folder;
        // The walks met each unread folder in them that is still there.
        if (!read.Contains(string.Empty))
            refused.AddRange((await store.UnreadFoldersAsync(pair.Id, ct).ConfigureAwait(false)).Where(f => !read.Contains(Key(f)) && !Below(Key(f), read)));
        // An unread or held folder already keeps what is below it. One that is gone keeps nothing: it can stand in another of these folders.
        var folders = refused.Where(f => looked.Add(Key(f)) && IsGone(pair, f) != true).ToDictionary(Key);
        var kept = new Dictionary<string, string>(covered);
        foreach (var key in folders.Keys) kept[key] = key;
        // They were already unread, so a folder that cannot be listed here is not logged a second time.
        foreach (var (_, folder) in folders.Where(f => !Below(f.Key, folders.Keys)))
            await foreach (var batch in LocalInventory.Walk(pair, scope, new(folder, LocalFacts.Unread(true)), Named, static _ => true, batchRows, ct, exact: true).ConfigureAwait(false))
                foreach (var (name, _) in await LeftNames(batch.Seen, kept, held: true).ConfigureAwait(false))
                    yield return name;
    }

    /// <summary>The walked rows, each folder without a number carrying the one the store knows for its place.</summary>
    internal async Task<List<LocalSeen>> Identified(IEnumerable<LocalSeen> rows)
    {
        var seen = new List<LocalSeen>();
        foreach (var row in rows)
        {
            seen.Add(row.Facts is { IsFolder: true, Size: < 0, FileId: 0 } ? await Refused(row.Path, true).ConfigureAwait(false) : row);
            if (seen[^1].Facts is not { IsFolder: true, Size: < 0 } facts) continue;
            refused.Add(row.Path);
            unplaced |= facts.FileId == 0;
        }
        return seen;
    }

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
            yield return new(row.Path, Unread(folder));
        }
    }

    // What the store holds for an item seen on the device, whose name there can differ from the recorded spelling.
    private Task<LocalFacts?> Known(LocalSeen row) => store.LocalAsync(pair.Id, RelativePaths.StoredPath(row.Path), ct);

    private async Task<LocalSeen> Refused(string path, bool folder) =>
        await Known(new(path, null)).ConfigureAwait(false) is { IsFolder: true } known ? new(path, Unread(known)) : new(path, LocalFacts.Unread(folder));

    /// <summary>For a walk: the name an item now has. The app's own cut-off capitals-only rename gets its final name; every other item keeps its own.</summary>
    internal async Task<string> Named(string folder, string name, LocalFacts facts, CancellationToken token) =>
        await OwnRename(PathNames.Child(folder, name), facts).ConfigureAwait(false) is { } final ? writes.FinishRename(pair, folder, name, final) : name;

    // The Dropbox spelling when the item at path is the app's own capitals-only rename, stopped at its temporary name with that spelling free;
    // otherwise null, whatever the name ends with. The store tells it from what it holds for the item's number in the same folder: the
    // spelling Dropbox has there gives exactly this temporary name. Only names with the ending cost a lookup.
    private async Task<string?> OwnRename(string path, LocalFacts? facts)
    {
        var name = PathNames.Name(path);
        if (facts is not { Size: >= 0, FileId: not 0 } || !writes.IsHopName(name)) return null;
        var folder = PathNames.Folder(path);
        foreach (var stored in (await store.PathsByLocalIdAsync(pair.Id, [facts.FileId], ct).ConfigureAwait(false))[facts.FileId])
        {
            if (PathNames.Key(PathNames.Folder(stored)) != PathNames.Key(folder)) continue;
            var key = PathNames.Key(stored);
            var row = await store.SubtreeAsync(pair.Id, key, ct).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (row?.Key == key && row.RemoteName is { } final && writes.HopName(final) == name && IsGone(pair, folder + final) == true) return final;
        }
        return null;
    }

    // Null when the name cannot be read: that is no evidence of absence.
    private static bool? IsGone(PairDef pair, string path)
    {
        try { return LocalInventory.Read(pair, path) == null; }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { return null; }
    }

    // One write. The last row for a place counts, and a folder comes before what is in it: another folder at a stored place clears everything below that.
    private async Task Store(IReadOnlyList<LocalSeen> rows, JournalPosition? end)
    {
        if (rows.Count == 0 && end == null) return;
        var states = new SortedDictionary<string, LocalSeen>(StringComparer.Ordinal);
        foreach (var row in rows) states[Key(row)] = row;
        LocalInventory.CheckRoot(pair);
        // The exclusions follow the items of the write, so what is read after it goes by the rules it answers with.
        scope = await store.ApplyLocalAsync(pair.Id, [.. states.Values], end, scope, ct).ConfigureAwait(false);
    }

    // Notes the old names of these items and returns what stands there.
    private async Task<IReadOnlyList<LocalSeen>> Find(IReadOnlyList<LocalSeen> seen)
    {
        var left = await LeftNames(seen, covered).ConfigureAwait(false);
        foreach (var (name, item) in left)
        {
            names[Key(name)] = name;
            items[Key(item)] = item;
            if (name.Facts is { IsFolder: true, Size: >= 0 }) places.TryAdd(Key(name), name);
        }
        return [.. left.Select(l => l.Name)];
    }

    // The other names the store knows for these items where they no longer stand, each with its item, without what went along with a folder that
    // left a covered name; adds each to the covered ones, with the key its item has now. A folder covered by its own key keeps all below it.
    private async Task<List<(LocalSeen Name, LocalSeen Item)>> LeftNames(IReadOnlyList<LocalSeen> rows, Dictionary<string, string> covered, bool held = false)
    {
        var left = new List<(LocalSeen Name, LocalSeen Item)>();
        var items = rows.Where(r => r.Facts is { Size: >= 0, FileId: not 0 }).DistinctBy(r => r.Facts!.FileId).ToDictionary(r => r.Facts!.FileId);
        if (items.Count == 0) return left;
        var known = await store.PathsByLocalIdAsync(pair.Id, items.Keys.ToArray(), ct).ConfigureAwait(false);
        var standing = rows.Select(r => (Key(r), r.Facts?.FileId)).ToHashSet();
        foreach (var (key, path, item) in known.SelectMany(g => g.Select(path => (Key: PathNames.Key(path), path, items[g.Key]))).OrderBy(n => n.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (standing.Contains((key, item.Facts!.FileId)) || scope.Hides(path, null, item.Facts.IsFolder) ||
                PathNames.Ancestors(key).Any(folder => covered.TryGetValue(folder, out var now) && (now == folder || Key(item) == now + key[folder.Length..]))) continue;
            if (Left(path, item.Facts, held) is { } name && covered.TryAdd(key, Key(item))) left.Add((name, item));
        }
        return left;
    }

    // What to store at an item's old name, or null while the item stands there. The inode locates a name to read, never proves a deletion: a name
    // that cannot be read is unread, as every name is when the items are held. It keeps the item's number, so the item's next change reads the name
    // again. Another item there takes the name.
    private LocalSeen? Left(string path, LocalFacts item, bool held)
    {
        LocalFacts? now;
        try { now = LocalInventory.Read(pair, path); }
        catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) { return new(path, Unread(item)); }
        if (now == null) return new(path, held ? Unread(item) : null);
        return held || now.FileId == item.FileId ? null : new(path, now);
    }

    private static LocalFacts Unread(LocalFacts facts) => LocalFacts.Unread(facts.IsFolder, listedId: facts.FileId);
    private static LocalSeen Unread(LocalSeen row) => row with { Facts = Unread(row.Facts!) };
    private static string Key(string path) => PathNames.Key(RelativePaths.StoredPath(path));
    private static string Key(LocalSeen row) => Key(row.Path);
    private static bool Below(string key, ICollection<string> folders) => PathNames.Ancestors(key).Any(folders.Contains);

    // Lists a folder once: all of it into a listing, to be stored as a scan stores a range, or straight into the store, in parts. A part leaves out
    // what would end a name: the known items that were moved into the folder, and, when it is stored already, what stands where the store has another
    // item. Such a file waits for the last write, such a folder is stored whole. One that cannot be listed is unread in its listing, which then ends nothing.
    private async Task List(LocalSeen folder, bool all, bool stored = false)
    {
        var listing = all ? listings[Key(folder)] = await store.OpenRepairAsync(pair.Id, false, Key(folder), ct).ConfigureAwait(false) : null;
        if (listing != null) await listing.AddLocalAsync([folder], ct).ConfigureAwait(false);
        var apart = listing == null ? whole : [];
        async Task<LocalFacts?> Other(LocalSeen row) => stored && await Known(row).ConfigureAwait(false) is { } known && (known.Size < 0 || known.FileId != row.Facts!.FileId) ? known : null;
        bool AsksEntered(LocalFacts? facts) => listing == null && facts is { IsFolder: true, Size: >= 0 };
        async Task<string> Entered(string parent, string name, LocalFacts facts, CancellationToken token)
        {
            name = await Named(parent, name, facts, token).ConfigureAwait(false);
            if (!AsksEntered(facts)) return name;
            var row = new LocalSeen(PathNames.Child(parent, name), facts);
            if (scope.IsRuleRoot(Key(row)) || scope.Hides(RelativePaths.StoredPath(row.Path), null, true)) return name;
            await Find([row]).ConfigureAwait(false);
            var other = await Other(row).ConfigureAwait(false);
            if (other != null || items.ContainsKey(Key(row))) ListLater(row, other);
            return name;
        }
        await foreach (var batch in LocalInventory.Walk(pair, scope, folder, Entered, path => !apart.ContainsKey(Key(path)) && watch!(path), batchRows, ct, exact: true,
            (path, reason) => { if (!apart.ContainsKey(Key(path))) unlisted?.Invoke(path, reason); }).ConfigureAwait(false))
        {
            var seen = await Identified(batch.Seen.Where(r => r.Facts is { IsFolder: false } || !apart.ContainsKey(Key(r)))).ConfigureAwait(false);
            await Find([.. seen.Where(r => !AsksEntered(r.Facts) || scope.IsRuleRoot(Key(r)))]).ConfigureAwait(false);
            var part = new List<LocalSeen>();
            foreach (var row in seen)
            {
                // The walk does not enter a folder at the place of a left-out item: it is unread here, and the rules after the moves tell whether it is listed.
                var isPlace = row.Facts is { IsFolder: true, Size: >= 0 } && scope.IsRuleRoot(Key(row));
                if (isPlace) places.TryAdd(Key(row), row);
                if (listing != null) part.Add(isPlace ? Unread(row) : row);
                else if (!isPlace) (items.ContainsKey(Key(row)) || !AsksEntered(row.Facts) && await Other(row).ConfigureAwait(false) != null ? last : part).Add(row);
            }
            await (listing?.AddLocalAsync(part, ct) ?? Store(part, null)).ConfigureAwait(false);
        }
    }
}
