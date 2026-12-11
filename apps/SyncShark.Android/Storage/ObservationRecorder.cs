#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

internal static class ObservationRecorder
{
    internal static async Task ApplyAsync(IObservedStore store, int batchRows, PairDef pair, PathScope scope, KeyValuePair<string, (ulong First, bool Arrival)>[] paths,
        JournalPosition end, Action<string> watch, CancellationToken ct, ObservationTrace? trace = null)
    {
        var rows = new List<LocalSeen>(paths.Length);
        foreach (var (path, change) in paths)
        {
            ct.ThrowIfCancellationRequested();
            var facts = LocalInventory.Read(pair, path);
            if (scope.Hides(path, null, facts?.IsFolder)) continue;
            rows.Add(new(path, facts));
            if (change.Arrival && facts is { IsFolder: true, Size: >= 0 } && !scope.IsRuleRoot(PathNames.Key(path)))
                await RecordArrival(store, batchRows, pair, scope, path, rows, watch, ct, trace).ConfigureAwait(false);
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
        LocalInventory.CheckRoot(pair);
        await Commit(store, pair.Id, rows, null, "watcher", trace, ct).ConfigureAwait(false);
        rows.Clear();
        await foreach (var batch in LocalInventory.Walk(pair, scope, path, watch, batchRows, ct, exact: true))
            await Commit(store, pair.Id, batch.Seen, null, "walk", trace, ct).ConfigureAwait(false);
    }
}
