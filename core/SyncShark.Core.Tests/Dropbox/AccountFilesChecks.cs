using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Host;
using SyncShark.Host;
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
            if(route==DropboxProtocol.GetMetadata){
                var id=arg.GetProperty("path").GetString();
                if(id=="id:gone")return new(System.Net.HttpStatusCode.Conflict){Content=new StringContent("""{"error":{".tag":"path","path":{".tag":"not_found"}}}""")};
                Check.Require(id is "id:folder" or "id:file","Destination was not looked up by ID");
                return await Json(JsonSerializer.Serialize(new Dictionary<string,string>{{".tag",id=="id:folder"?"folder":"file"},{"id",id!},{"path_display","/Current"}}));
            }
            if(route==DropboxProtocol.Delete){Check.Require(arg.GetProperty("path").GetString()=="id:chosen" && arg.GetProperty("parent_rev").GetString()=="selected","Delete addressed a replacement");return await Json("""{"metadata":{"id":"id:chosen","path_display":"/Moved"}}""");}
            if(route==DropboxProtocol.Copy || route==DropboxProtocol.Move){Check.Require(arg.GetProperty("from_path").GetString()=="id:chosen" && !arg.GetProperty("autorename").GetBoolean(),"Relocation lost source identity or allowed overwrite");
                var target=arg.GetProperty("to_path").GetString()!;Check.Require(calls[^2]==DropboxProtocol.GetMetadata ? target=="/Current/Leaf" : target.StartsWith("ns:42/",StringComparison.Ordinal),"Relocation missed the selected parent");
                return await Json(JsonSerializer.Serialize(new {metadata=new Dictionary<string,string>{{".tag","folder"},{"id",route==DropboxProtocol.Copy?"id:new":"id:chosen"},{"path_display",target.StartsWith("ns:",StringComparison.Ordinal)?target[5..]:target}}}));}
            if(route==DropboxProtocol.TemporaryLink)return await Json("""{"link":"https://example.invalid/video"}""");
            if(route==DropboxProtocol.ListLinks)return await Json("""{"links":[{"url":"https://example.invalid/item"}],"has_more":false}""");
            if(route==DropboxProtocol.ListRevisions)return await Json("""{"is_deleted":false,"has_more":true,"entries":[{"rev":"r","server_modified":"2000-01-01T00:00:00Z","size":1}]}""");
            throw new InvalidOperationException(route);
        }));
        var scope=BoundApi(http,TimeProvider.System).ForNamespace("42");var provider=new DropboxProvider(scope,new Dispatcher(scope));
        await using var fixture=new HostContractChecks.Fixture(_=>provider, accountFiles:provider);
        await fixture.Start();var productRoot=fixture.Folder.FullName;var commands=new Commands(productRoot,scope,fixture.Commands.Credentials);
        var account=Connections.CreateConnectionId("fixture-account");commands.Connections.SetConnected(productRoot,ref productRoot,account,true);
        var api=new HostApi(fixture.Host,commands);
        await using (var limited = new HostContractChecks.Fixture(_ => provider)) {
            await limited.Start();
            var readOnly = new HostApi(limited.Host, commands);
            var unsupported = await readOnly.Call("item.revisions", new ItemRevisions(account, "File"));
            Check.Require(unsupported.Status == ApiResult.Failed && unsupported.Reason?.StartsWith(nameof(InvalidCastException), StringComparison.Ordinal) == true &&
                calls.Count == 0, "The reader supplied an undeclared account capability");
        }
        var outcomes=new List<ItemOutcome>();
        Task<ApiResult> Move(string parent,string id,string leaf,bool copy=false)=>api.Call("item.move",new ItemMove(account,[new(new("File","id:chosen"),new(parent,id),leaf)],copy),default,row=>{outcomes.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!);return Task.CompletedTask;});
        Check.Require((await Move("","ns:43","Leaf")).Status==ApiResult.Partial && calls.Count==0,"Unbound root admitted a mutation");
        outcomes.Clear();
        Check.Require((await Move("Stale","id:gone","Leaf")).Status==ApiResult.Partial && (await Move("Stale","id:file","Leaf")).Status==ApiResult.Partial &&
            outcomes.Count==2 && outcomes.All(o=>o.Status==ApiResult.Failed && o.Reason==Text.Get(TextKey.FilesDestinationUnbound)) &&
            calls.SequenceEqual(new[]{DropboxProtocol.GetMetadata,DropboxProtocol.GetMetadata}),"Missing or non-folder parent admitted a mutation");
        Check.Require((await Move("Stale","id:folder","Leaf")).IsOk() && (await Move("Stale","id:folder","Leaf",true)).IsOk(),"Nested move or copy missed the resolved path");
        var moved=await Move("","ns:42","file");var copied=await Move("","ns:42","Copy",true);
        var deleted=await provider.DeleteAsync([new("/File","selected","id:chosen")],default);
        Check.Require(Routes.PolicyOf(DropboxProtocol.TemporaryLink)==Routes.Policy.Read && await provider.VideoLink("/File",default)=="https://example.invalid/video","Video preview must use a read route");
        var link=await provider.Link("/File",default);var history=await provider.Revisions("/File",default);var refused=await provider.Restore("/File",null,default);
        Check.Require(moved.IsOk() && copied.IsOk() && deleted.Single().Outcome==Outcome.Done && link.Link!=null && history.More && !history.IsDeleted && history.Items.Single().Size==1 && refused.Outcome!=Outcome.Done &&
            calls.SequenceEqual(new[]{DropboxProtocol.GetMetadata,DropboxProtocol.GetMetadata,DropboxProtocol.GetMetadata,DropboxProtocol.Move,DropboxProtocol.GetMetadata,DropboxProtocol.Copy,DropboxProtocol.Move,DropboxProtocol.Move,DropboxProtocol.Copy,DropboxProtocol.Delete,DropboxProtocol.TemporaryLink,DropboxProtocol.ListLinks,DropboxProtocol.ListRevisions,DropboxProtocol.ListRevisions}),"Unexpected account effects, live restore or shared-link creation");
    }
}
