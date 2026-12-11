using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;
namespace SyncShark.Core.Tests.Dropbox;
internal static class DropboxErrorsChecks
{
    public static Task Run()
    {
        var refused = JsonSerializer.Deserialize<JsonElement>("""{"error":{".tag":"path","path":{".tag":"conflict","conflict":{".tag":"file"}}}}""");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.Conflict, refused, true).Outcome == Outcome.Changed, "conditional refusal");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.Conflict, default, true).Outcome == Outcome.Lost, "malformed refusal");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.GatewayTimeout, default, true).Outcome == Outcome.Lost, "dispatched write");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.ServiceUnavailable, default, false).Outcome == Outcome.Transient, "read cannot commit");
        Check.Require(DropboxErrors.Classify(HttpStatusCode.Forbidden, default, true).Outcome == Outcome.Permanent, "access refused");
        return Task.CompletedTask;
    }
}
