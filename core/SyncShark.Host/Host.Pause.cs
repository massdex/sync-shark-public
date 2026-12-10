namespace SyncShark.Host;

public sealed partial class Host
{
    private HashSet<string>? heldRunners;
    /// <summary>Apply the platform's network policy before StartAsync and on later changes, without changing user pause settings.</summary>
    public async Task SetRunnersHeldAsync(bool held,CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            if (held) {
                if (heldRunners != null && members.IsEmpty) return;
                heldRunners ??= [];
                var active = members.Keys;
                heldRunners.UnionWith(active);
                await Task.WhenAll(active.Select(id => Cancel(id)));
            } else {
                if (heldRunners is not {} waiting) return;
                foreach (var pair in await List(ct))
                    if (waiting.Contains(pair.Id)) await LaunchNow(pair,CancellationToken.None);
                heldRunners = null;
            }
            Changed();
        } finally { Gate.Release(); }
    }
    private Task Launch(PairDef pair, CancellationToken ct, bool repair = false, bool requested = false)
    {
        if (heldRunners == null) return LaunchNow(pair,ct,repair,requested);
        heldRunners.Add(pair.Id);
        return Task.CompletedTask;
    }
    internal async Task Restart(string id, CancellationToken ct)
    {
        await Cancel(id);
        if ((await List(ct)).FirstOrDefault(p => p.Id == id) is {} pair) await Launch(pair, ct);
    }
    private void CancelResume(string id)
    {
        if (pauseWaits.Remove(id, out var wait)) { wait.Cancel(); wait.Dispose(); }
    }
    private void ScheduleResume(PairDef pair)
    {
        CancelResume(pair.Id);
        if (!pair.Rules.Paused || pair.Rules.ResumeAt is not {} deadline) return;
        var wait = new CancellationTokenSource(); pauseWaits.Add(pair.Id, wait);
        _ = ResumeWhenDue(wait.Token);
        async Task ResumeWhenDue(CancellationToken token)
        {
            try {
                await Settings.Backoff.WaitAsync(deadline - Settings.Clock.GetUtcNow(), Settings.Clock, token);
                await Gate.WaitAsync(token);
                try {
                    if (!token.IsCancellationRequested && Store?.Pairs.Find(pair.Id) is {} saved && saved.Rules.Paused && saved.Rules.ResumeAt == deadline)
                        await Pause(saved, false, CancellationToken.None, requested:false);
                } finally { Gate.Release(); }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception e) when (e is not OutOfMemoryException) { new DiagnosticLog().Line(RunLog.FailureTag(e)); }
        }
    }
    internal async Task Pause(PairDef? target, bool pause, CancellationToken ct, DateTimeOffset? resumeAt = null, bool requested = true)
    {
        IReadOnlyList<PairDef> pairs = target == null ? await List(ct) : [target];
        if (!pause) resumeAt = null;
        var changed = pairs.Where(p => p.Rules.Paused != pause || p.Rules.ResumeAt != resumeAt).ToArray();
        if (changed.Length == 0) return;
        await Store!.Pairs.SetPausedAsync(changed.Select(p => p.Id), pause, ct, resumeAt);
        async Task Apply(PairDef pair) {
            var updated = pair with { Rules = pair.Rules with { Paused = pause, ResumeAt = resumeAt } };
            var priorRun = members.GetValueOrDefault(pair.Id)?.Log.Id;
            ScheduleResume(updated);
            if (pause) await Cancel(pair.Id, SyncShark.Cli.Shared.RunHistory.Paused); else await Launch(updated, ct, requested:requested);
            ActionStage(pair.Id, pause ? TextKey.StagePaused : TextKey.StageResumed, priorRun);
        }
        if (pause) await Task.WhenAll(changed.Select(Apply));
        else foreach (var pair in changed) await Apply(pair); // Launch mutates the shared roots and feeds after recycling.
        Changed();
    }
}
