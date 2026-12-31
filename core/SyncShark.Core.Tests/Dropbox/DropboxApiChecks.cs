using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxApiChecks
{
    private sealed class Log : ILog
    {
        public int Waits; public void Line(string text) => Waits++;
    }
    private sealed class Handler : HttpMessageHandler
    {
        public string? Busy;
        public HttpRequestException? Outage;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{}";
        public int Calls;
        public readonly DateTimeOffset Date = DateTimeOffset.UnixEpoch;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken ct)
        {
            Calls++;
            if (Outage != null)
                throw Outage;
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.Download)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(Body),
                    Headers = { { "Dropbox-API-Result", """{"rev":"first"}""" } }
                };
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolderLongpoll)
            {
                using var args = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Check.Require(args.RootElement.GetProperty("timeout").GetInt32() == 30,
                    "wrong longpoll request timeout");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content =
                    new StringContent("""{"changes":false}""") };
            }
            if (Busy == null)
                return new HttpResponseMessage(Status) { Content = new StringContent(Body),
                    Headers = { Date = Date } };
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content =
                new StringContent("{\"error\":{\"reason\":{\".tag\":\"" + Busy + "\"}}}") };
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            Busy = null;
            return reply;
        }
    }
    public static async Task Run()
    {
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var log = new Log();
        var host = new DropboxApi(http, TimeProvider.System, SettingsParser.Load(), log);
        var a = host.CreateAccountScope(log, null, "one");
        var b = host.CreateAccountScope(log, null, "one");
        var provider = Provider(a);
        var second = Provider(b);
        var other = Provider(a.WithFixedToken("fixture", "two"));
        using (var body = await provider.DownloadAsync("/file", "first", default))
        using (var reader = new StreamReader(body))
            Check.Require(await reader.ReadToEndAsync() == handler.Body,
                "matching revision lost download body");
        try
        {
            using var body = await provider.DownloadAsync("/file", "second", default);
            throw new InvalidOperationException("wrong revision returned a stream with identical content");
        }
        catch (ItemFailedException e)
            when (e.Cause == TextKey.DownloadRevisionMismatch && e.Path == "/file") { }
        await provider.WaitForChangeAsync("cursor", default);
        handler.Outage = new HttpRequestException("synthetic network outage");
        // Feed reads retry by default; one-shot reads still surface the failure.
        try
        {
            await provider.ReadOneAsync("/File", default);
            throw new InvalidDataException("read hid outage");
        }
        catch (HttpRequestException ex) when (ReferenceEquals(ex, handler.Outage)) { }
        handler.Outage = null;
        handler.Status = HttpStatusCode.ServiceUnavailable;
        try
        {
            await provider.ReadOneAsync("/File", default);
            throw new InvalidDataException("read hid HTTP status");
        }
        catch (HttpRequestException ex)
            when (ex is RefusedReadException { StatusCode: HttpStatusCode.ServiceUnavailable,
                Reply.Outcome: Outcome.Transient }
            && ex.Message.Contains("503", StringComparison.Ordinal)) { }
        // A read without an answer in time is told by the same type, so who asked tries it again.
        using var late = new HttpClient(new ReplyWire((_, _) =>
            throw new TaskCanceledException(null, new TimeoutException())));
        try
        {
            await Provider(late).ReadOneAsync("/File", default);
            throw new InvalidDataException("read hid a timeout");
        }
        catch (RefusedReadException ex) when (ex is { StatusCode: null,
            Reply.Outcome: Outcome.Transient, InnerException: TaskCanceledException }) { }
        handler.Status = HttpStatusCode.Conflict;
        foreach (var (route, absent) in new (string, Func<Task<bool>>)[] {
            (DropboxProtocol.GetMetadata,
                async () => (await provider.ReadOneAsync("/File", default)).Facts == null),
            (DropboxProtocol.ListRevisions,
                async () => await provider.LastDeletionAsync("/File", default) == null) })
        {
            handler.Body =
                """{"error_summary":"path/not_found/","error":{".tag":"path","path":{".tag":"not_found"}}}""";
            Check.Require(await absent(), $"{route}: absent path accepted");
            handler.Body =
                """{"error_summary":"path/malformed_path/","error":{".tag":"path","path":{".tag":"malformed_path"}}}""";
            try
            {
                await absent();
                throw new InvalidDataException($"{route}: malformed path accepted");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict) { }
        }
        foreach (var (status, sent, reason) in new[] {
            (HttpStatusCode.BadRequest, "request body: path: did not match pattern",
                "request body: path: did not match pattern"),
            (HttpStatusCode.Unauthorized,
                """{"error_summary":"expired_access_token/","error":{".tag":"expired_access_token"}}""", "expired_access_token/") })
        {
            handler.Status = status;
            handler.Body = sent;
            try
            {
                await provider.ReadOneAsync("/File", default);
                throw new InvalidDataException("read hid a refusal");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == status)
            {
                Check.Require(ex.Message.EndsWith(reason, StringComparison.Ordinal),
                    "The reason Dropbox gave was lost: " + ex.Message);
            }
        }
        handler.Status = HttpStatusCode.OK;
        handler.Body = FolderReply;
        DeleteItem[] file = [new("/File", null)];
        handler.Busy = DropboxProtocol.TooManyWriteOperations;
        Check.Require((await provider.DeleteAsync(file, default)).Single()
            is { Outcome: Outcome.Transient, Wait: { TotalHours: 1 } }, "429 wait not returned");
        // The pause holds the writes of its namespace, for every account, and nothing else.
        Check.Require((await second.ReadOneAsync("/File", default)).Facts != null
            && (await other.DeleteAsync(file, default)).Single().Outcome == Outcome.Done
            && await HeldBack(ct => second.DeleteAsync(file, ct)), "lock scope");
        handler.Busy = DropboxProtocol.TooManyRequests;
        await other.DeleteAsync(file, default);
        var before = handler.Calls;
        using var stop = new CancellationTokenSource();
        var activity = PairActivitySlot.Current.Value = new();
        var read = provider.ChildrenAsync("/File", stop.Token).ToArrayAsync(stop.Token).AsTask();
        Check.Require(activity.Wait is { Kind: PairActivityKind.WaitForDropbox,
            RetryAtUtc: not null } && !read.IsCompleted && handler.Calls == before,
            "different route bypassed authorization wait");
        using var refresh = new HttpRequestMessage(HttpMethod.Post,
            Routes.Endpoint("oauth2/token"));
        using var verify = new HttpRequestMessage(HttpMethod.Post,
            Routes.Endpoint(DropboxProtocol.GetCurrentAccount));
        var refreshing = a.SendAsync(refresh, stop.Token);
        var verifying = a.SendAsync(verify, stop.Token);
        Check.Require(!refreshing.IsCompleted && !verifying.IsCompleted && handler.Calls == before,
            "prepared request bypassed linked authorization pause");
        stop.Cancel();
        try
        {
            await Check.Within("the end of the cancelled prepared requests",
                ct => Task.WhenAll(refreshing, verifying).WaitAsync(ct));
            throw new InvalidDataException("prepared wait ignored cancellation");
        }
        catch (OperationCanceledException) { }
        try
        {
            await Arrived("the end of the cancelled listing", read);
            throw new InvalidDataException("cancellation ignored");
        }
        catch (OperationCanceledException) { }
        await second.ReadOneAsync("/File", default);
        Check.Require(second.Clock
            is { Offset.TotalDays: < -1, Uncertainty.Ticks: 0 } && log.Waits == 2,
            "server clock or duplicate wait logs");
        handler.Busy = DropboxProtocol.TooManyRequests;
        using (var grant = new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint("oauth2/token")))
        using (var response = await b.SendAsync(grant, default))
        {
            using var body = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync());
            Check.Require(body.RootElement.GetProperty("error").ValueKind == JsonValueKind.Object
                && await HeldBack(ct => second.ReadOneAsync("/File", ct)),
                "token refusal lost its body or authorization floor");
        }
        var feedLog = new Log();
        var feed = host.CreateAccountScope(feedLog, null, "feed");
        handler.Busy = DropboxProtocol.TooManyRequests;
        using var cancelled = new CancellationTokenSource();
        var waiting = Provider(feed).ChildrenAsync("/File", cancelled.Token)
            .ToArrayAsync(cancelled.Token).AsTask();
        Check.Require(feedLog.Waits == 1 && !waiting.IsCompleted,
            "One feed 429 must have only its limiter pause");
        cancelled.Cancel();
        try
        {
            await Arrived("the end of the cancelled feed read", waiting);
            throw new InvalidDataException("Feed ignored cancellation");
        }
        catch (OperationCanceledException) { }
        await NamespaceCommit(false);
        await NamespaceCommit(true);
        await NamespaceCommit(false, true);
        await NamespaceCommit(true, true);
        await StagingAllowsCommit();
        await RawReplies();
        foreach (var failed in new[] { false, true })
        {
            var calls = new List<string>();
            using var client = new HttpClient(new ReplyWire(async (request, ct) =>
            {
                calls.Add(Routes.NameOf(request.RequestUri)!);
                if (calls.Count == 1)
                    return await Json("""{".tag":"async_job_id","async_job_id":"id"}""");
                var argument = await request.Content!.ReadAsStringAsync(ct);
                Check.Require(argument == """{"async_job_id":"id"}""", "wrong check argument");
                return failed ? await Json("""{".tag":"failed"}""")
                    : new HttpResponseMessage(HttpStatusCode.BadRequest);
            }));
            var result = await Provider(client).CallRouteAsync("sharing/share_folder", "{}", null,
                0, null, default);
            var value = JsonSerializer.SerializeToElement(result.Value);
            Check.Require(calls.SequenceEqual(
                ["sharing/share_folder", "sharing/check_share_job_status"]) &&
                value.GetProperty("async_job_id").GetString() == "id"
                    && (failed ? result.Outcome == Outcome.Permanent :
                result.Outcome == Outcome.Lost
                    && value.GetProperty("refusal").GetProperty("route")
                    .GetString() == calls.Last()),
                "failed or interrupted sharing job was replayed or credited");
        }
        foreach (var busy in new[] { DropboxProtocol.TooManyWriteOperations,
            DropboxProtocol.TooManyRequests })
        {
            var throttle = new Handler { Busy = busy, Body = FolderReply };
            using var client = new HttpClient(throttle);
            var scope = BoundApi(client,
                new FakeTimeProvider()).WithFixedToken("fixture", "root");
            var limited = Provider(scope);
            var elsewhere = Provider(scope.WithFixedToken("fixture", "other"));
            var result = await limited.CallRouteAsync(DropboxProtocol.Delete, "{}", null, 0, null,
                default);
            Check.Require(result.Outcome == Outcome.Transient
                && JsonSerializer.SerializeToElement(result.Value).GetProperty("status")
                .GetInt32() == 429 && throttle.Calls == 1, "raw 429 was replayed or lost");
            var shared = busy == DropboxProtocol.TooManyRequests;
            Check.Require(await HeldBack(ct => limited.DeleteAsync(file, ct))
                && await HeldBack(ct => limited.ReadOneAsync("/File", ct)) == shared
                && await HeldBack(ct => elsewhere.DeleteAsync(file, ct)) == shared,
                "raw 429 skipped the authorization or namespace limit");
        }
    }

    // The clock difference that one reply proves, in seconds: its date against this device's clock at
    // the receipt, and how long the request took by the timestamp and by the device's clock.
    internal static async Task ProvedClockDifference()
    {
        foreach (var (date, timestamp, device, offset, rest) in new[]
        {
            (-1, 0, 0, 0, 0), (-68, 0, 0, -67, 0), (58, 10, 10, 58, 11),
            // The date was set long before the reply arrived, or only at its end.
            (-138, 70, 70, -67, 0), (-68, 70, 70, 0, 3),
            // The timestamp stood still while the device slept.
            (-600, 1, 600, 0, 1)
        })
        {
            var clock = new RateLimitChecks.Clock { Utc = DateTimeOffset.UnixEpoch.AddDays(1) };
            using var http = new HttpClient(new ReplyWire(async (_, _) =>
            {
                clock.Ticks += TimeSpan.FromSeconds(timestamp).Ticks;
                clock.Utc += TimeSpan.FromSeconds(device);
                var reply = await Json(FolderReply);
                reply.Headers.Date = clock.Utc + TimeSpan.FromSeconds(date);
                return reply;
            }));
            var provider = Provider(BoundApi(http, clock));
            await provider.ReadOneAsync("/File", default);
            Check.Require(provider.Clock
                == (TimeSpan.FromSeconds(offset), TimeSpan.FromSeconds(rest)),
                $"A date {date} s from this clock after {timestamp} s, {device} s by the clock, "
                + $"proved {provider.Clock}");
        }
    }

    private static async Task StagingAllowsCommit()
    {
        foreach (var (route, bytes) in new (string, byte[]?)[] {
            (DropboxProtocol.UploadSessionStart, []),
            (DropboxProtocol.UploadSessionAppend, []),
            ("files/upload_session/start_batch", null),
            ("files/upload_session/append_batch", [1]) })
        {
            var pending = new TaskCompletionSource<HttpResponseMessage>();
            using var wire = new HttpClient(
                new ReplyWire((request, _) => Routes.NameOf(request.RequestUri) == route
                ? pending.Task
                    : Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Folder"}}""")));
            var provider = Provider(wire);
            using var source = bytes == null ? null : new MemoryStream(bytes);
            var staging = provider.CallRouteAsync(route, "{}", source, bytes?.Length ?? 0, null,
                default);
            var commit = provider.CreateFoldersAsync(["/Folder"], default);
            var concurrent = commit.IsCompleted && !staging.IsCompleted;
            pending.SetResult(await Json("{}"));
            Check.Require((await Arrived("the staged part", staging)).Outcome == Outcome.Done
                && (await Arrived("the folder", commit)).Single().Outcome == Outcome.Done
                && concurrent,
                route + " held the namespace commit slot");
        }
    }

    private static async Task RawReplies()
    {
        var log = new Log();
        var clock = new FakeTimeProvider();
        var calls = 0;
        var rejected = false;
        using var wire = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            calls++;
            var route = Routes.NameOf(request.RequestUri);
            if (route == DropboxProtocol.ListFolderLongpoll)
            {
                rejected = request.Headers.Authorization == null;
                return new(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("not JSON")
                };
            }
            if (route == DropboxProtocol.Upload)
            {
                await request.Content!.CopyToAsync(Stream.Null, ct);
                return await Json("{}");
            }
            if (route == DropboxProtocol.Delete)
                throw new HttpRequestException("lost reply");
            if (route == DropboxProtocol.GetMetadata)
                throw new HttpRequestException("offline");
            if (route == DropboxProtocol.GetSpaceUsage)
                return await Json("{");
            if (route == DropboxProtocol.Download)
                return new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([1]) { Headers = { ContentLength = 2 } }
                };
            if (route == DropboxProtocol.Thumbnails)
                return await Json(JsonSerializer.Serialize(new
                {
                    host = request.RequestUri!.Host
                }));
            return new(HttpStatusCode.Conflict)
            {
                Content =
                    new StringContent("""{"error_summary":"path/not_found/","error":{".tag":"path","path":{".tag":"not_found"}},"other":"private"}""")
            };
        }));
        var scope = BoundApi(wire, clock).CreateAccountScope(log, null,
            "one").WithFixedToken("fixture-access", "one");
        var provider = new DropboxProvider(scope, new Dispatcher(scope));
        Task<(Outcome Outcome, object? Value)> Send(string route) =>
            provider.CallRouteAsync(route, "{}", null, 0, null, default);
        var error = JsonSerializer.SerializeToElement(
            (await Send(DropboxProtocol.ListFolder)).Value);
        Check.Require(error.GetProperty("status").GetInt32() == 409
            && error.GetProperty("error").GetProperty("path").GetProperty(".tag")
            .GetString() == "not_found" &&
            error.GetProperty("error_summary").GetString() == "path/not_found/"
                && !error.GetRawText().Contains("private")
                && !error.GetRawText().Contains("fixture-access") &&
            !error.GetRawText().Contains("Authorization") && log.Waits == 0,
                "read refusal was collapsed, logged, retried or leaked headers");
        var plain = JsonSerializer.SerializeToElement(
            (await Send(DropboxProtocol.ListFolderLongpoll)).Value);
        Check.Require(rejected && plain.GetProperty("status").GetInt32() == 400
            && plain.GetProperty("route").GetString() == DropboxProtocol.ListFolderLongpoll &&
            plain.GetProperty("error_summary").GetString() == "not JSON" && calls == 2,
                "noauth or non-JSON refusal");
        Check.Require((await Send(DropboxProtocol.Delete)).Outcome == Outcome.Lost && calls == 3,
            "lost write replayed");
        Check.Require((await Send(DropboxProtocol.Thumbnails)).Value is JsonElement rpc
            && rpc.GetProperty("host").GetString() == "content.dropboxapi.com",
            "content RPC misrouted");
        using var source = new MemoryStream([1, 2]);
        var oversize = await provider.CallRouteAsync(DropboxProtocol.Upload, "{}", source,
            Routes.ContentRequestBytes + 1, null, default);
        var limit = JsonSerializer.SerializeToElement(oversize.Value);
        Check.Require(oversize.Outcome == Outcome.Permanent && calls == 4
            && limit.GetProperty("size").GetInt64() == Routes.ContentRequestBytes + 1
            && limit.GetProperty("limit").GetInt64() == Routes.ContentRequestBytes,
            "an oversize upload was sent or refused without its limit");
        Check.Require((await provider.CallRouteAsync(DropboxProtocol.Upload, "{}", source, 1, null,
            default)).Outcome != Outcome.Done && calls == 5, "upload ignored its EOF");
        // A read that broke off is a passing fault, named by its kind and never by its text: a short body, an
        // outage and an unreadable reply each by its own.
        foreach (var ((outcome, value), kind) in new[] {
            await provider.CallRouteAsync(DropboxProtocol.Download, "{}", null, 0, Stream.Null,
                default),
            await Send(DropboxProtocol.GetMetadata), await Send(DropboxProtocol.GetSpaceUsage) }
            .Zip(new[] { nameof(EndOfStreamException), nameof(HttpRequestException), "Json" }))
        {
            var broken = JsonSerializer.SerializeToElement(value);
            Check.Require(outcome == Outcome.Transient && !broken.TryGetProperty("status", out _)
                && broken.GetProperty("error").GetString() is { } named
                && named.StartsWith(kind, StringComparison.Ordinal) && named.EndsWith("Exception",
                StringComparison.Ordinal) && !broken.GetRawText().Contains("offline"),
                $"a short download, an outage or an unreadable reply was not a passing fault named {kind}: "
                + broken.GetRawText());
        }
        // A full disk is a failure of this device, not of the connection.
        try
        {
            await provider.CallRouteAsync(DropboxProtocol.Download, "{}", null, 0, new FullDisk(),
                default);
            throw new InvalidDataException("a local failure was reported as Dropbox's");
        }
        catch (IOException ex) when (ex.Message == nameof(FullDisk)) { }
    }

    private sealed class FullDisk : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            throw new IOException(nameof(FullDisk));
    }

    private static async Task NamespaceCommit(bool cancel, bool raw = false)
    {
        var clock = new FakeTimeProvider();
        using var stop = new CancellationTokenSource();
        int polls = 0, submissions = 0;
        using var wire = new HttpClient(new ReplyWire((request, _) =>
        {
            switch (Routes.NameOf(request.RequestUri))
            {
                case DropboxProtocol.GetMetadata:
                    return Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests));
                case DropboxProtocol.CreateFolder:
                    return Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Folder"}}""");
                case DropboxProtocol.DeleteBatch:
                    submissions++;
                    return Json("""{".tag":"async_job_id","async_job_id":"job"}""");
                case DropboxProtocol.DeleteBatchCheck:
                    if (++polls == 2)
                        return Task.FromResult(DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests));
                    return Json(polls == 1 ? """{".tag":"in_progress"}"""
                        : """{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/A"}},{".tag":"success","metadata":{"path_display":"/B"}}]}""");
                default:
                    throw new InvalidOperationException();
            }
        }));
        var a = BoundApi(wire, clock).CreateAccountScope(new Log(), null, "one");
        var b = a.CreateAccountScope(new Log(), null, "one");
        var provider = new DropboxProvider(a, new Dispatcher(a));
        var peer = new DropboxProvider(b, new Dispatcher(b));
        await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
        var queued = provider.CreateFoldersAsync(["/Folder"], stop.Token);
        Check.Require((await Arrived("the other account's folder",
            peer.CreateFoldersAsync(["/Folder"], stop.Token))).Single().Outcome == Outcome.Done
            && !queued.IsCompleted, "unsent Create held the namespace");
        Check.Require(clock.AdvanceToNextTimer()
            && (await Arrived("the paused folder", queued)).Single().Outcome == Outcome.Done,
            "paused Create did not resume");
        async Task<bool> Delete()
        {
            var expected = cancel ? Outcome.Lost : Outcome.Done;
            if (!raw)
                return await provider.DeleteAsync([new("/A", "r"), new("/B", "s")], stop.Token)
                    is [var x, var y] && x.Outcome == expected && y.Outcome == expected;
            var result = await provider.CallRouteAsync(DropboxProtocol.DeleteBatch, "{}", null, 0,
                null, stop.Token);
            return result.Outcome == expected
                && JsonSerializer.SerializeToElement(result.Value).GetProperty("async_job_id")
                .GetString() == "job";
        }
        var job = Delete();
        var next = peer.CreateFoldersAsync(["/Folder"], default);
        Check.Require(!next.IsCompleted && !job.IsCompleted && polls == 2
            && (await Arrived("the folder in another namespace",
                Provider(b.WithFixedToken("fixture", "two")).CreateFoldersAsync(["/Folder"],
                default))).Single().Outcome == Outcome.Done,
            "outstanding job did not isolate its namespace");
        if (cancel)
            stop.Cancel();
        else
            Check.Require(clock.AdvanceToNextTimer(), "missing settlement pause");
        Check.Require(await Arrived("the end of the job", job)
            && (await Arrived("the folder behind the job", next)).Single().Outcome == Outcome.Done
            && polls == (cancel ? 2 : 3) && submissions == 1,
            "job replay, overlap or wrong settlement");
    }
}
