using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxErrorsChecks
{
    public static Task Run()
    {
        // files.stone at the catalogue's commit: UploadError.path is the struct UploadWriteFailed,
        // whose fields stand beside the tag; UploadSessionFinishError.path is the union WriteError,
        // nested under its tag.
        foreach (
            var shape in new[] { """{"error":{".tag":"path","reason":@,"upload_session_id":"s"}}""",
            """{"error":{".tag":"path","path":@}}""" })
            foreach (var (reason, outcome, error) in new[] {
                ("""{".tag":"conflict","conflict":{".tag":"file"}}""", Outcome.Changed,
                    TextKey.ClashNameTaken),
                ("""{".tag":"not_found"}""", Outcome.Changed, TextKey.FailChanged),
                ("""{".tag":"insufficient_space"}""", Outcome.Permanent,
                    TextKey.FailDropboxNoSpace),
                ("""{".tag":"no_write_permission"}""", Outcome.Permanent,
                    TextKey.FailDropboxNoPermission),
                ("""{".tag":"disallowed_name"}""", Outcome.Permanent,
                    TextKey.FailDropboxNameRejected),
                ("""{".tag":"too_many_write_operations"}""", Outcome.Transient,
                    TextKey.WaitTooManyWrites) })
            {
                var refused = JsonSerializer.Deserialize<JsonElement>(
                    shape.Replace("@", reason, StringComparison.Ordinal));
                var result = DropboxErrors.Classify(HttpStatusCode.Conflict, refused, true);
                Check.Require(result.Outcome == outcome && result.Error == error.ToString(),
                    $"Upload refusal {reason} was read as {result.Error}");
            }
        Check.Require(DropboxErrors.Classify(HttpStatusCode.Conflict, default,
            true).Outcome == Outcome.Lost, "malformed refusal");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.GatewayTimeout, default,
            true).Outcome == Outcome.Lost, "dispatched write");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.ServiceUnavailable, default,
            false).Outcome == Outcome.Transient, "read cannot commit");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.Forbidden, default,
            true).Outcome == Outcome.Permanent, "access refused");
        return Task.CompletedTask;
    }
}
