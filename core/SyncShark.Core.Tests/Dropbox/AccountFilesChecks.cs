using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Host;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class AccountFilesChecks
{
    private static async Task RouteFiles(HostApi api,string account,HostContractChecks.Fixture fixture,List<string> calls)
    {
        const string method = "dropbox.api";
        var generation = fixture.Host.Generation;
        var list = await api.Call("dropbox.routes",new DropboxRoutes("TEMPORARY_LINK"));
        var dry = new DropboxCall("absent",DropboxProtocol.Upload,true,"@missing");
        Check.Require(list.Value is JsonElement rows && rows.GetProperty("count").GetInt32()==1 &&
            (await api.Call(method,dry)).Refusal==TextKey.DropboxConfirm &&
            (await api.Call(method,new {account,route=DropboxProtocol.Delete})).Status==ApiResult.Invalid &&
            (await api.Call(method,new DropboxCall(account,DropboxProtocol.Upload,false,In:"relative"))).Status==ApiResult.Invalid &&
            (await api.Call(method,new DropboxCall(account,"oauth2/token",false))).Status==ApiResult.Invalid &&
            (await api.Call(method,new DropboxCall(account,DropboxProtocol.Download,true))).Status==ApiResult.Invalid &&
            (await api.Call(method,new DropboxCall(account,DropboxProtocol.GetMetadata,true,"""{"a":1,"a":2}"""))).Status==ApiResult.Invalid &&
            (await api.Call(ApiWire.CallFrame(method,dry,"stale"),default)).Status==ApiResult.Stale && fixture.Providers==0 && calls.Count==0,
            "Invalid or unconfirmed route touched a provider");
        foreach (var route in new[] { DropboxProtocol.DeleteBatch, DropboxProtocol.CreateFolderBatch, DropboxProtocol.Thumbnails }) {
            var items = Enumerable.Repeat("/File",Routes.MaxEntries(route)+1);
            var body = route == DropboxProtocol.CreateFolderBatch ? JsonSerializer.Serialize(new { paths = items }) :
                JsonSerializer.Serialize(new { entries = items.Select(path => new { path }) });
            var result = await api.Call(method,new DropboxCall(account,route,false,body));
            Check.Require(result.Status == ApiResult.Refused && result.ShownReason() == Text.Get(TextKey.DropboxBatchTooLarge) && calls.Count == 0,
                "Oversized batch was sent, split or refused without a reason");
        }
        var read = new DropboxCall(account,DropboxProtocol.TemporaryLink,true);
        Check.Require((await api.Call(method,read)).IsOk() && fixture.Host.Generation==generation && calls.SequenceEqual([DropboxProtocol.TemporaryLink]),
            "Read needed confirmation, notified a watcher or did extra work");
        var path=Path.Combine(fixture.Folder.FullName,"chosen.txt");
        await File.WriteAllTextAsync(path,"{}");
        var upload=await api.Call(method,new DropboxCall(account,DropboxProtocol.Upload,false,"@"+path,In:path));
        var download=await api.Call(method,new DropboxCall(account,"files/get_thumbnail_v2",true,Out:path));
        var export=await api.Call(method,read with {Out=path});
        Check.Require(upload.Value is JsonElement sent && sent.GetProperty("content").GetString()=="{}" &&
            download.Value is JsonElement saved && saved.GetProperty("result").GetProperty("bytes").GetInt64()==5 &&
            ContentHash.IsValid(saved.GetProperty("result").GetProperty("contentHash").GetString()!) &&
            saved.GetProperty("result").GetProperty("metadata").GetProperty("content_hash").GetString()=="source" &&
            await File.ReadAllTextAsync(saved.GetProperty("path").GetString()!)=="image" && await File.ReadAllTextAsync(path)=="{}" &&
            export.Value is JsonElement output && (await File.ReadAllTextAsync(output.GetProperty("path").GetString()!)).Contains("video"),
            "Upload, thumbnail digest, collision or RPC export failed");
    }

    private static async Task RouteInputs(HostApi api,string account,DirectoryInfo folder,List<string> calls)
    {
        const string method = "dropbox.api";
        async Task Reject(string path) {
            var before = calls.Count;
            var body = await api.Call(method,new DropboxCall(account,DropboxProtocol.TemporaryLink,true,"@"+path));
            var input = await api.Call(method,new DropboxCall(account,DropboxProtocol.Upload,false,In:path));
            Check.Require(body.Status==ApiResult.Failed && body.Refusal==TextKey.RequestFailed &&
                input.Status==ApiResult.Failed && input.Refusal==TextKey.RequestFailed && calls.Count==before,
                "Unsupported route input reached the provider or changed its refusal");
        }
        const string argument = """{"path":"/file"}""";
        async Task Accept(string path) {
            var upload = await api.Call(method,new DropboxCall(account,DropboxProtocol.Upload,false,"@"+path,In:path));
            Check.Require(upload.IsOk() && upload.Value is JsonElement sent && sent.GetProperty("content").GetString()==argument &&
                sent.GetProperty("argument").GetString()==argument,
                "Resident route inputs were not sent");
        }
        using var pc = new Convergence.PcUser();
        Directory.CreateDirectory(pc.At("real"));
        await File.WriteAllTextAsync(pc.At("real/file"),argument);
        pc.Junction("","alias","real");
        await Reject(Path.Combine(pc.Root,"alias","file"));
        await Reject(pc.At("missing"));
        await Reject(pc.At("real"));
        await Reject(pc.At("alias"));
        pc.Apply("",new("",Side.Local,Convergence.StimulusKind.HardLink,"real/file","other"));
        await Accept(pc.At("other"));

        var root = folder.CreateSubdirectory("cloud").FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(root,nameof(AccountFilesChecks))) return;
        var pair = LocalWalkChecks.Pair(root) with { Id=Guid.NewGuid().ToString("N") };
        CloudFiles.Register(pair);
        try {
            int fetches = 0;
            var connection = CloudFiles.CfConnectSyncRoot(root,(request,_,_,offset,length)=>{
                Interlocked.Increment(ref fetches); CloudFiles.CfExecute(request,offset,length,null);
            },_=>{},new Loop.RepairChecks.Log());
            try {
                var parent = Directory.CreateDirectory(Path.Combine(root,"selected")).FullName;
                using (var handle = LocalNative.Open(parent,LocalNative.MarkAccess|LocalNative.ReadAttributes,FileShare.ReadWrite))
                    CloudFiles.CfConvertToPlaceholder(handle,null,dehydrate:false);
                Check.Require(File.GetAttributes(parent).HasFlag(FileAttributes.ReparsePoint),"Missing cloud directory tag");
                var path = Path.Combine(parent,"file");
                var bytes = System.Text.Encoding.UTF8.GetBytes(argument);
                await File.WriteAllBytesAsync(path,bytes);
                using var hash = new ContentHash();
                hash.Append(bytes);
                var version = ("rev",hash.Finish(),hash.TotalBytes);
                using (var handle = LocalNative.Open(path,LocalNative.ReadData|LocalNative.WriteData,FileShare.ReadWrite)) {
                    CloudFiles.CfConvertToPlaceholder(handle,version,dehydrate:false);
                    CloudFiles.CfSetPinState(handle,PinState.Pinned);
                }
                Check.Require(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint|LocalFacts.Pinned),"Missing pinned cloud file");
                await Accept(path);
                CloudFiles.CfCreatePlaceholders(parent,"cold",version,DateTimeOffset.UtcNow);
                await Reject(Path.Combine(parent,"cold"));
                Check.Require(Volatile.Read(ref fetches)==0,"Route input recalled a cloud-only file");
            } finally { CloudFiles.CfDisconnectSyncRoot(connection); }
        } finally { CloudFiles.Unregister(pair.Id); }
    }

    internal static async Task Run(){
        var calls=new List<string>();
        using var http=new HttpClient(new ReplyWire(async(request,ct)=>{
            var route=Routes.NameOf(request.RequestUri)!;calls.Add(route);
            if (route == "files/get_thumbnail_v2") {
                var response = await Json("image");
                response.Headers.Add("Dropbox-API-Result","""{"content_hash":"source"}""");
                return response;
            }
            if (route == DropboxProtocol.Upload) {
                var content = await request.Content!.ReadAsStringAsync(ct);
                var argument = request.Headers.GetValues(DropboxProtocol.ArgHeader).Single();
                return await Json(JsonSerializer.Serialize(new { content, argument }));
            }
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
            Check.Require((await readOnly.Call("dropbox.api",new DropboxCall(account,DropboxProtocol.GetMetadata,true))).Status==ApiResult.Unsupported,
                "raw route fell back to reader");
            var unsupported = await readOnly.Call("item.revisions", new ItemRevisions(account, "File"));
            Check.Require(unsupported.Status == ApiResult.Failed && unsupported.Reason?.StartsWith(nameof(InvalidCastException), StringComparison.Ordinal) == true &&
                calls.Count == 0, "The reader supplied an undeclared account capability");
        }
        await RouteFiles(api,account,fixture,calls);
        await RouteInputs(api,account,fixture.Folder,calls);
        calls.Clear();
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
