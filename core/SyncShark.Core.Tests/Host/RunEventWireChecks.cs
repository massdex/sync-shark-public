extern alias cli;
using cli::SyncShark.Cli.Shared;
using cli::SyncShark.Cli.Shared.Api;
using System.Text.Json;

namespace SyncShark.Core.Tests.Host;

internal static class RunEventWireChecks
{
    // The host wire carries only the record's stored fields; a computed property made public would appear here.
    private static readonly string[] Fields = ["detail", "kind", "outcome", "path", "what"];

    public static Task Run()
    {
        var item = new RunEvent(RunEventKind.Stage, nameof(TextKey.StageRepair), "", "dirtied=2; local=1; remote=1", LogLine.EndedOutcome);
        Check.Require(Names(item).SequenceEqual(Fields), "RunEvent JSON carries an unexpected field");
        Check.Require(Names(item with { Size = 7 }).SequenceEqual(["detail", "kind", "outcome", "path", "size", "what"]), "Sized RunEvent JSON carries an unexpected field");
        Check.Require((item with { Detail = "local=1; remote=skipped" }).SuccessfulRepairEnd &&
            !(item with { Detail = "local=1; remote=0" }).SuccessfulRepairEnd,
            "A completed walk succeeds only when the remote listing completed or was not selected");
        RepairResults(item);
        return Task.CompletedTask;
    }

    // What a Repair writes is read back from the same facts, and a line stored by an earlier version reads the same.
    private static void RepairResults(RunEvent item)
    {
        foreach (var (local, remote, stored, succeeded) in new (bool, bool?, string, bool)[]
        {
            (true, true, "dirtied=2; local=1; remote=1; walk=3/4; list=5/6; merge=7", true),
            (true, null, "dirtied=2; local=1; remote=skipped; walk=3/4; list=5/6; merge=7", true),
            (true, false, "dirtied=2; local=1; remote=0; walk=3/4; list=5/6; merge=7", false),
            (false, true, "dirtied=2; local=0; remote=1; walk=3/4; list=5/6; merge=7", false),
            (false, null, "dirtied=2; local=0; remote=skipped; walk=3/4; list=5/6; merge=7", false)
        })
        {
            Check.Require(LogLine.RepairEnd(2, local, remote, (3, 4), (5, 6), 7) == stored, "The stored form of a Repair result changed: " + stored);
            var end = RunEvent.Parse(LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), "", stored, LogLine.EndedOutcome));
            Check.Require(end.RepairEnd == (succeeded ? RunHistory.Completed : RunHistory.Failure), "A Repair that " + stored + " ended as " + end.RepairEnd);
            Check.Require(end.FullRepair && end.SuccessfulRepairEnd == succeeded && end.RepairDirtied() == 2, "A stored Repair result was misread: " + stored);
        }
        Check.Require(!(item with { Detail = LogLine.Stopped }).SuccessfulRepairEnd && (item with { Detail = LogLine.Stopped }).RepairDirtied() == null &&
            !(item with { Outcome = LogLine.InProgressOutcome }).SuccessfulRepairEnd && !(item with { Path = "Folder" }).FullRepair,
            "A stopped, unfinished or range Repair counted as a completed full Repair");
        Check.Require((item with { Detail = LogLine.Stopped }).RepairEnd == LogLine.Stopped && (item with { Outcome = LogLine.InProgressOutcome }).RepairEnd == null &&
            (item with { What = nameof(TextKey.StagePaused) }).RepairEnd == null, "A cancelled Repair counted as failed, or a line that ends none has an outcome");
        Check.Require(!Text.All.Values.Any(text => text.Contains("local=", StringComparison.Ordinal)), "An editable text holds the result of a Repair");
    }

    private static string[] Names(RunEvent item)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(item, ApiWire.Json));
        return document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
    }
}
