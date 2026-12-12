using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DispatcherChecks
{
    public static async Task Run()
    {
        await AccountFilesChecks.Run();
        var calls = new List<string?>();
        using var http = new HttpClient(new ReplyWire(async (r, ct) => {
            var route = Routes.NameOf(r.RequestUri); calls.Add(route);
            using var doc = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)); var arg = doc.RootElement;
            if (route == DropboxProtocol.DeleteBatch) {
                var rows = arg.GetProperty("entries"); Check.Require(rows[0].GetProperty("parent_rev").GetString() == "r" && !rows[1].TryGetProperty("parent_rev", out _), "delete preconditions");
                return await Json("""{".tag":"async_job_id","async_job_id":"job"}"""); }
            if (route == DropboxProtocol.DeleteBatchCheck) return await Json("""{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/File"}},{".tag":"failure","failure":{".tag":"no_write_permission"}}]}""");
            Check.Require(route == DropboxProtocol.Move, "unexpected move route"); var dest = arg.GetProperty("to_path").GetString();
            if(calls.Count(route => route == DropboxProtocol.Move)==1) Check.Require(dest=="/File.fixture-hop","case rename ignored composed suffix");
            return await Json(JsonSerializer.Serialize(new { metadata = new Dictionary<string,string>{{".tag","folder"},{"id","f"},{"path_display",dest!}} })); }));
        var settings = SettingsParser.Load() with {CaseRenameSuffix=".fixture-hop"};
        var scope=new DropboxApi(http,TimeProvider.System,settings,new Loop.RepairChecks.Log());
        var p = new DropboxProvider(scope,new Dispatcher(scope)); var deletes = await p.DeleteAsync([new("/File", "r"),new("/Folder",null)], default);
        var moved = await p.MoveAsync([new("/File","/file")], default);
        Check.Require(deletes is [{Outcome: Outcome.Done},{Outcome: Outcome.Permanent}] && moved is [{Outcome: Outcome.Done}] &&
            calls.SequenceEqual(new[]{DropboxProtocol.DeleteBatch,DropboxProtocol.DeleteBatchCheck,DropboxProtocol.Move,DropboxProtocol.Move}), "batch order, async job or case hop");
    }
}
