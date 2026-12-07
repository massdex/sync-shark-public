using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Host;

internal static class ActionStageChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.Add("A");
        try { await f.Host.Pause(null, true, new CancellationToken(true)); throw new InvalidDataException("Cancelled pause succeeded"); }
        catch (OperationCanceledException) { }
        await f.Call(0, "pause"); await f.Call(0, "pause");
        await f.Call(0, "resume"); await f.Call(0, "resume");
        var stages = new List<string>();
        await foreach (var (_,run) in f.Host.Runs(new(pair.Id), default)) {
            long position = 0;
            do {
                var result = await f.Host.Lines(new(pair.Id, run.Log, position), default);
                Check.Require(result.Status == ApiResult.Ok, "Action history could not be read");
                var page = (LinePage)result.Value!;
                stages.AddRange(page.Items.Where(x => x.Event.Kind == RunEventKind.Stage).Select(x => x.Event.What));
                if (page.Next == null) break;
                position = page.Next.Value;
            } while (true);
        }
        foreach (var key in new[] { TextKey.StagePairAdded, TextKey.StagePaused, TextKey.StageResumed })
            Check.Require(stages.Count(s => s == key.ToString()) == 1, $"Expected one action in history: {key}");
    }
}
