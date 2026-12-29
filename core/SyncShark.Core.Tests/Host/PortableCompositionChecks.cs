using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

// An app builds a fresh attached host and its API in process from the portable constructors and the shared provider factory.
internal static class PortableCompositionChecks
{
    internal sealed class NoSignIn : SignIn.IAuthorizer
    {
        public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct) => throw new NotSupportedException();
    }

    public static Task Run() => Check.All(
        new(nameof(Compose), Compose),
        new(nameof(ConnectRequests), ConnectRequests),
        new(nameof(RetainedAccountOnUiThread), RetainedAccountOnUiThread),
        new(nameof(RetainedAccountBrowseReturnsAtOnce), RetainedAccountBrowseReturnsAtOnce),
        new(nameof(ColdStartAsksOnce), ColdStartAsksOnce),
        new(nameof(ColdStartTokenAge), ColdStartTokenAge),
        new(nameof(ColdStartRefusals), ColdStartRefusals),
        new(nameof(OpenedDuringSignOut), OpenedDuringSignOut),
        new("folder changes: longpoll reset", () => FolderChangesResetIsStale(longpoll: true)),
        new("folder changes: continue reset", () => FolderChangesResetIsStale(longpoll: false)));

    private static async Task ConnectRequests()
    {
        await using var fixture = new HostContractChecks.Fixture();
        await fixture.Start();
        var calls = 0;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            calls++;
            return ConnectedAccount(request);
        }));
        var root = fixture.Folder.FullName;
        var credentials = new CredentialStoreChecks.Vault().Store();
        var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials,
            new SignInChecks.FakeAuthorizer("fixture-account"));
        var api = new HostApi(fixture.Host, commands);
        const string method = "account.connect", google = Connections.GoogleService;
        var id = Connections.CreateGoogleId("fixture-one");
        var file = Path.Combine(root, "client.json");
        foreach (var bad in new ConnectAccount[] { new("other"), new(ClientFile:file), new("dropbox",Account:id),
            new(google), new(google,file,id), new(google,"relative"), new(google,@"\\server\share\client.json"),
            new(google,@"\\.\NUL"), new(google,Account:Connections.CreateConnectionId("fixture-one")) })
            Check.Require((await api.Call(method,bad)).Status == ApiResult.Invalid, "invalid connection accepted");
        Check.Require(await api.Call(method,new ConnectAccount(google,file)) is { Status: ApiResult.Invalid, Refusal: TextKey.GoogleClientInvalid } &&
            (await api.Call(method,new ConnectAccount(google,Account:id))).Status == ApiResult.Invalid, "missing file or unknown reconnect accepted");
        Check.Require(calls == 0 && commands.Connections.Read(root).Count == 0 && credentials.ObserveGoogle(id) == null,
            "refused connection had effects");
        foreach (var request in new object[] { new Empty(), new ConnectAccount(""), new ConnectAccount("dropbox") })
        {
            var reply = await api.Call(method, request);
            Check.Require(reply.IsOk() && reply.Value is JsonElement json && json.Deserialize<AccountId>(ApiWire.Json)?.Id ==
                Connections.CreateConnectionId("fixture-account"), "default service or account reply changed");
        }
    }

    // Dropbox's replies for one connected account: its token, then its name and roots.
    private static Task<HttpResponseMessage> ConnectedAccount(HttpRequestMessage request) => DropboxProviderChecks.Json(request.RequestUri == Routes.Endpoint("oauth2/token")
        ? JsonSerializer.Serialize(new { access_token = "fixture-access", refresh_token = "fixture-refresh", scope = string.Join(' ', SignIn.RequiredScopes), account_id = "fixture-account" })
        : JsonSerializer.Serialize(new { account_id = "fixture-account", name = new { display_name = "Pair A account" }, root_info = new { root_namespace_id = "root", home_namespace_id = "home" } }));

    // A folder and commands without an account; Dropbox answers as given.
    private static async Task WithCommands(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply, Func<string, Commands, CredentialStore, Task> check, TimeProvider? clock = null)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => reply(request)));
            var root = temp.FullName;
            await check(root, new(root, DropboxProviderChecks.BoundApi(http, clock ?? TimeProvider.System), credentials, new NoSignIn()), credentials);
        }
        finally { temp.Delete(true); }
    }

    // One connected account that an app has not used since its restart.
    private static Task WithRetainedAccount(Func<HttpRequestMessage, Task<HttpResponseMessage>> reply, Func<string, Commands, string, Task> check, TimeProvider? clock = null) =>
        WithCommands(reply, (root, commands, credentials) =>
        {
            var id = Connections.CreateConnectionId("fixture-account");
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            return check(root, commands, id);
        }, clock);

    private static Task Compose() => WithCommands(_ => throw new InvalidOperationException("Building a provider must not call Dropbox"), async (root, commands, credentials) =>
    {
        var host = new SyncShark.Host.Host(id => commands.ProviderFor(id, default), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
        var api = new HostApi(host, commands);
        // The typed call carries this API's own instance and answers with the wire-shaped reply a pipe client decodes.
        var hello = await api.Call("host.get", new Empty());
        Check.Require(hello.IsOk() && hello.Value is JsonElement info && info.Deserialize<HostInfo>(ApiWire.Json)?.Version == ApiWire.Version,
            "The in-process typed call did not return the pipe client's host.get reply");
        Check.Require((await api.Call("pair.get", new PairId("missing"))).Status == ApiResult.NotReady,
            "The in-process typed call was not treated as a call to this host instance");
        var id = Connections.CreateConnectionId("fixture-account");
        try { await host.Providers.ProviderAsync(id,default); throw new InvalidOperationException("An unconnected account got a provider"); }
        catch (DropboxCredentialUnavailableException) { }
        commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
        commands.Verified[id] = ("fixture-account", "root", "home");
        var (reader, writer, files) = await host.Providers.ProviderAsync(id,default);
        Check.Require(reader is DropboxProvider && ReferenceEquals(reader, writer) && ReferenceEquals(reader, files) && ReferenceEquals((await host.Providers.ProviderAsync(id,default)).Reader, reader),
            "The shared factory did not give one Dropbox provider per connection");
        host.Attach(null, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => { });
        await HostWaits.Comes("the host stopped", host.StopAsync(default));
    });

    private static HttpResponseMessage Paused() => new(System.Net.HttpStatusCode.TooManyRequests) {
        Content = new StringContent("{}"), Headers = { RetryAfter = new(TimeSpan.FromHours(1)) }
    };

    internal static async Task OtherAccountDuringPause()
    {
        var directory = Directory.CreateTempSubdirectory(); using var cancel = new CancellationTokenSource();
        try {
            var root = directory.FullName; var credentials = new CredentialStoreChecks.Vault().Store();
            var a = Connections.CreateConnectionId("first"); var b = Connections.CreateConnectionId("second");
            int calls = 0;
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, ct) => {
                Interlocked.Increment(ref calls);
                if (request.RequestUri == Routes.Endpoint("oauth2/token")) {
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    var owner = form.Contains("refresh_token=first", StringComparison.Ordinal) ? "first" : "second";
                    return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = owner }));
                }
                var bearer = request.Headers.Authorization!.Parameter;
                if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount))
                    return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id=bearer, root_info=new {root_namespace_id="root",home_namespace_id="home"} }));
                if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetMetadata))
                    return await DropboxProviderChecks.Json("""{".tag":"folder","id":"id:selected","path_display":"/Folder"}""");
                Check.Require(request.RequestUri == Routes.Endpoint(DropboxProtocol.GetSpaceUsage), "unexpected send");
                return bearer == "first" ? Paused() : await DropboxProviderChecks.Json("""{"used":1}""");
            }));
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http,new FakeTimeProvider()), credentials, new NoSignIn());
            commands.Connections.SetConnected(root,ref root,a,true); credentials.Save(a,"first");
            commands.Connections.SetConnected(root,ref root,b,true); credentials.Save(b,"second");
            var building = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new SyncShark.Host.Host(id => { if (id == a) building.SetResult(); return commands.ProviderFor(id,cancel.Token); },new PortableNames(),(_,_)=>throw new NotSupportedException()) { PublishTopology = _ => { } };
            commands.Verified[b] = ("second","root","home"); await host.Providers.ProviderAsync(b,cancel.Token);
            commands.Verified[a] = ("first","root","home"); var reader = (await commands.ProviderFor(a,cancel.Token)).Reader; commands.Verified.TryRemove(a,out _);
            await commands.Accounts(cancel.Token,a);
            var heldData = reader.ReadOneAsync("/Folder",cancel.Token);
            var heldList = commands.Accounts(cancel.Token,a); var heldBrowse = host.Providers.ProviderAsync(a,cancel.Token);
            try {
                await HostWaits.Comes("the paused account's provider was built",building.Task,heldBrowse);
                var list = commands.Accounts(cancel.Token,b);
                var browse = Task.Run(async () => await (await host.Providers.ProviderAsync(b,cancel.Token)).Reader.ReadOneAsync("/Folder",cancel.Token));
                await HostWaits.Comes("the other account was listed and browsed during the pause",Task.WhenAll(list,browse));
                Check.Require(((AccountInfo[])list.Result.Value!).Single().UsedBytes == 1 && browse.Result.Facts?.Id == "id:selected" &&
                    !heldData.IsCompleted && !heldList.IsCompleted && !heldBrowse.IsCompleted && calls == 9, "one account's pause changed another account's work");
            } finally {
                cancel.Cancel(); try { await HostWaits.Comes("the paused calls ended",Task.WhenAll(heldList,heldBrowse,heldData)); throw new InvalidDataException("linked waits ignored cancellation"); } catch (OperationCanceledException) { }
            }
        } finally { directory.Delete(true); }
    }

    internal static Task LegacyPauseBeforeIdentity() => LegacyPause(false);
    internal static Task LegacyPauseDuringConnect() => LegacyPause(true);
    private static async Task LegacyPause(bool connect)
    {
        var directory = Directory.CreateTempSubdirectory(); using var stop = new CancellationTokenSource();
        try {
            var root = directory.FullName; var vault = new CredentialStoreChecks.Vault(); var credentials = vault.Store();
            var a = Connections.CreateConnectionId("first"); int probes=0, own=0; bool pauseQuota=false, removedBeforeProbe=false;
            var clock = new FakeTimeProvider();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request,ct) => {
                if (request.RequestUri == Routes.Endpoint("oauth2/token")) {
                    var form = await request.Content!.ReadAsStringAsync(ct);
                    if (form.Contains("refresh_token=second", StringComparison.Ordinal)) {
                        if (++probes == 2) removedBeforeProbe = credentials.ReadOwn(a) == null;
                        return Paused();
                    }
                    own++; return await DropboxProviderChecks.Json("""{"access_token":"first"}""");
                }
                if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount))
                    return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id=request.Headers.Authorization!.Parameter == "fixture-access" ? "third" : "first",root_info=new {root_namespace_id="root",home_namespace_id="home"} }));
                Check.Require(request.RequestUri == Routes.Endpoint(DropboxProtocol.GetSpaceUsage),"unexpected send");
                return pauseQuota ? Paused() : await DropboxProviderChecks.Json("{}");
            }));
            var commands = new Commands(root,DropboxProviderChecks.BoundApi(http,clock),credentials,new SignInChecks.FakeAuthorizer("third"));
            commands.Connections.SetConnected(root,ref root,a,true); vault.Put(CredentialStore.RegisteredTarget,"second");
            await commands.Accounts(stop.Token,a); // Only the fixed, unproven credential exists.
            credentials.Save(a,"first");
            var known = commands.Accounts(stop.Token,a);
            Check.Require(!known.IsCompleted && own == 0 && probes == 1 && clock.AdvanceToNextTimer(),"legacy proof did not pause its named account");
            Check.Require(((AccountInfo[])(await HostWaits.Comes("the paused account was read after its pause",known)).Value!).Single().Verified == true && own == 1,"named refresh did not resume");
            pauseQuota = true; await commands.Accounts(stop.Token,a);
            var host = new SyncShark.Host.Host(id=>commands.ProviderFor(id,stop.Token),new PortableNames(),(_,_)=>throw new NotSupportedException()) { PublishTopology = _ => { } };
            host.Attach(null,null,Path.Combine(root,"store.db"),Path.Combine(root,"logs"),()=>{}); await host.StartAsync(default);
            try {
                var disconnect = commands.Disconnect(host,new(a),stop.Token);
                Check.Require(!commands.Connections.Read(root).Contains(a) && !disconnect.IsCompleted && probes == 1,
                    "disconnect did not remove the account before its paused legacy probe");
                if (connect) Check.Require((await HostWaits.Comes("a new sign-in ended during another account's pause",commands.Connect(host,stop.Token))).IsOk() && probes == 1,
                    "a new grant waited for another credential's Retry-After");
                Check.Require(clock.AdvanceToNextTimer() && (await HostWaits.Comes("the disconnect ended after its pause",disconnect)).IsOk() && probes == 2 && removedBeforeProbe &&
                    credentials.ReadOwn(a) == null && credentials.ReadLegacy() == "second", "disconnect lost the quota pause or changed unproven credential custody");
            } finally { stop.Cancel(); await HostWaits.Comes("the host stopped",host.StopAsync(default)); }
        } finally { stop.Cancel(); directory.Delete(true); }
    }

    internal static async Task PauseDuringVerification()
    {
        var directory = Directory.CreateTempSubdirectory(); using var lifetime = new CancellationTokenSource();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); var clock = new FakeTimeProvider();
        try {
            var root = directory.FullName; var id = Connections.CreateConnectionId("first"); var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((req,_) => req.RequestUri == Routes.Endpoint("oauth2/token")
                ? DropboxProviderChecks.Json("""{"access_token":"first"}""") : req.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount)
                ? DropboxProviderChecks.Json("""{"account_id":"first","root_info":{"root_namespace_id":"root","home_namespace_id":"home"}}""") : Task.FromResult(Paused())));
            var commands = new Commands(root,DropboxProviderChecks.BoundApi(http,clock),credentials,new NoSignIn());
            commands.Connections.SetConnected(root,ref root,id,true); credentials.Save(id,"first"); await commands.Accounts(default,id);
            var host = new SyncShark.Host.Host(account => { ready.TrySetResult(true); return commands.ProviderFor(account,lifetime.Token); },new PortableNames(),
                (volume,observed)=>new SyncShark.Core.LocalFeed.VolumeFeed(volume,observed,new Loop.RepairChecks.Log())) { PublishTopology = _ => { } };
            var path = Path.Combine(root,"fixture.db"); var db = await Db.OpenAsync(path,default);
            host.Attach(db,null,path,Path.Combine(root,"logs"),()=>{}); await host.StartAsync(default);
            try {
                var first = new PairDef(ResourceNames.NewId(),"First",directory.CreateSubdirectory("local").FullName,"/",DropboxProtocol.ProviderId,id,new([],[],Paused:true),null,null);
                first = first with { Roots=LocalFeed.LocalWalkChecks.Pair(first.LocalRoot).Roots };
                var second = first with { Id=ResourceNames.NewId(),ConnectionId=Connections.CreateConnectionId("second"),LocalRoot=directory.CreateSubdirectory("other").FullName,Roots=null };
                await db.Pairs.AddAsync(first,default); await db.Pairs.AddAsync(second,default);
                var api = new HostApi(host,commands);
                if (LocalFeed.PlaceholdersChecks.RegistrationAvailable(first.LocalRoot,nameof(PauseDuringVerification))) {
                    Directory.CreateDirectory(Path.Combine(first.LocalRoot,"Folder"));
                    SyncShark.Core.LocalFeed.CloudFiles.Register(first);
                    try {
                        var pin = api.Call("item.pin",new Pin(first.Id,"Folder",true));
                        var repair = api.Call("pair.repair",new RepairPair(second.Id));
                        await HostWaits.Comes("the pin and the refused Repair were answered",Task.WhenAll(pin,repair));
                        Check.Require(pin.Result.IsOk() && repair.Result.Status == ApiResult.Refused && !ready.Task.IsCompleted && clock.GetTimestamp()==0,
                            $"pin={pin.Result}, repair={repair.Result}, provider={ready.Task.Status}, clock={clock.GetTimestamp()}");
                    } finally { if (ready.Task.IsCompleted) lifetime.Cancel(); SyncShark.Core.LocalFeed.CloudFiles.Unregister(first.Id); }
                }
                await api.Call("pair.setPaused",new SetPaused(false,first.Id)); await HostWaits.FromPair(host,first.Id,"the resumed pair asked for its provider",ready.Task);
                var pause = api.Call("pair.setPaused",new SetPaused(true,first.Id));
                Check.Require((await HostWaits.Comes("the pair was paused while its account was verified",pause)).IsOk() &&
                    (await api.Call("pair.repair",new RepairPair(second.Id))).Status == ApiResult.Refused && clock.GetTimestamp() == 0,
                    "draining one pair held another account's repair until the provider floor expired");
            } finally { lifetime.Cancel(); await HostWaits.Comes("the host stopped",host.StopAsync(default)); }
        } finally { directory.Delete(true); }
    }

    // Dropbox's cursor reset, on the longpoll or on the continue after it, answers Stale so the Files page lists the folder again.
    private static Task FolderChangesResetIsStale(bool longpoll)
    {
        static Task<HttpResponseMessage> Reset() => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
            { Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string,object> { ["error_summary"] = "reset/", ["error"] = new Dictionary<string,string> { [".tag"] = "reset" } })) });
        return WithRetainedAccount(request => Routes.NameOf(request.RequestUri) switch
        {
            DropboxProtocol.ListFolderLongpoll => longpoll ? Reset() : DropboxProviderChecks.Json("{\"changes\":true}"),
            DropboxProtocol.ListFolderContinue => Reset(),
            _ => ConnectedAccount(request)
        }, async (root, commands, id) =>
        {
            var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
            await using var store = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
            host.Attach(store, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => { });
            await host.StartAsync(default);
            var reply = await new HostApi(host, commands).Call("folder.changes", new FolderChanges(id, "fixture-cursor"));
            await HostWaits.Comes("the host stopped", host.StopAsync(default));
            Check.Require(reply.Status == ApiResult.Stale, $"A cursor reset on the {(longpoll ? "longpoll" : "continue")} answered {reply.Status}, not Stale");
        });
    }

    // A UI thread blocked in the call never runs what is posted to it.
    private sealed class BlockedOwnerContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    // Makes a call on such a thread and gives what the call returned to it.
    private static Task<T> OnBlockedThread<T>(Func<T> call)
    {
        var returned = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => {
            SynchronizationContext.SetSynchronizationContext(new BlockedOwnerContext());
            try { returned.SetResult(call()); } catch (Exception e) { returned.SetException(e); }
        }) { IsBackground = true }.Start();
        return returned.Task;
    }

    // After a restart the account is retained but not yet verified; an app may ask for its provider from a UI thread.
    private static Task RetainedAccountOnUiThread() => WithRetainedAccount(async request => { await Task.Yield(); return await ConnectedAccount(request); }, async (_, commands, id) =>
    {
        var built = OnBlockedThread(() => commands.ProviderFor(id, default).GetAwaiter().GetResult().Reader);
        Check.Require(await HostWaits.Comes("a retained account was verified without the caller's context", built) is DropboxProvider, "A retained account did not get a Dropbox provider");
    });

    // Dropbox for one retained account: it numbers its tokens and keeps the token of each folder read.
    private sealed class CountedAccount
    {
        internal readonly SignInChecks.SetClock Clock = new();
        internal readonly List<string?> Reads = [];
        internal int Tokens, Accounts;
        internal TimeSpan AccountRead;
        internal string Root = "root";
        internal bool Refuse;

        internal Task<HttpResponseMessage> Reply(HttpRequestMessage request)
        {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "token-" + ++Tokens,
                    expires_in = (int)TimeSpan.FromMinutes(50 + SettingsParser.Load().TokenRefreshMarginMinutes).TotalSeconds }));
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.GetCurrentAccount)
            {
                Accounts++;
                Clock.Now += AccountRead;
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = "fixture-account", name = new { display_name = "Pair A account" }, root_info = new { root_namespace_id = Root, home_namespace_id = "home" } }));
            }
            Reads.Add(request.Headers.Authorization?.Parameter);
            return Refuse ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)) : DropboxProviderChecks.Json(DropboxProviderChecks.FolderReply);
        }
    }

    // The first use after a restart asks for one token and one account read, also for two callers, and saves the account's name.
    private static Task ColdStartAsksOnce()
    {
        var dropbox = new CountedAccount();
        return WithRetainedAccount(dropbox.Reply, async (root, commands, id) =>
        {
            var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
            var callers = await Task.WhenAll(host.Providers.ProviderAsync(id, default), host.Providers.ProviderAsync(id, default));
            Check.Require(ReferenceEquals(callers[0].Reader, callers[1].Reader), "Two callers at once got two providers");
            Check.Require(commands.Connections.ReadAccounts(root)[id] == "Pair A account", "The first use did not save the account's name");
            foreach (var caller in callers) await caller.Reader.ReadOneAsync("/File", default);
            Check.Require((dropbox.Tokens, dropbox.Accounts) == (1, 1) && dropbox.Reads.SequenceEqual(["token-1", "token-1"]),
                $"The first use took {dropbox.Tokens} tokens and {dropbox.Accounts} account reads; the reads carried {string.Join(", ", dropbox.Reads)}");
        }, dropbox.Clock);
    }

    // The first token's life runs from its receipt: the account read that follows uses some of it.
    private static Task ColdStartTokenAge()
    {
        var dropbox = new CountedAccount { AccountRead = TimeSpan.FromMinutes(20) };
        return WithRetainedAccount(dropbox.Reply, async (_, commands, id) =>
        {
            var received = dropbox.Clock.Now;
            var reader = (await commands.ProviderFor(id, default)).Reader;
            foreach (var (minutes, tokens) in new[] { (49, 1), (50, 2) })
            {
                dropbox.Clock.Now = received + TimeSpan.FromMinutes(minutes);
                await reader.ReadOneAsync("/File", default);
                Check.Require(dropbox.Tokens == tokens, $"{dropbox.Tokens} tokens at minute {minutes}, not {tokens}");
            }
        }, dropbox.Clock);
    }

    // A token that Dropbox refuses is not used again, and the next one must open the same root as the first.
    private static Task ColdStartRefusals()
    {
        var dropbox = new CountedAccount();
        return WithRetainedAccount(dropbox.Reply, async (_, commands, id) =>
        {
            var reader = (await commands.ProviderFor(id, default)).Reader;
            async Task Refused()
            {
                dropbox.Refuse = true;
                try { await reader.ReadOneAsync("/File", default); throw new InvalidDataException("A refused token read a folder"); }
                catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Unauthorized) { dropbox.Refuse = false; }
            }
            await Refused();
            await reader.ReadOneAsync("/File", default);
            Check.Require(dropbox.Reads.Count == 2 && dropbox.Reads[0] != dropbox.Reads[1], "A refused token was used again");
            await Refused();
            dropbox.Root = "other";
            try { await reader.ReadOneAsync("/File", default); throw new InvalidDataException("Another root was accepted"); }
            catch (RemoteReadStoppedException e) when (e.Message == Text.Get(TextKey.AccountMoved)) { }
            Check.Require(dropbox.Reads.Count == 3, "A token of another root was used");
        }, dropbox.Clock);
    }

    // An account first opened while it is being signed out, after its pairs ended and before it is removed, keeps no provider.
    private static async Task OpenedDuringSignOut()
    {
        var dropbox = new CountedAccount();
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await WithRetainedAccount(async request =>
            {
                if (Routes.NameOf(request.RequestUri) == DropboxProtocol.GetCurrentAccount) { verifying.TrySetResult(); await release.Task; }
                return await dropbox.Reply(request);
            }, async (root, retained, id) =>
            {
                // The sign-out first reads the credential between the end of the account's pairs and its removal.
                Action? atCredential = null;
                var saved = new Dictionary<string, (string Value, long Stamp)> { [CredentialStore.AccountTarget(id)] = ("fixture-refresh", 1) };
                var credentials = new CredentialStore(key => { Interlocked.Exchange(ref atCredential, null)?.Invoke(); return saved.TryGetValue(key, out var entry) ? entry : null; },
                    (_, _) => throw new NotSupportedException(), key => saved.Remove(key));
                var commands = new Commands(root, retained.Api, credentials, new NoSignIn());
                var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { }, EligibleRoot = (_, _) => false };
                await using var store = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
                var pair = new PairDef(ResourceNames.NewId(), "Pair A", Directory.CreateDirectory(Path.Combine(root, "local")).FullName, "/", DropboxProtocol.ProviderId, id, new([], [], Paused: true), null, null);
                await store.Pairs.AddAsync(pair, default);
                host.Attach(store, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => { });
                await host.StartAsync(default);
                async Task<TextKey?> Use()
                {
                    try { await (await host.RootReader(pair, default)).ReadOneAsync("/File", default); return null; }
                    catch (Exception e) when (e is KeyNotFoundException or RemoteReadStoppedException) { return HostDispatch.Failed(e).Refusal; }
                }
                Task<TextKey?>? opening = null;
                atCredential = () =>
                {
                    opening = Use();
                    HostWaits.Comes("the account's first open passed its membership check", verifying.Task, opening).GetAwaiter().GetResult();
                };
                Check.Require((await commands.Disconnect(host, new(id), default)).IsOk() && commands.Connections.Read(root).Count == 0 && opening is { IsCompleted: false },
                    "The account was not signed out while its first open was held");
                release.SetResult();
                var opened = await HostWaits.Comes("the held open ended", opening!);
                dropbox.Reads.Clear();
                var later = await Use();
                Check.Require((opened, later) == (TextKey.AccountMissing, TextKey.AccountMissing) && (dropbox.Tokens, dropbox.Accounts, dropbox.Reads.Count) == (1, 1, 0),
                    $"After the sign-out the held open gave {opened?.ToString() ?? "a provider"} and a later use {later?.ToString() ?? "a provider"}, which sent {string.Join(", ", dropbox.Reads)}");
                await HostWaits.Comes("the host stopped", host.StopAsync(default));
            }, dropbox.Clock);
        }
        finally { release.TrySetResult(); }
    }

    // After a restart an app's first browse must hand its UI thread a task while the retained account is still being verified.
    private static async Task RetainedAccountBrowseReturnsAtOnce()
    {
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await WithRetainedAccount(async request => { await verifying.Task; return await ConnectedAccount(request); }, async (root, commands, id) =>
            {
                var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException()) { PublishTopology = _ => { } };
                await using var store = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
                bool intakeStopped = false;
                host.Attach(store, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => intakeStopped = true);
                await host.StartAsync(default);
                var api = new HostApi(host, commands);
                try { await api.Call("host.stop", new Empty(), new CancellationToken(true)); throw new InvalidOperationException("A cancelled typed call returned a reply"); }
                catch (OperationCanceledException) { }
                Check.Require(!intakeStopped, "A cancelled typed call still reached the host");
                var call = await HostWaits.Comes("an in-process browse returned to its caller", OnBlockedThread(() => api.Call("item.search", new ItemSearch(id, "", "a"))));
                Check.Require(!call.IsCompleted, "The browse finished before its account was verified");
                verifying.SetResult();
                await HostWaits.Comes("the browse finished after its account was verified", call);
                await HostWaits.Comes("the host stopped", host.StopAsync(default));
            });
        }
        finally { verifying.TrySetResult(); }
    }
}
