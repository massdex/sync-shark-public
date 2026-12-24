using System.Net;
using System.Net.Mime;
using System.Text;
using System.Text.Json;

namespace SyncShark.Dropbox;

/// <summary>Sends Dropbox operations, with admission shared by authorization and
/// namespace.</summary>
// One type: every request passes the same limiter, bearer and clock, and its refusal feeds them back.
public sealed class DropboxApi
{
    private readonly HttpClient http;
    internal TimeProvider Clock { get; }
    internal EngineSettings Settings { get; }
    private readonly ILog log;
    private readonly string ns;
    internal string Namespace => ns;
    internal string RootId => DropboxProtocol.NamespacePrefix + ns;
    // A signed-in connection renews its token through the source; a verified account's one lookup
    // carries a fixed token.
    private readonly RefreshingAccessTokenSource? source;
    private readonly string? fixedToken;
    internal RateLimit Limiter { get; }
    internal ServerClock ServerClock { get; }

    /// <summary>The transport of a whole host, before any account is linked.</summary>
    public DropboxApi(HttpClient http, TimeProvider clock, EngineSettings settings, ILog log)
        : this(http, clock, settings, log, new RateLimit(clock, settings), null, null,
            string.Empty) { }
    private DropboxApi(HttpClient http, TimeProvider clock, EngineSettings settings, ILog log,
        RateLimit limiter,
        RefreshingAccessTokenSource? source, string? fixedToken, string ns) =>
        (this.http, Clock, Settings, this.log, Limiter, ServerClock, this.source, this.fixedToken,
            this.ns) =
        (http, clock, settings, log, limiter, new ServerClock(clock), source, fixedToken, ns);
    /// <summary>Create once per linked authorization, not once per pair or token refresh.</summary>
    public DropboxApi CreateAccountScope(ILog log, RefreshingAccessTokenSource? accessToken,
        string pathRootNamespaceId) =>
        new(http, Clock, Settings, log, Limiter.NewAuthorization(), accessToken, null,
            pathRootNamespaceId);
    /// <summary>Binds a bearer without creating another authorization or refreshing it during a
    /// prepared request.</summary>
    public DropboxApi WithBearer(RefreshingAccessTokenSource accessToken, string namespaceId) =>
        new(http, Clock, Settings, log, Limiter, accessToken, null, namespaceId);
    /// <summary>Binds one already verified token, which is never renewed, within the same
    /// authorization.</summary>
    internal DropboxApi WithFixedToken(string accessToken, string namespaceId) =>
        new(http, Clock, Settings, log, Limiter, null, accessToken, namespaceId);

    /// <summary>The dispatcher holds this through submission and asynchronous job
    /// completion.</summary>
    internal async Task<T> CommitAsync<T>(Func<CancellationToken, Task<T>> commit,
        CancellationToken ct)
    {
        var gate = Limiter.Commit(ns);
        while (true)
        {
            await Limiter.WaitAsync(ns, false, ct).ConfigureAwait(false);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            if (Limiter.Remaining(ns, false) == TimeSpan.Zero)
                break;
            gate.Release();
        }
        try
        {
            return await commit(ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
    internal static bool IsStaging(string route) =>
        route is DropboxProtocol.UploadSessionStart or DropboxProtocol.UploadSessionAppend;

    /// <summary>Logs the step and the answer that leave a sent job without a confirmed outcome. A
    /// staged part commits nothing, and a local read failure is reported as itself. Activity does not
    /// show this kind of line.</summary>
    internal WriteResult Unclear(string route, string answer, HttpContent? upload = null)
    {
        if (!IsStaging(route) && upload is not UploadContent.Body { Failure: not null })
            log.Line(LogLine.Of(LogLine.StageKind, route, "", answer, nameof(Outcome.Lost)));
        return DropboxErrors.Unknown;
    }
    /// <summary>Returns the results, logging once when the reply left one of them
    /// unclear.</summary>
    internal IReadOnlyList<WriteResult> Confirmed(string route, JsonElement reply,
        IReadOnlyList<WriteResult> results)
    {
        if (results.Any(result => result.Outcome == Outcome.Lost))
            Unclear(route, DropboxErrors.Answer(HttpStatusCode.OK, reply));
        return results;
    }

    /// <summary>Submits one write and distinguishes a provider refusal from an unknown effect. A
    /// confirm runs after the last wait; a no sends nothing.</summary>
    internal async Task<(JsonElement Body, WriteResult? Failure)> WriteAsync(string route,
        string argument, HttpContent? upload, CancellationToken ct, string? itemPath = null,
        Action<DropboxRefusal>? refused = null,
        Func<CancellationToken, Task<bool>>? confirm = null)
    {
        if (Routes.PolicyOf(route) != Routes.Policy.Write)
            throw new ArgumentException(nameof(route));
        // A commit holds the namespace: without bytes to send it must not wait behind transfers.
        using var transfer = upload is null or { Headers.ContentLength: 0 } ? null
            : await Limiter.Transfers.AdmitAsync(ct).ConfigureAwait(false);
        var result = await SendAsync(route, argument, upload, 1, ct, itemPath, refused,
            confirm).ConfigureAwait(false);
        using var response = result.Response;
        if (result.Failure != null)
            return (default, result.Failure);
        try
        {
            var body = await DropboxReply.ReadAsync(response!.Content, ct).ConfigureAwait(false);
            if (route == DropboxProtocol.Upload)
                Limiter.Transfers.Finished(true);
            return (body, null);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested && !IsStaging(route))
        {
            return (default, Unclear(route, DropboxErrors.Answer(ex)));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is JsonException or IOException or HttpRequestException
            or OperationCanceledException)
        {
            return (default, Unclear(route, DropboxErrors.Answer(ex)));
        }
    }
    /// <summary>Reads an RPC reply, applying feed retry policy for listing and longpoll.</summary>
    internal Task<JsonElement> CallJsonAsync(string route, string argument, CancellationToken ct,
        string? itemPath = null) =>
        CallJsonAsync(route, argument, static body => body, ct, itemPath: itemPath);
    // One function: one loop owns the count of failures, the wait and the next try of one read.
    internal async Task<T> CallJsonAsync<T>(string route, string argument,
        Func<JsonElement, T> decode, CancellationToken ct, bool retryFeed = true,
        string? itemPath = null, Action<DropboxRefusal>? refused = null)
    {
        Routes.RequireStyle(route, Routes.Style.Rpc);
        if (Routes.PolicyOf(route) != Routes.Policy.Read)
            throw new ArgumentException(nameof(route));
        bool feed = route is DropboxProtocol.ListFolder or DropboxProtocol.ListFolderContinue
            or DropboxProtocol.ListFolderLongpoll;
        for (int failures = 1; ; failures++)
        {
            try
            {
                using var response = (await SendAsync(route, argument, null, failures, ct, itemPath,
                    refused).ConfigureAwait(false)).Response!;
                return decode(await DropboxReply.ReadAsync(response.Content,
                    ct).ConfigureAwait(false));
            }
            catch (Exception e) when (retryFeed && feed && !ct.IsCancellationRequested
                && e is not (ListingCursorResetException or RemoteReadStoppedException
                or FileNotFoundException))
            {
                bool limited = e
                    is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests };
                if (!limited)
                    log.Line(LogLine.Of("Wait", route, "",
                        WriteResult.LogRefusal(log, route, "", e) ? Text.Get(TextKey.WaitItemRetry)
                            : string.Concat(e.GetType().Name, ": ", e.Message),
                        nameof(Outcome.Transient)));
                await Limiter.WaitForRetryAsync(failures,
                    (e as DropboxRefusedException)?.Wait, ct, limited,
                    itemPath).ConfigureAwait(false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested
                && e.GetBaseException() is TimeoutException)
            {
                throw new DropboxRefusedException(e.Message, null,
                    DropboxErrors.Classify(HttpStatusCode.RequestTimeout, default, false),
                    e.GetType().Name, null, e);
            }
        }
    }
    /// <summary>Send the prepared sign-in or refresh request; only the bootstrap endpoints accept
    /// it.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken ct)
    {
        if (request.RequestUri != Routes.Endpoint(DropboxProtocol.TokenPath)
            && Routes.NameOf(request.RequestUri) != DropboxProtocol.GetCurrentAccount)
            throw new ArgumentException(nameof(request));
        await Limiter.WaitAsync(ns, false, ct).ConfigureAwait(false);
        var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                await RefusalAsync(response, 1, ct).ConfigureAwait(false);
            }
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
    /// <summary>Waits for a change behind the cursor, and for how long Dropbox asks to stay away
    /// afterwards.</summary>
    internal Task<(bool Changes, TimeSpan? Backoff)> LongpollAsync(string cursor,
        CancellationToken ct, bool retryFeed = true) =>
        CallJsonAsync<(bool, TimeSpan?)>(DropboxProtocol.ListFolderLongpoll,
            JsonSerializer.Serialize(new
            {
                cursor,
                timeout = DropboxHttp.LongpollMaxSeconds
            }),
            body => (body.GetProperty(DropboxProtocol.Changes).GetBoolean(),
                body.TryGetProperty(DropboxProtocol.Backoff, out var backoff)
                ? TimeSpan.FromSeconds(backoff.GetInt32()) : null), ct, retryFeed);
    // One request: bind the bearer, send once, classify the reply and drop a rejected bearer;
    // callers own retries.
    internal async Task<(HttpResponseMessage? Response, WriteResult? Failure)> SendAsync(
        string route, string argument, HttpContent? upload, int failures, CancellationToken ct,
        string? itemPath, Action<DropboxRefusal>? refused,
        Func<CancellationToken, Task<bool>>? confirm = null)
    {
        using var request = DropboxHttp.Request(route, argument, upload);
        bool write = Routes.PolicyOf(route) == Routes.Policy.Write;
        bool sent = false;
        HttpResponseMessage? response = null;
        try
        {
            var bearer = Routes.IsNoAuth(route) ? null : source == null ? fixedToken
                : await source.GetAccessTokenAsync(ct).ConfigureAwait(false);
            DropboxHttp.Bind(request, route, ns, bearer);
            await Limiter.WaitAsync(ns, write, ct, itemPath).ConfigureAwait(false);
            if (confirm != null && !await confirm(ct).ConfigureAwait(false))
                return (null, DropboxErrors.Failure(Outcome.Changed, TextKey.FailChanged));
            var start = Clock.GetTimestamp();
            sent = true;
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            ServerClock.Observe(response, start);
            if (response.IsSuccessStatusCode)
            {
                var ok = response;
                response = null;
                return (ok, null);
            }
            var status = response.StatusCode;
            if (status == HttpStatusCode.Unauthorized && source != null && bearer != null)
                await source.ExpireAsync(bearer, ct).ConfigureAwait(false);
            var (body, reason, wait) = await RefusalAsync(response, failures,
                ct, whole: refused != null).ConfigureAwait(false);
            var refusal = ClassifyRefusal(route, status, body, reason, write, wait, refused);
            // An unclear outcome has its own line, which never holds Dropbox's text: that can name a
            // path.
            if (refusal.Failure is { Outcome: Outcome.Lost } && !IsStaging(route))
                Unclear(route, DropboxErrors.Answer(status, body), upload);
            // The reason is evidence for the log, in a kind of line that Activity does not show; a
            // pause has its own line there.
            else if (write && status != HttpStatusCode.TooManyRequests)
                log.Line(LogLine.Of(LogLine.StageKind, route, itemPath ?? "",
                    reason ?? "", status.ToString()));
            return refusal;
        }
        catch (OperationCanceledException ex)
            when (write && sent && ct.IsCancellationRequested && !IsStaging(route))
        {
            return (null, Unclear(route, DropboxErrors.Answer(ex), upload));
        }
        catch (Exception ex) when (write && !ct.IsCancellationRequested
            && ex is HttpRequestException or IOException or OperationCanceledException)
        {
            return (null, sent ? Unclear(route, DropboxErrors.Answer(ex), upload)
                : DropboxErrors.Failure(Outcome.Transient, TextKey.DropboxRefused));
        }
        finally
        {
            response?.Dispose();
        }
    }

    private static (HttpResponseMessage? Response, WriteResult? Failure) ClassifyRefusal(
        string route, HttpStatusCode status, JsonElement body, string? reason, bool write,
            TimeSpan? wait, Action<DropboxRefusal>? refused)
    {
        if (refused != null)
        {
            var error = DropboxErrors.Field(body, DropboxProtocol.Error);
            refused(new(route, status, reason,
                error.ValueKind == JsonValueKind.Undefined ? null : error));
        }
        if (route is DropboxProtocol.ListFolderContinue or DropboxProtocol.ListFolderLongpoll
            && status == HttpStatusCode.Conflict &&
            DropboxErrors.Union(DropboxErrors.Field(body,
                DropboxProtocol.Error)) == DropboxProtocol.TagReset)
            throw new ListingCursorResetException(new HttpRequestException(null, null, status));
        // A missing pair root is caught by RootIdAsync at every Repair start; a missing sub-folder
        // only ends that listing.
        if (DropboxErrors.MissingRead(route, status, body))
            throw new FileNotFoundException();
        var failure = DropboxErrors.Classify(status, body, write, wait);
        if (write)
            return (null, failure);
        if (route == DropboxProtocol.Download && failure.Outcome == Outcome.Changed)
            throw new FileNotFoundException();
        throw new DropboxRefusedException(
            Text.Get(TextKey.ProviderFailure, (TextArg.Name, route),
            (TextArg.Count, ((int)status).ToString(
                System.Globalization.CultureInfo.InvariantCulture)),
            (TextArg.Message, string.IsNullOrWhiteSpace(reason) ? failure.Error! : reason)),
            status, failure, DropboxErrors.Answer(status, body), wait);
    }

    private const string Truncated = "; Truncated";
    // The body of a prepared request is buffered in its response and goes back to its start, so the
    // caller can read the same refusal. Who asked for the refusal gets the whole answer; any other
    // one is read past what the log reads at a time only when its error stands further behind, and
    // names a reason that is cut.
    private async Task<(JsonElement Body, string? Reason, TimeSpan? Wait)> RefusalAsync(
        HttpResponseMessage response, int failures, CancellationToken ct, bool whole = false)
    {
        JsonElement body = default;
        string? reason = null;
        Stream? stream = null;
        int limit = Settings.LogReadBufferBytes;
        bool cut = false;
        try
        {
            stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            // Dropbox answers HTTP 400 with a plain-text message and every other refusal with JSON.
            bool plain = response.Content.Headers.ContentType?.MediaType
                == MediaTypeNames.Text.Plain;
            if (whole && !plain)
                body = await DropboxReply.ReadAsync(response.Content, ct).ConfigureAwait(false);
            else
            {
                var kept = new byte[limit + 1]; // The last byte only tells that the text goes on.
                int read = await stream.ReadAtLeastAsync(kept, kept.Length, false, ct)
                    .ConfigureAwait(false);
                cut = read > limit;
                var text = cut ? Encoding.UTF8.GetString(kept, 0, limit) + Truncated
                    : Encoding.UTF8.GetString(kept, 0, read);
                if (plain)
                    reason = text;
                body = cut ? DropboxReply.Opening(kept, outermost: true)
                    : JsonSerializer.Deserialize<JsonElement>(kept.AsSpan(0, read));
                if (body.ValueKind == JsonValueKind.Object)
                    reason = text;
                if (cut && DropboxErrors.Field(body, DropboxProtocol.Error).ValueKind
                    == JsonValueKind.Undefined)
                {
                    using var all = new MemoryStream();
                    all.Write(kept);
                    try
                    {
                        await stream.CopyToAsync(all, limit, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or HttpRequestException)
                    { /* An answer that breaks off still means what it said until then. */ }
                    body = DropboxReply.Opening(all.GetBuffer().AsSpan(0, (int)all.Length),
                        outermost: false);
                }
            }
            var summary = DropboxProtocol.StringValue(
                DropboxErrors.Field(body, DropboxProtocol.ErrorSummary));
            reason = cut && summary?.Length > limit ? summary[..limit] + Truncated
                : summary ?? reason;
        }
        catch (Exception ex) when (ex is JsonException or IOException
            or HttpRequestException) { /* Status, headers and plain text remain evidence. */ }
        finally
        {
            if (stream is { CanSeek: true })
                stream.Position = 0;
        }
        var status = response.StatusCode;
        if (status == HttpStatusCode.UnprocessableEntity && DropboxErrors.Union(
            DropboxErrors.Field(body, DropboxProtocol.Error)) == DropboxProtocol.InvalidRoot)
            throw DropboxErrors.AccountMoved;
        var wait = DropboxProtocol.ProviderWait(DropboxHttp.RetryAfter(response, Clock), body);
        if (status == HttpStatusCode.TooManyRequests)
            wait = Limiter.Pause(ns, DropboxErrors.NamespaceBusy(body), wait, failures, log);
        return (body, reason, wait);
    }
}
