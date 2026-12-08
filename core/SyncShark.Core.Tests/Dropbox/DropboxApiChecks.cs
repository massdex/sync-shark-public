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
        Check.Require(activity.Wait is {Kind:PairActivityKind.WaitForDropbox,RetryAtUtc:not null} && !read.IsCompleted && handler.Calls == before, "different route bypassed authorization wait"); stop.Cancel();
        try { await read; throw new InvalidDataException("cancellation ignored"); } catch (OperationCanceledException) { }
        await b.CallJsonAsync(DropboxProtocol.ListFolder, "{}", default);
        Check.Require(b.ClockOffset is { Offset.TotalDays: < -1, Uncertainty.TotalSeconds: >= 1 } && log.Waits == 2, "server clock or duplicate wait logs");
        var finish = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = a.CommitAsync(_ => finish.Task, default); var second = b.CommitAsync(_ => Task.FromResult(2), default);
        Check.Require(!second.IsCompleted && await other.CommitAsync(_ => Task.FromResult(3), default) == 3, "namespace commit overlap or global lock");
        finish.SetResult(1); Check.Require(await first == 1 && await second == 2, "commit gate did not release");
    }
}
