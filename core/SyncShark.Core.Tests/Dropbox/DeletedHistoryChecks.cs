using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DeletedHistoryChecks
{
    public static async Task Run()
    {
        var root = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root;
        var missing = false;
        foreach (var name in new[]{"deleted","moved"})
        {
            var path = Path.Combine(root,"core","SyncShark.Core.Tests","Dropbox","Fixtures",$"list-revisions-{name}.json");
            if (!File.Exists(path)) { missing = true; continue; }
            var json = await File.ReadAllTextAsync(path); using var doc = JsonDocument.Parse(json); var body = doc.RootElement;
            if (body.ValueKind == JsonValueKind.Null) { missing = true; continue; }
            using var http = new HttpClient(new ReplyWire(async (r,ct) => {
                var arg = JsonSerializer.Deserialize<JsonElement>(await r.Content!.ReadAsStringAsync(ct));
                Check.Require(Routes.NameOf(r.RequestUri) == DropboxProtocol.ListRevisions && arg.GetProperty("mode").GetString() == "path" && arg.GetProperty("limit").GetInt32() == 1,"history lookup"); return await Json(json); }));
            var result = await Provider(http).LastDeletionAsync("/A",default);
            var expected = new DeletionRecord(body.GetProperty("is_deleted").GetBoolean(), body.TryGetProperty("server_deleted",out var time) && time.ValueKind == JsonValueKind.String ? time.GetDateTimeOffset() : null,
                body.GetProperty("entries")[0].GetProperty("content_hash").GetString()!.ToLowerInvariant());
            Check.Require(result == expected,"retained head differs from recorded reply");
        }
        if (missing) throw new NotImplementedException();
    }
}
