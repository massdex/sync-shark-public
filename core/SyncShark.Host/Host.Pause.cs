using SyncShark.Cli.Shared;
using SyncShark.Core.Loop;

namespace SyncShark.Host;

public sealed partial class Host
{
    private Dictionary<string,bool>? heldRunners;
    internal string? HoldReason { get; private set; }
    /// <summary>Apply the platform's network policy before StartAsync and on later changes, without changing user pause settings.</summary>
    public async Task SetRunnersHeldAsync(bool held,CancellationToken ct,string? reason = null)
    {
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            var nextReason = held ? reason : null;
            var changed = held != (heldRunners != null) || HoldReason != nextReason;
            if (held) {
                heldRunners ??= [];
                var active = members.Keys;
                foreach (var id in active) heldRunners.TryAdd(id,default);
                await Task.WhenAll(active.Select(id => Cancel(id,RunHistory.Paused)));
            } else if (heldRunners is {} waiting) {
                foreach (var pair in await List(ct))
                    if (waiting.TryGetValue(pair.Id, out var requested)) await LaunchNow(pair,ct,requested);
                heldRunners = null;
            }
            HoldReason = nextReason;
            if (changed) Changed();
        } finally { Gate.Release(); }
    }
    internal Task Rules(PairDef pair, Func<PairRules, PairRules> edit, CancellationToken ct)
    {
        if (LiveMember(pair.Id)?.Loop is {} loop) return loop.UpdateRulesAsync(edit, ct);
        var pairs = Store!.Pairs;
        PairRules? before = null;
        return pairs.SetRulesAsync(pair.Id, rules => {
            before = rules;
            return edit(rules);
        }, ct, next =>
            (before!.Paused || heldRunners?.ContainsKey(next.Id) == true) &&
            before.Ignores.Except(next.Rules.Ignores).Any()
                ? PairLoop.Fold(pairs.RepairOwed(next.Id), true, null) : null);
    }
    internal Task Launch(PairDef pair, CancellationToken ct, bool requested = false, Action<RunLog,PairLoop>? onRunner = null)
    {
        if (heldRunners == null) return LaunchNow(pair,ct,requested,onRunner);
        if (onRunner != null) return Task.CompletedTask; // An interactive Repair is refused, not queued for Wi-Fi.
        heldRunners[pair.Id] = requested || heldRunners.GetValueOrDefault(pair.Id);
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
            if (pause) await Cancel(pair.Id, RunHistory.Paused); else await Launch(updated, CancellationToken.None, requested:requested);
            ActionStage(pair.Id, pause ? TextKey.StagePaused : TextKey.StageResumed, priorRun);
        }
        try {
            if (pause) await Task.WhenAll(changed.Select(Apply));
            else foreach (var pair in changed) await Apply(pair); // Launch mutates shared roots and feeds; keep it serial.
        } finally { Changed(); }
    }
}
