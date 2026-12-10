using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class AccountFilesChecks
{
    internal static async Task Run(){
        var calls=new List<string>();
        using var http=new HttpClient(new ReplyWire(async(request,ct)=>{
            var route=Routes.NameOf(request.RequestUri)!;calls.Add(route);
            using var doc=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var arg=doc.RootElement;
            if(route==DropboxProtocol.Delete){Check.Require(arg.GetProperty("path").GetString()=="id:chosen" && arg.GetProperty("parent_rev").GetString()=="selected","Delete addressed a replacement");return await Json("""{"metadata":{"id":"id:chosen","path_display":"/Moved"}}""");}
            if(route==DropboxProtocol.Copy || route==DropboxProtocol.Move){Check.Require(arg.GetProperty("from_path").GetString()=="id:chosen" && !arg.GetProperty("autorename").GetBoolean(),"Relocation lost source identity or allowed overwrite");
                var target=arg.GetProperty("to_path").GetString()!;Check.Require(target.StartsWith("ns:42/",StringComparison.Ordinal),"Relocation lost namespace binding");
                return await Json(JsonSerializer.Serialize(new {metadata=new Dictionary<string,string>{{".tag","folder"},{"id",route==DropboxProtocol.Copy?"id:new":"id:chosen"},{"path_display",target[5..]}}}));}
            if(route==DropboxProtocol.ListLinks)return await Json("""{"links":[{"url":"https://example.invalid/item"}],"has_more":false}""");
            if(route==DropboxProtocol.ListRevisions)return await Json("""{"is_deleted":false,"has_more":true,"entries":[{"rev":"r","server_modified":"2000-01-01T00:00:00Z","size":1}]}""");
            throw new InvalidOperationException(route);
        }));
        var scope=BoundApi(http,TimeProvider.System).ForNamespace("42");var provider=new DropboxProvider(scope,new Dispatcher(scope));
        Check.Require(provider.DestinationNamespace("/Folder","id:folder")==null && provider.DestinationNamespace("","ns:43")==null && calls.Count==0,"Unbound parent admitted a first hop");
        var root=provider.DestinationNamespace("","ns:42");Check.Require(root=="ns:42","Account root not bound");
        var moved=await provider.Relocate([new("/File","/file","id:chosen",root)],false,default);
        var copied=await provider.Relocate([new("/File","/Copy","id:chosen",root)],true,default);
        var deleted=await provider.DeleteAsync([new("/File","selected","id:chosen")],default);
        var link=await provider.Link("/File",default);var history=await provider.Revisions("/File",default);var refused=await provider.Restore("/File",null,default);
        Check.Require(moved.Single().Facts?.Id=="id:chosen" && copied.Single().Facts?.Id=="id:new" && deleted.Single().Outcome==Outcome.Done && link.Link!=null && history.More && !history.IsDeleted && history.Items.Single().Size==1 && refused.Outcome!=Outcome.Done &&
            calls.SequenceEqual(new[]{DropboxProtocol.Move,DropboxProtocol.Move,DropboxProtocol.Copy,DropboxProtocol.Delete,DropboxProtocol.ListLinks,DropboxProtocol.ListRevisions,DropboxProtocol.ListRevisions}),"Unexpected account effects, live restore or shared-link creation");
    }
}
