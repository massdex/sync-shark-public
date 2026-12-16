using System.Text.Json;
using System.IO.Pipes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class FolderChildrenChecks
{
    private static async Task NewFolder(HostApi api,string parent,string account)
    {
        var prefix=SyncShark.Host.Presentation.ClientText.Get("NewFolder");
        var edit=await SyncShark.Host.Presentation.NewFolderEdit.Create(true,account,parent,[prefix],
            (key,input,_)=>api.Call(key==nameof(CreateFolder)?"folder.create":"item.move",input),r=>r.Status);
        Check.Require(edit.Name!=prefix && Directory.Exists(Path.Combine(parent,edit.Name)),"Create did not choose a free child");
        await edit.Rename("Renamed");
        Check.Require(Directory.Exists(Path.Combine(parent,"Renamed")),"Edit did not rename its created child");
        var made=await api.Call("folder.create",new CreateLocalFolder(parent,"Draft"));
        var identity=ApiExchange.Required<CreatedLocalFolder>(made);
        Check.Require(!(await api.Call("folder.create",new {account,localParent=parent,name="Other"})).IsOk(),"Mixed account and PC targets must not create a folder");
        Task<ApiResult> Rename(CreatedLocalFolder expected) => api.Call("item.move",new RenameLocalFolder(parent,"Draft","Named",expected));
        Check.Require(!(await Rename(identity with {FileId = ~identity.FileId})).IsOk() &&
            (await Rename(identity)).IsOk() && Directory.Exists(Path.Combine(parent,"Named")),"Rename must match the created PC folder");
    }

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
        await NewFolder(api,f.Folder.FullName,account);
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
        await Thumbnails(commands,account);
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
        await new FolderStatesSave(f.Host).SaveFolders(pair, [new("Parent/Nested", FolderStateChange.NotSynced), new("Parent/LocalOnly", FolderStateChange.NotSynced),
            new("Parent/RemoteOnly", FolderStateChange.NotSynced)], false, default);
        Check.Require(f.Host.Store!.Pairs.Find(pair.Id, PathNames.Key("Parent/Nested")) == null, "Fixture requires an excluded folder without an item record");
        foreach (var side in new[] { OptionKeys.LocalValue, SetExclusion.Remote }) {
            var listing = await Children(side, "Parent");
            Check.Require(listing.IsOk() && ((IEnumerable<FolderChild>)listing.Value!).Where(c => c.NotSynced == true).Single() == new FolderChild("Nested", true, NotSynced: true),
                "Only the excluded folder present in both listings should be marked, even without an item record");
        }
        // An editor request on the PC must not consume the next remote enumeration, even with a direct rule.
        f.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,1,FaultKind.ListingFailed));
        var single = await api.Call("folder.children",new FolderChildren(pair.Id,"local","Parent",true,SingleSide:true));
        Check.Require(single.IsOk() && (await Children("remote","Parent")).Status==ApiResult.Partial,"PC browsing consumed the opposite listing");
        // A paused pair can list a reappeared PC folder before the planner has an item record for it.
        const string reappearedPath = "Parent/RemoteOnly";
        var saved = await new FolderStatesSave(f.Host).SaveFolders(f.Host.Store.Pairs.Find(pair.Id)!, [new(reappearedPath, FolderStateChange.DropboxOnly)], false, default);
        folder.CreateSubdirectory("RemoteOnly");
        var seen = ((IEnumerable<FolderChild>)(await Children(SetExclusion.Remote, "Parent")).Value!).Single(c => c.Name == "RemoteOnly");
        Check.Require(seen.NotSynced == true && !seen.Appeared && f.Host.Store.Pairs.Find(pair.Id, PathNames.Key(reappearedPath))?.Local == null,
            "The badge must not imply that Save has observed the reappeared copy");
        var index = SyncShark.Host.Presentation.FolderDraft.Index(saved.Rules.Exclusions);
        var draft = new SyncShark.Host.Presentation.FolderDraft(); draft.Load(index.States, index.Below);
        draft.Toggle(SetExclusion.Remote, reappearedPath, seen.Appeared);
        var preview = await api.Call("pair.setExclusion", new SetExclusion(pair.Id, [new(reappearedPath, draft.Staged[reappearedPath])], Preview:true));
        Check.Require(preview.IsOk() && ApiExchange.Optional<FolderStates>(preview) is { Rows: [{ State: FolderStateChange.Synced, Outcome: FolderStateOutcome.CopyToPc }] },
            "A badge-only reappearance must allow the kept side to rejoin without proposing an opposite-side removal");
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
        // A paused pair cannot repair a missing sibling exclusion after this Save.
        var save = new FolderStatesSave(f.Host);
        var localParent = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "cafe\u0301"));
        localParent.CreateSubdirectory("sibling");
        const string blocked = "Parent/LocalFile/Blocked";
        foreach (var parent in new[] { "CAFÉ", "RemoteTree", blocked })
        {
            f.Cloud.User.Create("/Pair A/" + parent + "/selected/file", []);
            f.Cloud.User.Create("/Pair A/" + parent + "/other/file", []);
            PairDef Current() => f.Host.Store!.Pairs.Find(pair.Id)!;
            await save.SaveFolders(Current(), [new(parent, FolderStateChange.NotSynced)], false, default);
            FolderStateChange[] resume = [new(parent + "/selected", FolderStateChange.Synced, null, FolderStateChange.Keep)];
            if (parent == blocked)
            {
                var prior = Current();
                try { await save.SaveFolders(prior, resume, false, default); throw new InvalidDataException("Rejoined without a complete sibling list"); }
                catch (InvalidDataException e) when (e.Message == ApiResult.Partial) { }
                Check.Require(Current().Rules.Exclusions.SequenceEqual(prior.Rules.Exclusions), "A refused rejoin changed exclusions");
                continue;
            }
            var before = await save.SaveFolders(Current(), resume, true, default);
            var confirmed = await save.SaveFolders(Current(), resume, false, default, before.Siblings);
            var remaining = confirmed.Rules.ExcludedPaths();
            Check.Require(remaining.Covers(PathNames.Key(parent + "/other")) && !remaining.Covers(PathNames.Key(parent + "/selected")) &&
                (parent != "CAFÉ" || remaining.Covers(PathNames.Key(parent + "/sibling"))), "Partial rejoin exposed a sibling or refused a proved empty side");
        }
        localParent.CreateSubdirectory("other");
        var opposite = await Children(SetExclusion.Remote, "CAFÉ");
        Check.Require(opposite.IsOk() && ((IEnumerable<FolderChild>)opposite.Value!).Single(c => c.Name == "other").NotSynced == null,
            "Opposite-side browsing resolved a different local spelling");
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "CAFÉ"));
        var literal = await Children(OptionKeys.LocalValue, localParent.Name);
        Check.Require(literal.IsOk() && ((IEnumerable<FolderChild>)literal.Value!).Any(c => c.Name == "sibling"), "Browsing opened the composed twin");
        var away = pair.LocalRoot + ".away";
        Directory.Move(pair.LocalRoot, away);
        try { Check.Require((await Children(OptionKeys.LocalValue, "Parent/RemoteOnly")).Status == ApiResult.Partial, "Offline local root listed as an empty folder"); }
        finally { Directory.Move(away, pair.LocalRoot); }
    }
    private static async Task Thumbnails(Commands commands, string account)
    {
        var fetched = new List<string>();
        var images = new Dictionary<string,string>();
        using var http = new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire(async (request, ct) => {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var paths = body.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray();
            fetched.AddRange(paths);
            return await Dropbox.DropboxProviderChecks.Json(JsonSerializer.Serialize(new {
                entries = paths.Select(path => new Dictionary<string,string> { [".tag"] = "success", ["thumbnail"] = images[path] }) }));
        }));
        await using var fixture = new HostContractChecks.Fixture(_ => Dropbox.DropboxProviderChecks.Provider(http)); await fixture.Start();
        var api = new HostApi(fixture.Host, commands);
        var name = ResourceNames.NewId();
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var wait = server.WaitForConnectionAsync(); await client.ConnectAsync(); await wait;
        var serving = HostServer.DispatchAsync(server, api, default);
        var input = new ItemThumbnails(account, ["a.png", "skip.txt", "b.png"], FileThumbnail.List);
        async Task Read(string first, string last, string status, int delivered) {
            fetched.Clear(); images["/a.png"] = first; images["/b.png"] = last;
            var rows = new List<Thumbnail>();
            var reply = await ApiExchange.Send(client, "item.thumbnails", input, api.instance, default, json => {
                rows.Add(json.Deserialize<Thumbnail>(ApiWire.Json)!); return Task.CompletedTask;
            });
            Thumbnail[] expected = [new("a.png",first), new("skip.txt",null), new("b.png",last)];
            Check.Require(reply.Status == status && reply.Value == null && rows.SequenceEqual(expected.Take(delivered)) &&
                fetched.SequenceEqual(["/a.png", "/b.png"]), "Thumbnail fetch count, frame order, null or terminal status changed");
        }
        try {
            var half = new string('A', PipeFrame.MaximumPayload / 2);
            var oversized = new string('A', PipeFrame.MaximumPayload);
            await Read("AQ==", "Ag==", ApiResult.Ok, input.Paths.Length);
            await Read(half, half, ApiResult.Ok, input.Paths.Length);
            await Read(oversized, half, ApiResult.Refused, 0);
            await Read(half, oversized, ApiResult.Refused, input.Paths.Length - 1);
            fetched.Clear();
            Check.Require((await api.Call("item.thumbnails", input with { Paths = [" "] })).Status == ApiResult.Invalid, "Blank thumbnail path accepted");
            try { await api.Call("item.thumbnails", input, new CancellationToken(true)); throw new InvalidDataException("Cancelled thumbnail request dispatched"); }
            catch (OperationCanceledException) { }
            Check.Require(fetched.Count == 0, "Invalid or cancelled thumbnail request reached the provider");
        } finally { client.Dispose(); try { await serving; } catch (IOException) { } }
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
