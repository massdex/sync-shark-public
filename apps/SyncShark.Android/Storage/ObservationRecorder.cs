#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

internal static class ObservationRecorder
{
    internal static async Task ApplyAsync(IObservedStore store, int batchRows, PairDef pair, PathScope scope, (string Path, bool Arrival)[] paths,
        JournalPosition end, Action<string> watch, CancellationToken ct, ObservationTrace? trace = null)
    {
        var rows = new List<LocalSeen>(paths.Length);
        foreach (var (path, arrival) in paths)
        {
            ct.ThrowIfCancellationRequested();
            LocalSeen row;
            try { row = LocalInventory.Lookup(pair, path); }
            catch (global::Android.Systems.ErrnoException) { row = new(path, LocalFacts.Unread(false)); } // Unread: one notice for the item, not a lost observer.
            if (scope.Hides(row.Path, null, row.Facts?.IsFolder)) continue;
            rows.Add(row);
            if (arrival && row.Facts is { IsFolder: true, Size: >= 0 } && !scope.IsRuleRoot(PathNames.Key(row.Path)))
                await RecordArrival(store, batchRows, pair, scope, row.Path, rows, watch, ct, trace).ConfigureAwait(false);
        }
        await CommitChanges(store, pair, scope, rows, end, trace, ct).ConfigureAwait(false);
    }

    // A file arrival can be the only notification. Place its already-known names from this pair
    // in the same transaction; the inode locates a name to read, never proves a deletion.
    private static async Task CommitChanges(IObservedStore store, PairDef pair, PathScope scope, List<LocalSeen> rows, JournalPosition? end, ObservationTrace? trace, CancellationToken ct)
    {
        var ids = rows.Where(r => r.Facts is { IsFolder: false, Size: >= 0, FileId: not 0 }).Select(r => r.Facts!.FileId).Distinct().ToArray();
        if (ids.Length != 0)
        {
            var known = await store.PathsByLocalIdAsync(pair.Id, ids, ct).ConfigureAwait(false);
            var named = rows.Select(r => r.Path).ToHashSet(PathNames.Comparer);
            foreach (var path in known.SelectMany(group => group))
            {
                ct.ThrowIfCancellationRequested();
                if (!named.Add(path) || scope.Hides(path, null, false)) continue;
                try { if (LocalInventory.Read(pair, path) == null) rows.Add(new(path, null)); }
                catch (global::Android.Systems.ErrnoException) { /* An unreadable old name is not evidence of absence. */ }
            }
        }
        LocalInventory.CheckRoot(pair);
        await Commit(store, pair.Id, rows, end, "watcher", trace, ct).ConfigureAwait(false);
    }

    private static async Task Commit(IObservedStore store, string id, IReadOnlyList<LocalSeen> rows, JournalPosition? cursor, string source, ObservationTrace? trace, CancellationToken ct)
    {
        await store.ApplyLocalAsync(id, rows, cursor, ct).ConfigureAwait(false);
        if (trace?.Enabled == true) foreach (var row in rows) trace.Line("Recorded", row.Path, source, row.Facts == null ? "Absent" : "Present");
    }

    private static async Task RecordArrival(IObservedStore store, int batchRows, PairDef pair, PathScope scope, string path, List<LocalSeen> rows, Action<string> watch, CancellationToken ct, ObservationTrace? trace = null)
    {
        // Store the arrived folder before its children so the store can carry a renamed exclusion.
        await CommitChanges(store, pair, scope, rows, null, trace, ct).ConfigureAwait(false);
        rows.Clear();
        await foreach (var batch in LocalInventory.Walk(pair, scope, path, watch, batchRows, ct, exact: true))
            await Commit(store, pair.Id, batch.Seen, null, "walk", trace, ct).ConfigureAwait(false);
    }
}
