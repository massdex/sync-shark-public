using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>A waiting repair reads its backlog from disk. Only the terminal event must survive log failure.</summary>
public sealed class LiveOutput
{
    // A failed session can enter backoff before the requested scan emits either marker.
    // One waiting reader owns the read position and the terminal event, so that event is sent once and after everything before it.
    internal async Task<RunEvent?> FollowAsync(RunLog log, Func<Task> requestRepair, bool showFiles, Func<RunEvent?,Task> progress,
        EngineSettings settings,CancellationToken loopEnded,CancellationToken ct)
    {
        var quietPeriod = TimeSpan.FromSeconds(settings.QuietSeconds);
        var gate = new object();
        const int empty = 0, signaled = 1;
        using var changed = new SemaphoreSlim(empty, signaled);
        long latest = 0;
        bool started = false, stopped = false;
        RunEvent? terminal = null;
        void Wake() { if (changed.CurrentCount == empty) changed.Release(); }
        void Seen(RunEvent item, long offset) {
            lock (gate) {
                if (stopped || terminal.HasValue) return;
                if (item.FullRepair && item.Outcome == LogLine.InProgressOutcome) started = item.Detail == LogLine.Requested;
                if (started ? item.FullRepair && item.Outcome == LogLine.EndedOutcome
                            : item.Kind == RunEventKind.Wait && item.What == nameof(SyncShark.Core.Loop.PairLoop)) terminal = item;
                else latest = offset; // Read only the prefix before the terminal event; send that event exactly once below.
                Wake();
            }
        }
        using var watch = log.Watch(Seen, out var from);
        using var ended = loopEnded.Register(() => {
            lock (gate) {
                stopped = true;
                Wake();
            }
        });
        ct.ThrowIfCancellationRequested();
        if (!loopEnded.IsCancellationRequested) await requestRepair();
        while (true) {
            ct.ThrowIfCancellationRequested();
            long to;
            RunEvent? end;
            bool done;
            lock (gate) {
                to = latest;
                end = terminal;
                done = stopped;
            }
            if (from < to) {
                await foreach (var item in ReadPrefix(log,from,to,settings,ct)) {
                    if (item.Kind is RunEventKind.Stage or RunEventKind.Wait or RunEventKind.Failed || showFiles && item.Kind == RunEventKind.Effect)
                        await progress(item);
                }
                from = to;
            }
            if (end != null || done) return end;
            if (!await changed.WaitAsync(quietPeriod, ct)) await progress(null);
        }
    }
    private static async IAsyncEnumerable<RunEvent> ReadPrefix(RunLog log,long fromOffset,long toOffset,EngineSettings settings,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
        IAsyncEnumerator<(string? Text, bool WellFormed)> rows;
        try { rows = log.Files.ReadAsync(log.Path, fromOffset, toOffset, settings.LogReadBufferBytes, ct).GetAsyncEnumerator(ct); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        await using (rows) {
            while (true) {
                try { if (!await rows.MoveNextAsync()) yield break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
                var (line, valid) = rows.Current;
                var tab = line?.IndexOf(LogLine.FieldSeparator) ?? -1;
                if (valid && tab >= 0 && RunEvent.TryParse(line![(tab + 1)..], out var item)) yield return item;
            }
        }
    }
}
