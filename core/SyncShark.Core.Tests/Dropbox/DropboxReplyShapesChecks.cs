using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxReplyShapesChecks
{
    public static Task Run()
    {
        var mixed = JsonSerializer.Deserialize<JsonElement>("""{"entries":[{".tag":"success","success":{}},{".tag":"failure","failure":{".tag":"no_write_permission"}}]}""");
        static WriteResult Done(int i, JsonElement _) => new(Outcome.Done, null, null, null);
        var results = DropboxReplyShapes.Batch(mixed, 2, Done);
        Check.Require(results[0].Outcome == Outcome.Done && results[1].Outcome == Outcome.Permanent, "mixed batch in order");
        Check.Require(DropboxReplyShapes.Batch(mixed, 3, Done).Select(x => x.Outcome).SequenceEqual(Enumerable.Repeat(Outcome.Lost, 3)), "short reply credited");
        var malformed = JsonSerializer.Deserialize<JsonElement>("""{"entries":[{".tag":"success","success":{}},null]}""");
        Check.Require(DropboxReplyShapes.Batch(malformed, 2, Done).All(x => x.Outcome == Outcome.Lost), "malformed tail credited prefix");
        return Task.CompletedTask;
    }
}
