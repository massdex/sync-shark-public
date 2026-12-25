using System.Net;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Host;
using SyncShark.Dropbox;
using SyncShark.Host;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>What the raw Dropbox command answers for each way a call can end.</summary>
internal static class RouteOutcomesCheck
{
    private const string Method = "dropbox.api";
    private const string Body = """{"path":"/Private/Name"}""";
    private const string Refused =
        """{"error_summary":"path/no_write_permission/","error":{".tag":"path","path":{".tag":"no_write_permission"}}}""";

    private static HttpResponseMessage Status(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static HttpResponseMessage SlowDown()
    {
        var reply = Status(HttpStatusCode.TooManyRequests, """{"error_summary":"too_many_requests/"}""");
        // No pause, so that the next case is not held back.
        reply.Headers.RetryAfter = new(TimeSpan.Zero);
        return reply;
    }

    public static async Task Run()
    {
        Func<HttpResponseMessage> reply = null!;
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((_, _) =>
        {
            calls++;
            return Task.FromResult(reply());
        }));
        var (fixture, _, api, _, account) = await HostContractChecks.OverWire(http);
        await using var host = fixture;
        var root = fixture.Folder.FullName;
        var failures = new List<string>();
        using var log = LogFiles.OpenApp(root);
        LogFiles.Start(nameof(RouteOutcomesCheck)); // The log file is made by its first line.
        foreach (var (name, route, answer, status, shown) in new (string, string,
            Func<HttpResponseMessage>, string, string)[] {
            ("offline read", DropboxProtocol.GetMetadata,
                () => throw new HttpRequestException("offline"), ApiResult.Failed,
                nameof(HttpRequestException)),
            ("read timed out", DropboxProtocol.GetMetadata,
                () => throw new TaskCanceledException(null, new TimeoutException()),
                ApiResult.Failed, nameof(TaskCanceledException)),
            ("read, 503", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.ServiceUnavailable, ""), ApiResult.Failed, "503"),
            ("read, 429", DropboxProtocol.GetMetadata, SlowDown, ApiResult.Failed, "429"),
            ("unreadable read", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.OK, "{"), ApiResult.Failed, "Json"),
            ("refused read", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.Conflict, Refused), ApiResult.Refused, "409"),
            ("refused read without a reason", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.Conflict, ""), ApiResult.Refused, "409"),
            ("refused read with an unknown error", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.Conflict, """{"error":"x"}"""), ApiResult.Refused,
                "409"),
            ("moved account", DropboxProtocol.GetMetadata,
                () => Status(HttpStatusCode.UnprocessableEntity,
                    """{"error":{".tag":"invalid_root"}}"""), ApiResult.Refused,
                nameof(TextKey.AccountMoved)),
            ("fault of the program", DropboxProtocol.GetMetadata,
                () => throw new InvalidCastException(), ApiResult.Failed,
                nameof(TextKey.RequestFailed)),
            ("write, 429", DropboxProtocol.Delete, SlowDown, ApiResult.Failed, "429"),
            ("refused write", DropboxProtocol.Delete,
                () => Status(HttpStatusCode.Conflict, Refused), ApiResult.Refused, "409"),
            ("write, 503", DropboxProtocol.Delete,
                () => Status(HttpStatusCode.ServiceUnavailable, ""), ApiResult.Unknown, "503"),
            ("write without a reply", DropboxProtocol.Delete,
                () => throw new HttpRequestException("lost"), ApiResult.Unknown, ""),
            ("write with an unreadable reply", DropboxProtocol.Delete,
                () => Status(HttpStatusCode.OK, "{"), ApiResult.Unknown, "") })
        {
            (reply, calls) = (answer, 0);
            var before = RunLogChecks.ProcessLines(root).Length;
            var result = await api.Call(Method, new DropboxCall(account, route, false, Body));
            var reason = result.Value is JsonElement evidence
                ? evidence.TryGetProperty("status", out var code) ? code.GetRawText()
                    : evidence.GetProperty("error").GetString()!
                : result.Refusal?.ToString() ?? "";
            if (result.Status != status || calls != 1
                || (shown.Length == 0 ? reason.Length != 0
                    : !reason.StartsWith(shown, StringComparison.Ordinal)))
                failures.Add($"{name}: {result.Status}, '{reason}', {calls} calls");
            // The one line of the call names the route, and nothing the caller sent.
            var lines = RunLogChecks.ProcessLines(root)[before..];
            var called = lines.Where(line => line.Contains("\t" + nameof(DropboxCall) + "\t",
                StringComparison.Ordinal)).ToArray();
            // The user reads no cause of a fault of the program; the log keeps it.
            if (shown == nameof(TextKey.RequestFailed) && !lines.Any(line => line.Contains(
                nameof(InvalidCastException), StringComparison.Ordinal)))
                failures.Add($"{name} left no cause in the log: " + string.Join(" | ", lines));
            var detail = result.Refusal is { } refusal ? route + " " + refusal : route;
            if (called.Length != 1 || !called[0].EndsWith($"\t\t{detail}\t{status}",
                    StringComparison.Ordinal)
                || lines.Any(line => line.Contains("Private", StringComparison.Ordinal)
                    || line.Contains(account, StringComparison.Ordinal)))
                failures.Add($"{name} was logged as: " + string.Join(" | ", lines));
        }
        await UnknownRoute(api, account, root, failures);
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // A name outside the catalogue is whatever the caller typed: it is refused and never logged.
    private static async Task UnknownRoute(HostApi api, string account, string root,
        List<string> failures)
    {
        var before = RunLogChecks.ProcessLines(root).Length;
        var result = await api.Call(Method, new DropboxCall(account, "Private/typed", false, Body));
        var lines = RunLogChecks.ProcessLines(root)[before..];
        if (result.Status != ApiResult.Invalid || lines.Length != 1
            || !lines[0].EndsWith($"\t{nameof(DropboxCall)}\t\t\t{ApiResult.Invalid}",
                StringComparison.Ordinal))
            failures.Add($"unknown route: {result.Status}, logged as " + string.Join(" | ", lines));
    }
}
