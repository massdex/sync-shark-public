using System.Net;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Sends Dropbox operations, with admission shared by authorization and namespace.</summary>
public sealed class DropboxApi
{
    private const int DateResolutionSeconds = 1;
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    internal TimeProvider Clock => clock;
    internal EngineSettings Settings { get; }
    private readonly ILog log;
    private readonly string ns;
    internal string RootId => "ns:"+ns;
    private readonly Func<CancellationToken, ValueTask<string?>>? source;
    public RateLimit Limiter { get; }
    private readonly object clockLock = new();
    private long? lastReceipt;
    private (TimeSpan, TimeSpan)? sample;
    public (TimeSpan Offset, TimeSpan Uncertainty)? ClockOffset { get { lock (clockLock) return sample; } }

    public DropboxApi(HttpClient http, TimeProvider clock, EngineSettings settings, ILog log)
        : this(http, clock, settings, log, new RateLimit(clock, settings), null, string.Empty) { }
    private DropboxApi(HttpClient http, TimeProvider clock, EngineSettings settings, ILog log, RateLimit limiter, Func<CancellationToken, ValueTask<string?>>? source, string ns) =>
        (this.http, this.clock, Settings, this.log, Limiter, this.source, this.ns) = (http, clock, settings, log, limiter, source, ns);
    /// <summary>Create once per linked authorization, not once per pair or token refresh.</summary>
    public DropboxApi CreateAccountScope(ILog log, Func<CancellationToken, ValueTask<string?>>? accessToken, string pathRootNamespaceId) =>
        new(http, clock, Settings, log, Limiter.NewAuthorization(), accessToken, pathRootNamespaceId);
    /// <summary>Binds a bearer without creating another authorization or refreshing it during a prepared request.</summary>
    public DropboxApi WithBearer(Func<CancellationToken, ValueTask<string?>> accessToken, string namespaceId) =>
        new(http, clock, Settings, log, Limiter, accessToken, namespaceId);
    public DropboxApi ForNamespace(string namespaceId) => new(http, clock, Settings, log, Limiter, source, namespaceId);

    /// <summary>The dispatcher holds this through submission and asynchronous job completion.</summary>
    public async Task<T> CommitAsync<T>(Func<CancellationToken, Task<T>> commit, CancellationToken ct)
    {
        var gate = Limiter.Commit(ns);
        while (true) {
            await Limiter.WaitAsync(ns, false, ct).ConfigureAwait(false);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            if (Limiter.Remaining(ns, false) == TimeSpan.Zero) break;
            gate.Release();
        }
        try { return await commit(ct).ConfigureAwait(false); } finally { gate.Release(); }
    }
    internal static bool IsStaging(string route) => route is DropboxProtocol.UploadSessionStart or DropboxProtocol.UploadSessionAppend;

    /// <summary>Submits one write and distinguishes a provider refusal from an unknown effect.</summary>
    public async Task<(JsonElement Body, WriteResult? Failure)> WriteAsync(string route, string argument, HttpContent? upload, CancellationToken ct, int failures = 1,string? itemPath=null, Action<object>? refused=null)
    {
        if (Routes.PolicyOf(route) != Routes.Policy.Write) throw new ArgumentException(nameof(route));
        await using var transfer = upload == null ? null : await Limiter.AdmitAsync(ct).ConfigureAwait(false);
        var result = await SendAsync(route, argument, upload, failures, ct,itemPath,refused).ConfigureAwait(false);
        using var response = result.Response;
        if (result.Failure != null) return (default, result.Failure);
        try {
            var body = await DropboxReply.ReadAsync(response!.Content, ct).ConfigureAwait(false);
            if (route == DropboxProtocol.Upload) Limiter.TransferFinished(true);
            return (body, null);
        }
        catch (OperationCanceledException) when(ct.IsCancellationRequested && !IsStaging(route)){return (default,DropboxErrors.Unknown);}
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is JsonException or IOException or HttpRequestException or OperationCanceledException)
        { return (default, DropboxErrors.Unknown); }
    }
    /// <summary>Reads an RPC reply, applying feed retry policy for listing and longpoll.</summary>
    public Task<JsonElement> CallJsonAsync(string route, string argument, CancellationToken ct,string? itemPath=null) =>
        CallJsonAsync(route, argument, static body => body, ct,itemPath:itemPath);
    internal async Task<T> CallJsonAsync<T>(string route, string argument, Func<JsonElement,T> decode, CancellationToken ct,bool retryFeed=true,string? itemPath=null, Action<object>? refused=null)
    {
        Routes.RequireStyle(route, Routes.Style.Rpc);
        if (Routes.PolicyOf(route) != Routes.Policy.Read) throw new ArgumentException(nameof(route));
        bool feed = route is DropboxProtocol.ListFolder or DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll;
        for (int failures = 1; ; failures++)
        {
            try
            {
                using var response = (await SendAsync(route, argument, null, failures, ct,itemPath,refused).ConfigureAwait(false)).Response!;
                return decode(await DropboxReply.ReadAsync(response.Content, ct).ConfigureAwait(false));
            }
            catch (Exception e) when (retryFeed && feed && !ct.IsCancellationRequested && e is not (ListingCursorResetException or RemoteReadStoppedException or FileNotFoundException))
            {
                bool limited = e is HttpRequestException {StatusCode:HttpStatusCode.TooManyRequests};
                if (!limited) log.Line(LogLine.Of("Wait", route, "", string.Concat(e.GetType().Name, ": ", e.Message), nameof(Outcome.Transient)));
                await Limiter.WaitForRetryAsync(failures, e.Data[nameof(DropboxProtocol.RetryAfter)] as TimeSpan?, ct, limited,itemPath).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e.GetBaseException() is TimeoutException)
            { e.Data[typeof(WriteResult)] = DropboxErrors.Classify(HttpStatusCode.RequestTimeout, default, false); throw; }
        }
    }
    /// <summary>Send the prepared sign-in or refresh request; only the bootstrap endpoints accept it.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri != Routes.Endpoint(DropboxProtocol.TokenPath) && Routes.NameOf(request.RequestUri) != DropboxProtocol.GetCurrentAccount) throw new ArgumentException(nameof(request));
        await Limiter.WaitAsync(ns, false, ct).ConfigureAwait(false);
        var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        try {
            if (response.StatusCode == HttpStatusCode.TooManyRequests) {
                // The prepared caller owns the buffered response and must still be able to read the refusal.
                var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                try { await RefusalAsync(response, 1, ct).ConfigureAwait(false); }
                finally { stream.Position = 0; }
            }
            return response;
        } catch { response.Dispose(); throw; }
    }
    public Task<(bool Changes, TimeSpan? Backoff)> LongpollAsync(string cursor, CancellationToken ct,bool retryFeed=true) =>
        CallJsonAsync<(bool, TimeSpan?)>(DropboxProtocol.ListFolderLongpoll,
            JsonSerializer.Serialize(new { cursor, timeout = DropboxHttp.LongpollMaxSeconds }),
            body => (body.GetProperty(DropboxProtocol.Changes).GetBoolean(), body.TryGetProperty(DropboxProtocol.Backoff, out var backoff)
                ? TimeSpan.FromSeconds(backoff.GetInt32()) : null), ct,retryFeed);
    public async Task<Stream> DownloadAsync(string path, string rev, CancellationToken ct) => (await ContentAsync(DropboxProtocol.Download,path,rev,ct)).Body;
    internal async Task<(Stream Body,long? Size)> ContentAsync(string route,string path,string? rev,CancellationToken ct)
    {
        var argument=JsonSerializer.Serialize(new {path=rev==null?path:DropboxProtocol.RevisionPrefix+rev});
        var opened = await OpenContentAsync(route,argument,path,rev,ct,null);
        return (opened.Body,opened.Size);
    }
    internal async Task<(Stream Body,long? Size,JsonElement? Metadata)> OpenContentAsync(string route,string argument,
        string? path,string? rev,CancellationToken ct,Action<object>? refused)
    {
        Routes.RequireStyle(route, Routes.Style.Download);
        if (Routes.PolicyOf(route) != Routes.Policy.Read) throw new ArgumentException(nameof(route));
        var slot=await Limiter.AdmitAsync(ct).ConfigureAwait(false);
        try {
            var response=(await SendAsync(route,argument,null,1,ct,path,refused).ConfigureAwait(false)).Response!;
            try {
                JsonElement? metadata = rev != null || path == null && response.Headers.Contains(DropboxProtocol.ResultHeader)
                    ? JsonSerializer.Deserialize<JsonElement>(response.Headers.GetValues(DropboxProtocol.ResultHeader).Single()) : null;
                if (rev != null && DropboxEntries.Required(metadata!.Value,DropboxProtocol.Rev)!=rev)
                    throw new ItemFailedException(path!,TextKey.DownloadRevisionMismatch,null);
                var size=response.Content.Headers.ContentLength;
                return (new ResponseStream().Open(response,await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),ct,
                    outcome=>{Limiter.TransferFinished(outcome==ResponseStream.BodyOutcome.Completed);slot.DisposeAsync().GetAwaiter().GetResult();}),size,metadata);
            } catch { response.Dispose(); throw; }
        } catch { await slot.DisposeAsync().ConfigureAwait(false); throw; }
    }
    // One request: bind the bearer, send once, classify the reply and drop a rejected bearer; callers own retries.
    private async Task<(HttpResponseMessage? Response, WriteResult? Failure)> SendAsync(string route, string argument, HttpContent? upload, int failures, CancellationToken ct,string? itemPath,Action<object>? refused)
    {
        using var request = DropboxHttp.Request(route, argument, upload);
        bool write = Routes.PolicyOf(route) == Routes.Policy.Write;
        bool sent = false;
        HttpResponseMessage? response = null;
        try
        {
            await DropboxHttp.BindAsync(request, route, ns, source, ct).ConfigureAwait(false);
            await Limiter.WaitAsync(ns, write, ct,itemPath).ConfigureAwait(false);
            var start = clock.GetTimestamp(); sent = true;
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            ObserveServerClock(response,start);
            if (response.IsSuccessStatusCode) { var ok = response; response = null; return (ok, null); }
            var status = response.StatusCode;
            if (status == HttpStatusCode.Unauthorized && request.Headers.Authorization is { Scheme: DropboxProtocol.BearerScheme, Parameter: {} rejected }
                && source?.Target is RefreshingAccessTokenSource cache)
                await cache.ExpireAsync(rejected, ct).ConfigureAwait(false);
            var (body, wait) = await RefusalAsync(response, failures, ct).ConfigureAwait(false);
            return ClassifyRefusal(route, status, body, write, wait, refused);
        }
        catch (OperationCanceledException) when(write && sent && ct.IsCancellationRequested && !IsStaging(route))
        { return (null,DropboxErrors.Unknown); }
        catch (Exception ex) when (write && !ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException)
        { return (null, sent ? DropboxErrors.Unknown : DropboxErrors.Failure(Outcome.Transient, TextKey.DropboxRefused)); }
        finally { response?.Dispose(); }
    }

    private static (HttpResponseMessage? Response, WriteResult? Failure) ClassifyRefusal(
        string route, HttpStatusCode status, JsonElement body, bool write, TimeSpan? wait, Action<object>? refused)
    {
        if (refused != null) {
            var error = DropboxErrors.Field(body, DropboxProtocol.Error);
            refused(new { route, status = (int)status,
                error_summary = DropboxProtocol.StringValue(DropboxErrors.Field(body, DropboxProtocol.ErrorSummary)),
                error = error.ValueKind == JsonValueKind.Undefined ? (JsonElement?)null : error });
        }
        if (route is DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll && status == HttpStatusCode.Conflict &&
            DropboxErrors.Union(DropboxErrors.Field(body, DropboxProtocol.Error)) == DropboxProtocol.TagReset)
            throw new ListingCursorResetException(new HttpRequestException(null, null, status));
        // A missing pair root is caught by RootIdAsync at every Repair start; a missing sub-folder only ends that listing.
        if (DropboxErrors.MissingRead(route, status, body)) throw new FileNotFoundException();
        var failure = DropboxErrors.Classify(status, body, write, wait);
        if (write) return (null, failure);
        if (route == DropboxProtocol.Download && failure.Outcome == Outcome.Changed) throw new FileNotFoundException();
        var refusal = new HttpRequestException(Text.Get(TextKey.ProviderFailure, (TextArg.Name, route),
            (TextArg.Count, ((int)status).ToString(System.Globalization.CultureInfo.InvariantCulture)),
            (TextArg.Message, failure.Error!)), null, status);
        refusal.Data[typeof(WriteResult)] = failure;
        if (wait != null) refusal.Data[nameof(DropboxProtocol.RetryAfter)] = wait;
        throw refusal;
    }

    private void ObserveServerClock(HttpResponseMessage response,long start) {
        var receipt = clock.GetTimestamp(); var now = clock.GetUtcNow();
        if (response.Headers.Date is { } date && response.IsSuccessStatusCode)
            lock (clockLock) if (lastReceipt == null || receipt >= lastReceipt) {
                lastReceipt = receipt; sample = (date - now, clock.GetElapsedTime(start, receipt) + TimeSpan.FromSeconds(DateResolutionSeconds)); // HTTP Date has second precision.
            }
    }
    private async Task<(JsonElement Body, TimeSpan? Wait)> RefusalAsync(HttpResponseMessage response, int failures, CancellationToken ct)
    {
        JsonElement body = default;
        try { body = await DropboxReply.ReadAsync(response.Content, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException) { /* Status and headers remain evidence. */ }
        var status = response.StatusCode;
        var wait = DropboxProtocol.ProviderWait(DropboxHttp.RetryAfter(response, clock), body);
        if (status == HttpStatusCode.TooManyRequests) wait = Limiter.Pause(ns, DropboxErrors.NamespaceBusy(body), wait, failures, log);
        return (body, wait);
    }
}
