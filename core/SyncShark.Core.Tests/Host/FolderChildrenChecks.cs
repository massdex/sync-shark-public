using System.Text.Json;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class FolderChildrenChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pair = await f.AddPaused("Pair A");
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "Parent"));
        folder.CreateSubdirectory("Nested");
        File.WriteAllText(Path.Combine(folder.FullName, "LocalFile"), "");
        f.Cloud.User.Create("/Pair A/Parent/Nested/Grandchild", []);
        f.Cloud.User.Create("/Pair A/Parent/RemoteFile", []);
        var productRoot=f.Folder.FullName;
        var commands=new Commands(productRoot,f.Commands.Api,f.Commands.Credentials);
        var account=SyncShark.Dropbox.Connections.CreateConnectionId("fixture-account");
        commands.Connections.SetConnected(productRoot,ref productRoot,account,true);
        var api = new HostApi(f.Host, commands);
        f.Cloud.User.CreateFolder("/Elsewhere");
        var created=await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","Child"));
        Check.Require(created.IsOk() && ((JsonElement)created.Value!).GetString()=="/Elsewhere/Child", "Created path was not returned");
        f.Cloud.User.Create("/Elsewhere/Taken",[]);
        Check.Require((await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","Taken"))).Status==ApiResult.Conflict &&
            (await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","../Bad"))).Status==ApiResult.Invalid, "Occupied or invalid child name accepted");
        var invalidMove=await api.Call("item.delete",new ItemDelete(account,[new("Elsewhere/Taken","")]));
        Check.Require(invalidMove.Status==ApiResult.Invalid && (await api.Call("item.stat",new ItemStat(account,"Elsewhere","id:also"))).Status==ApiResult.Invalid &&
            (await api.Call("item.stat",new ItemStat("missing",Path:"Elsewhere"))).Status==ApiResult.Absent,"Files accepted missing identity, mixed addressing or unknown account");
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input), instance)), default);
        var hello = (HostInfo)(await Call("host.get", new {})).Value!;
        Task<ApiResult> Children(string side, string path) => Call("folder.children", new { pair = pair.Id, side, path }, hello.Instance);
        foreach(var args in new object[]{new {path=""},new {pair=pair.Id,account="account",side="remote",path=""},new {pair=pair.Id,side="remote",includeDeleted=false,path=""}})
            Check.Require((await Call("folder.children",args,hello.Instance)).Status==ApiResult.Invalid,"Ambiguous listing target accepted");
        Check.Require((await Call("item.search",new {account="missing",path="",query=" "},hello.Instance)).Status==ApiResult.Invalid,"Blank search accepted");
        Check.Require((await Call("item.thumbnails",new {account="missing",paths=Array.Empty<string>(),size=FileThumbnail.List},hello.Instance)).Status==ApiResult.Invalid,"Empty thumbnail request accepted");
        Check.Require((await Call("folder.children",new {account="missing",path=""},hello.Instance)).Status==ApiResult.Absent,"Unknown account browsable");
        await StrictAccountListing(commands,account);
        foreach (var side in new[] { OptionKeys.LocalValue, SetExclusion.Remote }) {
            var root = await Children(side, "");
            Check.Require(root.IsOk() && ((IEnumerable<FolderChild>)root.Value!).Contains(new("Parent", true)), "Pair root not listed");
            var result = await Children(side, "Parent");
            var file = side == OptionKeys.LocalValue ? "LocalFile" : "RemoteFile";
            Check.Require(result.IsOk() && ((IEnumerable<FolderChild>)result.Value!).ToHashSet().SetEquals([new(file, false), new("Nested", true)]), "Expected only direct children across all pages");
        }
        // A typed in-process caller without progress gets the whole paged listing, as a pipe client does.
        var typed = await api.Call("folder.children", new FolderChildren(pair.Id, SetExclusion.Remote, "Parent", true));
        Check.Require(typed.IsOk() && typed.Value is FolderChild[] rows && rows.ToHashSet().SetEquals([new("RemoteFile", false), new("Nested", true)]),
            "A typed paged listing without progress lost its pages");
        folder.CreateSubdirectory("LocalOnly");
        f.Cloud.User.CreateFolder("/Pair A/Parent/RemoteOnly");
        foreach (var (side, name) in new[] { (OptionKeys.LocalValue,"RemoteOnly"), (SetExclusion.Remote,"LocalOnly") }) {
            var missing = await Children(side,"Parent/" + name);
            Check.Require(missing.IsOk() && missing.Value is List<FolderChild> { Count: 0 }, "Missing side must list no children");
        }
        // Use the actual dispatch boundary: a successful in-process result can still exceed its wire frame.
        var names = new HashSet<string>();
        var stem = new string('x',200);
        for (int i=0; i<=PipeFrame.MaximumPayload/stem.Length; i++) {
            var name=stem+i; names.Add(name); f.Cloud.User.Create("/Pair A/Large/"+name,[]);
        }
        var pipeName=Guid.NewGuid().ToString("N");
        using var server=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var client=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        var connecting=server.WaitForConnectionAsync(); await client.ConnectAsync(); await connecting;
        var serving=HostServer.DispatchAsync(server,api,default);
        try {
            var wire=await ApiExchange.Send(client,"folder.children",new { pair=pair.Id,side=SetExclusion.Remote,path="Large" },hello.Instance,default);
            Check.Require(wire.Status==ApiResult.Unrepresentable,"Legacy clients must not receive a partial success");
            var typedLarge=await api.Call("folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large"));
            Check.Require(typedLarge.Status==wire.Status,"A typed in-process call and the pipe gave different outcomes for an oversized listing");
            var paged=await ApiExchange.Send(client,"folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large",true),hello.Instance,default);
            Check.Require(paged.IsOk() && paged.Value is FolderChild[] all && all.Length==names.Count && names.SetEquals(all.Select(row=>row.Name)),"Paged listing lost or repeated children");
            f.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),names.Count-1,1,FaultKind.ListingFailed));
            var interrupted=await ApiExchange.Send(client,"folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large",true),hello.Instance,default);
            Check.Require(interrupted.Status==ApiResult.Partial && interrupted.Value is FolderChild[] partial && partial.Length==names.Count && names.SetEquals(partial.Select(row=>row.Name)), "Interrupted listing lost delivered children or reported success");
        } finally { client.Dispose(); try { await serving; } catch(IOException) {} }
        f.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync), 1, 1, FaultKind.ListingFailed));
        Check.Require((await Children(SetExclusion.Remote, "Parent")).Status == ApiResult.Partial, "Interrupted listing reported complete");
        var away = pair.LocalRoot + ".away";
        Directory.Move(pair.LocalRoot, away);
        try { Check.Require((await Children(OptionKeys.LocalValue, "Parent/RemoteOnly")).Status == ApiResult.Partial, "Offline local root listed as an empty folder"); }
        finally { Directory.Move(away, pair.LocalRoot); }
    }
    private static async Task StrictAccountListing(Commands commands,string account) {
        bool emptyFirst=false;
        using var http=new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_,_)=> {
            if(emptyFirst) { emptyFirst=false; return Dropbox.DropboxProviderChecks.Json("""{"entries":[],"cursor":"next","has_more":true}"""); }
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict) {
                Content=new StringContent("""{"error":{ ".tag":"path","path":{ ".tag":"not_found"}}}""") });
        }));
        await using var fixture=new HostContractChecks.Fixture(_=>Dropbox.DropboxProviderChecks.Provider(http)); await fixture.Start();
        var api=new HostApi(fixture.Host,commands); var folder=new FolderChildren(null,null,"Missing",Paged:true,Account:account);
        Check.Require((await api.Call("folder.children",folder)).IsOk(),"The picker no longer lists a missing folder as empty");
        folder=folder with {StrictMissing=true};
        Check.Require((await api.Call("folder.children",folder)).Status==ApiResult.Absent,"The drive did not report a missing folder");
        emptyFirst=true;
        Check.Require((await api.Call("folder.children",folder)).Status==ApiResult.Partial,"A missing continuation after an empty page was treated as EOF");
    }
}
