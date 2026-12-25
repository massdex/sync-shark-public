using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A slow-down while Dropbox works on a pair's deletions leaves the pair's session open and starts no Repair.</summary>
internal static class SlowDownCheck
{
    internal static async Task Run()
    {
        await using var wire = new DropboxPairWire();
        int checks = 0; bool paused = false;
        wire.Script = route => route switch {
            DropboxProtocol.DeleteBatch => DropboxProviderChecks.Json("""{".tag":"async_job_id","async_job_id":"job"}"""),
            DropboxProtocol.DeleteBatchCheck => Interlocked.Increment(ref checks) switch {
                1 => Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests)),
                2 => DropboxProviderChecks.Json("""{".tag":"in_progress"}"""),
                _ => DropboxProviderChecks.Json("""{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/Parent/a"}},{".tag":"success","metadata":{"path_display":"/Parent/b"}}]}""") },
            _ => null };
        await wire.Synced(deleted: true);
        await wire.Session("space", loop => {
            if (checks == 1 && !paused) paused = wire.Clock.AdvanceToNextTimer();
            return RepairChecks.Quiet(loop, wire.Db, wire.Pair, default) || wire.Lines.Any(line => line.Contains("Relist", StringComparison.Ordinal));
        });
        int Sent(string route) => wire.Calls.Count(call => call == route);
        Check.Require(!wire.Lines.Any(line => line.Split(LogLine.FieldSeparator) is ["Stage", "Relist" or "RequestRepair" or nameof(TextKey.StageRepair), ..]) &&
            Sent(DropboxProtocol.ListFolderContinue) == 1, "A slow-down reopened the session or started a Repair: " + string.Join("|", wire.Lines));
        Check.Require(Sent(DropboxProtocol.DeleteBatch) == 1 && checks == 3 && wire.Row("a") == null && wire.Row("b") == null,
            $"The deletions were sent again or not settled: checks {checks}, " + string.Join(",", wire.Calls));
    }
}
