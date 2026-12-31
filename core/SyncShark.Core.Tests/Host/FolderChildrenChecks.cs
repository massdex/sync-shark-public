using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;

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
        Task<ApiResult> Rename(CreatedLocalFolder expected,string name="Named") => api.Call("item.move",new RenameLocalFolder(parent,"Draft",name,expected));
        var refused=await Rename(identity,"a?b");
        Check.Require(refused is { Status:ApiResult.Invalid, Refusal:TextKey.RequestFailed } && refused.Reason==Text.Get(TextKey.RequestFailed),
            $"An invalid folder name exposed a parameter: {refused}");
        Check.Require(!(await Rename(identity with {FileId = ~identity.FileId})).IsOk() &&
            (await Rename(identity)).IsOk() && Directory.Exists(Path.Combine(parent,"Named")),"Rename must match the created PC folder");
    }

    private static async Task GoogleFolders()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var root = f.Folder.FullName; var id = Connections.CreateGoogleId("first"); var store = new CredentialStoreChecks.Vault().Store();
        var mode = "twins"; var calls = 0; var rows = new List<FolderChild>();
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            calls++; var uri = request.RequestUri!;
            if (mode == "client") return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) {
                Content = new StringContent("""{"error":"invalid_client"}""") });
            return DropboxProviderChecks.Json(uri.AbsolutePath switch {
                "/token" => HostContractChecks.GoogleGrant, "/v1/userinfo" => """{"sub":"first"}""",
                "/drive/v3/files/root" => mode == "denied" ? DriveApiChecks.Root.Replace("true", "false") : DriveApiChecks.Root.Replace("\"id\"", "\"name\":\"My Drive\",\"id\""),
                "/drive/v3/files/two" => DriveApiChecks.Root.Replace("parent", "two"),
                "/drive/v3/files" => Children(SignInChecks.Query(uri)), _ => throw new InvalidOperationException() });
        }));
        var commands = HostContractChecks.GoogleCommands(f, store, http); var api = new HostApi(f.Host, commands);
        var request = new FolderChildren(null, null, "", true, id, ParentId: "");
        Task<ApiResult> List(FolderChildren input) => api.Call("folder.children", input, default, page => {
            rows.AddRange(page.Deserialize<FolderChild[]>(ApiWire.Json)!);
            if (mode == "race") store.SaveGoogle(id, HostContractChecks.GoogleBundle);
            return Task.CompletedTask;
        });
        foreach (var bad in new[] { request with { Account = Connections.CreateConnectionId("first") }, request with { Pair = "pair" },
            request with { Side = "local" }, request with { Path = "a" }, request with { Paged = false }, request with { IncludeDeleted = false },
            request with { SingleSide = true }, request with { StrictMissing = true }, request with { ParentId = " " } })
            Check.Require((await List(bad)).Status == ApiResult.Invalid, "Ambiguous or path-based Google listing accepted");
        store.SaveGoogle(id, HostContractChecks.GoogleBundle);
        Check.Require((await List(request)).Status == ApiResult.Stale && calls == 0, "Unconnected bundle used");
        commands.Connections.SetConnected(root, ref root, id, true);
        Check.Require(ApiExchange.Required<FolderCursor>(await List(request)) == new FolderCursor(null, null, "parent", "My Drive") &&
            rows.SequenceEqual([new FolderChild("A/B", true, Id: "one"), new FolderChild("A/B", true, Id: "two")]) && calls == 5,
            "Lost root, twins, slash or continuation");
        Check.Require((await api.Call("folder.children", request)).Status == ApiResult.Unrepresentable, "No receiver silently lost rows");
        rows.Clear();
        Check.Require(ApiExchange.Required<FolderCursor>(await List(request with { ParentId = "two" })) == new FolderCursor(null, null, "two") && rows.Count == 0,
            "Opening the second twin followed its name instead of its ID");
        foreach (var (failure, status, key) in new[] { ("denied", ApiResult.Refused, TextKey.FolderUnavailable),
            ("incomplete", ApiResult.Partial, TextKey.FolderListIncomplete), ("client", ApiResult.Failed, TextKey.GoogleConnectAgain),
            ("race", ApiResult.Stale, TextKey.AccountChangeStale), ("late", ApiResult.Partial, TextKey.FolderListIncomplete) }) {
            mode = failure; rows.Clear(); var result = await List(request);
            if (status == ApiResult.Partial) Check.Require(result.Reason?.StartsWith(mode == "late" ? nameof(HttpRequestException) : nameof(InventoryIncompleteException), StringComparison.Ordinal) == true,
                "Lost the cause of a partial listing: " + failure);
            Check.Require(result.Status == status && result.Refusal == key && result.Value == null && rows.Count == (mode switch { "race" => 2, "late" => 1, _ => 0 }),
                "A failed folder listing returned a choice or lost its reason: " + failure);
        }
        mode = "huge"; rows.Clear();
        Check.Require((await List(request)).Status == ApiResult.Unrepresentable && rows.Count == 0, "An oversized row reached the receiver");

        string Children(Dictionary<string,string> fields) {
            if (fields["q"].StartsWith("'two' ", StringComparison.Ordinal)) return """{"incompleteSearch":false,"files":[]}""";
            var next = fields.ContainsKey("pageToken");
            if (next && mode == "late") throw new HttpRequestException();
            var name = mode switch { "huge" => new string('x', PipeFrame.MaximumPayload), "late" => new string('x', PipeFrame.MaximumPayload / 2), _ => "A/B" };
            object Row(string child) => new { id = child, name, parents = new[] { "parent" }, mimeType = "application/vnd.google-apps.folder", trashed = false };
            if (next) return JsonSerializer.Serialize(new { incompleteSearch = mode == "incomplete", files = new[] { Row("two") } });
            return JsonSerializer.Serialize(new { incompleteSearch = false, files = mode == "late" ? new[] { Row("a"), Row("b") } : new[] { Row("one") }, nextPageToken = "next" });
        }
    }

    public static async Task Run()
    {
        await GoogleFolders();
        await UnusableFolder();
        await BlankName();
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pair = await f.AddPaused("Pair A");
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "Parent"));
        folder.CreateSubdirectory("Nested");
        File.WriteAllText(Path.Combine(folder.FullName, "LocalFile"), "");
        f.Cloud.User.Create("/Pair A/Parent/Nested/Grandchild", []);
        f.Cloud.User.Create("/Pair A/Parent/RemoteFile", []);
        var (api, commands, account) = f.Connected(f.Commands.Api);
        await NewFolder(api,f.Folder.FullName,account);
        f.Cloud.User.CreateFolder("/Elsewhere");
        var created=await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","Child"));
        Check.Require(created.IsOk() && ((JsonElement)created.Value!).GetString()=="/Elsewhere/Child", "Created path was not returned");
        f.Cloud.User.Create("/Elsewhere/Taken",[]);
        Check.Require((await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","Taken"))).Status==ApiResult.Conflict &&
            (await api.Call("folder.create",new CreateFolder(account,"/Elsewhere","../Bad"))).Status==ApiResult.Invalid, "Occupied or invalid child name accepted");
        // A client gets our own sentence with its key; a text of .NET is replaced.
        var ours=await api.Call("item.stat",new ItemStat(account,Path:"a/../b"));
        Check.Require(ours is {Status:ApiResult.Invalid,Refusal:TextKey.InvalidInventoryPath} && ours.Reason==Text.Get(TextKey.InvalidInventoryPath),$"A path that leaves its folder was refused as {ours}");
        try { ArgumentException.ThrowIfNullOrEmpty(""); }
        catch(ArgumentException e) { Check.Require(HostDispatch.Failed(e)==new ApiResult(ApiResult.Invalid,Reason:Text.Get(TextKey.RequestFailed),Refusal:TextKey.RequestFailed),$"A text of .NET reached the client: {HostDispatch.Failed(e)}"); }
        // A sentence with a place to fill in goes as text, because a key cannot carry the value.
        try { throw new ItemFailedException("Leaf",TextKey.DownloadRevisionMismatch,null); }
        catch(ItemFailedException e) {
            var answer=HostDispatch.Failed(e);
            var expected=new ApiResult(ApiResult.Failed,Reason:"Dropbox sent a different version of Leaf. Sync Shark didn't use it. If this is part of a sync, Sync Shark will retry automatically.");
            Check.Require(answer==expected,$"A failure that names its item was answered as {answer}");
        }
        // A failure that names its cause keeps it, for a request and for a listing.
        static async IAsyncEnumerable<RemotePage> Broken(Exception error) { await Task.Yield(); if(error.Message.Length!=0) throw error; yield break; }
        foreach(var (error,cause) in new (Exception,TextKey)[]{(new RemoteReadStoppedException(TextKey.AccountMoved,Text.Get(TextKey.AccountMoved)),TextKey.AccountMoved),
            (new SyncShark.Dropbox.DropboxCredentialUnavailableException("example"),TextKey.AccountMissing),(new IOException("text of Windows"),TextKey.RequestFailed)})
            foreach(var reply in new[]{HostDispatch.Failed(error),await AccountBrowser.Pages(Broken(error),_=>Task.CompletedTask,false,default)})
                Check.Require(reply is {Status:ApiResult.Failed,Reason:{} tag} && reply.Refusal==cause && !tag.Contains(error.Message),$"{error.GetType().Name} was answered as {reply}");
        var unconnected=await api.Call("item.move",new ItemMove("missing",[new(new("File","id:file"),new("Folder","id:folder"),"File")]));
        Check.Require(unconnected is {Status:ApiResult.Absent,Refusal:TextKey.AccountMissing} && unconnected.ShownReason()=="The Dropbox account is not connected.",$"A move in an account that is not connected answered {unconnected}");
        // An account that is disconnected while it is opened says the same.
        HostProviders leaving=null!;
        leaving=new(id=>{ leaving.Detach(id); return Task.FromResult<(IRemoteReader,IRemoteWriter,IAccountFiles?)>((null!,null!,null)); });
        try { await leaving.ProviderAsync("account",default); throw new InvalidOperationException("A disconnected account got a provider"); }
        catch(KeyNotFoundException e) { Check.Require(HostDispatch.Failed(e) is {Status:ApiResult.Absent,Refusal:TextKey.AccountMissing},$"An account that was disconnected meanwhile answered {HostDispatch.Failed(e)}"); }
        var invalidMove=await api.Call("item.delete",new ItemDelete(account,[new("Elsewhere/Taken","")]));
        Check.Require(invalidMove.Status==ApiResult.Invalid && (await api.Call("item.stat",new ItemStat(account,"Elsewhere","id:also"))).Status==ApiResult.Invalid &&
            (await api.Call("item.stat",new ItemStat("missing",Path:"Elsewhere"))).Status==ApiResult.Absent,"Files accepted missing identity, mixed addressing or unknown account");
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.CallFrame(method, input, instance), default);
        var hello = (HostInfo)(await Call("host.get", new {})).Value!;
        Task<ApiResult> Children(string side, string path) => Call("folder.children", new { pair = pair.Id, side, path }, hello.Instance);
        foreach(var args in new object[]{new {path=""},new {pair=pair.Id,account="account",side="remote",path=""},new {pair=pair.Id,side="remote",includeDeleted=false,path=""}})
            Check.Require((await Call("folder.children",args,hello.Instance)).Status==ApiResult.Invalid,"Ambiguous listing target accepted");
        Check.Require((await Call("item.search",new {account="missing",path="",query=" "},hello.Instance)).Status==ApiResult.Invalid,"Blank search accepted");
        Check.Require((await Call("item.thumbnails",new {account="missing",paths=Array.Empty<string>(),size=ThumbnailSize.List},hello.Instance)).Status==ApiResult.Invalid,"Empty thumbnail request accepted");
        Check.Require((await Call("item.thumbnails",new {account="missing",paths=new[]{"a.png"},size="Other"},hello.Instance)).Status==ApiResult.Invalid,"Unknown thumbnail size accepted");
        Check.Require((await Call("folder.children",new {account="missing",path=""},hello.Instance)).Status==ApiResult.Absent,"Unknown account browsable");
        await StrictAccountListing(commands,account);
        await Thumbnails(commands,account);
        await FileTypes(commands,account);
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
        using (LogFiles.OpenApp(f.Folder.FullName)) {
            var across = await api.Call("pair.setExclusion", new SetExclusion(pair.Id, [new(reappearedPath, FolderStateChange.PcOnly)], Preview:true));
            Check.Require(across is { Status: ApiResult.Invalid, Refusal: TextKey.RequestFailed } && across.ShownReason() == Text.Get(TextKey.RequestFailed) &&
                across.Reason == across.ShownReason() && f.Host.Store.Pairs.Find(pair.Id)!.Rules.Exclusions.SequenceEqual(saved.Rules.Exclusions) &&
                RunLogChecks.ProcessLines(f.Folder.FullName).Any(line => line.Contains("ArgumentException: Target", StringComparison.Ordinal)),
                $"An opposite choice exposed a field name or lost its cause: {across}");
        }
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
        await CliAnswerChecks.Served(server=>HostServer.DispatchAsync(server,api,default),async client=>{
            var wire=await ApiExchange.Send(client,"folder.children",new { pair=pair.Id,side=SetExclusion.Remote,path="Large" },hello.Instance,default);
            Check.Require(wire.Status==ApiResult.Unrepresentable,"Legacy clients must not receive a partial success");
            var typedLarge=await api.Call("folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large"));
            Check.Require(typedLarge.Status==wire.Status,"A typed in-process call and the pipe gave different outcomes for an oversized listing");
            var paged=await ApiExchange.Send(client,"folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large",true),hello.Instance,default);
            Check.Require(paged.IsOk() && paged.Value is FolderChild[] all && all.Length==names.Count && names.SetEquals(all.Select(row=>row.Name)),"Paged listing lost or repeated children");
            f.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),names.Count-1,1,FaultKind.ListingFailed));
            var interrupted=await ApiExchange.Send(client,"folder.children",new FolderChildren(pair.Id,SetExclusion.Remote,"Large",true),hello.Instance,default);
            Check.Require(interrupted.Status==ApiResult.Partial && interrupted.Value is FolderChild[] partial && partial.Length==names.Count && names.SetEquals(partial.Select(row=>row.Name)), "Interrupted listing lost delivered children or reported success");
            return true;
        },"the large folder was listed over the pipe");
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
    // Dropbox allows a name of only a tab or another blank character: the folder syncs, so it can be opened and left out as well.
    private static async Task BlankName()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var api = new HostApi(f.Host, f.Commands); var save = new FolderStatesSave(f.Host);
        foreach (var name in new[] { "\t", "\u0085" })
        {
            f.Cloud.User.Create("/Pair A/" + name + "/inner", []);
            var tree = await api.Call("folder.children", new FolderChildren(pair.Id, SetExclusion.Remote, name, true));
            Check.Require(tree.IsOk() && tree.Value is FolderChild[] rows && rows is [{ Name: "inner" }], $"A folder with the blank name U+{(int)name[0]:X4} did not open: {tree.Status}");
            await save.SaveFolders(f.Host.Store!.Pairs.Find(pair.Id)!, [new(name, FolderStateChange.NotSynced)], false, default);
            Check.Require(f.Host.Store.Pairs.Find(pair.Id)!.Rules.Exclusions.Any(rule => rule.Path == name), $"A folder with the blank name U+{(int)name[0]:X4} was not left out");
        }
    }
    // Dropbox has nothing at a respelled path, which reads like an empty folder: neither the tree nor the Save of a folder in it asks.
    private static async Task UnusableFolder()
    {
        const string unusable = "?:..";
        Loop.PairLoopChecks.Reader? reader = null;
        await using var f = new HostContractChecks.Fixture(cloud => reader ??= new(cloud)); await f.Start();
        var pair = await f.AddPaused("Pair A"); var save = new FolderStatesSave(f.Host);
        await save.SaveFolders(pair, [new(unusable, FolderStateChange.NotSynced)], false, default);
        PairDef Current() => f.Host.Store!.Pairs.Find(pair.Id)!;
        var prior = Current(); string? stopped = null;
        var tree = await new HostApi(f.Host, f.Commands).Call("folder.children", new FolderChildren(pair.Id, SetExclusion.Remote, unusable));
        try { await save.SaveFolders(prior, [new(unusable + "/child", FolderStateChange.Synced, null, FolderStateChange.Keep)], false, default); }
        catch (InvalidDataException e) { stopped = e.Message; }
        Check.Require(tree == new ApiResult(ApiResult.Invalid) && stopped == ApiResult.Invalid, $"The tree of an unusable folder answered {tree} and the Save ended with {stopped ?? "success"}");
        Check.Require(prior.Rules.Exclusions is [{ Path: unusable }] && Current().Rules.Exclusions.SequenceEqual(prior.Rules.Exclusions), "A refused Save changed the exclusions");
        Check.Require((reader?.Calls[nameof(IRemoteReader.ChildrenAsync)] ?? 0) == 0, "Dropbox was asked for a respelled path");
    }
    private static async Task Thumbnails(Commands commands, string account)
    {
        var fetched = new List<string>(); string? size = null;
        var images = new Dictionary<string,string>();
        using var http = new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire(async (request, ct) => {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var paths = body.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("path").GetString()!).ToArray();
            size = body.RootElement.GetProperty("entries")[0].GetProperty("size").GetString();
            fetched.AddRange(paths);
            return await Dropbox.DropboxProviderChecks.Json(JsonSerializer.Serialize(new {
                entries = paths.Select(path => new Dictionary<string,string> { [".tag"] = "success", ["thumbnail"] = images[path] }) }));
        }));
        await using var fixture = new HostContractChecks.Fixture(_ => Dropbox.DropboxProviderChecks.Provider(http)); await fixture.Start();
        var api = new HostApi(fixture.Host, commands);
        var input = new ItemThumbnails(account, ["a.png", "skip.txt", "b.png"], ThumbnailSize.List);
        async Task Read(Stream client, string first, string last, string status, int delivered) {
            fetched.Clear(); images["/a.png"] = first; images["/b.png"] = last;
            var rows = new List<Thumbnail>();
            var reply = await ApiExchange.Send(client, "item.thumbnails", input, api.instance, default, json => {
                rows.Add(json.Deserialize<Thumbnail>(ApiWire.Json)!); return Task.CompletedTask;
            });
            Thumbnail[] expected = [new("a.png",first), new("skip.txt",null), new("b.png",last)];
            Check.Require(reply.Status == status && reply.Value == null && rows.SequenceEqual(expected.Take(delivered)) &&
                fetched.SequenceEqual(["/a.png", "/b.png"]), "Thumbnail fetch count, frame order, null or terminal status changed");
        }
        await CliAnswerChecks.Served(server => HostServer.DispatchAsync(server, api, default), async client => {
            var half = new string('A', PipeFrame.MaximumPayload / 2);
            var oversized = new string('A', PipeFrame.MaximumPayload);
            await Read(client, "AQ==", "Ag==", ApiResult.Ok, input.Paths.Length);
            foreach (var (view, asked) in new[] { (ThumbnailSize.List, "w64h64"), (ThumbnailSize.Grid, "w256h256") })
                Check.Require((await api.Call("item.thumbnails", input with { Size = view }, default, _ => Task.CompletedTask)).IsOk() && size == asked, $"The size {view} was asked for as {size}");
            await Read(client, half, half, ApiResult.Ok, input.Paths.Length);
            await Read(client, oversized, half, ApiResult.Refused, 0);
            await Read(client, half, oversized, ApiResult.Refused, input.Paths.Length - 1);
            fetched.Clear();
            Check.Require((await api.Call("item.thumbnails", input with { Paths = [" "] })).Status == ApiResult.Invalid, "Blank thumbnail path accepted");
            try { await api.Call("item.thumbnails", input, new CancellationToken(true)); throw new InvalidDataException("Cancelled thumbnail request dispatched"); }
            catch (OperationCanceledException) { }
            Check.Require(fetched.Count == 0, "Invalid or cancelled thumbnail request reached the provider");
            return true;
        }, "the thumbnails were read over the pipe");
    }
    // Each row says what Dropbox makes of its file, for every type in the lists; one listing stays one request.
    private static async Task FileTypes(Commands commands,string account) {
        using var types=EmbeddedJson.Load(typeof(SyncShark.Dropbox.FileThumbnail).Assembly,ResourceNames.FileThumbnails);
        static string[] Words(IEnumerable<JsonElement> list) => [..list.Select(e=>e.GetString()!)];
        var pictures=Words(types.RootElement.GetProperty("extensions").EnumerateArray());
        var previews=Words(types.RootElement.GetProperty(nameof(SyncShark.Dropbox.FilePreview)).EnumerateObject().SelectMany(kind=>kind.Value.EnumerateArray()));
        string[] files=[..pictures.Concat(previews).SelectMany(type=>new[]{"lower"+type,"UPPER"+type.ToUpperInvariant()}),"sheet.xlsx","none"];
        object Entry(string tag,string name) => new Dictionary<string,object> { [".tag"]=tag,["id"]="id:"+name,["path_display"]="/"+name,["rev"]="1",["size"]=1,["client_modified"]="2000-01-01T00:00:00Z" };
        int calls=0;
        using var http=new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_,_)=> {
            calls++;
            return Dropbox.DropboxProviderChecks.Json(JsonSerializer.Serialize(new { entries=files.Select(name=>Entry("file",name))
                .Concat([Entry("folder","Folder.pdf"),Entry("folder","Folder.png"),Entry("deleted","Gone.pdf"),Entry("deleted","Gone.png")]),cursor="end",has_more=false }));
        }));
        await using var fixture=new HostContractChecks.Fixture(_=>Dropbox.DropboxProviderChecks.Provider(http)); await fixture.Start();
        var rows=new List<JsonElement>();
        var request = new FolderChildren(null,null,"",Paged:true,Account:account,IncludeDeleted:true);
        var reply=await new HostApi(fixture.Host,commands).Call("folder.children",request,default,
            page=>{ rows.AddRange(page.EnumerateArray().Select(row=>row.Clone())); return Task.CompletedTask; });
        Check.Require(reply.IsOk() && rows.Count==files.Length+4 && calls==1 && pictures.Length>0 && previews.Length>0,$"The listing answered {reply.Status} with {rows.Count} rows after {calls} requests");
        Check.Require(!JsonSerializer.SerializeToElement(request, ApiWire.Json).TryGetProperty("parentId", out _) &&
            reply.Value is JsonElement cursor && !cursor.TryGetProperty("parentId", out _), "Dropbox listing sent a Drive parent");
        foreach(var row in rows) {
            var name=row.GetProperty("name").GetString()!;
            bool Marked(string mark) => row.TryGetProperty(mark,out var value) && value.GetBoolean();
            bool Listed(string[] list) => files.Contains(name) && list.Contains(Path.GetExtension(name).ToLowerInvariant());
            Check.Require(Marked("preview")==Listed(previews) && Marked("thumbnail")==Listed(pictures),$"{name} was marked wrongly: {row}");
        }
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
