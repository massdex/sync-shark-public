using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxReplyShapesChecks
{
    public static Task Run()
    {
        var mixed = JsonSerializer.Deserialize<JsonElement>("""{".tag":"complete","entries":[{".tag":"success","metadata":{}},{".tag":"failure","failure":{".tag":"no_write_permission"}}]}""");
        static WriteResult Done(int i, JsonElement _) => new(Outcome.Done, null, null, null);
        var results = DropboxReplyShapes.Batch(DropboxProtocol.CreateFolderBatch, mixed, 2, Done);
        Check.Require(results[0].Outcome == Outcome.Done && results[1].Outcome == Outcome.Permanent, "mixed batch in order");
        Check.Require(DropboxReplyShapes.Batch(DropboxProtocol.CreateFolderBatch, mixed, 3, Done).Select(x => x.Outcome).SequenceEqual(Enumerable.Repeat(Outcome.Lost, 3)), "short reply credited");
        var malformed = JsonSerializer.Deserialize<JsonElement>("""{".tag":"complete","entries":[{".tag":"success","metadata":{}},null]}""");
        var count = malformed.GetProperty(DropboxProtocol.Entries).GetArrayLength();
        var lost = DropboxReplyShapes.Batch(DropboxProtocol.CreateFolderBatch, malformed, count, Done);
        Check.Require(count > 0 && lost.Count == count && lost.All(x => x.Outcome == Outcome.Lost), "malformed tail credited prefix");
        foreach (var (route, json) in new[] {
            (DropboxProtocol.MoveBatch, """{".tag":"complete","entries":[{".tag":"success","success":{"id":"1"}}]}"""),
            (DropboxProtocol.UploadSessionFinishBatch, """{"entries":[{".tag":"success","id":"1"}]}""") })
            Check.Require(DropboxReplyShapes.Batch(route, JsonSerializer.Deserialize<JsonElement>(json), 1,
                (i, member) => member.GetProperty("id").GetString() == "1" ? Done(i, member) : throw new InvalidDataException())[0].Outcome == Outcome.Done, "route-specific member metadata");
        return Task.CompletedTask;
    }
}
