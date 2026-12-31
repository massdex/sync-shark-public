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
        if (!held) { await StartRunners(release: true, ct); return; }
        await Gate.WaitAsync(ct);
        try {
            if (stopped) return;
            var changed = heldRunners == null || HoldReason != reason;
            heldRunners ??= [];
            var active = members.Keys;
            foreach (var id in active) heldRunners.TryAdd(id,default);
            await Task.WhenAll(active.Select(id => Cancel(id,RunHistory.Paused)));
            await AttendSender();
            HoldReason = reason;
            if (changed) Changes.Changed();
        } finally { Gate.Release(); }
    }
    private async Task ReleaseLocked(IReadOnlyList<PairDef> pairs, CancellationToken ct)
    {
        foreach (var pair in pairs)
            if (heldRunners!.TryGetValue(pair.Id, out var requested)) await LaunchOrSwitchOff(pair, () => LaunchNow(pair,ct,requested));
        heldRunners = null;
        await AttendSender();
        HoldReason = null;
        Changes.Changed();
    }
    // The caller holds the gate. The sender stops with the pairs while the network rule holds them, and when the host stops.
    private Task AttendSender() => started && Sender is { } sender ? sender.AttendAsync(held: stopped || heldRunners != null) : Task.CompletedTask;
    internal Task Rules(PairDef pair, Func<PairRules, PairRules> edit, CancellationToken ct)
    {
        if (LiveMember(pair.Id)?.Loop is {} loop) return loop.UpdateRulesAsync(edit, ct);
        var pairs = Store!.Pairs;
        PairRules? before = null;
        return pairs.SetRulesAsync(pair.Id, rules => {
            before = rules;
            return edit(rules);
        }, ct, next => SetIgnores(next, before!, () => pairs.RepairOwed(next.Id)).Request);
    }
    internal (PendingRepair? Request, Action? Publish) SetIgnores(PairDef next, PairRules before, Func<PendingRepair?> owed)
    {
        if (LiveMember(next.Id)?.Loop is {} loop) return loop.PrepareRules(next, before);
        // A stopped pair needs a listing only when a formerly hidden name can now be seen.
        return before.InForce().Except(next.Rules.InForce(), IgnoreRule.ByKindAndValue).Any()
            ? (PairLoop.Fold(owed(), true, null), null) : default;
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
    /// <summary>Launches one pair, perhaps among several. One that cannot start is switched Off with its cause, the others go on, and the answer is false.</summary>
    internal async Task<bool> LaunchOrSwitchOff(PairDef pair, Func<Task> launch)
    {
        try {
            await launch();
            return true;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException)) {
            var log = new DiagnosticLog();
            log.Line(RunLog.FailureTag(e));
            if (pair.Rules.Paused) return false; // Off already: it keeps its problem and its resume time.
            var cause = e switch {
                ItemFailedException item => item.Cause,
                RemoteReadStoppedException remote => remote.Cause,
                _ => TextKey.PairNotSyncing
            };
            try { await Store!.Pairs.SetPairErrorAsync(pair.Id, cause.ToString(), CancellationToken.None); }
            catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) { log.Line(RunLog.FailureTag(error)); }
            try { await Pause(pair, true, CancellationToken.None); }
            catch (Exception error) when (error is not (OutOfMemoryException or OperationCanceledException)) { log.Line(RunLog.FailureTag(error)); }
            return false;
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
            resumes.Schedule(updated);
            if (pause) await Cancel(pair.Id, RunHistory.Paused);
            else if (!await LaunchOrSwitchOff(updated, () => Launch(updated, CancellationToken.None, requested:requested))) return;
            ActionStage(pair, pause ? TextKey.StagePaused : TextKey.StageResumed, priorRun);
        }
        try {
            if (pause) await Task.WhenAll(changed.Select(Apply));
            else foreach (var pair in changed) await Apply(pair); // Launch mutates shared roots and feeds; keep it serial.
        } finally { Changes.Changed(); }
    }
}
