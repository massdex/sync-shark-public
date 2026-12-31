using System.Net;
using System.Text.Json;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Loop;
using SyncShark.Google;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using static SyncShark.Core.Tests.Dropbox.DriveProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DriveInventoryChecks
{
    internal const string Folder = "application/vnd.google-apps.folder";
    internal const string Document = "application/vnd.google-apps.document";
    internal static object Item(string id, string name, string mimeType = "text/plain", string parent = "parent", string? hash = null) =>
        new { id, name, mimeType, parents = new[] { parent }, trashed = false, version = "1", size = "4",
            modifiedTime = "2026-01-01T00:00:01.123Z", md5Checksum = hash ?? new string('A', 32) };
    internal static string Page(object[] files, string? next = null) => next == null
        ? JsonSerializer.Serialize(new { files, incompleteSearch = false })
        : JsonSerializer.Serialize(new { files, incompleteSearch = false, nextPageToken = next });

    public static Task Run() => Check.All([new(nameof(Facts), Facts), new("MD5 checksum without SHA-256", Checksum), new(nameof(Walk), Walk), new(nameof(Stopped), Stopped), new(nameof(ListedTwice), ListedTwice),
        new("Renamed document", () => Renamed(false, false)), new("Renamed document with a PC file at its old place", () => Renamed(false, true)),
        new("Renamed file without a checksum", () => Renamed(true, true)), new(nameof(StaysIgnored), StaysIgnored), new(nameof(RenamedBeforeTheFirstSyncEnds), RenamedBeforeTheFirstSyncEnds),
        ..from moved in new[] { "B/x", "A/y" } from checksum in new[] { false, true } select new Check($"Retry at the old place of {moved}, {(checksum ? "version" : "checksum")} missing", () => RetryOldPlace(moved, !checksum)),
        ..from oneSide in new[] { OneSidePolicy.KeepEverything, OneSidePolicy.MatchExactly } select new Check($"Cannot give: {oneSide}", () => CannotGive(oneSide)),
        new("ReadableFolderAbove", () => RetryAbove(false)), new("ReplacedBelowRetry", () => RetryAbove(true)),
        ..from scan in new[] { false, true } select new Check($"{nameof(ReasonChanges)} in a {(scan ? "scan" : "page")}", () => ReasonChanges(scan)),
        ..from service in new[] { "dropbox", global::SyncShark.Dropbox.Connections.GoogleService } from range in new[] { null, "A" } select new Check($"{nameof(NotListed)}: {service}, {range ?? "whole pair"}", () => NotListed(service, range)),
        ..from service in new[] { "dropbox", global::SyncShark.Dropbox.Connections.GoogleService } from range in new[] { null, "A" } select new Check($"{nameof(ListedAnew)}: {service}, {range ?? "whole pair"}", () => ListedAnew(service, range)),
        ..from service in new[] { "dropbox", global::SyncShark.Dropbox.Connections.GoogleService } from range in new[] { null, "A" }
          select new Check($"Ignored unread item, another listed at its place: {service}, {range ?? "whole pair"}", () => IgnoredUnread(service, range, false)),
        new("Ignored unread item, the same item with another reason: Google Drive, A", () => IgnoredUnread(global::SyncShark.Dropbox.Connections.GoogleService, "A", true)),
        .. Unread(), new(nameof(RefusedContent), RefusedContent),
        ..from status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests } select new Check($"Access refused with {status} at the end of a file", () => RefusedAccess(status)),
        ..from turn in new[] { 1, 2, 3, 5 } select new Check($"Incomplete answer {turn} about the pair's folder", () => IncompleteRoot(turn)),
        new(nameof(FreshAccess), FreshAccess), new("Bad child at root", () => BadChild(true)), new("Bad child below root", () => BadChild(false)),
        ..from fault in new[] { "network", "service", "rateLimitExceeded", "userRateLimitExceeded", "dailyLimitExceeded", "denied", "missing", "malformed", "twins" }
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
        await db.Observed.ApplyRemoteAsync(pair.Id, [new(path, old)], "saved", default);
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
            "changes" => Json(Quiet),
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
                    size = "4", version = "1", modifiedTime = "2026-01-01T00:00:01Z" },
                new { id = "d", name = "NoVersion", parents = new[] { "parent" }, trashed = false, mimeType = "text/plain",
                    size = "4", md5Checksum = new string('A', 32), modifiedTime = "2026-01-01T00:00:01Z" }]))));
        var pair = Pair() with { Rules = new([], [new(IgnoreRule.KindName.FileExtension, ".tmp")]) };
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(pair).Reader;
        var rows = new Dictionary<string, RemoteFacts>();
        await foreach (var page in reader.ChildrenAsync("/", default))
            foreach (var entry in page.Entries) { calls++; rows.Add(entry.Path, entry.Facts!); }
        Check.Require(calls == 6 && rows["/File"] is { Size: 4, Modified: 1767225601, Rev: not null } file &&
            file.Id == Account + ":x" && file.Hash == new string('a', 32) && rows["/NoSum"].Size == -1 && rows["/Bad"].Size == -1 && rows["/Link"].Size == -1 &&
            rows.ContainsKey("/" + RelativePaths.StoredPart("?:a%0041", "b")), "Failed metadata, unsupported kind or escaped leaf");
        Check.Require(new[] { "/NoSum", "/Bad", "/Link" }.All(path => rows[path].Rev == nameof(TextKey.FailDriveUnsupported)) && rows["/NoVersion"] is { Size: -1, Rev: null },
            "What Drive cannot give looks like what could not be read");
    }

    // A file Google gives an MD5 checksum for, and no SHA-256, is an ordinary file.
    private static async Task Checksum()
    {
        var sum = Convert.ToHexString(System.Security.Cryptography.MD5.HashData("md5"u8));
        using var http = new HttpClient(new ReplyWire((request, _) => request.RequestUri!.Segments.Last() == "root"
            ? Json(DriveApiChecks.Root) : Json(Page([new { id = "md5", name = "Md5", parents = new[] { "parent" }, trashed = false, mimeType = "text/plain",
                size = "3", version = "1", modifiedTime = "2026-01-01T00:00:01Z", md5Checksum = sum }]))));
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Empty)(Pair()).Reader;
        var rows = new Dictionary<string, RemoteFacts>();
        await foreach (var page in reader.ChildrenAsync("/", default))
            foreach (var entry in page.Entries) rows.Add(entry.Path, entry.Facts!);
        Check.Require(rows["/Md5"] is { Size: 3, Id: var id } file && id == Account + ":md5" && file.Hash == sum.ToLowerInvariant() &&
            file.Rev != nameof(TextKey.FailDriveUnsupported), "A file with an MD5 checksum and no SHA-256 was not an ordinary file");
    }

    // One item is listed at two places when it moves during the walk.
    private static async Task ListedTwice()
    {
        using var http = new HttpClient(new ReplyWire((request, _) => Json(RequestKey(request.RequestUri!) switch {
            "root" => DriveApiChecks.Root, "startPageToken" => """{"startPageToken":"start"}""",
            "parent" => Page([Item("A", "A", Folder), Item("B", "B", Folder)]), var parent => Page([Item("x", "x", Document, parent)]) })));
        Task<IReadOnlyList<ItemRow>> Read(string pair, string[] ids, string[] keys, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ItemRow>>(new[] { "A/x", "B/x" }.Select(path => Saved(path, "x", null, new(false, null, null, null, Account + ":x", null, null, null, null))).ToArray());
        var reader = new DriveApi(http).Bind(Account, Access, Settings with { StoreBatchRows = 8 }, Pending, Read)(Pair()).Reader;
        var rows = (await reader.ListAsync("", false, default).SingleAsync()).Entries;
        Check.Require(rows.Select(r => r.Path).Order().SequenceEqual(["/A", "/A/x", "/B", "/B/x"]), "An ID listed twice stopped the listing or lost a place");
    }

    private static ItemRow Saved(string path, string id, string? rev, BaseFacts? saved) =>
        new(PathNames.Key(path), path, null, PathNames.Name(path), null, new(false, Account + ":" + id, rev, null, -1, 0), saved, 0, null);

    // The old place stays held, with the reason, while a PC item stands there; without one there is nothing to protect.
    private static async Task Renamed(bool synced, bool onPc)
    {
        using var http = new HttpClient(new ReplyWire((request, _) => Json(RequestKey(request.RequestUri!) switch {
            "root" => DriveApiChecks.Root, "startPageToken" => """{"startPageToken":"start"}""", _ => Page([Item("x", "Renamed", hash: "")]) })));
        Task<IReadOnlyList<ItemRow>> Read(string pair, string[] ids, string[] keys, CancellationToken ct) => Task.FromResult<IReadOnlyList<ItemRow>>(
            [Saved("Old", "x", nameof(TextKey.FailDriveUnsupported), synced ? new(false, null, null, null, Account + ":x", null, null, null, null) : null)
                with { Local = onPc ? new(false, 1, 4, 1) : null }]);
        var reader = new DriveApi(http).Bind(Account, Access, Settings, Pending, Read)(Pair()).Reader;
        var rows = (await reader.ListAsync("", false, default).ToListAsync()).SelectMany(p => p.Entries).ToDictionary(r => r.Path, r => r.Facts!);
        Check.Require(rows.ContainsKey("/Renamed") && rows.ContainsKey("/Old") == onPc &&
            rows.Values.All(f => f is { Size: -1, Rev: nameof(TextKey.FailDriveUnsupported) }), "Wrong hold or reason at the old place");
    }

    // A whole pair over the fake wire: what Drive cannot give and what it does not take is told once and holds nothing else up.
    private static async Task CannotGive(OneSidePolicy oneSide)
    {
        object[] files = [Item("good", "good", hash: Sum), Item("plan", "Plan", Document), Item("nosum", "NoSum", hash: ""),
            Item("link", "Link", "application/vnd.google-apps.shortcut")];
        await using var f = await Wired.Open(oneSide, _ => files, "Plan", "NoSum", "good", "Fresh/file");
        var (db, pair) = (f.Db, f.Pair);
        const string unsupported = nameof(TextKey.FailDriveUnsupported), refused = nameof(TextKey.FailDriveReadOnly);
        var keeps = oneSide == OneSidePolicy.KeepEverything;
        (string?, string, int)[] stayed = keeps ? [("Fresh", refused, 1), ("Fresh/file", refused, 1)] : [];
        await f.Session(async (loop, settle) => {
            await settle("the first sync ended", () => f.Rules is { FirstSynced: true, FirstSyncs.Count: 0 });
            PressedRetryCheck.PassMonth(f.Clock);
            await f.Told([("Link", unsupported, 1), ("NoSum", unsupported, 1), ("Plan", unsupported, 1), .. stayed]);
            Check.Require(File.Exists(f.At("Plan")) && File.Exists(f.At("NoSum")) && File.Exists(f.At("good")) && File.Exists(f.At("Fresh/file")) == keeps, "A PC file went for an item that Drive cannot give, or a refused one did not stay");
            PairRules? saved = null;
            await db.Pairs.SetRulesAsync(pair.Id, r => saved = r with { Removals = [new("good", Side.Local)] }, default);
            loop.RulesSaved(saved!);
            await settle("the unrelated untick ended", () => f.Rules.Removals.Count == 0 && !File.Exists(f.At("good")));
        });
        files = [files[0], Item("nosum", "NoSum", hash: Sum)];
        f.Position++;
        await f.Session(async (_, settle) => {
            await settle("the changed items were looked at anew", () => f.Find("NoSum")?.Base != null && f.Find("Plan") is { Remote: null, Tries: > 0 });
            await f.Told([("Plan", refused, 2), .. stayed]);
            Check.Require(File.Exists(f.At("Plan")) && File.Exists(f.At("NoSum")), "A PC file was lost when its item changed in Drive");
        });
    }

    private static readonly string Sum = Convert.ToHexString(System.Security.Cryptography.MD5.HashData("data"u8));

    // A pair whose Drive side is the fake wire. A listing gives what files answers for a folder ID; a new Position tells of a change in the Drive.
    private sealed class Wired(Convergence.PcUser pc, PairDef pair, Db db, FakeTimeProvider clock, Func<string, object[]> files) : IAsyncDisposable
    {
        private RepairChecks.Log log = null!;
        private PairLoopChecks.JournalFree volume = null!;
        private HttpClient http = null!;
        private (IRemoteReader, IRemoteWriter) drive;
        internal Db Db => db;
        internal PairDef Pair => pair;
        internal FakeTimeProvider Clock => clock;
        internal int Position;
        internal int Listed, Scans;
        internal int? Read;
        internal readonly List<string> Loaded = [];
        internal Func<string, (string Parent, string Content)> Content = _ => ("A", "news");
        internal Func<string, bool> Refuses = _ => false; // The content of a file.
        internal Func<string> Root = () => DriveApiChecks.Root;
        internal Func<Task<string>> Opened = () => Access(default);
        internal PairRules Rules => db.Pairs.Find(pair.Id)!.Rules;
        internal string At(string name) => pc.At("pair/" + name);
        internal ItemRow? Find(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));

        internal static async Task<Wired> Open(OneSidePolicy oneSide, Func<string, object[]> files, params string[] onPc)
        {
            var clock = new FakeTimeProvider();
            var pc = new Convergence.PcUser(clock);
            var (local, _) = await RepairChecks.Bound(pc, clock);
            var pair = DriveProviderChecks.Pair() with { LocalRoot = local.LocalRoot, Roots = local.Roots! with { RemoteRootId = "parent", RemoteNamespaceId = Account },
                Rules = new([], [], FirstSyncs: [new("", FirstRunPolicy.DropboxWins, oneSide)]) };
            var f = new Wired(pc, pair, await RepairChecks.Stored(pc, pair, clock), clock, files);
            foreach (var name in onPc)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(f.At(name))!);
                File.WriteAllText(f.At(name), "data");
                File.SetLastWriteTimeUtc(f.At(name), new(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc));
            }
            f.Connect();
            return f;
        }

        private void Connect()
        {
            log = new(line => { if (line.Split(LogLine.FieldSeparator) is [LogLine.StageKind, nameof(TextKey.StageRepair), .., LogLine.EndedOutcome]) Scans++; });
            http = new HttpClient(new ReplyWire((request, _) => request.RequestUri is { Query: "?alt=media" } uri && Refuses(uri.Segments.Last())
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)) : Json(Reply(request.RequestUri!))));
            drive = new DriveApi(http).Bind(Account, _ => Opened(), Settings, Pending, db.Observed.RemoteRowsAsync)(pair);
            volume = new(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }) { WalksEveryStart = false, Walks = 1 };
        }

        // The app is closed and started again: what comes next knows only what was stored.
        internal async Task Restart()
        {
            await volume.DisposeAsync();
            http.Dispose();
            await db.DisposeAsync();
            db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
            Connect();
        }

        internal bool Settled => DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, default).Batch.Rows.Count == 0;
        internal IEnumerable<string> OnPc => Contents(pair.LocalRoot, true);
        internal IEnumerable<string> InBin => Directory.Exists(pc.OwnBin) ? Directory.EnumerateDirectories(pc.OwnBin).SelectMany(entry => Contents(entry, false)) : [];

        // Each file with its content; a folder only when it is empty.
        private static IEnumerable<string> Contents(string root, bool paths)
        {
            var all = Convergence.PcUser.Local(root).ToArray();
            return all.Where(e => e.Bytes != null || paths && !all.Any(c => c.Path.StartsWith(e.Path + "/", StringComparison.Ordinal)))
                .Select(e => (paths ? e.Path : "") + (e.Bytes == null ? "/" : "=" + System.Text.Encoding.UTF8.GetString(e.Bytes)));
        }

        private string Reply(Uri uri)
        {
            switch (RequestKey(uri))
            {
                case "root": return Root();
                case "startPageToken": Listed++; Read = Position; return $$"""{"startPageToken":"p{{Position}}"}""";
                case "changes": return SignInChecks.Query(uri)["pageToken"] == $"p{Position}" ? $$"""{"changes":[],"newStartPageToken":"p{{Position}}"}"""
                    : $$"""{"changes":[{"fileId":"nosum"}],"newStartPageToken":"p{{Position}}"}""";
                case var id when uri.Segments.Last() != "files":
                    var (parent, content) = Content(id);
                    if (uri.Query != "?alt=media") return JsonSerializer.Serialize(new { id, version = "1", parents = new[] { parent }, trashed = false });
                    Loaded.Add(content);
                    return content;
                case var folder: return Page(files(folder));
            }
        }

        internal async Task Session(Func<PairLoop, Func<string, Func<bool>, Task>, Task> steps)
        {
            var loop = new PairLoop(pair, db, volume, pc.Files, _ => new(drive), SettingsParser.Load(), log, clock);
            using var stop = new CancellationTokenSource();
            var running = loop.RunAsync(stop.Token);
            try { await steps(loop, (awaited, done) => PairLoopChecks.Comes(loop, clock, stop, running, awaited, () => { clock.AdvanceSave(); return done() && loop.Status.Phase == PairPhase.Idle; })); }
            finally { await RepairChecks.Stopped(running, stop); }
        }

        internal Task Told(params (string? Path, string Reason, int Tries)[] expected) => Told(false, expected);
        internal async Task Told(bool ignored, params (string? Path, string Reason, int Tries)[] expected)
        {
            var told = await db.Notices.NoticesAsync(pair.Id, default, ignored).ToArrayAsync();
            Check.Require(told.Select(n => (n.Path, n.Error, n.Tries)).Order().SequenceEqual(expected.Order()) && told.All(n => n.NextTryMs == long.MaxValue) &&
                await db.Observed.NextDueAsync(pair.Id, default) is null or long.MaxValue, "Wrong, repeated or due notices: " + string.Join("; ", told.AsEnumerable()));
        }

        public async ValueTask DisposeAsync()
        {
            await volume.DisposeAsync();
            http.Dispose();
            await db.DisposeAsync();
            pc.Dispose();
        }
    }

    // Google gives the content of one file to nobody: its notice, the growing waits, and the other file comes.
    private static async Task RefusedContent()
    {
        await using var f = await Wired.Open(OneSidePolicy.KeepEverything, _ => [Item("new", "new", hash: Sum), Item("good", "good", hash: Sum)]);
        f.Content = _ => ("parent", "data");
        var refused = true;
        f.Refuses = id => id == "new" && refused;
        await f.Session(async (_, settle) =>
        {
            await settle("the refused file was tried", () => f.Find("new")?.Tries > 0 && f.Find("good")?.Base != null);
            var told = await f.Db.Notices.NoticesAsync(f.Pair.Id, default).SingleAsync();
            Check.Require(told is { Path: "new", Error: CannotRead } && told.NextTryMs < long.MaxValue, "Refused content was told as " + told);
            PressedRetryCheck.PassMonth(f.Clock);
            await settle("the file was tried again, and its next wait counts that try", () => f.Find("new")?.Tries > told.Tries);
            refused = false;
            PressedRetryCheck.PassMonth(f.Clock);
            await settle("the file came", () => f.Find("new")?.Base != null);
            Check.Require(File.ReadAllText(f.At("new")) == "data" && !await f.Db.Notices.NoticesAsync(f.Pair.Id, default).AnyAsync(), "The file came with its notice or with other content");
        });
    }

    // The content has come, and the renewal of the access for its last look is refused or meets a limit, twice. That is no refusal of the file:
    // after a limit it only waits, else its download counts as broken until the next try.
    private static async Task RefusedAccess(HttpStatusCode status)
    {
        await using var f = await Wired.Open(OneSidePolicy.KeepEverything, _ => [Item("new", "new", hash: Sum)]);
        var bodies = 0;
        var refused = 0;
        f.Content = _ => ("parent", "data");
        f.Opened = () =>
        {
            if (f.Loaded.Count == bodies || refused == 2) return Access(default);
            bodies = f.Loaded.Count;
            refused++;
            throw new HttpRequestException(Text.Get(TextKey.GoogleUnavailable), null, status);
        };
        var told = new HashSet<string>();
        await f.Session((_, settle) => settle("the file came", () =>
        {
            if (f.Db.Pairs.VisibleNotice(f.Pair.Id, "new")?.LastError is { } note) told.Add(SavedNotice.Read(note).Reason!);
            return f.Find("new")?.Base != null;
        }));
        Check.Require(refused == 2 && f.Loaded.Count == 3 && File.ReadAllText(f.At("new")) == "data", $"Setup: {refused} refusals and {f.Loaded.Count} contents");
        string[] right = status == HttpStatusCode.TooManyRequests ? [] : [nameof(TextKey.DownloadIncomplete)];
        Check.Require(told.SetEquals(right), "The account's refusal was told as " + string.Join(", ", told));
    }

    // One answer about the pair's own folder lacks what is needed, or has an odd kind at the check after the listing. The pair goes on.
    private static async Task IncompleteRoot(int turn)
    {
        object[] files = [Item("good", "good", hash: Sum)];
        await using var f = await Wired.Open(OneSidePolicy.KeepEverything, _ => files);
        f.Content = _ => ("parent", "data");
        await f.Session((_, settle) => settle("the pair synced", () => f.Find("good")?.Base != null));
        files = turn == 5 ? [Item("new", "new", hash: Sum)] : [.. files, Item("new", "new", hash: Sum)];
        f.Position++;
        var asked = 0;
        f.Root = () =>
        {
            var call = ++asked;
            if (call == turn) return turn == 5 ? """{"id":"parent","mimeType":"text/plain","capabilities":{"canListChildren":true}}""" : """{"id":"parent"}""";
            if (turn == 5 && call == 6)
                Check.Require(File.Exists(f.At("good")) && f.Find("good")?.Remote != null, "A rejected listing deleted the old file and its row");
            return DriveApiChecks.Root;
        };
        await f.Session((_, settle) => settle("the new file came", () =>
        {
            Check.Require(f.Db.Pairs.Find(f.Pair.Id)!.LastError == null, "One incomplete answer stopped the pair: " + f.Db.Pairs.Find(f.Pair.Id)!.LastError);
            return f.Find("new")?.Base != null;
        }));
        Check.Require(asked > turn, $"Setup: Google was asked {asked} times about the folder");
    }

    // The PC spells the name of the two items in its own way.
    private static async Task StaysIgnored()
    {
        const string unsupported = nameof(TextKey.FailDriveUnsupported), names = nameof(TextKey.FailNameForbidden);
        object[] files = [Item("plan", "Plan", Document), Item("one", "Twin"), Item("two", "Twin")];
        await using var f = await Wired.Open(OneSidePolicy.KeepEverything, folder => folder == "parent" ? files : [], "twin");
        (string?, string, int)[] told = [("Plan", unsupported, 1), ("twin", names, 1)];
        await f.Session(async (_, settle) => {
            await settle("the first sync ended", () => f.Rules is { FirstSynced: true, FirstSyncs.Count: 0 });
            await f.Told(told);
        });
        foreach (var path in new[] { "Plan", "twin" }) Check.Require(await f.Db.Pairs.IgnoreAsync(f.Pair.Id, path, default), "The notice could not be ignored: " + path);
        files = [.. files, Item("later", "later", Folder)];
        f.Position++;
        await f.Session(async (_, settle) => {
            await settle("the unrelated change was listed", () => f.Find("later")?.Base != null);
            await f.Told();
            await f.Told(true, told);
        });
        files = [.. files, Item("second", "Plan", Document)];
        f.Position++;
        await f.Session(async (_, settle) => {
            await settle("the second document of the name was listed", () => f.Find("Plan") is { Remote: { } held, Tries: 2 } && RelativePaths.IsRespelled(held.Id));
            await f.Told(("Plan", names, 2));
            await f.Told(true, ("twin", names, 1));
        });
    }

    // Ignore hides one reason and ends when the item is decided with another one, whether a page or a scan told of it; a mute hides them all.
    private static async Task ReasonChanges(bool scan)
    {
        using var pc = new Convergence.PcUser();
        var (pair, _) = await RepairChecks.Bound(pc);
        await using var db = await RepairChecks.Stored(pc, pair);
        async Task<string?[]> Visible(RemoteFacts facts, Func<string, string> note)
        {
            RemoteSeen[] seen = [new("Muted", facts), new("Plan", facts)];
            if (scan)
            {
                await using var repair = await db.Observed.OpenRepairAsync(pair.Id, false, null, default);
                await repair.AddRemoteAsync(seen, default);
                await repair.MergeAsync(false, true, default);
            }
            else await db.Observed.ApplyRemoteAsync(pair.Id, seen, null, default);
            await db.Base.RecordAsync(pair.Id, [.. seen.Select(s => db.Pairs.Find(pair.Id, PathNames.Key(s.Path))!).Select(row => new Recorded(row, RecordKind.Failed, null, row.Remote, null, note(row.Path), long.MaxValue))], default);
            return await db.Notices.NoticesAsync(pair.Id, default).Select(n => n.Path).ToArrayAsync();
        }
        const string unsupported = nameof(TextKey.FailDriveUnsupported);
        var plan = new RemoteFacts(false, "plan", unsupported, null, -1, 0);
        Check.Require((await Visible(plan, _ => unsupported)).SequenceEqual(["Muted", "Plan"]), "Setup: the notices are missing");
        Check.Require(await db.Pairs.IgnoreAsync(pair.Id, "Plan", default) && await db.Pairs.IgnoreAsync(pair.Id, "Muted", default, mute: true), "Setup: nothing was hidden");
        Check.Require((await Visible(plan with { Id = "other" }, _ => unsupported)).Length == 0, "The same reason showed an ignored notice again");
        Check.Require((await Visible(new(false, RelativePaths.RefusedSpelling("Plan", "plan"), null, null, -1, 0), path => SavedNotice.Of(nameof(TextKey.FailNameForbidden), path))).SequenceEqual(["Plan"]), "A new reason stayed ignored, or a mute ended");
    }

    private static readonly RemoteSeen FolderA = new("A", new(true, "A", null, null, 0, 0));

    // A pair of this service, by its ID, whose folder A is known with these items.
    private static async Task Knowing(string service, RemoteSeen[] known, Func<Db, string, Task> check)
    {
        using var pc = new Convergence.PcUser();
        var (bound, _) = await RepairChecks.Bound(pc);
        var pair = bound with { Provider = service };
        await using var db = await RepairChecks.Stored(pc, pair);
        await db.Observed.ApplyRemoteAsync(pair.Id, [FolderA, .. known], null, default);
        await check(db, pair.Id);
    }

    // A scan of the range, or of the whole pair, lists the folder A with these items.
    private static async Task Scanned(Db db, string pair, string? range, params RemoteSeen[] listed)
    {
        await using var scan = await db.Observed.OpenRepairAsync(pair, false, range, default);
        await scan.AddRemoteAsync([FolderA, .. listed], default);
        await scan.MergeAsync(false, true, default);
    }

    // One folder's scan cannot tell where an item of Google Drive is that is held in it. Dropbox's scan can, and so can the whole pair's.
    private static Task NotListed(string service, string? range) =>
        Knowing(service, [new("A/held", new(false, "held", null, null, -1, 0)), new("A/read", new(false, "read", "1", "hash", 4, 0))], async (db, pair) =>
        {
            await Scanned(db, pair, range);
            var held = db.Pairs.Find(pair, PathNames.Key("A/held"))?.Remote;
            Check.Require(db.Pairs.Find(pair, PathNames.Key("A/read"))?.Remote == null && held != null == (range != null && service != "dropbox"), "Wrong items count as gone; held: " + held);
        });

    // The Drive has the folders A and B with what these answer, and the file of A is synced.
    private static async Task<Wired> SyncedInA(Func<object[]> a, Func<object[]> b)
    {
        var f = await Wired.Open(OneSidePolicy.KeepEverything, folder => folder switch {
            "parent" => [Item("A", "A", Folder), Item("B", "B", Folder)], "A" => a(), "B" => b(), _ => throw new InvalidOperationException(folder) }, "A/x");
        try { await f.Session((_, settle) => settle("the file synced", () => f.Find("A/x")?.Base != null && f.Rules.FirstSynced)); }
        catch { await f.DisposeAsync(); throw; }
        return f;
    }

    // A folder can be read again, and the file held in it stands in another folder. The folder is empty, or has another file at the place of the held one.
    // Only the whole listing tells when the held one is gone.
    private static async Task RetryAbove(bool replaced)
    {
        object[] a = [Item("x", "x", parent: "A", hash: Sum)], b = [];
        var readB = 0;
        await using var f = await SyncedInA(() => a, () => { readB++; return b; });
        a = [new { name = "NoId" }]; b = [Item("x", "x", parent: "B", hash: "")];
        f.Position++;
        await f.Session(async (loop, settle) => {
            await settle("the file was held below an unread folder", () => f.Find("B/x")?.Tries > 0 && f.Find("A") is { Remote.Size: -1, Tries: > 0 } && f.Find("A/x") is { Remote.Size: -1 });
            a = replaced ? [Item("new", "x", parent: "A", hash: Convert.ToHexString(System.Security.Cryptography.MD5.HashData("news"u8)))] : [];
            var (_, unread) = await f.Db.Pairs.RetryAsync(f.Pair.Id, "A", default);
            var before = readB;
            loop.Retry([unread!]);
            await settle("the folder was read", () => f.Find("A") is { Remote.Size: 0 });
            var held = f.Find("A/x") is { Remote.Size: -1, Base: not null };
            if (replaced) Check.Require(File.ReadAllText(f.At("A/x")) == "data" && held, "A Retry on the folder above replaced an unchanged PC file");
            else Check.Require(File.Exists(f.At("A/x")) && held, "A Retry on the folder above sent an unchanged PC file to the bin");
            Check.Require(readB == before, "The Retry read more than the folder above");
        });
        b = [];
        f.Position++;
        await f.Session((_, settle) => replaced ? settle("the new file came once the held one was gone", () => f.Find("A/x")?.Base?.RemoteId == Account + ":new")
            : settle("the file that is gone from Drive went", () => !File.Exists(f.At("A/x"))));
        if (replaced) Check.Require(File.ReadAllText(f.At("A/x")) == "news", "The new file was recorded and is not on the PC");
    }

    // Another file at the place of a held one waits as well, for the listing that tells where the held one is. The held file itself is read at once.
    private static Task ListedAnew(string service, string? range)
    {
        RemoteFacts held = new(false, "held", null, null, -1, 0), read = new(false, "held", "1", "hash", 4, 0), other = read with { Id = "other" };
        return Knowing(service, [new("A/other", held), new("A/same", held), new("A/read", read)], async (db, pair) =>
        {
            await Scanned(db, pair, range, new("A/other", other), new("A/same", read), new("A/read", other));
            RemoteFacts? Now(string path) => db.Pairs.Find(pair, PathNames.Key(path))?.Remote;
            Check.Require(Now("A/same") == read && Now("A/read") == other && Now("A/other") == (range != null && service != "dropbox" ? held : other), "Wrong items were replaced; held: " + Now("A/other"));
        });
    }

    // An ignored unread item keeps its ID, reason and ignore when a folder scan of Google Drive lists another ID with another reason at its place; the same ID with another reason, the whole pair and Dropbox end it.
    private static Task IgnoredUnread(string service, string? range, bool sameId)
    {
        const string unsupported = nameof(TextKey.FailDriveUnsupported), changed = nameof(TextKey.FailRemoteUnreadable);
        var held = new RemoteFacts(false, "held", unsupported, null, -1, 0);
        return Knowing(service, [new("A/held", held)], async (db, pair) =>
        {
            Check.Require(await db.Pairs.IgnoreAsync(pair, "A/held", default), "Setup: the notice was not ignored");
            var listed = held with { Id = sameId ? held.Id : "other", Rev = null };
            await Scanned(db, pair, range, new RemoteSeen("A/held", listed));
            var row = db.Pairs.Find(pair, PathNames.Key("A/held"));
            var ignored = await db.Notices.NoticesAsync(pair, default, ignored: true).Select(n => n.Path).ToArrayAsync();
            var shown = await db.Notices.NoticesAsync(pair, default).Select(n => n.Path).ToArrayAsync();
            var stays = !sameId && range != null && service == global::SyncShark.Dropbox.Connections.GoogleService;
            Check.Require(stays
                ? row is { Remote.Id: var id, LastError: unsupported } && id == held.Id && ignored.SequenceEqual(["A/held"]) && shown.Length == 0
                : row is { LastError: changed } && ignored.Length == 0 && shown.SequenceEqual(["A/held"]) && row.Remote!.Id == listed.Id,
                "Wrong ID, reason or ignore after the scan: " + row?.Remote?.Id + ", " + row?.LastError);
        });
    }

    // The whole pair is listed again, with the document renamed, while another item still holds the first sync open.
    private static async Task RenamedBeforeTheFirstSyncEnds()
    {
        var name = "Plan";
        var blocked = new { id = "blocked", name = "Blocked", parents = new[] { "parent" }, trashed = false, mimeType = "text/plain", size = "4", md5Checksum = Sum };
        await using var f = await Wired.Open(OneSidePolicy.MatchExactly, _ => [Item("plan", name, Document), blocked], "Plan", "Blocked");
        await f.Session((_, settle) => settle("both items were tried", () => f.Find("Plan")?.Tries > 0 && f.Find("Blocked")?.Tries > 0));
        Check.Require(f.Rules.FirstSyncs.Count == 1, "Setup: the first sync ended");
        name = "Renamed";
        f.Position++;
        await f.Session((_, settle) => settle("the renamed document was tried", () => f.Find("Renamed")?.Tries > 0 && f.Listed == 2));
        Check.Require(File.Exists(f.At("Plan")), "The PC file went to the bin because a document of its name was renamed in Drive");
    }

    // A synced file moves and cannot be read any more. The press does what the host does for one notice, for each of several and for the command line.
    private static async Task RetryOldPlace(string moved, bool unsupported)
    {
        object[] a = [Item("x", "x", parent: "A", hash: Sum)], b = [];
        await using var f = await SyncedInA(() => a, () => b);
        var (parent, name) = (PathNames.Parent(moved), PathNames.Name(moved));
        object now = unsupported ? Item("x", name, parent: parent, hash: "") : new { id = "x", name, parents = new[] { parent }, trashed = false, mimeType = "text/plain", size = "4", md5Checksum = Sum };
        if (parent == "A") a = [now]; else (a, b) = ([], [now]);
        f.Position++;
        await f.Session(async (loop, settle) => {
            await settle("the old place was held", () => f.Find(moved)?.Tries > 0 && f.Find("A/x") is { Remote.Size: -1, Tries: > 0 });
            var listed = f.Listed;
            for (var press = 0; press < 2; press++)
            {
                var scans = f.Scans;
                var (found, unread) = await f.Db.Pairs.RetryAsync(f.Pair.Id, "A/x", default, SavedNotice.Read(f.Find("A/x")!.LastError).Reason);
                Check.Require(found, "The press did not find the notice");
                loop.Retry(unread is { } row ? [row] : []);
                await settle("the press was answered", () => f.Scans > scans && f.Find("A/x") is not { Tries: 0 });
                Check.Require(File.Exists(f.At("A/x")) && f.Find("A/x") is { Remote.Size: -1, Base: not null }, "A Retry at the old place sent an unchanged PC file to the bin");
            }
            Check.Require(f.Listed == listed, "A Retry at the old place started the session anew");
        });
    }

    // One item of a Drive that a check changes: a folder without Content. Fault is what keeps Sync Shark from reading it.
    private sealed record Thing(string Id, string Name, string Parent = "parent", string? Content = null, Fault Fault = Fault.None);
    private enum Fault { None, Closed, Checksum, Version }

    // A synced pair and its Drive. Each look at the PC, the bin, the notices and what was downloaded since the last look is held against what the user is to find.
    private sealed class Tale(Wired f, List<Thing> drive) : IAsyncDisposable
    {
        private readonly List<string> wrong = [];

        internal static async Task<Tale> Synced(params Thing[] things)
        {
            List<Thing> drive = [.. things];
            var f = await Wired.Open(OneSidePolicy.KeepEverything, folder => drive.Any(t => t is { Fault: Fault.Closed } && t.Id == folder) ? [] : [.. drive.Where(t => t.Parent == folder).Select(Shown)]);
            f.Content = id => { var file = drive.Single(t => t.Id == id); return (file.Parent, file.Content!); };
            var tale = new Tale(f, drive);
            await tale.Read(_ => { Check.Require(f.Rules is { FirstSynced: true, FirstSyncs.Count: 0 }, "Setup: the first sync did not end"); return Task.CompletedTask; });
            f.Loaded.Clear();
            return tale;
        }

        private static object Shown(Thing t) => t.Content == null
            ? new { id = t.Id, name = t.Name, parents = new[] { t.Parent }, mimeType = Folder, trashed = false, capabilities = new { canListChildren = t.Fault != Fault.Closed } }
            : t.Fault == Fault.Version ? new { id = t.Id, name = t.Name, parents = new[] { t.Parent }, mimeType = "text/plain", trashed = false, size = "4", md5Checksum = SumOf(t.Content) }
            : Item(t.Id, t.Name, parent: t.Parent, hash: t.Fault == Fault.Checksum ? "" : SumOf(t.Content));

        private static string SumOf(string content) => Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(content)));

        internal void Change(string id, Func<Thing, Thing> to) { drive[drive.FindIndex(t => t.Id == id)] = to(drive.Single(t => t.Id == id)); f.Position++; }
        internal void Add(Thing thing) { drive.Add(thing); f.Position++; }
        internal void Remove(params string[] ids) { drive.RemoveAll(t => ids.Contains(t.Id)); f.Position++; }
        internal Task Restart() => f.Restart();

        // The pair starts, reads the whole Drive when anything in it changed, and tries for a month what it could not read.
        internal Task Read(Func<Session, Task> then) => f.Session(async (loop, settle) =>
        {
            await settle("the pair was read", () => f.Read == f.Position && f.Settled);
            PressedRetryCheck.PassMonth(f.Clock);
            await settle("the month passed", () => f.Settled);
            await then(new(f, loop, settle));
        });

        internal Task Stands(string when, string[] pc, string[] bin, string[] told, params string[] loaded) => Read(_ => Look(when, pc, bin, told, loaded));

        internal async Task Look(string when, string[] pc, string[] bin, string[] told, params string[] loaded)
        {
            static string Line(IEnumerable<string> pc, IEnumerable<string> bin, IEnumerable<string> told, IEnumerable<string> loaded) =>
                string.Join("; ", new[] { ("PC", pc), ("bin", bin), ("notices", told), ("downloaded", loaded) }.Select(part => $"{part.Item1} [{string.Join(", ", part.Item2.Order(StringComparer.Ordinal))}]"));
            var notices = await f.Db.Notices.NoticesAsync(f.Pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();
            var (now, right) = (Line(f.OnPc, f.InBin, notices, f.Loaded), Line(pc, bin.Select(content => "=" + content), told, loaded));
            f.Loaded.Clear();
            if (now != right) wrong.Add($"{when}: {now}{Environment.NewLine}    instead of {right}");
        }

        internal void End() => Check.Require(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Prepend("")));
        public ValueTask DisposeAsync() => f.DisposeAsync();
    }

    // The pair while it runs.
    private sealed class Session(Wired f, PairLoop loop, Func<string, Func<bool>, Task> settle)
    {
        // Retry on every notice there is, as often as the user presses it.
        internal async Task Press(int times = 1)
        {
            for (var press = 0; press < times; press++)
                foreach (var notice in await f.Db.Notices.NoticesAsync(f.Pair.Id, default).ToArrayAsync())
                {
                    var scans = f.Scans;
                    var (found, unread) = await f.Db.Pairs.RetryAsync(f.Pair.Id, notice.Path!, default, notice.Error);
                    if (!found) continue; // The press before it answered this one.
                    loop.Retry(unread is { } row ? [row] : []);
                    await settle("the press was answered: " + notice.Path, () => (unread == null || f.Scans > scans) && f.Settled);
                }
        }

        // The folder is left out, the Drive changes, and the folder is ticked again: it alone is read.
        internal async Task TickAgain(string folder, Action change)
        {
            await Save(folder, FolderStateChange.NotSynced);
            change();
            var scans = f.Scans;
            await Save(folder, FolderStateChange.Synced);
            await settle("the folder was read", () => f.Scans > scans && f.Settled);
        }

        private async Task Save(string folder, string state)
        {
            loop.RulesSaved(await f.Db.Pairs.SaveRulesAsync<PairRules>(f.Pair.Id, null, (pair, find, _) =>
            {
                var (rules, effects, _) = FolderStatePlan.Evaluate([new(folder, state, null, null)], SettingsParser.Load(), pair, [find(PathNames.Key(folder))!], f.Clock.GetUtcNow(), true, _ => []);
                return (rules, effects, rules);
            }, default));
            await settle("the tick was saved", () => f.Settled);
        }
    }

    private const string CannotRead = nameof(TextKey.FailRemoteUnreadable), CannotGiveIt = nameof(TextKey.FailDriveUnsupported), CannotUse = nameof(TextKey.FailNameForbidden);

    // What Drive lists and Sync Shark cannot read stays on the PC; what Drive lists no more goes to the bin.
    private static IEnumerable<Check> Unread() => [
        new("Closed at its place", () => ClosedAtItsPlace(0, false)), new("Closed at its place, restarted", () => ClosedAtItsPlace(0, true)),
        ..from presses in new[] { 1, 2 } select new Check($"Closed at its place, {presses} times Retry", () => ClosedAtItsPlace(presses, false)),
        ..from to in new[] { "N", "B/A" } from closedFirst in new[] { false, true } select new Check($"Moved to {to} and closed, closed first {closedFirst}", () => MovedAndClosed(to, closedFirst)),
        ..from range in new[] { false, true } select new Check($"Moved to its name's twin, read as a range {range}", () => MovedToTwin(range)),
        ..from presses in new[] { 1, 2 } select new Check($"Moved to its name's twin, {presses} times Retry", () => MovedToTwin(false, presses)),
        new("Moved to its name's twin, restarted", () => MovedToTwin(false, restarted: true)),
        ..from fault in new[] { Fault.Checksum, Fault.Version } from to in new[] { "A/x", "A/z", "B/x" } select new Check($"{fault} missing at {to}", () => DetailsMissing(fault, to)),
        ..from fault in new[] { Fault.Checksum, Fault.Version, Fault.None } from to in new[] { "A/z", "B/x" } select new Check($"New file at the old name, the old one at {to} {(fault == Fault.None ? "has a twin" : "without " + fault)}", () => NewAtTheOldName(fault, to)),
        new("New folder at the old name of a closed one", NewFolderAtTheOldName),
        ..from beside in new[] { "nothing", "version", "checksum", "closed", "twins" } from folder in new[] { false, true } select new Check($"Gone from Drive, unread beside it: {beside}, folder {folder}", () => GoneFromDrive(beside, folder)),
        ..from fault in new[] { Fault.Checksum, Fault.Version, Fault.Closed } select new Check($"Gone from Drive after it was unread: {fault}", () => GoneAfterUnread(fault))];

    private static readonly Thing Good = new("good", "good", Content: "good"), A = new("A", "A"), B = new("B", "B"), X = new("x", "x", "A", "data"), Twin = new("twin", "x", "B", "twin");
    private static Func<Thing, Thing> To(string path, Fault fault = Fault.None) => t => t with { Name = PathNames.Name(path), Parent = PathNames.Parent(path) is { Length: > 0 } parent ? parent : "parent", Fault = fault };

    private static async Task ClosedAtItsPlace(int presses, bool restarted)
    {
        await using var tale = await Tale.Synced(Good, A, X, new("S", "S", "A"), new("y", "y", "S", "more"));
        string[] pc = ["good=good", "A/x=data", "A/S/y=more"], told = ["A " + CannotRead];
        tale.Change("A", To("A", Fault.Closed));
        await tale.Read(async session =>
        {
            await tale.Look("closed", pc, [], told);
            if (presses == 0) return;
            await session.Press(presses);
            await tale.Look("Retry while closed", pc, [], told);
            tale.Change("A", To("A"));
            await session.Press(presses);
            await tale.Look("Retry once open", pc, [], []);
        });
        if (restarted)
        {
            await tale.Restart();
            await tale.Stands("restarted while closed", pc, [], told);
        }
        if (presses == 0) tale.Change("A", To("A"));
        await tale.Stands("open", pc, [], []);
        tale.End();
    }

    private static async Task MovedAndClosed(string to, bool closedFirst)
    {
        await using var tale = await Tale.Synced(Good, A, B, X, new("S", "S", "A"), new("y", "y", "S", "more"));
        string[] pc = ["good=good", "B/", "A/x=data", "A/S/y=more"];
        if (closedFirst)
        {
            tale.Change("A", To("A", Fault.Closed));
            await tale.Stands("closed", pc, [], ["A " + CannotRead]);
        }
        tale.Change("A", To(to, Fault.Closed));
        await tale.Stands("moved and closed", pc, [], ["A " + CannotRead, to + " " + CannotRead]);
        tale.Change("A", To(to));
        await tale.Stands("open at its new place", [.. new[] { "good=good", to + "/x=data", to + "/S/y=more" }, .. to == "N" ? new[] { "B/" } : []], [], []);
        tale.End();
    }

    private static async Task MovedToTwin(bool range, int presses = 0, bool restarted = false)
    {
        var (top, parent) = range ? ("T/", "T") : ("", "parent");
        Thing[] things = [Good, A with { Parent = parent }, B with { Parent = parent }, X, Twin];
        await using var tale = await Tale.Synced(range ? [.. things, new("T", "T")] : things);
        string[] pc = ["good=good", top + "A/x=data", top + "B/x=twin"], told = [top + "A/x " + CannotUse, top + "B/x " + CannotUse];
        string[] after = ["good=good", top + "A/", top + "B/x=twin", top + "B/z=data"];
        void Move() => tale.Change("x", To("B/x"));
        void Rename() => tale.Change("x", To("B/z"));
        if (!range) Move();
        await tale.Read(async session =>
        {
            if (range) await session.TickAgain("T", Move);
            await tale.Look("two of one name", pc, [], told);
            if (presses == 0) return;
            await session.Press(presses);
            await tale.Look("Retry with two of one name", pc, [], told);
            Rename();
            await session.Press(presses);
            await tale.Look("Retry once one is renamed", after, [], []);
        });
        if (restarted)
        {
            await tale.Restart();
            await tale.Stands("restarted with two of one name", pc, [], told);
        }
        if (presses == 0) Rename();
        await tale.Stands("one renamed", after, [], []);
        tale.End();
    }

    private static string Reason(Fault fault) => fault == Fault.Checksum ? CannotGiveIt : CannotRead;

    private static async Task DetailsMissing(Fault fault, string to)
    {
        await using var tale = await Tale.Synced(Good, A, B, X, new("y", "y", "A", "more"));
        tale.Change("x", To(to, fault));
        await tale.Stands("details missing", ["good=good", "A/x=data", "A/y=more", "B/"], [], [.. new[] { "A/x", to }.Distinct().Select(path => path + " " + Reason(fault))]);
        tale.Change("x", To(to));
        await tale.Stands("details there", ["good=good", to + "=data", "A/y=more", .. to == "B/x" ? Array.Empty<string>() : ["B/"]], [], []);
        tale.End();
    }

    private static async Task NewAtTheOldName(Fault fault, string to)
    {
        await using var tale = await Tale.Synced(Good, A, B, X);
        tale.Change("x", To(to, fault));
        if (fault == Fault.None) tale.Add(new("other", PathNames.Name(to), PathNames.Parent(to), "twin"));
        tale.Add(new("new", "x", "A", "news"));
        await tale.Stands("unread", ["good=good", "A/x=data", "B/"], [], [.. new[] { "A/x", to }.Select(path => path + " " + (fault == Fault.None ? CannotUse : Reason(fault)))]);
        tale.End();
    }

    private static async Task NewFolderAtTheOldName()
    {
        await using var tale = await Tale.Synced(Good, A, B, X);
        tale.Change("A", To("B/A", Fault.Closed));
        tale.Add(new("A2", "A"));
        tale.Add(new("new", "n", "A2", "news"));
        await tale.Stands("closed at its new place", ["good=good", "A/x=data", "B/"], [], ["A " + CannotRead, "B/A " + CannotRead]);
        tale.Change("A", To("B/A"));
        await tale.Stands("open at its new place", ["good=good", "A/n=news", "B/A/x=data"], [], [], "news");
        tale.End();
    }

    private static async Task GoneFromDrive(string beside, bool folder)
    {
        await using var tale = await Tale.Synced(Good, A, B, X, Twin, new("y", "y", "A", "more"), new("C", "C"), new("c", "c", "C", "last"));
        if (beside == "closed") tale.Change("C", To("C", Fault.Closed));
        if (beside is "version" or "checksum") tale.Change("twin", To("B/x", beside == "version" ? Fault.Version : Fault.Checksum));
        if (beside == "twins") tale.Add(new("other", "x", "B", "many"));
        string[] told = beside switch { "closed" => ["C " + CannotRead], "version" => ["B/x " + CannotRead], "checksum" => ["B/x " + CannotGiveIt], "twins" => ["B/x " + CannotUse], _ => [] };
        if (folder) tale.Remove("A", "x", "y"); else tale.Remove("x");
        await tale.Stands("gone", ["good=good", "B/x=twin", "C/c=last", .. folder ? Array.Empty<string>() : ["A/y=more"]], folder ? ["data", "more"] : ["data"], told);
        tale.End();
    }

    private static async Task GoneAfterUnread(Fault fault)
    {
        await using var tale = await Tale.Synced(Good, A, X);
        var id = fault == Fault.Closed ? "A" : "x";
        tale.Change(id, t => t with { Fault = fault });
        await tale.Stands("unread", ["good=good", "A/x=data"], [], [(fault == Fault.Closed ? "A " : "A/x ") + Reason(fault)]);
        tale.Remove(id, "x");
        await tale.Stands("gone", ["good=good", .. fault == Fault.Closed ? Array.Empty<string>() : ["A/"]], ["data"], []);
        tale.End();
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
