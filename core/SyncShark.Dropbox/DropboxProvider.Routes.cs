using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;

namespace SyncShark.Dropbox;

public sealed partial class DropboxProvider
{
    /// <summary>Submit one admitted request, never replaying an uncertain write or logging its payload.</summary>
    public async Task<(Outcome Outcome, object? Value)> CallRouteAsync(string route, string argument,
        Stream? input, long size, Stream? download, CancellationToken ct)
    {
        object? evidence = null;
        void Refused(object error) => evidence = error;
        try {
            if (Routes.ExceedsBatchLimit(route,argument)) return (Outcome.Permanent,TextKey.DropboxBatchTooLarge);
            if (Routes.PolicyOf(route) == Routes.Policy.Write) {
                if (size > Routes.ContentRequestBytes) return (Outcome.Permanent, null);
                using var hash = input == null ? null : new ContentHash();
                using var upload = input == null ? null : new UploadContent.Body(input,size,true,hash!,null,0,true);
                if (DropboxApi.IsStaging(route)) return await SubmitRoute(route,argument,upload,ct);
                return await scope.CommitAsync(token => SubmitRoute(route,argument,upload,token),ct);
            }
            if (download != null) {
                var opened = await scope.OpenContentAsync(route,argument,null,null,ct,Refused);
                await using var body = opened.Body;
                using var hash = new ContentHash();
                var contentHash = await ContentDigest.Digest(body,hash,download,ct);
                if (opened.Size is {} length && length != hash.TotalBytes) throw new EndOfStreamException();
                return (Outcome.Done, new { metadata = opened.Metadata, bytes = hash.TotalBytes, contentHash });
            }
            var reply = await scope.CallJsonAsync(route,argument,static body => body,ct,retryFeed:false,refused:Refused);
            return (Outcome.Done, reply.ValueKind == JsonValueKind.Undefined ? null : reply);
        } catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) {
            return (Outcome.Permanent, evidence);
        }
    }

    private async Task<(Outcome, object?)> SubmitRoute(string route, string argument, UploadContent.Body? upload,
        CancellationToken ct)
    {
        object? evidence = null;
        var (body,failure) = await scope.WriteAsync(route,argument,upload,ct,refused:value => evidence = value);
        if (upload?.Failure is {} local) return (local.Outcome, evidence);
        if (failure != null) return (failure.Outcome,evidence);
        var tag = DropboxErrors.Union(body);
        if (tag == TagFailed) return (Outcome.Permanent,body);
        if (tag != AsyncJobId)
            return (Outcome.Done,body.ValueKind == JsonValueKind.Undefined ? null : body);
        var job = StringValue(DropboxErrors.Field(body,AsyncJobId));
        var check = Routes.CheckOf(route);
        if (!string.IsNullOrEmpty(job) && check != null) {
            try {
                var terminal = await dispatcher.SettleAsync(check,job,ct,value => evidence = value);
                var outcome = DropboxErrors.Union(terminal) switch { TagComplete => Outcome.Done, TagFailed => Outcome.Permanent, _ => Outcome.Lost };
                if (outcome != Outcome.Lost) return (outcome,new { async_job_id = job, check, result = terminal });
            } catch (Exception ex) when (ex is not OutOfMemoryException) { /* Only the check failed; the write may have completed. */ }
        }
        return (Outcome.Lost,new { async_job_id = job, check, refusal = evidence });
    }
}
