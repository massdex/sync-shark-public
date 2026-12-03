using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>A waiting repair reads its backlog from disk. Only the terminal event must survive log failure.</summary>
public sealed class LiveOutput
{
    // One waiting reader owns the cursor and the terminal-event boundary.
    public async Task<int> WaitAsync(RunLog log, Action requestRepair, bool showFiles, TextWriter output,
        EngineSettings settings, CancellationToken loopEnded, CancellationToken ct)
    {
        var end = await FollowAsync(log,requestRepair,showFiles,item => output.WriteLineAsync((item is {} e ? LogText.Format(e) :
            Text.Get(TextKey.StatusStillWorking,(TextArg.Name,Text.Get(TextKey.StageRepair)))).AsMemory(),ct),settings,loopEnded,ct);
        if (end is {} final) await output.WriteLineAsync(LogText.Format(final).AsMemory(),ct);
        return end?.SuccessfulRepairEnd == true ? CliSyntax.SuccessExitCode : CliSyntax.TransientExitCode;
    }

    internal async Task<RunEvent?> FollowAsync(RunLog log, Action requestRepair, bool showFiles, Func<RunEvent?,Task> progress,
        EngineSettings settings,CancellationToken loopEnded,CancellationToken ct)
    {
        var quietPeriod = TimeSpan.FromSeconds(EngineSettings.QuietSeconds);
        var gate = new object();
        using var changed = new SemaphoreSlim(0, 1);
        long latest = 0;
        bool started = false, stopped = false;
        RunEvent? terminal = null;
        void Wake() { if (changed.CurrentCount == 0) changed.Release(); }
        void Seen(RunEvent item, long offset) {
            lock (gate) {
                if (stopped || terminal.HasValue) return;
                if (item.FullRepair && item.Outcome == LogLine.InProgressOutcome) started = true;
                if (started && item.FullRepair && item.Outcome == LogLine.EndedOutcome) terminal = item;
                else latest = offset; // Read only the prefix before the terminal event; send that event exactly once below.
                Wake();
            }
        }
        using var watch = log.Watch(Seen, out var from);
        using var ended = loopEnded.Register(() => { lock (gate) { stopped = true; Wake(); } });
        ct.ThrowIfCancellationRequested();
        if (!loopEnded.IsCancellationRequested) requestRepair();
        while (true) {
            ct.ThrowIfCancellationRequested();
            long to; RunEvent? end; bool done;
            lock (gate) { to = latest; end = terminal; done = stopped; }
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
