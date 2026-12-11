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
    internal static void CheckAccountRequest(HttpRequestMessage request, string bearer) =>
        Check.Require(request.Method == HttpMethod.Post && request.RequestUri == Routes.Endpoint(DropboxProtocol.GetCurrentAccount) &&
            request.Headers.Authorization is { Scheme: DropboxProtocol.BearerScheme } auth && auth.Parameter == bearer &&
            !request.Headers.Contains(DropboxProtocol.PathRootHeader), "Incorrect account request or token scope");
    public static async Task Run()
    {
        using(var stop=new CancellationTokenSource())
        using(var wire=new HttpClient(new ReplyWire((_,ct)=>{stop.Cancel();return Task.FromCanceled<HttpResponseMessage>(ct);}))) {
            try { await Provider(wire).CreateFoldersAsync(["/Folder"],stop.Token); throw new InvalidOperationException("Engine write swallowed cancellation after submission"); }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        }
        var browserCalls=new List<string>();
        using(var web=new HttpClient(new ReplyWire((request,_)=>{
            var route=Routes.NameOf(request.RequestUri)!;browserCalls.Add(route);
            return Json(route switch {
                DropboxProtocol.Search=>"""{"matches":[],"has_more":true,"cursor":"next"}""",
                DropboxProtocol.SearchContinue=>"""{"matches":[{"metadata":{"metadata":{".tag":"folder","id":"id:f","path_display":"/Parent/Child"}}}],"has_more":false}""",
                DropboxProtocol.Thumbnails=>"""{"entries":[{".tag":"success","thumbnail":"AQ=="},{".tag":"failure"}]}""",_=>throw new InvalidOperationException()});}))) {
            var browser=Provider(web);var found=new List<RemoteSeen>();await foreach(var page in browser.Search("/Parent","child",default))found.AddRange(page.Entries);
            Check.Require(found.Single().Path=="/Parent/Child","Empty first search page ended listing");
            var images=await browser.Thumbnails(["/Parent/doc.txt","/Parent/a.JPG","/Parent/b.png"],FileThumbnail.List,default);
            Check.Require(images.SequenceEqual(new string?[]{null,"AQ==",null}),"Thumbnails lost path alignment");
            await browser.Thumbnails(["/Parent/doc.txt"],FileThumbnail.Grid,default);
            Check.Require(browserCalls.SequenceEqual(new[]{DropboxProtocol.Search,DropboxProtocol.SearchContinue,DropboxProtocol.Thumbnails}),"Unexpected browsing request");
        }
        using(var metadata=new HttpClient(new ReplyWire((_,_)=>Json("""{".tag":"folder","id":"id:selected","path_display":"/Renamed"}""")))) {
            var reader=Provider(metadata);
            Check.Require((await reader.ReadOneAsync("id:selected",default)).Path=="/Renamed","ID lookup ignored renamed item");
            try { await reader.ReadOneAsync("id:other",default); throw new Exception("Returned a different item"); }
            catch (InvalidDataException) { }
        }
        var calls = new List<string>();
        using var http = new HttpClient(new ReplyWire((r, _) => {
            var route = Routes.NameOf(r.RequestUri)!; calls.Add(route);
            if (route == DropboxProtocol.GetCurrentAccount) CheckAccountRequest(r, "fixture-access");
            return Json(route switch {
                DropboxProtocol.GetCurrentAccount => """{"root_info":{"root_namespace_id":"n"}}""",
                DropboxProtocol.GetMetadata => """{".tag":"folder","id":"id:a","path_display":"/A"}""",
                DropboxProtocol.ListFolderLongpoll => """{"changes":true,"backoff":3600}""", _ => throw new InvalidOperationException() }); }));
        var scope = BoundApi(http, TimeProvider.System).CreateAccountScope(new Log(), _ => ValueTask.FromResult<string?>("fixture-access"), "n");
        var p = new DropboxProvider(scope, new Dispatcher(scope));
        Check.Require(((IRemoteWriter)p).UploadBatchMaximum == Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch), "upload batch limit");
        Check.Require(await p.RootIdAsync("/", default) == ("ns:n", "n") && await p.RootIdAsync("/A", default) == ("id:a", "n"), "root identity");
        Check.Require(await p.WaitForChangeAsync("c", default), "longpoll notification");
        using var cancel = new CancellationTokenSource(); var waiting = p.WaitForChangeAsync("d", cancel.Token);
        Check.Require(!waiting.IsCompleted && calls.SequenceEqual(new[] { DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetMetadata, DropboxProtocol.ListFolderLongpoll }), "extra metadata or premature poll");
        cancel.Cancel(); try { await waiting; throw new InvalidDataException(); } catch (OperationCanceledException) { }
    }
}
