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
            try { host.Provider(id); throw new InvalidOperationException("An unconnected account got a provider"); }
            catch (DropboxCredentialUnavailableException) { }
            commands.Connections.SetConnected(root, ref root, id, true); credentials.Save(id, "fixture-refresh");
            commands.Verified[id] = ("fixture-account", "root", "home");
            var (reader, writer) = host.Provider(id);
            Check.Require(reader is DropboxProvider && ReferenceEquals(reader, writer) && ReferenceEquals(host.Provider(id).Reader, reader),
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
