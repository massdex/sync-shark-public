using System.Net;
using System.Text.Json;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Loop;
using SyncShark.Google;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using static SyncShark.Core.Tests.Dropbox.DriveProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DriveInventoryChecks
{
    internal const string Folder = "application/vnd.google-apps.folder";
    internal static object Item(string id, string name, string mimeType = "text/plain", string parent = "parent", string? hash = null) =>
        new { id, name, mimeType, parents = new[] { parent }, trashed = false, version = "1", size = "4",
            modifiedTime = "2026-01-01T00:00:01.123Z", sha256Checksum = hash ?? new string('A', 64) };
    internal static string Page(object[] files, string? next = null) => next == null
        ? JsonSerializer.Serialize(new { files, incompleteSearch = false })
        : JsonSerializer.Serialize(new { files, incompleteSearch = false, nextPageToken = next });

    public static Task Run() => Check.All([new(nameof(Facts), Facts), new(nameof(Walk), Walk), new(nameof(Stopped), Stopped),
        new(nameof(FreshAccess), FreshAccess), new("Bad child at root", () => BadChild(true)), new("Bad child below root", () => BadChild(false)),
        ..from fault in new[] { "network", "service", "rateLimitExceeded", "userRateLimitExceeded", "denied", "missing", "malformed", "twins" }
          select new Check(fault, () => RepairListing(fault))]);

    private static string RequestKey(Uri uri) => uri.Segments.Last() == "files" ? SignInChecks.Query(uri)["q"].Split('\'')[1] : uri.Segments.Last();

    private static async Task FreshAccess()
    {
        var opened = 0;
        var seen = new List<string?>();
        using var http = new HttpClient(new ReplyWire((request, _) => {
            seen.Add(request.Headers.Authorization?.Parameter);
            return Json(RequestKey(request.RequestUri!) switch {
                "root" => DriveApiChecks.Root, "startPageToken" => """{"startPageToken":"start"}""",
                "parent" => Page([Item("folder", "Folder", Folder)]), "folder" => Page([]), _ => throw new InvalidOperationException() });
        }));
        var reader = new DriveApi(http).Bind(Account, _ => Task.FromResult($"value{++opened}"), Settings, Pending, Empty)(Pair()).Reader;
        await reader.ListAsync("", false, default).ToListAsync();
        Check.Require(seen.SequenceEqual(["value1", "value2", "value3", "value4"]), "A folder used an earlier access value");
    }

    private static async Task BadChild(bool top)
    {
        var parent = top ? "parent" : "folder";
        using var http = new HttpClient(new ReplyWire((request, _) => Json(RequestKey(request.RequestUri!) switch {
            "root" => DriveApiChecks.Root, "startPageToken" => """{"startPageToken":"start"}""",
            "parent" when !top => Page([Item("folder", "Folder", Folder)]),
            _ => Page([Item("bad", "Bad", parent: "other"), Item("good", "Good", parent: parent),
                new { id = "unknown", name = "Unknown", parents = new[] { parent }, trashed = false }]) })));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader;
        var rows = (await reader.ListAsync("", false, default).ToListAsync()).SelectMany(p => p.Entries).ToDictionary(x => PathNames.Name(x.Path));
        Check.Require(rows["Bad"].Facts is { Size: -1 } bad && bad.Id == Account + ":bad" && rows["Good"].Facts?.Size == 4 &&
            rows["Unknown"].Facts?.Size == -1, "A bad child hid its siblings");
    }

    private static async Task RepairListing(string fault)
    {
        using var pc = new Convergence.PcUser();
        var (local, _) = await RepairChecks.Bound(pc);
        var pair = Pair() with { LocalRoot = local.LocalRoot, Roots = local.Roots! with { RemoteRootId = "parent", RemoteNamespaceId = Account },
            Rules = new([new("F/Excluded")], []) };
        await using var db = await RepairChecks.Stored(pc, pair);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        var twins = fault == "twins";
        var path = twins ? "F/Plan.txt" : "F/Blocked/Plan.txt";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(pair.LocalRoot, path))!);
        File.WriteAllText(Path.Combine(pair.LocalRoot, path), "data");
        var file = LocalStat.Read(Path.Combine(pair.LocalRoot, path))!;
        var old = new RemoteFacts(false, Account + ":plan", "old", null, file.Size, 0);
        ItemRow? Find(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));
        await db.Observed.ApplyLocalAsync(pair.Id, [new(path, file)], null, default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new(path, old)], null, default);
        await db.Base.RecordAsync(pair.Id, [new(Find(path)!, RecordKind.Synced, file, old, null, null, 0)], default);
        Task<IReadOnlyList<ItemRow>> Read(string id, string[] ids, string[] keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ItemRow>>(ids.Contains(old.Id) ? [Find(path)!] : []);
        using var http = new HttpClient(new ReplyWire((request, _) => Reply(RequestKey(request.RequestUri!))));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Read)(pair).Reader;
        var scan = await Repair.RunAsync(pair, volume, db.Observed, reader, false, twins ? "F" : null, log, default);
        var refused = fault is "missing" or "denied" or "malformed";
        Check.Require(scan.LocalComplete && scan.RemoteComplete == (twins || refused), $"Wrong completeness after {fault}");
        if (twins) Check.Require(Find(path) is { Remote.Size: -1, Local: not null } && Find("F/Budget.txt")?.Remote?.Size == -1,
            "A rename to a duplicate made the synced file look gone");
        else Check.Require(Find(path)?.Remote == old && (refused ? Find("F/Blocked")?.Remote?.Size == -1 && Find("F/Good")?.Remote?.Size == 4 :
            Find("F")?.Remote == null && scan.RemoteStart == ""), $"Wrong staged rows after {fault}");

        Task<HttpResponseMessage> Reply(string key) => key switch {
            "root" => Json(DriveApiChecks.Root), "startPageToken" => Json("""{"startPageToken":"start"}"""),
            "parent" => Json(Page([Item("f", "F", Folder)])),
            "f" when twins => Json(Page([Item("plan", "Budget.txt", parent: "f"), Item("budget", "Budget.txt", parent: "f")])),
            "f" => Json(Page([Item("blocked", "Blocked", Folder, "f"), Item("good", "Good", parent: "f")])),
            "blocked" when fault == "malformed" => Json("{"),
            "blocked" when fault == "network" => throw new HttpRequestException(),
            "blocked" => Task.FromResult(new HttpResponseMessage(fault switch { "service" => HttpStatusCode.ServiceUnavailable,
                "missing" => HttpStatusCode.NotFound, _ => HttpStatusCode.Forbidden }) {
                Content = new StringContent(JsonSerializer.Serialize(new { error = new { errors = new[] { new { reason = fault } } } })) }),
            _ => throw new InvalidOperationException(key) };
    }

    private static async Task Facts()
    {
        var calls = 0;
        using var http = new HttpClient(new ReplyWire((request, _) => request.RequestUri!.Segments.Last() == "root"
            ? Json(DriveApiChecks.Root) : Json(Page([Item("x", "File"), Item("y", "Bad", hash: "wrong"),
                Item("z", "Link", "application/vnd.google-apps.shortcut"), Item("a", "a/b.tmp"), Item("b", "?:a%0041"),
                new { id = "c", name = "NoSum", parents = new[] { "parent" }, trashed = false, mimeType = "text/plain",
                    size = "4", version = "1", modifiedTime = "2026-01-01T00:00:01Z" }]))));
        var pair = Pair() with { Rules = new([], [new(IgnoreRule.KindName.FileExtension, ".tmp")]) };
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(pair).Reader;
        var rows = new Dictionary<string, RemoteFacts>();
        await foreach (var page in reader.ChildrenAsync("/", default))
            foreach (var entry in page.Entries) { calls++; rows.Add(entry.Path, entry.Facts!); }
        Check.Require(calls == 5 && rows["/File"] is { Size: 4, Modified: 1767225601, Rev: not null } file &&
            file.Id == Account + ":x" && file.Hash == new string('a', 64) && rows["/NoSum"].Size == -1 && rows["/Bad"].Size == -1 && rows["/Link"].Size == -1 &&
            rows.ContainsKey("/" + RelativePaths.StoredPart("?:a%0041", "b")), "Failed metadata, unsupported kind or escaped leaf");
    }

    private static async Task Walk()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new ReplyWire((request, _) =>
        {
            var uri = request.RequestUri!;
            var key = RequestKey(uri);
            requests.Add(key);
            return key switch {
                "root" => Json(DriveApiChecks.Root), "startPageToken" => Json("""{"startPageToken":"position"}"""),
                "parent" when uri.Query.Contains("pageToken=") => Json(Page([Item("a", "same"), Item("bad", "Blocked", Folder)])),
                "parent" => Json(Page([Item("A", "Same", Folder), Item("ok", "A/B", Folder)], "next")),
                "ok" => Json(Page([Item("child", "Child", parent: "ok")])),
                "bad" => Json(Page([new { name = "NoId" }])),
                _ => throw new InvalidOperationException("Unexpected per-item request") };
        }));
        Task<IReadOnlyList<ItemRow>> Read(string pair, string[] ids, string[] keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ItemRow>>(ids.Contains(Account + ":A") ? [new("OLD", "Old", null, "Old", null, null,
                new(true, null, null, null, Account + ":A", null, null, null, null), 0, null)] : []);
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Read)(Pair()).Reader;
        var pages = await reader.ListAsync("", true, default).ToListAsync();
        var rows = pages.SelectMany(p => p.Entries).ToDictionary(r => r.Path, r => r.Facts!, PathNames.Comparer);
        Check.Require(requests.Take(4).SequenceEqual(["root", "startPageToken", "parent", "parent"]) && requests.Count == 6 &&
            pages.All(p => p.Entries.Count <= Settings.StoreBatchRows) && pages.Take(pages.Count - 1).All(p => p.HasMore) &&
            pages.Last() is { HasMore: false, Cursor: "position" }, "Incomplete walk or wrong position");
        Check.Require(rows["/Same"] is { IsFolder: true, Size: -1 } held && RelativePaths.IsRespelled(held.Id) &&
            rows.Values.Count(r => r.Size == RemoteFacts.NonDownloadable) == 2 && rows["/Old"].Size == -1 &&
            rows["/Blocked"].Size == -1 && rows["/" + RelativePaths.StoredPart("A/B", "ok") + "/Child"].Size == 4,
            "Lost twins, old place or refused folder contents");
    }

    private static async Task Stopped()
    {
        var pages = new Queue<HttpResponseMessage>();
        using var http = new HttpClient(new ReplyWire((request, _) => request.RequestUri!.Segments.Last() switch {
            "root" => Json(DriveApiChecks.Root), "startPageToken" => Json("""{"startPageToken":"start"}"""),
            _ => Task.FromResult(pages.Dequeue()) }));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader;
        pages.Enqueue(await Json(Page([])));
        Check.Require(await reader.ListAsync("", false, default).SingleAsync() is { HasMore: false, Cursor: "start", Entries.Count: 0 }, "Empty root lost cursor");
        pages.Enqueue(await Json(Page([Item("discard", "Discard")], "rejected")));
        pages.Enqueue(new(HttpStatusCode.BadRequest));
        pages.Enqueue(await Json(Page([Item("kept", "Kept")])));
        Check.Require((await reader.ListAsync("", false, default).SingleAsync()).Entries.Single().Path == "/Kept", "Rejected page survived restart");
        pages.Enqueue(await Json(Page([Item("partial", "Partial")], "next")));
        pages.Enqueue(new(HttpStatusCode.Forbidden));
        try
        {
            await foreach (var page in reader.ListAsync("", false, default)) throw new InvalidOperationException("Published failed parent");
            throw new InvalidOperationException("Refusal became absence");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { }
    }
}
