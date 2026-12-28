using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxProviderChecks
{
    internal sealed class ReplyWire(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken ct) => reply(request, ct);
    }
    private sealed class Log : ILog
    {
        public void Line(string text) { }
    }
    internal static DropboxApi BoundApi(HttpClient http, TimeProvider clock) =>
        new DropboxApi(http, clock, SettingsParser.Load(), new Log());
    internal static DropboxProvider Provider(HttpClient http) =>
        Provider(BoundApi(http, TimeProvider.System));
    internal static DropboxProvider Provider(DropboxApi api) => new(api, new Dispatcher(api));
    /// <summary>Binds a token that the public sign-in gives, within the same authorization. The
    /// sign-in has a wire of its own, so the wire under test sees only the calls of the
    /// check.</summary>
    internal static DropboxApi WithFixedToken(this DropboxApi api, string accessToken, string ns,
        string? home = null)
    {
        home ??= ns;
        const string account = "fixture";
        var id = Connections.CreateConnectionId(account);
        var store = new CredentialStoreChecks.Vault().Store();
        store.Save(id, "fixture-refresh");
        var signIn = BoundApi(new HttpClient(new ReplyWire((request, _) =>
            Json(request.RequestUri == Routes.Endpoint("oauth2/token")
                ? JsonSerializer.Serialize(new { access_token = accessToken })
                : JsonSerializer.Serialize(new
                {
                    account_id = account,
                    root_info = new { root_namespace_id = ns, home_namespace_id = home }
                })))), TimeProvider.System);
        return api.WithBearer(SignIn.AccessTokenSource(signIn, store, id, account, ns, home), ns);
    }
    /// <summary>One reply that reads as the folder /File for a lookup, a new folder and a
    /// delete.</summary>
    internal const string FolderReply =
        """{".tag":"folder","id":"id:f","path_display":"/File","metadata":{".tag":"folder","id":"id:f","path_display":"/File"}}""";
    /// <summary>The result the check waits for; the failure names what did not come.</summary>
    internal static async Task<T> Arrived<T>(string awaited, Task<T> result)
    {
        await Check.Within(awaited, ct => result.WaitAsync(ct));
        return await result;
    }
    /// <summary>Whether the client holds the call back now. The call is cancelled afterwards, so a
    /// held one sends nothing.</summary>
    internal static async Task<bool> HeldBack(Func<CancellationToken, Task> call)
    {
        using var stop = new CancellationTokenSource();
        var pending = call(stop.Token);
        var held = !pending.IsCompleted;
        stop.Cancel();
        try
        {
            await Check.Within("the end of a cancelled call", ct => pending.WaitAsync(ct));
        }
        catch (OperationCanceledException) when (held) { }
        return held;
    }
    internal static Task<HttpResponseMessage> Json(string json) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content =
        new StringContent(json) });
    internal static void CheckAccountRequest(HttpRequestMessage request, string bearer) =>
        Check.Require(request.Method == HttpMethod.Post
            && request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount) &&
            request.Headers.Authorization is { Scheme: DropboxProtocol.BearerScheme } auth
                && auth.Parameter == bearer &&
            !request.Headers.Contains(DropboxProtocol.PathRootHeader),
                "Incorrect account request or token scope");
    // Calls to the home space name no space. On a personal account its writes wait for the pair's
    // writes, because both go to one space; beside a separate team space they do not.
    private static async Task HomeSpace()
    {
        foreach (var root in new[] { "home", "team" })
        {
            var first = new TaskCompletionSource<HttpResponseMessage>();
            var sent = new TaskCompletionSource<bool>();
            var spaces = new List<string?>();
            using var wire = new HttpClient(new ReplyWire((request, _) =>
            {
                Check.Require(request.Headers.Authorization?.Parameter == "fixture",
                    "The home space used another sign-in");
                spaces.Add(request.Headers.TryGetValues(DropboxProtocol.PathRootHeader,
                    out var named) ? named.Single() : null);
                if (spaces.Count > 1)
                    return Json(FolderReply);
                sent.SetResult(true);
                return first.Task;
            }));
            var pair = Provider(BoundApi(wire, TimeProvider.System)
                .WithFixedToken("fixture", root, "home"));
            var home = pair.ForHome();
            var held = pair.CreateFoldersAsync(["/File"], default);
            await Arrived("the pair's write", sent.Task);
            var write = home.Writer.CreateFoldersAsync(["/File"], default);
            if (root == "home")
                Check.Require(!write.IsCompleted && spaces.Count == 1,
                    "A home write did not wait for the pair's write to the same space");
            else
                await Arrived("the home write beside a team write", write);
            first.SetResult(await Json(FolderReply));
            Check.Require((await Arrived("the end of the pair's write", held)).Single().Outcome
                == Outcome.Done && (await Arrived("the home write", write)).Single().Outcome
                == Outcome.Done, "A write failed");
            Check.Require((await home.Reader.ReadOneAsync("/File", default)).Facts is
                { IsFolder: true }, "The home space was not read");
            Check.Require(spaces.Count == 3 && spaces[0]!.Contains($"\"{root}\"")
                && spaces[1] == null && spaces[2] == null,
                "Named spaces: " + string.Join(", ", spaces));
        }
    }
    // An item without a link gets a new one; Dropbox's refusal comes back with its reason, and a
    // link that is not https is no link.
    private static async Task CreatedLink()
    {
        foreach (var (status, reply, link, outcome) in new (HttpStatusCode, string, string?,
            Outcome?)[] {
            (HttpStatusCode.OK, """{"url":"https://example.invalid/new"}""",
                "https://example.invalid/new", null),
            (HttpStatusCode.OK, """{"url":"http://example.invalid/new"}""", null, Outcome.Lost),
            (HttpStatusCode.Conflict, """{"error":{".tag":"path","path":{".tag":"not_found"}}}""",
                null, Outcome.Changed) })
        {
            var routes = new List<string?>();
            using var http = new HttpClient(new ReplyWire((request, _) =>
            {
                routes.Add(Routes.NameOf(request.RequestUri));
                return routes.Count == 1 ? Json("""{"links":[],"has_more":false}""") :
                    Task.FromResult(new HttpResponseMessage(status) { Content =
                        new StringContent(reply) });
            }));
            var result = await Provider(http).Link("/File", default);
            Check.Require((result.Link, result.Failure?.Outcome) == (link, outcome) &&
                routes.SequenceEqual([DropboxProtocol.ListLinks,
                    "sharing/create_shared_link_with_settings"]), "Wrong new share link: " + reply);
        }
    }

    public static async Task Run()
    {
        using (var stop = new CancellationTokenSource())
        using (var wire = new HttpClient(
            new ReplyWire((_, ct) =>
            { stop.Cancel(); return Task.FromCanceled<HttpResponseMessage>(ct); })))
        {
            Check.Require((await Provider(wire).CreateFoldersAsync(["/Folder"], stop.Token))
                .Single().Outcome == Outcome.Lost,
                "cancel after create submission was reported as not sent");
        }
        var browserCalls = new List<string>();
        using (var web = new HttpClient(new ReplyWire((request, _) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            browserCalls.Add(route);
            return Json(route switch
            {
                DropboxProtocol.Search => """{"matches":[],"has_more":true,"cursor":"next"}""",
                DropboxProtocol.SearchContinue =>
                    """{"matches":[{"metadata":{"metadata":{".tag":"folder","id":"id:f","path_display":"/Parent/Child"}}}],"has_more":false}""",
                DropboxProtocol.Thumbnails =>
                    """{"entries":[{".tag":"success","thumbnail":"AQ=="},{".tag":"failure"}]}""",
                _ => throw new InvalidOperationException()
            });
        })))
        {
            var browser = Provider(web);
            var found = new List<RemoteSeen>();
            await foreach (var page in browser.Search("/Parent", "child", default))
                found.AddRange(page.Entries);
            Check.Require(found.Single().Path == "/Parent/Child",
                "Empty first search page ended listing");
            var images = await browser.Thumbnails(
                ["/Parent/doc.txt", "/Parent/a.JPG", "/Parent/b.png"], FileThumbnail.List, default);
            Check.Require(images.SequenceEqual(new string?[] { null, "AQ==", null }),
                "Thumbnails lost path alignment");
            await browser.Thumbnails(["/Parent/doc.txt"], FileThumbnail.Grid, default);
            Check.Require(browserCalls.SequenceEqual(
                new[] { DropboxProtocol.Search, DropboxProtocol.SearchContinue,
                DropboxProtocol.Thumbnails }), "Unexpected browsing request");
        }
        var sizes = new List<int>();
        using (var wire = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            using var json = System.Text.Json.JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(ct));
            var entries = json.RootElement.GetProperty("entries");
            sizes.Add(entries.GetArrayLength());
            return await Json(System.Text.Json.JsonSerializer.Serialize(new
            {
                entries = entries.EnumerateArray().Select(x =>
                    new Dictionary<string, string> { { ".tag", "success" },
                    { "thumbnail", x.GetProperty("path").GetString()! } })
            }));
        })))
        {
            var maximum = Routes.MaxEntries(DropboxProtocol.Thumbnails);
            var paths = Enumerable.Range(0, maximum + 1).Select(i => $"/{i}.png").ToArray();
            Check.Require((await Provider(wire).Thumbnails(paths, FileThumbnail.List, default))
                .SequenceEqual(paths) && sizes.SequenceEqual(new[] { maximum, 1 }),
                "oversized thumbnail batch or lost order");
        }
        using (var metadata = new HttpClient(
            new ReplyWire((_, _) =>
            Json("""{".tag":"folder","id":"id:selected","path_display":"/Renamed"}"""))))
        {
            var reader = Provider(metadata);
            Check.Require((await reader.ReadOneAsync("id:selected", default)).Path == "/Renamed",
                "ID lookup ignored renamed item");
            try
            {
                await reader.ReadOneAsync("id:other", default);
                throw new Exception("Returned a different item");
            }
            catch (InvalidDataException) { }
        }
        // A deleted item is named by its path only.
        using (var metadata = new HttpClient(
            new ReplyWire((_, _) =>
            Json("""{".tag":"deleted","name":"Gone","path_display":"/Gone"}"""))))
            Check.Require((await Provider(metadata).ReadOneAsync("id:selected", default)).Facts == null,
                "An item that Dropbox answers as deleted does not read as gone by its ID");
        await CreatedLink();
        await HomeSpace();
        var calls = new List<string>();
        using var http = new HttpClient(new ReplyWire((r, _) =>
        {
            var route = Routes.NameOf(r.RequestUri)!;
            calls.Add(route);
            if (route == DropboxProtocol.GetCurrentAccount)
                CheckAccountRequest(r, "fixture-access");
            return Json(route switch
            {
                DropboxProtocol.GetCurrentAccount => """{"root_info":{"root_namespace_id":"n"}}""",
                DropboxProtocol.GetMetadata =>
                    """{".tag":"folder","id":"id:a","path_display":"/A"}""",
                DropboxProtocol.ListFolderLongpoll => """{"changes":true,"backoff":3600}""",
                _ => throw new InvalidOperationException()
            });
        }));
        var clock = new FakeTimeProvider();
        var scope = BoundApi(http, clock).CreateAccountScope(new Log(), null,
            "n").WithFixedToken("fixture-access", "n");
        var p = new DropboxProvider(scope, new Dispatcher(scope));
        Check.Require(((IRemoteWriter)p).UploadBatchMaximum == Routes.MaxEntries(
            DropboxProtocol.UploadSessionFinishBatch), "upload batch limit");
        Check.Require(await p.RootIdAsync("/", default) == ("ns:n", "n")
            && await p.RootIdAsync("/A", default) == ("id:a", "n"), "root identity");
        var host = new SyncShark.Host.Host(_ => Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((p, p, p))) { PublishTopology = _ => { } };
        var pair = host.Providers.ObserverProvider("account");
        var other = host.Providers.ObserverProvider("account");
        Check.Require(await (await pair(default)).Reader.WaitForChangeAsync("c", default),
            "longpoll changes were delayed");
        using var cancel = new CancellationTokenSource();
        var waiting = (await pair(default)).Reader.WaitForChangeAsync("advanced", cancel.Token);
        var independent = (await other(default)).Reader.WaitForChangeAsync("other", cancel.Token);
        Check.Require(!waiting.IsCompleted && independent.IsCompletedSuccessfully
            && await independent && ReferenceEquals((await pair(default)).Writer, (await other(default)).Writer),
            "observers shared a wait or split the account writer");
        Check.Require(calls.SequenceEqual(
            new[] { DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetCurrentAccount,
            DropboxProtocol.GetMetadata, DropboxProtocol.ListFolderLongpoll,
            DropboxProtocol.ListFolderLongpoll }), "extra metadata or premature poll");
        cancel.Cancel();
        try
        {
            await Arrived("the end of the cancelled poll", waiting);
            throw new InvalidDataException();
        }
        catch (OperationCanceledException) { }
        var resumed = (await pair(default)).Reader.WaitForChangeAsync("advanced", default);
        Check.Require(!resumed.IsCompleted && clock.AdvanceToNextTimer()
            && clock.GetTimestamp() == TimeSpan.FromHours(1).Ticks
            && await Arrived("the poll after its pause", resumed)
            && calls.Count == 6, "observer lost its floor at cursor advance or cancellation");
    }
}
