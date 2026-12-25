using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Runs the Repair the user asks for and follows it to its end, or stops it.</summary>
internal sealed class PairRepairs(Host host)
{
    internal async Task<ApiResult> Cancel(PairId p,CancellationToken ct) {
        Task<bool>? settlement = null;
        var asked = await host.Mutate(async () => {
            await host.Pair(p.Id,ct);
            settlement = host.Loop(p.Id)?.CancelRepair();
            return new(ApiResult.Ok);
        },ct);
        if (!asked.IsOk()) return asked;
        return new(settlement == null ? ApiResult.Stale : await settlement ? ApiResult.Ok : ApiResult.Failed);
    }
    internal async Task<ApiResult> Run(RepairPair p,Func<object?,Task> progress,CancellationToken ct) {
        Task<RunEvent?>? waiting = null;
        var acceptance = Task.CompletedTask;
        var launched = await host.Mutate(async () => {
            var pair = await host.Pair(p.Id,ct);
            if (await host.RunFor(pair,(log,loop) =>
                waiting = new LiveOutput().FollowAsync(log,() => {
                    loop.RequestRepair(userOnly:true);
                    return acceptance = loop.SaveRepairAsync(ct);
                },p.ShowFiles,e=>progress(e),host.Settings,log.Ended,ct),ct) is {} refused) return refused;
            try { await acceptance; }
            catch {
                await waiting!;
                throw;
            }
            return new(ApiResult.Ok);
        },ct);
        if (!launched.IsOk()) return launched;
        var end = await waiting!;
        if (end is {} terminal) return new(terminal.RepairEnd switch { LogLine.Stopped => ApiResult.Cancelled, RunHistory.Completed => ApiResult.Ok, _ => ApiResult.Failed },terminal);
        await host.Gate.WaitAsync(ct);
        try {
            return host.Store?.Pairs.Find(p.Id) is { LastError: {} error } pair
                ? new(ApiResult.Refused,Reason:Render.Reason(pair,error)) : new(ApiResult.Failed,Reason:RepairPair.MemberEnded);
        } finally { host.Gate.Release(); }
    }
}
