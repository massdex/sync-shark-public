using System.Net;
using System.Text.Json;
using SyncShark.Google;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using static SyncShark.Core.Tests.Dropbox.GoogleSignInChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Checks the selected parent and every page without opening a real Drive.</summary>
internal static class DriveApiChecks
{
    internal const string Root = """
        {"id":"parent","mimeType":"application/vnd.google-apps.folder","trashed":false,"capabilities":{"canListChildren":true}}
        """;
    private const string First = """
        {"incompleteSearch":false,"files":[{"id":"one","name":"A/B","parents":["parent"],"mimeType":"application/vnd.google-apps.folder","trashed":false}],"nextPageToken":"a+&"}
        """;

    public static async Task Run()
    {
        await Pages();
        await Refused();
        await EscapedParent();
        await Cancelled();
    }

    private static async Task Pages()
    {
        var requests = new List<Uri>();
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            Check.Require(uri.GetLeftPart(UriPartial.Authority) == "https://www.googleapis.com" &&
                request.Method == HttpMethod.Get && request.Headers.Authorization?.ToString() == "Bearer fixture",
                "Unexpected metadata request");
            var fields = SignInChecks.Query(uri);
            if (uri.AbsolutePath == "/drive/v3/about")
            {
                Check.Require(fields["fields"] == "user(displayName),storageQuota(usage,limit)", "Wrong account fields");
                return Json("""{"user":{"displayName":"Account A"},"storageQuota":{"usage":"0","limit":"200"}}""");
            }
            if (uri.AbsolutePath == "/drive/v3/files/root")
            {
                Check.Require(fields["fields"] == "id,mimeType,trashed,driveId,capabilities(canListChildren)", "Missing parent facts");
                return Json(Root);
            }
            Check.Require(uri.AbsolutePath == "/drive/v3/files" && fields["q"] ==
                "'parent' in parents and mimeType = 'application/vnd.google-apps.folder' and trashed = false" &&
                fields["fields"] == "nextPageToken,incompleteSearch,files(id,name,parents,mimeType,trashed,driveId)", "Unscoped list");
            return Json(fields.GetValueOrDefault("pageToken") switch
            {
                null => First,
                "a+&" => """{"files":[],"nextPageToken":"last","incompleteSearch":false}""",
                "last" => First.Replace("one", "two").Replace(",\"nextPageToken\":\"a+&\"", ""),
                _ => throw new InvalidOperationException("Wrong continuation")
            });
        }));
        var api = new DriveApi(http);
        var facts = await api.AccountAsync("fixture", default);
        Check.Require(facts.Label == "Account A" && facts.Used == 0 && facts.Limit == 200, "Quota or label lost");
        var rows = new List<(string, string)>();
        var actual = await api.FoldersAsync("fixture", "", (id, name) =>
        {
            rows.Add((id, name));
            return Task.CompletedTask;
        }, default);
        Check.Require(actual == "parent" && rows.SequenceEqual([("one", "A/B"), ("two", "A/B")]) &&
            requests.Count == 5 && http.DefaultRequestHeaders.Authorization == null, "Lost twins or fetched extra metadata");
    }

    private static async Task Refused()
    {
        var rows = new List<string>();
        var replies = new Queue<HttpResponseMessage>();
        using var http = new HttpClient(new ReplyWire((_, _) => Task.FromResult(replies.Dequeue())));
        var api = new DriveApi(http);
        Task List() => api.FoldersAsync("fixture", "parent", (id, _) => { rows.Add(id); return Task.CompletedTask; }, default);
        foreach (var parent in new[] { Root.Replace("true", "false"), Root.Replace("capabilities", "other"),
            Root.Replace("parent", "other"), Root.Replace("false", "true"), Root.Replace("folder", "shortcut"),
            Root.Replace("\"id\"", "\"driveId\":\"shared\",\"id\"") })
        {
            replies.Enqueue(await Json(parent));
            await Fails<InvalidDataException>(List, TextKey.FolderUnavailable);
        }
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.NotFound));
        await Fails<InvalidDataException>(List, TextKey.FolderUnavailable);
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.Forbidden));
        await Fails<HttpRequestException>(List, TextKey.GoogleUnavailable);
        foreach (var bad in new[] { "{}", First.Replace("[\"parent\"]", "[\"other\"]"),
            First.Replace("incompleteSearch\":false", "incompleteSearch\":true"),
            First.Replace("trashed\":false", "trashed\":true"),
            First.Replace("folder", "shortcut"), First.Replace("name", "other"), First.Replace("\"id\"", "\"driveId\":\"shared\",\"id\"") })
        {
            replies.Enqueue(await Json(Root));
            replies.Enqueue(await Json(bad));
            await Fails<InventoryIncompleteException>(List, TextKey.FolderListIncomplete);
        }
        Check.Require(rows.Count == 0, "Unverified folder emitted");
        replies.Enqueue(await Json(Root));
        replies.Enqueue(await Json(First));
        replies.Enqueue(await Json("""{"files":[],"nextPageToken":"a+&","incompleteSearch":false}"""));
        await Fails<InventoryIncompleteException>(List, TextKey.FolderListIncomplete);
        Check.Require(rows.SequenceEqual(["one"]) && replies.Count == 0, "Repeated page token accepted");
        rows.Clear();
        replies.Enqueue(await Json(Root));
        replies.Enqueue(await Json(First));
        replies.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        await Fails<HttpRequestException>(List, TextKey.GoogleUnavailable);
        Check.Require(rows.SequenceEqual(["one"]) && replies.Count == 0, "Late failure passed as empty");
    }

    private static async Task EscapedParent()
    {
        const string parent = "a'\\b&c";
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/drive/v3/files/" + Uri.EscapeDataString(parent))
                return Json(Root.Replace("\"parent\"", JsonSerializer.Serialize(parent)));
            Check.Require(SignInChecks.Query(uri)["q"].StartsWith("'a\\'\\\\b&c' in parents ", StringComparison.Ordinal),
                "Parent was interpreted as a query");
            return Json("""{"files":[],"incompleteSearch":false}""");
        }));
        var resolved = await new DriveApi(http).FoldersAsync("fixture", parent,
            (_, _) => throw new InvalidOperationException("Unexpected child"), default);
        Check.Require(resolved == parent, "Parent identity changed");
    }

    private static async Task Cancelled()
    {
        using var stop = new CancellationTokenSource();
        var requests = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => Json(++requests == 1 ? Root : First)));
        try
        {
            await new DriveApi(http).FoldersAsync("fixture", "", (_, _) =>
            {
                stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token);
            throw new InvalidOperationException("Cancelled list succeeded");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(requests == 2, "Request after cancellation");
    }
}
