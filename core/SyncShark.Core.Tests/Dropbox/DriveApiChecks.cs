using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SyncShark.Google;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using static SyncShark.Core.Tests.Dropbox.GoogleSignInChecks;
using static SyncShark.Core.Tests.Dropbox.DriveProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Checks the selected parent and every page without opening a real Drive.</summary>
internal static class DriveApiChecks
{
    internal const string Root = """
        {"id":"parent","mimeType":"application/vnd.google-apps.folder","trashed":false,"capabilities":{"canListChildren":true}}
        """;
    private const string First = """
        {"incompleteSearch":false,"files":[{"id":"one","name":"A/B","parents":["parent"],"mimeType":"application/vnd.google-apps.folder","trashed":false}],"nextPageToken":"a+&"}
        """;

    public static async Task Run()
    {
        await Check.All(new(nameof(Ancestry), Ancestry), new(nameof(Inventory), Inventory),
            new(nameof(Inactivity), Inactivity), new(nameof(Refusals), Refusals),
            new(nameof(Hash), Hash), new(nameof(Media), Media), new(nameof(Release), Release));
        await Pages();
        await Refused();
        await EscapedParent();
        await Cancelled();
    }

    private static async Task Ancestry()
    {
        string Folder(string id, string name, string parent) => JsonSerializer.Serialize(new {
            id, name, parents = new[] { parent }, mimeType = "application/vnd.google-apps.folder", trashed = false,
            capabilities = new { canListChildren = true } });
        var ancestor = Folder("up", "Container", "parent");
        var selected = Folder("choice", "Original", "up");
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            if (++calls > 3) throw new InvalidOperationException("Repeated ancestor");
            return Json(request.RequestUri!.Segments.Last() switch {
                "root" => Root, "choice" => selected, "up" => ancestor, _ => throw new InvalidOperationException() });
        }));
        var api = new DriveApi(http);
        Task<string> Resolve() { calls = 0; return api.ResolveAsync("fixture", "choice", default); }
        Check.Require(await Resolve() == "choice" && calls == 3, "Unproved ancestry");
        selected = Folder("choice", "Renamed", "up");
        Check.Require(await Resolve() == "choice" && calls == 3, "Rename lost the selected ID");
        foreach (var bad in new[] { Folder("up", "Container", ""), Folder("up", "Container", "choice"),
            Folder("up", IgnoreRule.Reserved.Value, "parent"), ancestor.Replace("true", "false"), Folder("UP", "Container", "parent") })
        {
            ancestor = bad;
            await Fails<InvalidDataException>(Resolve, TextKey.FolderUnavailable);
        }
    }

    private static async Task Inventory()
    {
        var pages = new Queue<HttpResponseMessage>();
        var rows = new List<(string, string, string, string?, string?, string?, string?, string?, bool)>();
        var queries = new List<string?>();
        using var http = new HttpClient(new ReplyWire((request, _) => {
            var q = SignInChecks.Query(request.RequestUri!);
            Check.Require(q["q"] == "'parent' in parents and trashed = false" && q["fields"].Contains("md5Checksum,version,headRevisionId,capabilities(canListChildren)"), "Filtered inventory");
            queries.Add(q.GetValueOrDefault("pageToken"));
            return Task.FromResult(pages.Dequeue());
        }));
        Task List() => new DriveApi(http).ListParentAsync("fixture", "parent", item => {
            rows.Add(item); return Task.CompletedTask;
        }, rows.Clear, default);
        const string empty = """{"files":[],"incompleteSearch":false,"nextPageToken":"b"}""";
        pages.Enqueue(await Json(First));
        pages.Enqueue(new(HttpStatusCode.BadRequest));
        pages.Enqueue(await Json(empty.Replace("\"b\"", "\"a+&\"")));
        pages.Enqueue(await Json("""{"files":[{"id":"file","version":"42","headRevisionId":"head","size":"7","modifiedTime":"time","md5Checksum":"0123456789abcdef0123456789abcdef","name":"Item","mimeType":"text/plain","trashed":false,"parents":["parent"]}],"incompleteSearch":false}"""));
        await List();
        Check.Require(rows.Single() == ("file", "Item", "text/plain", "42", "head", "7", "time", "0123456789abcdef0123456789abcdef", false) &&
            queries.SequenceEqual([null, "a+&", null, "a+&"]), "Restart mixed two listings or lost inventory facts");
        queries.Clear();
        foreach (var page in new[] { First, empty })
        {
            pages.Enqueue(await Json(page));
            pages.Enqueue(new(HttpStatusCode.BadRequest));
        }
        await Fails<HttpRequestException>(List, TextKey.GoogleUnavailable);
        Check.Require(queries.SequenceEqual([null, "a+&", null, "b"]), "Restarted more than once");
        foreach (var bad in new[] { First, empty.Replace("false", "true"), First.Replace("\"id\"", "\"other\""), First.Replace("name", "other") })
        {
            pages.Enqueue(await Json(First)); pages.Enqueue(await Json(empty)); pages.Enqueue(await Json(bad));
            await Fails<InventoryIncompleteException>(List, TextKey.FolderListIncomplete);
        }
    }

    private static Task Hash()
    {
        var block = global::SyncShark.Dropbox.ContentHash.DropboxBlockSize;
        foreach (var length in new[] { 0, block, block + 1 })
        {
            var bytes = new byte[length];
            using var hash = DriveApi.NewHash();
            var split = Math.Min(length, block - 1);
            hash.Append(bytes.AsSpan(0, split)); hash.Append(bytes.AsSpan(split));
            Check.Require(hash.Finish() == Convert.ToHexStringLower(MD5.HashData(bytes)), "Not raw MD5");
        }
        return Task.CompletedTask;
    }

    internal const string Current = """{"id":"file","parents":["parent"],"version":"42","headRevisionId":"head","trashed":false}""";
    internal static readonly string Revision = JsonSerializer.Serialize(new[] { Account, Pair().RemoteRootId, "file", "parent", "42", "head" });

    private static async Task Media()
    {
        var bytes = new byte[] { 1, 2 };
        var digest = Convert.ToHexStringLower(MD5.HashData(bytes));
        var current = Current; var reads = 0; var metadata = 0;
        using var http = new HttpClient(new ReplyWire((request, _) => {
            Check.Require(request.RequestUri!.AbsolutePath == "/drive/v3/files/file" && request.Headers.Authorization?.Parameter == (reads == 0 ? "first" : "current") &&
                request.Method == HttpMethod.Get, "Wrong download identity");
            if (request.RequestUri.Query == "?alt=media") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StreamContent(new GatedBody(bytes, () => reads++)) });
            Check.Require(reads == metadata && SignInChecks.Query(request.RequestUri)["fields"] == "id,parents,trashed,driveId,version,headRevisionId",
                "Membership was not checked at the end of the body");
            return Json(metadata++ == 0 ? Current : current);
        }));
        var reader = new DriveApi(http).Bind(Account, _ => Task.FromResult(reads == 0 ? "first" : "current"), Settings, Pending, Empty)(Pair()).Reader;
        async Task Stage(long size, string expected)
        {
            reads = metadata = 0;
            await using var body = await reader.DownloadAsync("Item", Revision, default);
            Check.Require(reads == 0, "Buffered the download");
            using var hash = DriveApi.NewHash();
            await using var stage = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                SettingsParser.Load().StreamCopyBufferBytes, FileOptions.DeleteOnClose);
            await ContentDigest.VerifyBody("Item", size, expected, body, hash, stage, default);
            Check.Require(reads == 1 && stage.Length == bytes.Length && await body.ReadAsync(new byte[1]) == 0 && metadata == 2, "Stage or version not checked once");
        }
        await Stage(bytes.Length, digest);
        foreach (var (size, expected, cause) in new[] { (bytes.Length + 1, digest, TextKey.DownloadIncomplete),
            (bytes.Length, new string('0', digest.Length), TextKey.DownloadHashMismatch) })
            try { await Stage(size, expected); throw new InvalidOperationException("Bad content accepted: " + cause); }
            catch (ItemFailedException e) when (e.Cause == cause) { }
        foreach (var changed in new[] { "42", "head\"", "parent\"", "file", "false" })
        {
            current = Current.Replace(changed, changed == "false" ? "true" : "other" + changed);
            try { await Stage(bytes.Length, digest); throw new InvalidOperationException("Changed source accepted"); }
            catch (ChangedUnderneathException e) when (e.Path == "Item") { }
        }
    }

    private static Task Inactivity() => Check.Within("Drive body inactivity", async ct =>
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var local = new Uri($"http://{listener.LocalEndpoint}/");
        var clock = new FakeTimeProvider();
        var settings = SettingsParser.Load() with { Clock = clock };
        // The client of the app itself, which stays internal to its project.
        using var transport = (HttpClient)typeof(DriveApi).GetMethod("CreateClient", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [settings])!;
        using var http = new HttpClient(new ReplyWire(async (request, token) =>
        {
            if (request.RequestUri!.Query != "?alt=media") return await Json(Current);
            using var wire = new HttpRequestMessage(request.Method, new Uri(local, request.RequestUri!.PathAndQuery));
            return await transport.SendAsync(wire, HttpCompletionOption.ResponseHeadersRead, token);
        }));
        var opening = new DriveApi(http).Bind(Account, Access, settings, Pending, Empty)(Pair()).Reader.DownloadAsync("Item", Revision, ct);
        using var peer = await listener.AcceptTcpClientAsync(ct);
        using var reader = new StreamReader(peer.GetStream());
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        await peer.GetStream().WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\n"u8.ToArray(), ct);
        await using var body = await opening;
        var buffer = new byte[1];
        var allowance = TimeSpan.FromSeconds(120); // ResponseStream's ordinary read allowance.
        for (int i = 0; i < 2; i++)
        {
            using var tick = clock.CreateTimer(_ => { }, null, allowance - TimeSpan.FromTicks(1), Timeout.InfiniteTimeSpan);
            var read = body.ReadAsync(buffer, ct);
            Check.Require(clock.AdvanceToNextTimer(), "Missing progress tick");
            await peer.GetStream().WriteAsync(new byte[] { 1 }, ct);
            Check.Require(await read == 1 && buffer[0] == 1, "A moving download expired");
        }
        var start = clock.GetTimestamp();
        var silent = body.ReadAsync(buffer, ct);
        Check.Require(clock.AdvanceToNextTimer() && clock.GetElapsedTime(start) == allowance, "No ordinary inactivity deadline");
        try { await silent; throw new InvalidOperationException("Silent download survived"); }
        catch (IOException e) when (e.InnerException is TimeoutException) { }
    });

    private static Task Refusals() => Check.Within("Drive refusal", async ct =>
    {
        var settings = SettingsParser.Load() with { InitialLimiterLevel = 2 };
        const string message = "rateLimitExceeded";
        var tooLong = new string('x', settings.LogReadBufferBytes + 1);
        foreach (var atEnd in new[] { false, true })
        foreach (var (status, reason, text, slows) in new[] {
            (HttpStatusCode.TooManyRequests, "", message, true), (HttpStatusCode.Forbidden, "rateLimitExceeded", message, true),
            (HttpStatusCode.Forbidden, "userRateLimitExceeded", message, true), (HttpStatusCode.Forbidden, "dailyLimitExceeded", message, true), (HttpStatusCode.Forbidden, "forbidden", message, false),
            (HttpStatusCode.Forbidden, "", message, false), (HttpStatusCode.Forbidden, "rateLimitExceeded", tooLong, false) })
        {
            var calls = 0;
            var error = reason == "" ? "not JSON" : JsonSerializer.Serialize(new { error = new {
                message = text, errors = new[] { new { reason } } } });
            using var http = new HttpClient(new ReplyWire((request, _) => ++calls == (atEnd ? 3 : 2)
                ? Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(error) }) : Json(request.RequestUri!.Query == "?alt=media" ? "" : Current)));
            var reader = new DriveApi(http).Bind(Account, Access, settings, Pending, Empty)(Pair()).Reader;
            Task<Stream> Start() => reader.DownloadAsync("Item", Revision, ct);
            try
            {
                await using var body = await Start();
                _ = await body.ReadAsync(new byte[1], ct);
                throw new InvalidOperationException("Refusal lost");
            }
            catch (ItemFailedException e) when (!slows && e is { Path: "Item", Cause: TextKey.FailRemoteUnreadable, InnerException: null }) { }
            catch (HttpRequestException e) when (slows && e.StatusCode == HttpStatusCode.TooManyRequests && e.InnerException == null && e.Message == Text.Get(TextKey.GoogleUnavailable)) { }
            await using var first = await Start();
            var next = Start();
            var waiting = !next.IsCompleted;
            await first.DisposeAsync();
            await using var second = await next;
            Check.Require(waiting == slows, $"Wrong capacity after {status} {reason}, {text.Length} characters, at end: {atEnd}");
        }
    });

    private static Task Release() => Check.Within("Drive transfer release", async ct =>
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((request, _) => request.RequestUri!.Query != "?alt=media" ? Json(Current) : Task.FromResult(new HttpResponseMessage(
            ++calls == 1 ? HttpStatusCode.Redirect : HttpStatusCode.OK) { Content = new ByteArrayContent([1]) })));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader;
        Task<Stream> Start(CancellationToken token) => reader.DownloadAsync("Item", Revision, token);
        await Fails<HttpRequestException>(() => Start(ct), TextKey.GoogleUnavailable);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var first = await Start(cancel.Token);
        var waiting = Start(ct);
        Check.Require(!waiting.IsCompleted && calls == 2, "An open body did not hold the transfer place");
        cancel.Cancel();
        try { await first.ReadExactlyAsync(new byte[1], ct); throw new InvalidOperationException("Read after cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        await using var second = await waiting;
        var last = Start(ct);
        Check.Require(!last.IsCompleted && calls == 3, "Cancelled transfer credited as success");
        await second.DisposeAsync();
        await using var third = await last;
        Check.Require(calls == 4, "Abandoned transfer kept its place");
    });

    private static async Task Pages()
    {
        var requests = new List<Uri>();
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            Check.Require(uri.GetLeftPart(UriPartial.Authority) == "https://www.googleapis.com" &&
                request.Method == HttpMethod.Get && request.Headers.Authorization?.ToString() == "Bearer fixture",
                "Unexpected metadata request");
            var fields = SignInChecks.Query(uri);
            if (uri.AbsolutePath == "/drive/v3/about")
            {
                Check.Require(fields["fields"] == "user(displayName),storageQuota(usage,limit)", "Wrong account fields");
                return Json("""{"user":{"displayName":"Account A"},"storageQuota":{"usage":"0","limit":"200"}}""");
            }
            if (uri.AbsolutePath == "/drive/v3/files/root")
            {
                Check.Require(fields["fields"] == "id,name,parents,mimeType,trashed,driveId,capabilities(canListChildren)", "Missing parent facts");
                return Json(Root.Replace("\"id\"", "\"name\":\"My Drive\",\"id\""));
            }
            Check.Require(uri.AbsolutePath == "/drive/v3/files" && fields["q"] ==
                "'parent' in parents and mimeType = 'application/vnd.google-apps.folder' and trashed = false" &&
                fields["fields"] == "nextPageToken,incompleteSearch,files(id,name,parents,mimeType,trashed,driveId)", "Unscoped list");
            return Json(fields.GetValueOrDefault("pageToken") switch
            {
                null => First,
                "a+&" => """{"files":[],"nextPageToken":"last","incompleteSearch":false}""",
                "last" => First.Replace("one", "two").Replace(",\"nextPageToken\":\"a+&\"", ""),
                _ => throw new InvalidOperationException("Wrong continuation")
            });
        }));
        var api = new DriveApi(http);
        var facts = await api.AccountAsync("fixture", default);
        Check.Require(facts.Label == "Account A" && facts.Used == 0 && facts.Limit == 200, "Quota or label lost");
        var rows = new List<(string, string)>();
        var actual = await api.FoldersAsync("fixture", "", (id, name) =>
        {
            rows.Add((id, name));
            return Task.CompletedTask;
        }, default);
        Check.Require(actual == ("parent", "My Drive") && rows.SequenceEqual([("one", "A/B"), ("two", "A/B")]) &&
            requests.Count == 5 && http.DefaultRequestHeaders.Authorization == null, "Lost twins or fetched extra metadata");
    }

    private static async Task Refused()
    {
        var rows = new List<string>();
        var replies = new Queue<HttpResponseMessage>();
        using var http = new HttpClient(new ReplyWire((_, _) => Task.FromResult(replies.Dequeue())));
        var api = new DriveApi(http);
        Task List() => api.FoldersAsync("fixture", "parent", (id, _) => { rows.Add(id); return Task.CompletedTask; }, default);
        foreach (var parent in new[] { Root.Replace("true", "false"), Root.Replace("capabilities", "other"),
            Root.Replace("parent", "other"), Root.Replace("false", "true"), Root.Replace("folder", "shortcut"),
            Root.Replace("\"id\"", "\"driveId\":\"shared\",\"id\"") })
        {
            replies.Enqueue(await Json(parent));
            await Fails<InvalidDataException>(List, TextKey.FolderUnavailable);
        }
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.NotFound));
        await Fails<InvalidDataException>(List, TextKey.FolderUnavailable);
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.Forbidden));
        await Fails<HttpRequestException>(List, TextKey.GoogleUnavailable);
        foreach (var bad in new[] { "{}", First.Replace("[\"parent\"]", "[\"other\"]"),
            First.Replace("incompleteSearch\":false", "incompleteSearch\":true"),
            First.Replace("trashed\":false", "trashed\":true"),
            First.Replace("folder", "shortcut"), First.Replace("name", "other"), First.Replace("\"id\"", "\"driveId\":\"shared\",\"id\"") })
        {
            replies.Enqueue(await Json(Root));
            replies.Enqueue(await Json(bad));
            await Fails<InventoryIncompleteException>(List, TextKey.FolderListIncomplete);
        }
        Check.Require(rows.Count == 0, "Unverified folder emitted");
        replies.Enqueue(await Json(Root));
        replies.Enqueue(await Json(First));
        replies.Enqueue(await Json("""{"files":[],"nextPageToken":"a+&","incompleteSearch":false}"""));
        await Fails<InventoryIncompleteException>(List, TextKey.FolderListIncomplete);
        Check.Require(rows.SequenceEqual(["one"]) && replies.Count == 0, "Repeated page token accepted");
        rows.Clear();
        replies.Enqueue(await Json(Root));
        replies.Enqueue(await Json(First));
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await Fails<HttpRequestException>(List, TextKey.GoogleUnavailable);
        Check.Require(rows.SequenceEqual(["one"]) && replies.Count == 0, "Late failure passed as empty");
    }

    private static async Task EscapedParent()
    {
        const string parent = "a'\\b&c";
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/drive/v3/files/" + Uri.EscapeDataString(parent))
                return Json(Root.Replace("\"parent\"", JsonSerializer.Serialize(parent)));
            Check.Require(SignInChecks.Query(uri)["q"].StartsWith("'a\\'\\\\b&c' in parents ", StringComparison.Ordinal),
                "Parent was interpreted as a query");
            return Json("""{"files":[],"incompleteSearch":false}""");
        }));
        var resolved = await new DriveApi(http).FoldersAsync("fixture", parent,
            (_, _) => throw new InvalidOperationException("Unexpected child"), default);
        Check.Require(resolved == (parent, null), "Parent identity changed");
    }

    private static async Task Cancelled()
    {
        using var stop = new CancellationTokenSource();
        var requests = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => Json(++requests == 1 ? Root : First)));
        try
        {
            await new DriveApi(http).FoldersAsync("fixture", "", (_, _) =>
            {
                stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token);
            throw new InvalidOperationException("Cancelled list succeeded");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(requests == 2, "Request after cancellation");
    }
}
