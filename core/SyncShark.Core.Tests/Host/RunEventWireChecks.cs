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
        return Task.CompletedTask;
    }

    private static string[] Names(RunEvent item)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(item, ApiWire.Json));
        return document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
    }
}
