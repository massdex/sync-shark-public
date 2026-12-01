using SyncShark.Core.Loop;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class StatusChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); await f.Call(0, "pause"); var p = await f.Add("A");
        var text = await f.Call(0, "status", "--pair", p.Id); Check.Require(text.Contains("no Repair yet") && text.Contains(p.Id) && text.Contains("open notices: 0"), "Fresh status");
        var now = DateTimeOffset.UnixEpoch; var progress = new PairStatus(p.Id, PairPhase.Idle, 0, 0, now);
        text = await Status.Line(p, progress, f.Host.Store!.Pairs, default);
        Check.Require(text.Contains(now.ToString("O")) && !text.Contains("no Repair yet"), "Status did not show last observed Repair end");
    }
}
