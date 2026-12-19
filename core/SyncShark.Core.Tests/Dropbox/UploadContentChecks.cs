using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;
internal static class UploadContentChecks
{
    public static async Task Run()
    {
        byte[] bytes = [1,2,3]; using var hash = new ContentHash(); hash.Append(bytes); var digest = hash.Finish();
        var slot=PairActivitySlot.Current.Value=new();
        var routes = new List<string?>();
        using var http = new HttpClient(new ReplyWire(async (r, ct) => {
            var route = Routes.NameOf(r.RequestUri); lock(routes) routes.Add(route);
            if (route == DropboxProtocol.UploadSessionFinishBatch) {
                Check.Require(slot.Files.Count(f=>f.Done==bytes.Length)==2,"Staged files lost their measured bytes");
                Check.Require(slot.Operation is {Kind:PairActivityKind.FinishUpload,WritePath:null,Reason:null,ItemCount:2,BytesTotal:null} && slot.BytesDone==null,"Grouped commit claimed a single file or cause");
                using var args = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
                return await Json(JsonSerializer.Serialize(new { entries = args.RootElement.GetProperty("entries").EnumerateArray().Select(a => Metadata(a.GetProperty("commit"),"success")) })); }
            if(route==DropboxProtocol.Upload) Check.Require(slot.Operation is {Kind:PairActivityKind.Upload,ReadPath:"Source",WritePath:"Target",BytesTotal:3} && slot.Operation.Reason==Text.Get(TextKey.ReasonUpdateRemote) && slot.BytesDone==0,"Direct upload must report its endpoints before the first byte");
            var payload = await r.Content!.ReadAsByteArrayAsync(ct); Check.Require(payload.SequenceEqual(bytes), "source bytes");
            if (route == DropboxProtocol.UploadSessionStart) return await Json("""{"session_id":"s"}""");
            Check.Require(slot.Files.Single().Done==bytes.Length,"Direct body progress missing");
            Check.Require(slot.Operation is {Kind:PairActivityKind.FinishUpload,ReadPath:"Source",WritePath:"Target",BytesTotal:3} && slot.BytesDone==3,"Sending the request body is not verified completion");
            var arg = JsonSerializer.Deserialize<JsonElement>(r.Headers.GetValues(DropboxProtocol.ArgHeader).Single());
            Check.Require(arg.GetProperty("mode").GetProperty("update").GetString() == "seen" && arg.GetProperty("client_modified").GetString() == "1970-01-01T00:00:00Z", "observed revision/mtime");
            return await Json(JsonSerializer.Serialize(Metadata(arg,"file"))); }));
        Dictionary<string,object> Metadata(JsonElement arg, string tag) => new() {{".tag",tag},{"id","f"},{"rev","new"},{"size",bytes.Length},{"client_modified","1970-01-01T00:00:00Z"},{"content_hash",digest},{"path_display",arg.GetProperty("path").GetString()!}};
        var api = BoundApi(http, TimeProvider.System);
        var p = new DropboxProvider(api, new Dispatcher(api));
        UploadItem Item(string path) => new(new MemoryStream(bytes), path,"seen",new(false,1,bytes.Length,DateTime.UnixEpoch.Ticks),"Source","Target",new());
        var one = await p.UploadAsync([Item("/A")],default);
        slot.Files.Single().Dispose();
        var beforeBatch = api.Limiter.Level;
        var many = await p.UploadAsync([Item("/A"), Item("/B")],default);
        foreach(var file in slot.Files) file.Dispose();
        Check.Require(api.Limiter.Level > beforeBatch, "Staged uploads did not grow transfer capacity");
        Check.Require(slot.Operation==null && slot.BytesDone==null,"Completed upload leaked a file");
        var changed = await p.UploadAsync([Item("/C") with { Content = new MemoryStream() }],default);
        Check.Require(slot.Files.Length==0,"Invalid source appeared in progress");
        Check.Require(one is [{ Outcome: Outcome.Done }] && many is [{ Outcome: Outcome.Done },{ Outcome: Outcome.Done }] && changed is [{ Outcome: Outcome.Permanent }] &&
            routes.SequenceEqual(new[]{DropboxProtocol.Upload,DropboxProtocol.UploadSessionStart,DropboxProtocol.UploadSessionStart,DropboxProtocol.UploadSessionFinishBatch}), "upload grouping, digest, or source error");
        // A source the device reports changed at its end fails only its own entry and keeps the local cause for the engine.
        var edited = new LocalReadStream(new MemoryStream(bytes), () => throw new ChangedUnderneathException("B"));
        var mixed = await p.UploadAsync([Item("/A"), Item("/B") with { Content = edited }, Item("/C")],default);
        Check.Require(mixed is [{ Outcome: Outcome.Done },{ Outcome: Outcome.Permanent },{ Outcome: Outcome.Done }] && edited.Failure is ChangedUnderneathException,
            "A source changed at its end failed the other entry or lost its local cause");
    }
}
