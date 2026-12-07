using System.Net;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DropboxProviderChecks
{
    internal sealed class ReplyWire(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => reply(request, ct);
    }
    private sealed class Log : ILog { public void Line(string text) { } }
    internal static DropboxApi BoundApi(HttpClient http, TimeProvider clock) => new DropboxApi(http, clock, SettingsParser.Load(), new Log());
    internal static DropboxProvider Provider(HttpClient http) { var api = BoundApi(http, TimeProvider.System); return new(api, new Dispatcher(api)); }
    internal static Task<HttpResponseMessage> Json(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    public static async Task Run()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ReplyWire((r, _) => {
            var route = Routes.NameOf(r.RequestUri)!; calls.Add(route);
            return Json(route switch {
                DropboxProtocol.GetCurrentAccount => """{"root_info":{"root_namespace_id":"n"}}""",
                DropboxProtocol.GetMetadata => """{".tag":"folder","id":"id:a","path_display":"/A"}""",
                DropboxProtocol.ListFolderLongpoll => """{"changes":true,"backoff":3600}""", _ => throw new InvalidOperationException() }); }));
        var p = Provider(http);
        Check.Require(((IRemoteWriter)p).UploadBatchMaximum == Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch), "upload batch limit");
        Check.Require(await p.RootIdAsync("/", default) == ("ns:n", "n") && await p.RootIdAsync("/A", default) == ("id:a", "n"), "root identity");
        Check.Require(await p.WaitForChangeAsync("c", default), "longpoll notification");
        using var cancel = new CancellationTokenSource(); var waiting = p.WaitForChangeAsync("d", cancel.Token);
        Check.Require(!waiting.IsCompleted && calls.SequenceEqual(new[] { DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetMetadata, DropboxProtocol.ListFolderLongpoll }), "extra metadata or premature poll");
        cancel.Cancel(); try { await waiting; throw new InvalidDataException(); } catch (OperationCanceledException) { }
    }
}
