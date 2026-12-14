using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

// An app builds a fresh attached host and its API in process from the portable constructors and the shared provider factory.
internal static class PortableCompositionChecks
{
    private sealed class NoSignIn : SignIn.IAuthorizer
    {
        public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct) => throw new NotSupportedException();
    }

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) => throw new InvalidOperationException("Building a provider must not call Dropbox")));
            var root = temp.FullName;
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new NoSignIn());
            var host = new SyncShark.Host.Host(id => commands.ProviderFor(id, default), new PortableNames(), (_, _) => throw new NotSupportedException());
            var api = new HostApi(host, commands);
            // The typed call carries this API's own instance and answers with the wire-shaped reply a pipe client decodes.
            var hello = await api.Call("host.get", new Empty());
            Check.Require(hello.IsOk() && hello.Value is JsonElement info && info.Deserialize<HostInfo>(ApiWire.Json)?.Version == ApiWire.Version,
                "The in-process typed call did not return the pipe client's host.get reply");
            Check.Require((await api.Call("pair.get", new PairId("missing"))).Status == ApiResult.NotReady,
                "The in-process typed call was not treated as a call to this host instance");
            var id = Connections.CreateConnectionId("fixture-account");
            try { host.Providers.Provider(id,default); throw new InvalidOperationException("An unconnected account got a provider"); }
            catch (DropboxCredentialUnavailableException) { }
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            commands.Verified[id] = ("fixture-account", "root", "home");
            var (reader, writer, files) = host.Providers.Provider(id,default);
            Check.Require(reader is DropboxProvider && ReferenceEquals(reader, writer) && ReferenceEquals(reader, files) && ReferenceEquals(host.Providers.Provider(id,default).Reader, reader),
                "The shared factory did not give one Dropbox provider per connection");
            host.Attach(null, null, Path.Combine(temp.FullName, "store.db"), Path.Combine(temp.FullName, "logs"), () => { });
            await host.StopAsync(default);
        }
        finally { temp.Delete(true); }
        await RetainedAccountOnUiThread();
        await RetainedAccountBrowseReturnsAtOnce();
        await FolderChangesResetIsStale(longpoll: true);
        await FolderChangesResetIsStale(longpoll: false);
    }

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
            var host = new SyncShark.Host.Host(id => { if (id == a) building.SetResult(); return commands.ProviderFor(id,cancel.Token); },new PortableNames(),(_,_)=>throw new NotSupportedException());
            commands.Verified[b] = ("second","root","home"); host.Providers.Provider(b,cancel.Token);
            commands.Verified[a] = ("first","root","home"); var reader = commands.ProviderFor(a,cancel.Token).Reader; commands.Verified.TryRemove(a,out _);
            await commands.Accounts(cancel.Token,a);
            var heldData = reader.ReadOneAsync("/Folder",cancel.Token);
            var heldList = commands.Accounts(cancel.Token,a); var heldBrowse = Task.Run(() => host.Providers.Provider(a,cancel.Token));
            try {
                await building.Task;
                var list = commands.Accounts(cancel.Token,b);
                var browse = Task.Run(() => host.Providers.Provider(b,cancel.Token).Reader.ReadOneAsync("/Folder",cancel.Token));
                await Task.WhenAll(list,browse).WaitAsync(TimeSpan.FromSeconds(5));
                Check.Require(((AccountInfo[])list.Result.Value!).Single().UsedBytes == 1 && browse.Result.Facts?.Id == "id:selected" &&
                    !heldData.IsCompleted && !heldList.IsCompleted && !heldBrowse.IsCompleted && calls == 9, "one account's pause changed another account's work");
            } finally {
                cancel.Cancel(); try { await Task.WhenAll(heldList,heldBrowse,heldData); throw new InvalidDataException("linked waits ignored cancellation"); } catch (OperationCanceledException) { }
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
            Check.Require(((AccountInfo[])(await known).Value!).Single().Verified == true && own == 1,"named refresh did not resume");
            pauseQuota = true; await commands.Accounts(stop.Token,a);
            var host = new SyncShark.Host.Host(id=>commands.ProviderFor(id,stop.Token),new PortableNames(),(_,_)=>throw new NotSupportedException()) { PublishTopology = _ => { } };
            host.Attach(null,null,Path.Combine(root,"store.db"),Path.Combine(root,"logs"),()=>{}); await host.StartAsync(default);
            try {
                var disconnect = commands.Disconnect(host,a,stop.Token);
                Check.Require(!commands.Connections.Read(root).Contains(a) && !disconnect.IsCompleted && probes == 1,
                    "disconnect did not remove the account before its paused legacy probe");
                if (connect) Check.Require((await commands.Connect(host,stop.Token).WaitAsync(TimeSpan.FromSeconds(5))).IsOk() && probes == 1,
                    "a new grant waited for another credential's Retry-After");
                Check.Require(clock.AdvanceToNextTimer() && await disconnect.WaitAsync(TimeSpan.FromSeconds(5)) == null && probes == 2 && removedBeforeProbe &&
                    credentials.ReadOwn(a) == null && credentials.ReadLegacy() == "second", "disconnect lost the quota pause or changed unproven credential custody");
            } finally { stop.Cancel(); await host.StopAsync(default); }
        } finally { stop.Cancel(); directory.Delete(true); }
    }

    internal static async Task PauseDuringVerification()
    {
        var directory = Directory.CreateTempSubdirectory(); using var lifetime = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var clock = new FakeTimeProvider();
        try {
            var root = directory.FullName; var id = Connections.CreateConnectionId("first"); var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((req,_) => req.RequestUri == Routes.Endpoint("oauth2/token")
                ? DropboxProviderChecks.Json("""{"access_token":"first"}""") : req.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount)
                ? DropboxProviderChecks.Json("""{"account_id":"first","root_info":{"root_namespace_id":"root","home_namespace_id":"home"}}""") : Task.FromResult(Paused())));
            var commands = new Commands(root,DropboxProviderChecks.BoundApi(http,clock),credentials,new NoSignIn());
            commands.Connections.SetConnected(root,ref root,id,true); credentials.Save(id,"first"); await commands.Accounts(default,id);
            var host = new SyncShark.Host.Host(account => { ready.TrySetResult(); return commands.ProviderFor(account,lifetime.Token); },new PortableNames(),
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
                        await Task.WhenAll(pin,repair).WaitAsync(TimeSpan.FromSeconds(5));
                        Check.Require(pin.Result.IsOk() && repair.Result.Status == ApiResult.Refused && !ready.Task.IsCompleted && clock.GetTimestamp()==0,
                            $"pin={pin.Result}, repair={repair.Result}, provider={ready.Task.Status}, clock={clock.GetTimestamp()}");
                    } finally { if (ready.Task.IsCompleted) lifetime.Cancel(); SyncShark.Core.LocalFeed.CloudFiles.Unregister(first.Id); }
                }
                await api.Call("pair.setPaused",new SetPaused(false,first.Id)); await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var pause = api.Call("pair.setPaused",new SetPaused(true,first.Id));
                Check.Require((await pause.WaitAsync(TimeSpan.FromSeconds(5))).IsOk() &&
                    (await api.Call("pair.repair",new RepairPair(second.Id))).Status == ApiResult.Refused && clock.GetTimestamp() == 0,
                    "draining one pair held another account's repair until the provider floor expired");
            } finally { lifetime.Cancel(); await host.StopAsync(default); }
        } finally { directory.Delete(true); }
    }

    // Dropbox's cursor reset, on the longpoll or on the continue after it, answers Stale so the Files page lists the folder again.
    private static async Task FolderChangesResetIsStale(bool longpoll)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            static Task<HttpResponseMessage> Reset() => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                { Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string,object> { ["error_summary"] = "reset/", ["error"] = new Dictionary<string,string> { [".tag"] = "reset" } })) });
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
                if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                    return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "fixture-access", refresh_token = "fixture-refresh",
                        scope = string.Join(' ', SignIn.RequiredScopes), account_id = "fixture-account" }));
                var route = Routes.NameOf(request.RequestUri);
                if (route == DropboxProtocol.ListFolderLongpoll) return longpoll ? Reset() : DropboxProviderChecks.Json("{\"changes\":true}");
                if (route == DropboxProtocol.ListFolderContinue) return Reset();
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = "fixture-account", name = new { display_name = "Pair A account" },
                    root_info = new { root_namespace_id = "root", home_namespace_id = "home" } }));
            }));
            var root = temp.FullName;
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new NoSignIn());
            var id = Connections.CreateConnectionId("fixture-account");
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException());
            await using var store = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
            host.Attach(store, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => { });
            await host.StartAsync(default);
            var reply = await new HostApi(host, commands).Call("folder.changes", new FolderChanges(id, "fixture-cursor"));
            await host.StopAsync(default);
            Check.Require(reply.Status == ApiResult.Stale, $"A cursor reset on the {(longpoll ? "longpoll" : "continue")} answered {reply.Status}, not Stale");
        }
        finally { temp.Delete(true); }
    }

    // A UI thread blocked in the call never runs what is posted to it.
    private sealed class BlockedOwnerContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    // After a restart the account is retained but not yet verified; an app may ask for its provider from a UI thread.
    private static async Task RetainedAccountOnUiThread()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, _) => {
                await Task.Yield();
                if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                    return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "fixture-access", refresh_token = "fixture-refresh",
                        scope = string.Join(' ', SignIn.RequiredScopes), account_id = "fixture-account" }));
                return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = "fixture-account", name = new { display_name = "Pair A account" },
                    root_info = new { root_namespace_id = "root", home_namespace_id = "home" } }));
            }));
            var root = temp.FullName;
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new NoSignIn());
            var id = Connections.CreateConnectionId("fixture-account");
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            var built = new TaskCompletionSource<IRemoteReader>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ui = new Thread(() => {
                SynchronizationContext.SetSynchronizationContext(new BlockedOwnerContext());
                try { built.SetResult(commands.ProviderFor(id, default).Reader); } catch (Exception e) { built.SetException(e); }
            }) { IsBackground = true };
            ui.Start();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { Check.Require(await built.Task.WaitAsync(deadline.Token) is DropboxProvider, "A retained account did not get a Dropbox provider"); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { throw new InvalidOperationException("Verifying a retained account deadlocked on the caller's context"); }
        }
        finally { temp.Delete(true); }
    }
    // After a restart an app's first browse must hand its UI thread a task while the retained account is still being verified.
    private static async Task RetainedAccountBrowseReturnsAtOnce()
    {
        var temp = Directory.CreateTempSubdirectory();
        var verifying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var credentials = new CredentialStoreChecks.Vault().Store();
            using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, _) => {
                await verifying.Task;
                if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                    return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { access_token = "fixture-access", refresh_token = "fixture-refresh",
                        scope = string.Join(' ', SignIn.RequiredScopes), account_id = "fixture-account" }));
                return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = "fixture-account", name = new { display_name = "Pair A account" },
                    root_info = new { root_namespace_id = "root", home_namespace_id = "home" } }));
            }));
            var root = temp.FullName;
            var commands = new Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new NoSignIn());
            var id = Connections.CreateConnectionId("fixture-account");
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), new PortableNames(), (_, _) => throw new NotSupportedException());
            await using var store = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
            bool intakeStopped = false;
            host.Attach(store, null, Path.Combine(root, "store.db"), Path.Combine(root, "logs"), () => intakeStopped = true);
            await host.StartAsync(default);
            var api = new HostApi(host, commands);
            try { await api.Call("host.stop", new Empty(), new CancellationToken(true)); throw new InvalidOperationException("A cancelled typed call returned a reply"); }
            catch (OperationCanceledException) { }
            Check.Require(!intakeStopped, "A cancelled typed call still reached the host");
            var returned = new TaskCompletionSource<Task<ApiResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ui = new Thread(() => {
                SynchronizationContext.SetSynchronizationContext(new BlockedOwnerContext());
                try { returned.SetResult(api.Call("item.search", new ItemSearch(id, "", "a"))); } catch (Exception e) { returned.SetException(e); }
            }) { IsBackground = true };
            ui.Start();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Task<ApiResult> call;
            try { call = await returned.Task.WaitAsync(deadline.Token); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { throw new InvalidOperationException("An in-process browse held the caller's thread while the account was verified"); }
            Check.Require(!call.IsCompleted, "The browse finished before its account was verified");
            verifying.SetResult();
            await call.WaitAsync(deadline.Token);
            await host.StopAsync(default);
        }
        finally { verifying.TrySetResult(); temp.Delete(true); }
    }
}
