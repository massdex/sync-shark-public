using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>Records what was observed of one pair: a round of changes, or the rows of a walk. A round holds the folders to list whole as unread, looks at
/// everything, writes all moves at once, lists the folders that it found at old names, merges the listings and ends with the position.</summary>
internal sealed class ObservationRecorder(IObservedStore store, int batchRows, PairDef pair, PathScope scope, LocalWrites writes, CancellationToken ct,
    Func<string, bool>? watch = null, Action<string, Exception>? unlisted = null,
    (Func<bool, string[]> Left, Action<IEnumerable<string>?> GiveBack)? round = null)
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
    // The folders met without being read.
    private readonly List<string> refused = [];

    internal static Task ApplyAsync(IObservedStore store, int batchRows, PairDef pair, PathScope scope, IEnumerable<(string Path, bool Arrival, bool IsFolder)> paths,
        JournalPosition end, LocalWrites writes, Func<string, bool> watch, CancellationToken ct, Action<string, Exception>? unlisted = null,
        (Func<bool, string[]> Left, Action<IEnumerable<string>?> GiveBack)? round = null) =>
        new ObservationRecorder(store, batchRows, pair, scope, writes, ct, watch, unlisted, round).Record(paths, end);

    // One function: the order of the writes carries the meaning: a folder before what is in it, the moves before the listings are merged, and the position only in the last write.
    private async Task Record(IEnumerable<(string Path, bool Arrival, bool IsFolder)> paths, JournalPosition end)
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
                // No name has ended yet. What left a folder while it was listed, or left with one, is in no listing: a later round decides all of this one.
                if (round is { } reports && listed.Any(Places(reports.Left(false)).Overlaps)) { reports.GiveBack(null); return; }
                round = null;
                await Publish().ConfigureAwait(false);
            } while (whole.Count != 0);
            // The listed folders become readable, and what one held before and no longer holds is gone, unless it is unread.
            foreach (var (key, name) in held)
                foreach (var folder in PathNames.Ancestors(key))
                    if (listings.TryGetValue(folder, out var listing)) await listing.AddLocalAsync([name], ct).ConfigureAwait(false);
            // A listing at or above an old name comes first: until it is stored, what left that name would count as new where it is now. A folder still comes
            // before a listed one in it: its own listing has that one as unread.
            var left = covered.Keys.SelectMany(key => PathNames.Ancestors(key).Prepend(key)).Where(listings.ContainsKey).ToHashSet();
            foreach (var (_, listing) in listings.OrderBy(l => !left.Contains(l.Key)).ThenBy(l => l.Key, StringComparer.Ordinal)) await listing.MergeAsync(true, false, ct).ConfigureAwait(false);
        }
        finally { foreach (var listing in listings.Values) await listing.DisposeAsync().ConfigureAwait(false); }
        // The listing read a listed folder and what stands in it later than this round did.
        rows.RemoveAll(r => (listed.Contains(Key(r)) || Below(Key(r), listed)) && (r.Facts is { Size: >= 0 } || LocalInventory.IsGone(pair, r.Path) != true));
        await Store([.. rows, .. held.Values, .. last, .. places.Values], end).ConfigureAwait(false);
    }

    private static PrefixSet Places(IEnumerable<string> names)
    {
        var places = new PrefixSet();
        foreach (var name in names) places.Add(Key(name));
        return places;
    }

    // What stands at the reported names now.
    private async Task<List<(LocalSeen Row, bool Arrival)>> Look(IEnumerable<(string Path, bool Arrival, bool IsFolder)> paths)
    {
        var looks = new Dictionary<string, (LocalSeen Row, bool Arrival)>();
        foreach (var (path, arrival, isFolder) in paths)
        {
            ct.ThrowIfCancellationRequested();
            LocalSeen row;
            try { row = LocalInventory.Lookup(pair, path); }
            catch (Exception e) when (LocalErrors.IsManagedIoFailure(e)) // Unread: one notice for the item, not a lost observer.
            {
                row = await Refused(path, isFolder).ConfigureAwait(false);
            }
            if (scope.Hides(RelativePaths.StoredPath(row.Path), null, row.Facts?.IsFolder)) { looks.Remove(path); continue; }
            looks[path] = (row, arrival || looks.TryGetValue(path, out var before) && before.Arrival);
        }
        // The round could not read on: what was moved, with what is in or above its old name, waits for a later one unless its item was found.
        if (round is { } reports && reports.Left(false).Length != 0)
        {
            var left = Places(reports.Left(true));
            var moved = looks.Keys.Where(name => left.Overlaps(Key(name))).ToArray();
            var found = looks.Keys.Except(moved).Select(name => looks[name].Row.Facts).Where(f => f is { Size: >= 0 }).Select(f => f!.FileId).ToHashSet();
            foreach (var name in moved)
                if (await Known(new(name, null)).ConfigureAwait(false) is { } known && !found.Contains(known.FileId) && looks.Remove(name)) reports.GiveBack([name]);
        }
        var seen = looks.Values.ToList();
        // The app's own capitals-only rename in flight: neither its temporary name nor the absence of the spelling it leaves is a change.
        // Its second rename is, and it comes as a notification of its own.
        var renaming = new HashSet<string>();
        foreach (var (row, _) in seen)
            if (await writes.CaseRename.OwnRename(store, pair, row.Path, row.Facts, ct).ConfigureAwait(false) is { } final)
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
        // What was never synced and went along with a moved folder has its number only in a row that the write of the moves ends. So it is stored before, in
        // parts, where the new name is unread with the folder's number: that write clears nothing there, and nothing acts on what is below it.
        foreach (var key in names.Keys)
            if (items.TryGetValue(covered[key], out var folder) && folder.Facts is { IsFolder: true } its)
                await foreach (var part in store.SubtreeAsync(pair.Id, key, ct)
                    .Where(r => r.Key != key && r.Base == null && r.Local is { FileId: not 0 } now && !scope.Hides(r.Path, null, now.IsFolder) && PathNames.Ancestors(r.Key).Prepend(r.Key).First(covered.ContainsKey) == key)
                    .Select(r => new LocalSeen(folder.Path + r.Path[key.Length..], r.Local)).Chunk(batchRows).ConfigureAwait(false))
                    if (await Known(folder).ConfigureAwait(false) is { Size: < 0 } known && known.FileId == its.FileId) await Store([.. part.Select(Unread)], null).ConfigureAwait(false);
                    else foreach (var row in part) items.TryAdd(Key(row), row);
        await Store([.. old, .. held.Values, .. whole.Values.Concat(places.Values).Concat(items.Values).Concat(await StillThere().ConfigureAwait(false)).Select(Unread)], null).ConfigureAwait(false);
        // What stands at an old name now, or that nothing does, counts in the last write too, not what a look saw there before.
        rows.AddRange(old.Where(n => n.Facts is not { IsFolder: true }));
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

    /// <summary>The stored names in these places, given by key and read or found gone, that are missing and no proven deletions, as unread rows:
    /// what now stands in an unread folder. That was moved there, and its old name waits until the folder is
    /// read. Looks once at everything in each unread folder, and at nothing when there are none.</summary>
    internal async IAsyncEnumerable<LocalSeen> UnprovenNames(HashSet<string> read)
    {
        // The walks met each unread folder in them that is still there.
        if (!read.Contains(string.Empty))
            refused.AddRange((await store.UnreadFoldersAsync(pair.Id, ct).ConfigureAwait(false)).Where(f => !read.Contains(Key(f)) && !Below(Key(f), read)));
        // An unread or held folder already keeps what is below it. One that is gone keeps nothing: it can stand in another of these folders.
        var folders = refused.Where(f => looked.Add(Key(f)) && LocalInventory.IsGone(pair, f) != true).ToDictionary(Key);
        var kept = new Dictionary<string, string>(covered);
        foreach (var key in folders.Keys) kept[key] = key;
        // They were already unread, so a folder that cannot be listed here is not logged a second time.
        foreach (var (_, folder) in folders.Where(f => !Below(f.Key, folders.Keys)))
            await foreach (var batch in LocalInventory.Walk(pair, scope, new(folder, LocalFacts.Unread(true)),
                (parent, name, facts, token) => writes.CaseRename.Named(store, pair, parent, name, facts, token), static _ => true, batchRows, ct, exact: true).ConfigureAwait(false))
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
            if (seen[^1].Facts is { IsFolder: true, Size: < 0 }) refused.Add(row.Path);
        }
        return seen;
    }

    // What the store holds for an item seen on the device, whose name there can differ from the recorded spelling.
    private Task<LocalFacts?> Known(LocalSeen row) => store.LocalAsync(pair.Id, RelativePaths.StoredPath(row.Path), ct);

    private async Task<LocalSeen> Refused(string path, bool folder) =>
        await Known(new(path, null)).ConfigureAwait(false) is { IsFolder: true } known ? new(path, Unread(known)) : new(path, LocalFacts.Unread(folder));

    // One write. The last row for a place counts, and a folder comes before what is in it: another folder at a stored place clears everything below that.
    private async Task Store(IReadOnlyList<LocalSeen> rows, JournalPosition? end)
    {
        if (rows.Count == 0 && end == null) return;
        var states = new SortedDictionary<string, LocalSeen>(StringComparer.Ordinal);
        foreach (var row in rows) states[Key(row)] = row;
        // What was read in a folder that is gone by a later look went with it. An unread row there is kept: it holds back a deletion.
        foreach (var key in states.Keys.Where(k => states[k].Facts is { Size: >= 0 } && PathNames.Ancestors(k).Any(a => states.TryGetValue(a, out var over) && over.Facts == null)).ToArray()) states.Remove(key);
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
        var listing = all ? listings[Key(folder)] = await store.OpenRepairAsync(pair.Id, false, PathNames.Key(RelativePaths.StoredPath(folder.Path)), ct).ConfigureAwait(false) : null;
        if (listing != null) await listing.AddLocalAsync([folder], ct).ConfigureAwait(false);
        var apart = listing == null ? whole : [];
        async Task<LocalFacts?> Other(LocalSeen row) => stored && await Known(row).ConfigureAwait(false) is { } known && (known.Size < 0 || known.FileId != row.Facts!.FileId) ? known : null;
        bool AsksEntered(LocalFacts? facts) => listing == null && facts is { IsFolder: true, Size: >= 0 };
        async Task<string> Entered(string parent, string name, LocalFacts facts, CancellationToken token)
        {
            name = await writes.CaseRename.Named(store, pair, parent, name, facts, token).ConfigureAwait(false);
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
