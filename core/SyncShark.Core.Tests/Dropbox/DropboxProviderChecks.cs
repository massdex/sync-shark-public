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
            Check.Require((await Provider(wire).CreateFoldersAsync(["/Folder"],stop.Token)).Single().Outcome == Outcome.Lost, "cancel after create submission was reported as not sent");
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
        var sizes = new List<int>();
        using(var wire = new HttpClient(new ReplyWire(async (request,ct) => {
            using var json=System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var entries=json.RootElement.GetProperty("entries");sizes.Add(entries.GetArrayLength());
            return await Json(System.Text.Json.JsonSerializer.Serialize(new {entries=entries.EnumerateArray().Select(x=>new Dictionary<string,string>{{".tag","success"},{"thumbnail",x.GetProperty("path").GetString()!}})}));
        }))) {
            var maximum=Routes.MaxEntries(DropboxProtocol.Thumbnails);
            var paths=Enumerable.Range(0,maximum+1).Select(i=>$"/{i}.png").ToArray();
            Check.Require((await Provider(wire).Thumbnails(paths,FileThumbnail.List,default)).SequenceEqual(paths) && sizes.SequenceEqual(new[]{maximum,1}),"oversized thumbnail batch or lost order");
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
        var clock = new TestDoubles.FakeTimeProvider();
        var scope = BoundApi(http, clock).CreateAccountScope(new Log(), _ => ValueTask.FromResult<string?>("fixture-access"), "n");
        var p = new DropboxProvider(scope, new Dispatcher(scope));
        Check.Require(((IRemoteWriter)p).UploadBatchMaximum == Routes.MaxEntries(DropboxProtocol.UploadSessionFinishBatch), "upload batch limit");
        Check.Require(await p.RootIdAsync("/", default) == ("ns:n", "n") && await p.RootIdAsync("/A", default) == ("id:a", "n"), "root identity");
        var host = new SyncShark.Host.Host(_ => (p, p, p));
        var pair = host.Providers.ObserverProvider("account"); var other = host.Providers.ObserverProvider("account");
        Check.Require(await pair(default).Reader.WaitForChangeAsync("c", default), "longpoll changes were delayed");
        using var cancel = new CancellationTokenSource(); var waiting = pair(default).Reader.WaitForChangeAsync("advanced", cancel.Token);
        var independent = other(default).Reader.WaitForChangeAsync("other", cancel.Token);
        Check.Require(!waiting.IsCompleted && independent.IsCompletedSuccessfully && await independent && ReferenceEquals(pair(default).Writer, other(default).Writer), "observers shared a wait or split the account writer");
        Check.Require(calls.SequenceEqual(new[] { DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetMetadata, DropboxProtocol.ListFolderLongpoll, DropboxProtocol.ListFolderLongpoll }), "extra metadata or premature poll");
        cancel.Cancel(); try { await waiting; throw new InvalidDataException(); } catch (OperationCanceledException) { }
        var resumed = pair(default).Reader.WaitForChangeAsync("advanced", default);
        Check.Require(!resumed.IsCompleted && clock.AdvanceToNextTimer() && clock.GetTimestamp() == TimeSpan.FromHours(1).Ticks && await resumed && calls.Count == 6, "observer lost its floor at cursor advance or cancellation");
    }
}
