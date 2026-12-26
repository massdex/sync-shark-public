namespace SyncShark.Host;

/// <summary>Resumes a pair when the time its pause was given has come. While that cannot be saved the pair stays paused, and each next try follows the usual retry wait until the save succeeds or the pause was changed or removed.</summary>
internal sealed class TimedResumes(Host host)
{
    private readonly Dictionary<string, CancellationTokenSource> waits = [];
    internal void CancelAll()
    {
        foreach (var id in waits.Keys.ToArray()) Cancel(id);
    }
    internal void Cancel(string id)
    {
        if (waits.Remove(id, out var wait)) {
            wait.Cancel();
            wait.Dispose();
        }
    }
    internal void Schedule(PairDef pair)
    {
        Cancel(pair.Id);
        if (!pair.Rules.Paused || pair.Rules.ResumeAt is not {} deadline) return;
        var wait = new CancellationTokenSource();
        waits.Add(pair.Id, wait);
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
                new Host.DiagnosticLog().Line(RunLog.FailureTag(e));
                retries.Failed();
            }
        }
    }
}
