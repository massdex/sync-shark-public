using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxApiChecks
{
    private sealed class Log : ILog { public int Waits; public void Line(string text) => Waits++; }
    private sealed class Handler : HttpMessageHandler
    {
        public string? Busy;
        public HttpRequestException? Outage;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "{}";
        public int Calls;
        public readonly DateTimeOffset Date = DateTimeOffset.UnixEpoch;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Outage != null) throw Outage;
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.Download)
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body),
                    Headers = { { "Dropbox-API-Result", """{"rev":"first"}""" } } };
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolderLongpoll)
            {
                using var args = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Check.Require(args.RootElement.GetProperty("timeout").GetInt32() == 30, "wrong longpoll request timeout");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"changes":false}""") };
            }
            if (Busy == null) return new HttpResponseMessage(Status) { Content = new StringContent(Body), Headers = { Date = Date } };
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{\"error\":{\"reason\":{\".tag\":\"" + Busy + "\"}}}") };
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1)); Busy = null; return reply;
        }
    }
    public static async Task Run()
    {
        var handler = new Handler(); using var http = new HttpClient(handler); var log = new Log();
        var host = new DropboxApi(http, TimeProvider.System, SettingsParser.Load(), log);
        var a = host.CreateAccountScope(log, null, "one"); var b = host.CreateAccountScope(log, null, "one"); var other = a.ForNamespace("two");
        var provider = new DropboxProvider(a, new Dispatcher(a));
        using (var body = await provider.DownloadAsync("/file", "first", default))
        using (var reader = new StreamReader(body))
            Check.Require(await reader.ReadToEndAsync() == handler.Body, "matching revision lost download body");
        try {
            using var body = await provider.DownloadAsync("/file", "second", default);
            throw new InvalidOperationException("wrong revision returned a stream with identical content");
        } catch (ItemFailedException e) when (e.Cause == TextKey.DownloadRevisionMismatch && e.Path == "/file") { }
        await a.LongpollAsync("cursor", default);
        handler.Outage = new HttpRequestException("synthetic network outage");
        // Feed reads retry by default; one-shot reads still surface the failure.
        try { await a.CallJsonAsync(DropboxProtocol.GetMetadata, "{}", default); throw new InvalidDataException("read hid outage"); }
        catch (HttpRequestException ex) when (ReferenceEquals(ex, handler.Outage)) { }
        handler.Outage = null; handler.Status = HttpStatusCode.ServiceUnavailable;
        try { await a.CallJsonAsync(DropboxProtocol.GetMetadata, "{}", default); throw new InvalidDataException("read hid HTTP status"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable && ex.Message.Contains("503", StringComparison.Ordinal)) { }
        handler.Status = HttpStatusCode.Conflict;
        foreach (var route in new[] { DropboxProtocol.GetMetadata, DropboxProtocol.ListRevisions })
        {
            handler.Body = """{"error_summary":"path/not_found/","error":{".tag":"path","path":{".tag":"not_found"}}}""";
            try { await a.CallJsonAsync(route, "{}", default); throw new InvalidDataException($"{route}: absent path accepted"); }
            catch (FileNotFoundException) { }
            handler.Body = """{"error_summary":"path/malformed_path/","error":{".tag":"path","path":{".tag":"malformed_path"}}}""";
            try { await a.CallJsonAsync(route, "{}", default); throw new InvalidDataException($"{route}: malformed path accepted"); }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Conflict) { }
        }
        handler.Status = HttpStatusCode.OK; handler.Body = "{}";
        handler.Busy = DropboxProtocol.TooManyWriteOperations;
        var refusal = await a.WriteAsync(DropboxProtocol.Delete, "{}", null, default);
        Check.Require(refusal.Failure is { Outcome: Outcome.Transient, Wait: { TotalHours: 1 } }, "429 wait not returned");
        await b.CallJsonAsync(DropboxProtocol.GetMetadata, "{}", default); await other.WriteAsync(DropboxProtocol.Delete, "{}", null, default);
        Check.Require(other.Limiter.Remaining("two", true) == default && b.Limiter.Remaining("one", true) > default(TimeSpan), "lock scope");
        handler.Busy = DropboxProtocol.TooManyRequests; await other.WriteAsync(DropboxProtocol.Delete, "{}", null, default);
        var before = handler.Calls; using var stop = new CancellationTokenSource();
        var activity=PairActivitySlot.Current.Value=new();
        var read = a.CallJsonAsync(DropboxProtocol.ListFolder, "{}", stop.Token);
        Check.Require(activity.Wait is {Kind:PairActivityKind.WaitForDropbox,RetryAtUtc:not null} && !read.IsCompleted && handler.Calls == before, "different route bypassed authorization wait");
        using var refresh = new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint("oauth2/token"));
        using var verify = new HttpRequestMessage(HttpMethod.Post, Routes.Endpoint(DropboxProtocol.GetCurrentAccount));
        var refreshing = a.SendAsync(refresh, stop.Token); var verifying = a.SendAsync(verify, stop.Token);
        Check.Require(!refreshing.IsCompleted && !verifying.IsCompleted && handler.Calls == before, "prepared request bypassed linked authorization pause");
        stop.Cancel();
        try { await Task.WhenAll(refreshing, verifying); throw new InvalidDataException("prepared wait ignored cancellation"); } catch (OperationCanceledException) { }
        try { await read; throw new InvalidDataException("cancellation ignored"); } catch (OperationCanceledException) { }
        await b.CallJsonAsync(DropboxProtocol.ListFolder, "{}", default);
        Check.Require(b.ClockOffset is { Offset.TotalDays: < -1, Uncertainty.TotalSeconds: >= 1 } && log.Waits == 2, "server clock or duplicate wait logs");
        handler.Busy=DropboxProtocol.TooManyRequests;
        using(var grant=new HttpRequestMessage(HttpMethod.Post,Routes.Endpoint("oauth2/token")))
        using(var response=await b.SendAsync(grant,default)) {
            using var body=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            Check.Require(body.RootElement.GetProperty("error").ValueKind==JsonValueKind.Object && b.Limiter.Remaining("one",false)>TimeSpan.Zero,"token refusal lost its body or authorization floor");
        }
        var feedLog = new Log(); var feed = host.CreateAccountScope(feedLog,null,"feed");
        handler.Busy = DropboxProtocol.TooManyRequests;
        using var cancelled = new CancellationTokenSource();
        var waiting = feed.CallJsonAsync(DropboxProtocol.ListFolder,"{}",cancelled.Token);
        Check.Require(feedLog.Waits==1 && !waiting.IsCompleted,"One feed 429 must have only its limiter pause");
        cancelled.Cancel();
        try { await waiting; throw new InvalidDataException("Feed ignored cancellation"); } catch(OperationCanceledException) { }
        await NamespaceCommit(false); await NamespaceCommit(true);
    }

    private static async Task NamespaceCommit(bool cancel)
    {
        var clock = new TestDoubles.FakeTimeProvider(); DropboxApi a = null!;
        using var stop = new CancellationTokenSource(); int polls = 0, submissions = 0;
        using var wire = new HttpClient(new ReplyWire((request,_) => {
            switch (Routes.NameOf(request.RequestUri)) {
                case DropboxProtocol.CreateFolder: return Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Folder"}}""");
                case DropboxProtocol.DeleteBatch: submissions++; return Json("""{".tag":"async_job_id","async_job_id":"job"}""");
                case DropboxProtocol.DeleteBatchCheck:
                    if (++polls == 2) a.Limiter.Pause("one",false,TimeSpan.FromHours(1),1);
                    return Json(polls <= 2 ? """{".tag":"in_progress"}""" : """{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/A"}},{".tag":"success","metadata":{"path_display":"/B"}}]}""");
                default: throw new InvalidOperationException();
            }
        }));
        a = BoundApi(wire,clock).CreateAccountScope(new Log(),null,"one"); var b = a.CreateAccountScope(new Log(),null,"one");
        var provider = new DropboxProvider(a,new Dispatcher(a)); var peer = new DropboxProvider(b,new Dispatcher(b));
        a.Limiter.Pause("one",false,TimeSpan.FromHours(1),1);
        var queued = provider.CreateFoldersAsync(["/Folder"],stop.Token);
        Check.Require((await peer.CreateFoldersAsync(["/Folder"],stop.Token).WaitAsync(TimeSpan.FromSeconds(5))).Single().Outcome == Outcome.Done && !queued.IsCompleted,"unsent Create held the namespace");
        Check.Require(clock.AdvanceToNextTimer() && (await queued).Single().Outcome == Outcome.Done,"paused Create did not resume");
        var job = provider.DeleteAsync([new("/A","r"),new("/B","s")],stop.Token); var next = peer.CreateFoldersAsync(["/Folder"],default);
        Check.Require(!next.IsCompleted && !job.IsCompleted && polls == 2 && await b.ForNamespace("two").CommitAsync(_=>Task.FromResult(true),default),"outstanding job did not isolate its namespace");
        if (cancel) stop.Cancel(); else Check.Require(clock.AdvanceToNextTimer(),"missing settlement pause");
        var expected = cancel ? Outcome.Lost : Outcome.Done;
        Check.Require(await job is [var x,var y] && x.Outcome == expected && y.Outcome == expected && (await next).Single().Outcome == Outcome.Done && polls == (cancel ? 2 : 3) && submissions == 1,"job replay, overlap or wrong settlement");
    }
}
