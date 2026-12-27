namespace SyncShark.Host;

/// <summary>Resumes a pair when the time its pause was given has come. While that cannot be saved the pair stays paused, and each next try follows the usual retry wait until the save succeeds or the pause was changed or removed.</summary>
internal sealed class TimedResumes(Host host)
{
    // Status reads run outside the host gate. A replacement pause never inherits the previous wait's failure.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (CancellationTokenSource Stop, bool DiskFull)> waits = new();
    internal bool DiskFull(string id) => waits.TryGetValue(id, out var wait) && wait.DiskFull;
    internal void CancelAll()
    {
        foreach (var id in waits.Keys.ToArray()) Cancel(id);
    }
    internal void Cancel(string id)
    {
        if (waits.TryRemove(id, out var wait)) {
            wait.Stop.Cancel();
            wait.Stop.Dispose();
        }
    }
    internal void Schedule(PairDef pair)
    {
        Cancel(pair.Id);
        if (!pair.Rules.Paused || pair.Rules.ResumeAt is not {} deadline) return;
        var wait = new CancellationTokenSource();
        waits[pair.Id] = (wait, false);
        _ = ResumeWhenDue(wait.Token);
        async Task ResumeWhenDue(CancellationToken token)
        {
            var retries = new RetryWait();
            while (!token.IsCancellationRequested) try {
                await ClockWait.WaitAsync(deadline - host.Settings.Clock.GetUtcNow(), host.Settings.Clock, token);
                await retries.WaitAsync(host.Settings.Backoff.RetryDelay, host.Settings.Clock, token);
                await host.Gate.WaitAsync(token);
                try {
                    if (!token.IsCancellationRequested && host.Store?.Pairs.Find(pair.Id) is {} saved && saved.Rules.Paused && saved.Rules.ResumeAt == deadline)
                        await host.Pause(saved, false, CancellationToken.None, requested:false);
                    return;
                } finally { host.Gate.Release(); }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) when (e is not OutOfMemoryException) {
                if (e is InsufficientSpaceException && waits.TryUpdate(pair.Id, (wait, true), (wait, false))) host.Changes.Changed();
                new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
                retries.Failed();
            }
        }
    }
}
