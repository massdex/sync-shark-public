using System.Net;
using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

/// <summary>Sends a route the command line names, under the limits that syncing obeys.</summary>
internal static class RouteCalls
{
    /// <summary>Submit one admitted request, never replaying an uncertain write or logging its
    /// payload. Returns what Dropbox answered, or what broke a read off; a failure on this device is
    /// thrown.</summary>
    // One function: a write, a download and a read share one admission and one record of the refusal.
    internal static async Task<(Outcome Outcome, object? Value)> CallAsync(DropboxApi scope,
        Dispatcher dispatcher, string route, string argument,
        Stream? input, long size, Stream? download, CancellationToken ct)
    {
        if (Routes.ExceedsBatchLimit(route, argument))
            return (Outcome.Permanent, TextKey.DropboxBatchTooLarge);
        try
        {
            if (Routes.PolicyOf(route) != Routes.Policy.Write)
                return await ReadRoute(scope, route, argument, download, ct);
            if (size > Routes.ContentRequestBytes)
                return (Outcome.Permanent, new
                {
                    route,
                    size,
                    limit = Routes.ContentRequestBytes
                });
            using var hash = input == null ? null : new ContentHash();
            using var upload = input == null ? null : new UploadContent.Body(input, size, true,
                hash!, null, 0, scope.Settings.StreamCopyBufferBytes);
            if (DropboxApi.IsStaging(route))
                return await SubmitRoute(scope, dispatcher, route, argument, upload, ct);
            return await scope.CommitAsync(token =>
                SubmitRoute(scope, dispatcher, route, argument, upload, token), ct);
        }
        catch (RemoteReadStoppedException ex)
        {
            return (Outcome.Permanent, ex.Cause);
        }
    }

    // The refusal in the words of the command line's reply.
    private static object Evidence(DropboxRefusal refusal) => new
    {
        route = refusal.Route,
        status = (int)refusal.Status,
        error_summary = refusal.Reason,
        error = refusal.Error
    };

    // One function: both kinds of read report a refusal while they run, and the same failure answers with that evidence.
    private static async Task<(Outcome, object?)> ReadRoute(DropboxApi scope, string route,
        string argument, Stream? download, CancellationToken ct)
    {
        object? evidence = null;
        void Refused(DropboxRefusal refusal) => evidence = Evidence(refusal);
        try
        {
            if (download == null)
            {
                var reply = await scope.CallJsonAsync(route, argument, static body =>
                    body, ct, retryFeed: false, refused: Refused);
                return (Outcome.Done, reply.ValueKind == JsonValueKind.Undefined ? null : reply);
            }
            var opened = await ContentDownload.OpenAsync(scope, route, argument, null, null, ct,
                Refused);
            await using var body = opened.Body;
            using var hash = new ContentHash();
            var contentHash = await ContentDigest.Digest(body, hash, download, ct);
            if (opened.Size is { } length && length != hash.TotalBytes)
                throw new EndOfStreamException();
            return (Outcome.Done, new
            {
                metadata = opened.Metadata,
                bytes = hash.TotalBytes,
                contentHash
            });
        }
        catch (Exception ex) when (evidence != null && ex is not OutOfMemoryException)
        {
            // A read changes nothing, so a refusal that names no reason leaves no effect in doubt.
            return (ex is DropboxRefusedException { Reply.Outcome: not Outcome.Lost } refused
                ? refused.Reply.Outcome : Outcome.Permanent, evidence);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && DropboxErrors.Unanswered(ex))
        {
            return (Outcome.Transient, new
            {
                route,
                error = DropboxErrors.Answer(ex)
            });
        }
    }

    // One function: once a write is sent, each later step can only confirm it or leave it unknown.
    private static async Task<(Outcome, object?)> SubmitRoute(DropboxApi scope,
        Dispatcher dispatcher, string route, string argument, UploadContent.Body? upload,
        CancellationToken ct)
    {
        object? evidence = null;
        var (body, failure) = await scope.WriteAsync(route, argument, upload, ct,
            refused: refusal => evidence = Evidence(refusal), whole: true);
        if (upload?.Failure is { } local)
            return (local.Outcome, evidence);
        if (failure != null)
            return (failure.Outcome, evidence);
        var tag = DropboxErrors.Union(body);
        if (tag == TagFailed)
            return (Outcome.Permanent, body);
        if (tag != AsyncJobId)
            return (Outcome.Done, body.ValueKind == JsonValueKind.Undefined ? null : body);
        var job = StringValue(DropboxErrors.Field(body, AsyncJobId));
        var check = Routes.CheckOf(route);
        var step = route;
        var answer = DropboxErrors.Answer(HttpStatusCode.OK, body);
        if (!string.IsNullOrEmpty(job) && check != null)
        {
            step = check;
            try
            {
                var terminal = await dispatcher.SettleAsync(check, job, ct, refusal =>
                    evidence = Evidence(refusal));
                var outcome = DropboxErrors.Union(terminal) switch
                {
                    TagComplete => Outcome.Done,
                    TagFailed => Outcome.Permanent,
                    _ => Outcome.Lost
                };
                if (outcome != Outcome.Lost)
                    return (outcome, new
                    {
                        async_job_id = job,
                        check,
                        result = terminal
                    });
                answer = DropboxErrors.Answer(HttpStatusCode.OK, terminal);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Only the check failed; the write may have completed.
                answer = DropboxErrors.Answer(ex);
            }
        }
        scope.Unclear(step, answer);
        return (Outcome.Lost, new
        {
            async_job_id = job,
            check,
            refusal = evidence
        });
    }
}
