using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;
using SyncShark.Google;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DriveProviderChecks
{
    internal static readonly string Account = Connections.CreateGoogleId("subject");
    internal static PairDef Pair(string root = "parent") => new PairDef(root, "Pair", "C:/Parent", "/",
        Connections.GoogleService, Account, new([], []), null, null) { RemoteRootId = root };

    internal static Task<IReadOnlyList<ItemRow>> Empty(string pair, string[] ids, string[] keys, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ItemRow>>([]);

    internal static Task<string> Access(CancellationToken ct) => Task.FromResult("fixture");
    internal const TextKey Pending = TextKey.FailDriveReadOnly;
    internal static readonly EngineSettings Settings = SettingsParser.Load() with { InitialLimiterLevel = 1, StoreBatchRows = 2 };
    public static Task Run() => Check.All([new(nameof(Binding), Binding), new(nameof(Refuse), Refuse),
        new(nameof(Paths), Paths), new("Gone", () => SavedPath("gone")), new("Replacement", () => SavedPath("replacement")),
        new("Unread sibling", () => SavedPath("unread")), new("Document sibling", () => SavedPath("document")), new(nameof(Transfers), Transfers), new(nameof(Busy), Busy),
        ..from reply in new[] { "quiet", "removal", "cycle", "both", "blank", "neither", "no array", "rejected", "expired", "unauthorized" }
          select new Check("Changes: " + reply, () => Changes(reply)),
        ..from fault in new[] { "trash", "gone", "sign-in" } select new Check("Root: " + fault, () => LostRoot(fault)),
        new(nameof(SavedRoot), SavedRoot)]);

    internal const string Changed = "Google Drive changed during the check. Sync Shark will check again.";
    internal const string Quiet = """{"changes":[],"newStartPageToken":"end"}""";

    private static async Task LostRoot(string fault)
    {
        using var http = new HttpClient(new ReplyWire((request, _) => request.RequestUri!.Segments.Last() == "root"
            ? Json(DriveApiChecks.Root) : fault == "trash" ? Json("""{"id":"chosen","name":"Chosen","parents":["parent"],"mimeType":"application/vnd.google-apps.folder","trashed":true,"capabilities":{"canListChildren":true}}""")
            : Task.FromResult(new HttpResponseMessage(fault == "gone" ? HttpStatusCode.NotFound : HttpStatusCode.Unauthorized))));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair("chosen")).Reader;
        var key = fault == "sign-in" ? TextKey.GoogleReconnect : TextKey.FolderUnavailable;
        await GoogleSignInChecks.Fails<RemoteReadStoppedException>(() => reader.RootIdAsync("/", default), key);
        await GoogleSignInChecks.Fails<RemoteReadStoppedException>(() => reader.ContinueAsync("saved", default), key);
    }

    // Each answer about the pair's own folder or the folder above it: Google says that it is lost, or leaves out or garbles what is needed to know.
    private static async Task SavedRoot()
    {
        static Dictionary<string, object?> Folder(string id, string parent) => new() {
            ["id"] = id, ["name"] = "Name", ["parents"] = new[] { parent }, ["mimeType"] = DriveInventoryChecks.Folder, ["trashed"] = false,
            ["capabilities"] = new { canListChildren = true } };
        var wrong = new List<string>();
        var other = Connections.CreateGoogleId("other");
        foreach (var asked in new[] { "chosen", "above", "root" })
        foreach (var (field, value, lost) in new (string, object?, bool)[] {
            ("trashed", true, true), ("mimeType", ("text/plain", false), true), ("mimeType", ("text/plain", true), false),
            ("capabilities", new { canListChildren = false }, true), ("id", "other", true),
            ("driveId", "shared", true), ("name", IgnoreRule.Reserved.Value, true),
            ("trashed", null, false), ("trashed", "false", false), ("mimeType", null, false), ("mimeType", " ", false), ("capabilities", null, false),
            ("capabilities", new { canListChildren = "true" }, false), ("id", null, false), ("id", 1, false), ("driveId", 1, false),
            ("name", null, false), ("name", "", false), ("parents", null, false), ("parents", new[] { "chosen" }, false), ("", null, false) })
        {
            if (asked == "root" && (field is "name" or "parents" || field == "id" && lost)) continue; // Nothing is asked of My Drive's own name and place, and its ID is what it says.
            using var http = new HttpClient(new ReplyWire((request, _) =>
            {
                var id = request.RequestUri!.Segments.Last();
                var folder = Folder(id == "root" ? "parent" : id, id == "chosen" ? "above" : "parent");
                if (id != asked) return Json(JsonSerializer.Serialize(folder));
                if (field == "") return Json("[]");
                if (value is ValueTuple<string, bool> file)
                {
                    folder["mimeType"] = file.Item1;
                    folder["capabilities"] = new { canListChildren = file.Item2 };
                }
                else
                {
                    folder[field] = value;
                    if (value == null) folder.Remove(field);
                }
                return Json(JsonSerializer.Serialize(folder));
            }));
            var bind = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty);
            var saved = Pair("chosen") with { Roots = new(1, "file", "chosen", Account) };
            async Task Answers(string who, Func<Task> read, bool stops)
            {
                try
                {
                    await read();
                    wrong.Add($"{asked} {field}={value} {who}: accepted");
                }
                catch (RemoteReadStoppedException e) when (stops && e.Cause == TextKey.FolderUnavailable) { }
                catch (HttpRequestException e) when (!stops && e is { StatusCode: HttpStatusCode.OK, InnerException: null } && e.Message == Text.Get(TextKey.GoogleUnavailable)) { }
                catch (Exception e) { wrong.Add($"{asked} {field}={value} {who}: {e.GetType().Name} {e.Message}"); }
            }
            await Answers("scan", () => bind(saved).Reader.RootIdAsync("/", default), lost);
            await Answers("changes", () => bind(saved).Reader.ContinueAsync("saved", default), lost);
            // A folder that is only being chosen has to be proved.
            await Answers("new pair", () => bind(saved with { Roots = null }).Reader.RootIdAsync("/", default), true);
            await Answers("another folder", () => bind(saved with { Roots = saved.Roots! with { RemoteRootId = "before" } }).Reader.RootIdAsync("/", default), true);
            var moved = new DriveApi(http).Bind(other, Access, Settings, Pending, Empty)(saved with { ConnectionId = other }).Reader;
            await Answers("another account", () => moved.RootIdAsync("/", default), true);
        }
        Check.Require(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Prepend("")));
    }

    private static async Task Changes(string reply)
    {
        var calls = new List<string>();
        using var http = new HttpClient(new ReplyWire((request, _) => {
            var uri = request.RequestUri!;
            if (uri.Segments.Last() == "root") { calls.Add("root"); return Json(DriveApiChecks.Root); }
            var query = SignInChecks.Query(uri);
            Check.Require(request.Method == HttpMethod.Get && uri.Segments.Last() == "changes" && query["includeRemoved"] == "true", "Wrong changes request");
            calls.Add(query["pageToken"]);
            if (calls.Count == 2) return Json(reply == "removal" ? """{"changes":[{"fileId":"twin","removed":true}],"nextPageToken":"a+&"}""" : """{"changes":[],"nextPageToken":"a+&"}""");
            if (calls.Count != 3) throw new InvalidOperationException("Repeated a page");
            return reply switch {
                "rejected" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)),
                "expired" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Gone)),
                "unauthorized" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)),
                "quiet" => Json(Quiet), "removal" => Json(Quiet),
                "cycle" => Json("""{"changes":[],"nextPageToken":"saved"}"""), "blank" => Json("""{"changes":[],"newStartPageToken":" "}"""),
                "both" => Json("""{"changes":[],"nextPageToken":"a","newStartPageToken":"end"}"""),
                "neither" => Json("""{"changes":[]}"""), _ => Json("""{"newStartPageToken":"end"}""") };
        }));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader.ForObserver();
        await GoogleSignInChecks.Fails<RemoteReadStoppedException>(() => reader.ContinueAsync("saved", default, false), TextKey.FolderListIncomplete);
        Check.Require(calls.Count == 0, "A one-shot removal or Save probe claimed a Drive position");
        Task<RemotePage> Next() => reader.ContinueAsync("saved", default);
        if (reply == "quiet") Check.Require(await Next() is { Entries.Count: 0, HasMore: false, Cursor: "end" }, "Wrong terminal page");
        else if (reply == "removal")
        {
            try { await Next(); throw new InvalidOperationException("An ID-only removal looked quiet"); }
            catch (ListingCursorResetException e) when (e.Message == Changed) { }
        }
        else if (reply is "rejected" or "expired" or "unauthorized") await GoogleSignInChecks.Fails<RemoteReadStoppedException>(Next,
            reply == "unauthorized" ? TextKey.GoogleReconnect : TextKey.FolderListIncomplete);
        else await GoogleSignInChecks.Fails<InventoryIncompleteException>(Next, TextKey.FolderListIncomplete);
        Check.Require(calls.SequenceEqual(reply == "removal" ? ["root", "saved"] : ["root", "saved", "a+&"]), "Did not check the root and drain empty pages in order");
    }

    private static async Task Binding()
    {
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var id = request.RequestUri!.Segments.Last();
            return Json(id == "root" ? DriveApiChecks.Root : JsonSerializer.Serialize(new { id, name = "Same",
                parents = new[] { "parent" }, mimeType = DriveInventoryChecks.Folder, trashed = false,
                capabilities = new { canListChildren = true } }));
        }));
        var bind = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty);
        var first = bind(Pair("A")).Reader;
        var second = bind(Pair("a")).Reader;
        Check.Require(await first.ForObserver().RootIdAsync("/", default) == ("A", Account) &&
            await second.RootIdAsync("/", default) == ("a", Account) && first.Provider == Connections.GoogleService &&
            first.Clock == null && await first.LastDeletionAsync("/item", default) == null, "Mixed pair identities or invented history");
        foreach (var invalid in new[] { Pair() with { ConnectionId = "other" }, Pair() with { RemoteRootId = null }, Pair("root") })
            try { bind(invalid); throw new InvalidOperationException("Accepted wrong binding"); }
            catch (InvalidDataException) { }
    }

    private static async Task Refuse()
    {
        var requests = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => { requests++; return Json("{}"); }));
        var (reader, writer) = new DriveApi(http).Bind(Account, _ => throw new InvalidOperationException(), Settings, Pending, Empty)(Pair());
        Check.Require(await HeldBack(ct => reader.WaitForChangeAsync("start", ct)), "Idle spun");
        var results = new[] { await writer.CreateFoldersAsync(["/folder", "/folder/child"], default),
            await writer.UploadAsync([new(Stream.Null, "/folder/child", null, new(false, 1, 0, 0))], default),
            await writer.MoveAsync([new("/file", "/File"), new("/folder", "/other"), new("/bad?", "/fixed")], default),
            await writer.DeleteAsync([new("/file", "revision", Confirm: _ => throw new InvalidOperationException()), new("/folder", null)], default) };
        Check.Require(requests == 0 && writer.UploadBatchMaximum == Settings.StoreBatchRows &&
            results.Select(r => r.Count).SequenceEqual([2, 1, 3, 2]) && results.SelectMany(r => r).All(r =>
                r == new WriteResult(Outcome.Permanent, null, Pending.ToString(), null)), "A trial write escaped or appeared successful");
    }

    private static async Task Paths()
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            if (request.RequestUri!.Segments.Last() == "root") return Json(DriveApiChecks.Root);
            calls++;
            return calls switch {
                1 => Json(DriveInventoryChecks.Page([DriveInventoryChecks.Item("A", "Place", DriveInventoryChecks.Folder)], "next")),
                2 => Json(DriveInventoryChecks.Page([DriveInventoryChecks.Item("B", "place")])),
                3 => Json(DriveInventoryChecks.Page([DriveInventoryChecks.Item("file", "child", parent: "other")])),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) };
        }));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader;
        Check.Require((await reader.ReadOneAsync("/Place/child", default)).Facts is { Size: -1 } && calls == 2, "Walked through a held place");
        Check.Require((await reader.ReadOneAsync("/child", default)).Facts is { Size: -1 }, "Wrong parent passed as a readable child");
        await GoogleSignInChecks.Fails<InvalidDataException>(() => reader.ChildrenAsync("", default).ToListAsync().AsTask(), TextKey.FolderUnavailable);
    }

    private static async Task SavedPath(string state)
    {
        var old = new RemoteFacts(false, Account + ":old", "old", null, 4, 0);
        Task<IReadOnlyList<ItemRow>> Read(string pair, string[] ids, string[] keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ItemRow>>([new(keys.Single(), "File", null, "File", null, old, null, 0, null)]);
        using var http = new HttpClient(new ReplyWire((request, _) => Json(request.RequestUri!.Segments.Last() == "root" ? DriveApiChecks.Root :
            DriveInventoryChecks.Page(state switch {
                "replacement" => [DriveInventoryChecks.Item("other", "File")],
                "unread" => [DriveInventoryChecks.Item("old", "Other", hash: "bad")],
                "document" => [DriveInventoryChecks.Item("doc", "Other", DriveInventoryChecks.Document)], _ => [] }))));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Read)(Pair()).Reader;
        if (state == "unread") await GoogleSignInChecks.Fails<InventoryIncompleteException>(() => reader.ReadOneAsync("/File", default), TextKey.FolderListIncomplete);
        else Check.Require((await reader.ReadOneAsync("/File", default)).Facts?.Id == (state is "gone" or "document" ? null : Account + ":other"), "Stale saved identity");
    }

    private static Task Busy() => Check.Within("one slowdown per busy period", async ct =>
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        using var http = new HttpClient(new ReplyWire(async (request, token) =>
        {
            if (request.RequestUri!.Query != "?alt=media") return await Json(DriveApiChecks.Current);
            if (Interlocked.Increment(ref requests) > 4) return await Json("body");
            await release.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        }));
        var reader = new DriveApi(http).Bind(Account, Access, Settings with { InitialLimiterLevel = 4 }, Pending, Empty)(Pair()).Reader;
        Task<Stream> Start() => reader.DownloadAsync("/Item", DriveApiChecks.Revision, ct);
        var refused = Enumerable.Range(0, 4).Select(_ => Start()).ToList();
        release.SetResult();
        foreach (var task in refused) await GoogleSignInChecks.Fails<HttpRequestException>(() => task, TextKey.GoogleUnavailable);
        await using var first = await Start();
        var second = Start();
        Check.Require(requests == 6, "Four simultaneous refusals shrank the allowance more than once");
        await using var other = await second;
        Check.Require(await HeldBack(token => reader.DownloadAsync("/Item", DriveApiChecks.Revision, token)), "No slowdown");
    });

    private static Task Transfers() => Check.Within("shared admission", async ct =>
    {
        var version = "1";
        var bodies = 0;
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            if (request.RequestUri!.Segments.Last() == "root") return Json(DriveApiChecks.Root);
            if (request.RequestUri.Segments.Last() == "files") return Json(DriveInventoryChecks.Page([DriveInventoryChecks.Item("file", "Item")]));
            if (request.RequestUri.Query == "?alt=media") { bodies++; return Json("body"); }
            return version == "gone" ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)) :
                Json(JsonSerializer.Serialize(new { id = "file", version, parents = new[] { "parent" }, trashed = false }));
        }));
        var bind = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty);
        var reader = bind(Pair()).Reader;
        var other = bind(Pair("other")).Reader;
        var rev = (await reader.ReadOneAsync("/Item", ct)).Facts!.Rev!;
        using var hash = reader.NewHash();
        Check.Require(hash.Finish() == Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData([])), "Wrong digest");
        await using var body = await reader.DownloadAsync("/Item", rev, ct);
        Check.Require(await HeldBack(token => other.WithTransferAsync(() => Task.FromResult(true), token)), "Second pair bypassed admission");
        await body.DisposeAsync();
        Check.Require(await other.WithTransferAsync(() => Task.FromResult(true), ct), "Abandoned transfer leaked admission");
        foreach (var source in new[] { other, reader, reader })
        {
            try { await using var stale = await source.DownloadAsync("/Item", rev, ct); throw new InvalidOperationException("Accepted stale revision"); }
            catch (ChangedUnderneathException) { }
            version = version == "1" ? "2" : "gone";
        }
        Check.Require(bodies == 1, "Downloaded before checking revision");
        version = "1";
        await using var removed = await reader.DownloadAsync("/Item", rev, ct);
        version = "gone";
        try { await removed.CopyToAsync(Stream.Null, ct); throw new InvalidOperationException("Gone source looked complete"); }
        catch (ChangedUnderneathException e) when (e.Path == "/Item") { }
    });
}
