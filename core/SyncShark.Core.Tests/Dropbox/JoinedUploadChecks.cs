using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Small files whose contents go to Dropbox together. Files of one size always have
/// different contents, so that a mix-up shows.</summary>
internal static class JoinedUploadChecks
{
    private const string StartBatch = "files/upload_session/start_batch";
    private const string AppendBatch = "files/upload_session/append_batch";
    private const string Start = DropboxProtocol.UploadSessionStart;
    private const string Finish = DropboxProtocol.UploadSessionFinish;
    private const string FinishBatch = DropboxProtocol.UploadSessionFinishBatch;
    private const int Pack = 334;
    private static readonly TimeSpan Named = TimeSpan.FromSeconds(10);
    private static readonly int Largest = SettingsParser.Load().StreamCopyBufferBytes;

    internal static Task Run() => Check.All(
        new(nameof(ExactBytes), ExactBytes),
        new(nameof(FailedReads), FailedReads),
        new(nameof(ReadErrorBesideRefusal), ReadErrorBesideRefusal),
        new(nameof(FewFiles), FewFiles),
        new(nameof(HalfAnswers), HalfAnswers),
        new(nameof(StartOutcomes), StartOutcomes),
        new(nameof(PackOutcomes), PackOutcomes),
        new(nameof(MovedAccount), MovedAccount),
        new(nameof(NotSent), NotSent),
        new(nameof(UnansweredPackGoesAlone), UnansweredPackGoesAlone),
        new(nameof(UnansweredStartJoinsAgain), UnansweredStartJoinsAgain),
        new(nameof(PausedPackDue), PausedPackDue),
        new(nameof(Stopped), Stopped),
        new(nameof(NothingOverwritten), NothingOverwritten),
        new(nameof(RowsAndHome), RowsAndHome),
        new(nameof(RowsAndHomeOfPacks), RowsAndHomeOfPacks),
        new(nameof(OnePermit), OnePermit),
        new(nameof(OneCredit), OneCredit),
        new(nameof(BrokenLargeFile), BrokenLargeFile),
        new(nameof(ByHand), ByHand));

    /// <summary>Dropbox for uploads: it keeps the bytes of each session, saves a file only on the
    /// revision it holds, and lets a check answer any call instead.</summary>
    private sealed class Account : IDisposable
    {
        private readonly HttpClient http;
        private readonly object gate = new();
        private readonly Dictionary<string, byte[]> sessions = [];
        private int revisions;
        internal readonly FakeTimeProvider Clock = new();
        internal readonly List<string> Calls = [];
        internal readonly List<(int Files, long Announced, int Sent)> Packs = [];
        internal readonly Dictionary<string, (byte[] Bytes, string Rev)> Files = [];
        internal readonly ConcurrentQueue<string> Lines = [];
        internal readonly DropboxProvider Provider;
        /// <summary>Answers a call by its route and its number; the function gives the usual
        /// answer.</summary>
        internal Func<string, int, Func<Task<HttpResponseMessage>>, CancellationToken,
            Task<HttpResponseMessage>> Script = (_, _, usual, _) => usual();
        internal Func<string, bool> Refuses = _ => false;
        internal bool Offline;

        internal Account(bool signedIn = false)
        {
            http = new(new ReplyWire(Reply));
            var api = BoundApi(http, Clock);
            RefreshingAccessTokenSource? source = null;
            if (signedIn)
            {
                var id = Connections.CreateConnectionId("fixture");
                var store = new CredentialStoreChecks.Vault().Store();
                store.Save(id, "fixture-refresh");
                source = SignIn.AccessTokenSource(api, store, id, "fixture", "space", "home");
            }
            Provider = Provider(api.CreateAccountScope(new Loop.RepairChecks.Log(Lines.Enqueue),
                source, "space"));
        }

        internal int Sent(string route)
        {
            lock (gate)
                return Calls.Count(call => call == route);
        }

        internal bool Holds(int i, byte[] bytes) =>
            Files.TryGetValue("/" + i, out var file) && file.Bytes.SequenceEqual(bytes);

        internal void Put(string path, byte[] bytes)
        {
            lock (gate)
                Files[path] = (bytes, "rev" + ++revisions);
        }

        private async Task<HttpResponseMessage> Reply(HttpRequestMessage request,
            CancellationToken ct)
        {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return Offline ? throw new HttpRequestException("offline")
                    : await Json("""{"access_token":"fixture-access"}""");
            var route = Routes.NameOf(request.RequestUri)!;
            if (route == DropboxProtocol.GetCurrentAccount)
                return await Json("""{"account_id":"fixture","root_info":{"root_namespace_id":"space","home_namespace_id":"home"}}""");
            int number;
            lock (gate)
            {
                Calls.Add(route);
                number = Calls.Count(call => call == route);
            }
            return await Script(route, number, () => Usual(route, request, ct), ct);
        }

        private async Task<HttpResponseMessage> Usual(string route, HttpRequestMessage request,
            CancellationToken ct)
        {
            var body = await request.Content!.ReadAsByteArrayAsync(ct);
            bool header = request.Headers.TryGetValues(DropboxProtocol.ArgHeader, out var values);
            using var document = JsonDocument.Parse(header ? values!.Single()
                : System.Text.Encoding.UTF8.GetString(body));
            var argument = document.RootElement;
            lock (gate)
                switch (route)
                {
                    case StartBatch:
                        var count = argument.GetProperty("num_sessions").GetInt32();
                        return Ok(new
                        {
                            session_ids = Enumerable.Range(0, count).Select(_ => Opened([]))
                                .ToArray()
                        });
                    case Start:
                        return Ok(new
                        {
                            session_id = Opened(body)
                        });
                    case AppendBatch:
                        return Ok(new
                        {
                            entries = Appended(argument.GetProperty("entries"), body)
                        });
                    case Finish:
                        var saved = Saved(argument, "file");
                        return saved.ContainsKey("failure") ? new(HttpStatusCode.Conflict)
                        {
                            Content = new StringContent(JsonSerializer.Serialize(new
                            {
                                error = saved["failure"]
                            }))
                        } : Ok(saved);
                    case FinishBatch:
                        return Ok(new
                        {
                            entries = argument.GetProperty("entries").EnumerateArray()
                                .Select(entry => Saved(entry, "success")).ToArray()
                        });
                    case DropboxProtocol.GetMetadata:
                        return argument.GetProperty("path").GetString() is { } path
                            && Files.TryGetValue(path, out var held) ? Ok(Facts(path, held, "file"))
                            : throw new InvalidDataException("A lookup found nothing");
                    default:
                        throw new InvalidDataException("Unexpected request " + route);
                }
        }

        internal static HttpResponseMessage Ok(object reply) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(reply))
        };

        private string Opened(byte[] bytes)
        {
            var id = "s" + sessions.Count;
            sessions.Add(id, bytes);
            return id;
        }

        private object[] Appended(JsonElement entries, byte[] body)
        {
            var replies = new List<object>();
            int at = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var cursor = entry.GetProperty("cursor");
                var session = cursor.GetProperty("session_id").GetString()!;
                var length = entry.GetProperty("length").GetInt32();
                Check.Require(cursor.GetProperty("offset").GetInt64() == 0
                    && entry.GetProperty("close").GetBoolean(), "A file was not sent as a whole");
                if (Refuses(session))
                    replies.Add(new Dictionary<string, object>
                    {
                        [".tag"] = "failure",
                        ["failure"] = Tag("not_found")
                    });
                else
                {
                    sessions[session] = body.Skip(at).Take(length).ToArray();
                    replies.Add(Tag("success"));
                }
                at += length;
            }
            Packs.Add((replies.Count, at, body.Length));
            return [.. replies];
        }

        private static Dictionary<string, object> Tag(string tag) => new()
        {
            [".tag"] = tag
        };

        private Dictionary<string, object> Saved(JsonElement entry, string tag)
        {
            var cursor = entry.GetProperty("cursor");
            var commit = entry.GetProperty("commit");
            var bytes = sessions[cursor.GetProperty("session_id").GetString()!];
            Check.Require(cursor.GetProperty("offset").GetInt64() == bytes.Length,
                "A save named another length than the session has");
            var path = commit.GetProperty("path").GetString()!;
            var mode = commit.GetProperty("mode");
            var seen = mode.ValueKind == JsonValueKind.Object
                ? mode.GetProperty("update").GetString() : null;
            bool overwrites = mode.ValueKind == JsonValueKind.String && mode.GetString() != "add";
            if (!overwrites
                && (Files.TryGetValue(path, out var there) ? there.Rev != seen : seen != null))
            {
                var conflict = Tag("conflict");
                conflict["conflict"] = Tag("file");
                var refused = Tag("path");
                refused["path"] = conflict;
                var reply = Tag("failure");
                reply["failure"] = refused;
                return reply;
            }
            Put(path, bytes);
            return Facts(path, Files[path], tag);
        }

        private static Dictionary<string, object> Facts(string path,
            (byte[] Bytes, string Rev) file, string tag)
        {
            using var hash = new ContentHash();
            hash.Append(file.Bytes);
            return new()
            {
                [".tag"] = tag,
                ["id"] = "id:" + path,
                ["rev"] = file.Rev,
                ["size"] = file.Bytes.Length,
                ["client_modified"] = "1970-01-01T00:00:00Z",
                ["content_hash"] = hash.Finish(),
                ["path_display"] = path
            };
        }

        /// <summary>Uploads the files and lets the time of each wait pass.</summary>
        internal Task<IReadOnlyList<WriteResult>> Upload(params UploadItem[] items) =>
            UploadContentChecks.Retried(Provider.UploadAsync(items, default), Clock);

        public void Dispose() => http.Dispose();
    }

    private static byte[] Bytes(int i, int size = 8)
    {
        var bytes = new byte[size];
        new Random(i).NextBytes(bytes);
        return bytes;
    }

    private static UploadItem Item(int i, byte[]? bytes = null, Stream? content = null)
    {
        bytes ??= Bytes(i);
        var name = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(content ?? new MemoryStream(bytes), "/" + name, null,
            new(false, i + 1, bytes.Length, DateTime.UnixEpoch.Ticks), name, name, new(),
            Together: true);
    }

    private static UploadItem[] Items(int count) =>
        [.. Enumerable.Range(0, count).Select(i => Item(i))];

    // A file that the device reports as changed once its last byte was read.
    private static UploadItem Changed(int i, byte[]? bytes = null) =>
        Item(i, bytes, new LocalReadStream(new MemoryStream(bytes ?? Bytes(i)), () =>
            throw new ChangedUnderneathException("fixture")));

    private static string Told(IEnumerable<WriteResult> results) => string.Join(", ",
        results.GroupBy(r => (r.Outcome, r.Error)).Select(g => $"{g.Count()} {g.Key}"));

    private static Task<HttpResponseMessage> Refusal(HttpStatusCode status, string body = "{}") =>
        Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body)
        });

    private static Task<HttpResponseMessage> Paused()
    {
        var reply = DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
        reply.Headers.RetryAfter = new(Named);
        return Task.FromResult(reply);
    }

    // Refusals of the whole request that name no pause.
    private static readonly (string What, Func<Task<HttpResponseMessage>> Answer)[] Refused = [
        ("400", () => Refusal(HttpStatusCode.BadRequest)),
        ("401", () => Refusal(HttpStatusCode.Unauthorized)),
        ("403", () => Refusal(HttpStatusCode.Forbidden)),
        ("409 without a tag", () => Refusal(HttpStatusCode.Conflict)),
        ("409 with a tag", () => Refusal(HttpStatusCode.Conflict,
            """{"error":{".tag":"payload_too_large"}}""")),
        ("409 too many writes", () => Refusal(HttpStatusCode.Conflict,
            """{"error":{".tag":"too_many_write_operations"}}""")),
        ("422", () => Refusal(HttpStatusCode.UnprocessableEntity,
            """{"error":{".tag":"no_permission"}}""")),
        ("431", () => Refusal(HttpStatusCode.RequestHeaderFieldsTooLarge))];

    // Nothing says what became of the request.
    private static readonly (string What, Func<Task<HttpResponseMessage>> Answer)[] Unanswered = [
        ("408", () => Refusal(HttpStatusCode.RequestTimeout)),
        ("500", () => Refusal(HttpStatusCode.InternalServerError)),
        ("503", () => Refusal(HttpStatusCode.ServiceUnavailable)),
        ("a cut connection", () => throw new HttpRequestException("cut")),
        ("a cut answer", () => Json("{")),
        ("an empty answer", () => Json("{}"))];

    // Mixed sizes, up to the largest that joins, beside one that is too large and an empty one.
    private static async Task ExactBytes()
    {
        using var account = new Account();
        int Size(int i) => i == 3 ? Largest : 1 + i * 37 % 5000;
        UploadItem[] items = [.. Enumerable.Range(0, Pack + 1).Select(i => Item(i,
            Bytes(i, Size(i)))), Item(1000, Bytes(1000, Largest + 1)), Item(1001, [])];
        var results = await account.Upload(items);
        Check.Require(account.Sent(StartBatch) == 1 && account.Sent(AppendBatch) == 2
            && account.Sent(Start) == 2 && account.Sent(FinishBatch) == 1
            && account.Calls.Count == 6, "Asked: " + string.Join(", ", account.Calls));
        Check.Require(account.Packs.Select(p => p.Files).SequenceEqual([Pack, 1])
            && account.Packs.All(p => p.Announced == p.Sent),
            "Packs: " + string.Join(", ", account.Packs));
        Check.Require(results.All(r => r.Outcome == Outcome.Done)
            && Enumerable.Range(0, Pack + 1).All(i => account.Holds(i, Bytes(i, Size(i))))
            && account.Holds(1000, Bytes(1000, Largest + 1)) && account.Holds(1001, []),
            "A file arrived with other bytes: " + Told(results));
    }

    // Files that fail at their end, in the middle, as the last of a pack and as the first of a
    // shorter one, leave nothing of theirs in a body. One of them has grown, and another one in the
    // middle cannot be opened.
    private static async Task FailedReads()
    {
        using var account = new Account();
        var items = Enumerable.Range(0, Pack + 3).Select(i => Item(i, Bytes(i, 100 + i % 7)))
            .ToArray();
        int[] bad = [5, Pack - 1, Pack, Pack + 2];
        foreach (var i in bad)
            items[i] = Changed(i, Bytes(i, 3000));
        items[9] = Item(9, Bytes(9), new LocalReadStream(() =>
            new(new MemoryStream(Bytes(9, 20))), 8));
        items[20] = Item(20, Bytes(20), new LocalReadStream(() =>
            throw new UnauthorizedAccessException("fixture"), 8));
        var results = await account.Upload(items);
        Check.Require(bad.All(i => results[i].Outcome == Outcome.Permanent)
            && results[9] is { Outcome: Outcome.Permanent, Error: nameof(TextKey.FailLocalInUse) }
            && results[20] is { Outcome: Outcome.Permanent,
                Error: nameof(TextKey.FailLocalUnreadable) },
            "A failed read was not told by its own reason: " + Told(results));
        Check.Require(account.Packs.Select(p => p.Files).SequenceEqual([Pack - 4, 1])
            && account.Packs.All(p => p.Announced == p.Sent),
            "Packs: " + string.Join(", ", account.Packs));
        Check.Require(account.Files.Count == items.Length - 6 && Enumerable.Range(0, items.Length)
            .Except([.. bad, 9, 20]).All(i => account.Holds(i, Bytes(i, 100 + i % 7))),
            "A file beside a failed one arrived with other bytes");
        // The check before the reading leaves a file out of the sessions as well.
        using var checkedFirst = new Account();
        var before = await checkedFirst.Upload([Item(0), Item(1, null, new MemoryStream()),
            Item(2)]);
        Check.Require(before[1] is { Outcome: Outcome.Permanent,
            Error: nameof(TextKey.FailLocalUnreadable) } && checkedFirst.Sent(StartBatch) == 1
            && checkedFirst.Holds(0, Bytes(0)) && checkedFirst.Holds(2, Bytes(2))
            && checkedFirst.Packs is [{ Files: 2 }], "An unreadable file: " + Told(before));
        using var none = new Account();
        await none.Upload([.. Enumerable.Range(0, 3).Select(i =>
            Item(i, null, new MemoryStream()))]);
        Check.Require(none.Calls.Count == 0, "Files that cannot be read asked for sessions");
        using var unread = new Account();
        await unread.Upload(Changed(0), Changed(1), Changed(2));
        Check.Require(unread.Calls.SequenceEqual([StartBatch]), "A pack without a file was sent");
    }

    private static async Task ReadErrorBesideRefusal()
    {
        using var account = new Account { Refuses = session => session == "s4" };
        var items = new List<UploadItem>();
        for (int i = 0; i < 6; i++)
        {
            account.Put("/" + i, [0]);
            items.Add((i == 1 ? Changed(i) : Item(i)) with
            {
                IfRev = account.Files["/" + i].Rev
            });
        }
        var results = await account.Upload([.. items]);
        Check.Require(results[1].Outcome == Outcome.Permanent
            && results[4].Outcome == Outcome.Changed
            && new[] { 1, 4 }.All(i => account.Holds(i, [0])), "The two files: " + Told(results));
        Check.Require(new[] { 0, 2, 3, 5 }.All(i => account.Holds(i, Bytes(i))
            && results[i] is { Outcome: Outcome.Done, Facts: { } facts }
            && facts.Rev == account.Files["/" + i].Rev), "The others: " + Told(results));
    }

    // Joining begins at three files, and the one that is left of three is saved by itself.
    private static async Task FewFiles()
    {
        using var account = new Account();
        var results = await account.Upload(Changed(0), Item(1), Changed(2));
        Check.Require(account.Calls.SequenceEqual([StartBatch, AppendBatch, Finish])
            && account.Holds(1, Bytes(1)) && results[1].Outcome == Outcome.Done,
            "One of three: " + string.Join(", ", account.Calls));
        using var two = new Account();
        await two.Upload(Item(0), Item(1), Item(2) with { Together = false });
        Check.Require(two.Sent(StartBatch) == 0 && two.Sent(Start) == 3 && two.Files.Count == 3,
            "Two files: " + string.Join(", ", two.Calls));
    }

    // Half an answer counts for nothing.
    private static async Task HalfAnswers()
    {
        var faults = new List<string>();
        foreach (var ids in new[] { """["a","b"]""", """["a","b","b"]""", """["a","b",""]""",
            """["a","b","c","d"]""", """["a","b","c",""]""", """["a","b",3]""", "\"abc\"", "null" })
        {
            using var account = new Account
            {
                Script = (route, _, usual, _) => route == StartBatch
                    ? Json($"{{\"session_ids\":{ids}}}") : usual()
            };
            var results = await account.Upload(Items(3));
            if (!results.All(r => r is { Outcome: Outcome.Transient, Wait: null })
                || !account.Calls.SequenceEqual([StartBatch]))
                faults.Add($"{ids}: {Told(results)} after {string.Join(", ", account.Calls)}");
        }
        const string good = """{".tag":"success"}""";
        foreach (var entries in new[] { $"[{good},{good}]", $"[{good},{good},{good},{good}]",
            $"[{good},{good},null]", $"[{good},{good},{{}}]",
            $$"""[{{good}},{{good}},{".tag":"failure"}]""",
            $$"""[{{good}},{{good}},{".tag":"other"}]""", "{}", "null" })
        {
            using var account = new Account
            {
                Script = (route, _, usual, _) => route == AppendBatch
                    ? Json($"{{\"entries\":{entries}}}") : usual()
            };
            var results = await account.Upload(Items(3));
            if (!results.All(r => r.Outcome == Outcome.Changed)
                || !account.Calls.SequenceEqual([StartBatch, AppendBatch]))
                faults.Add($"{entries}: {Told(results)} after {string.Join(", ", account.Calls)}");
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    private static async Task StartOutcomes()
    {
        var faults = new List<string>();
        foreach (var (what, answer, expected, wait) in Refused
            .Select(r => (r.What, r.Answer, Outcome.Changed, (TimeSpan?)null))
            .Concat(Unanswered.Select(r => (r.What, r.Answer, Outcome.Transient, (TimeSpan?)null)))
            .Append(("429", Paused, Outcome.Transient, Named)))
        {
            using var account = new Account
            {
                Script = (route, _, usual, _) => route == StartBatch ? answer() : usual()
            };
            var results = await account.Upload(Items(3));
            if (!results.All(r => r.Outcome == expected && r.Wait == wait)
                || !account.Calls.SequenceEqual([StartBatch]) || Unclear(account))
                faults.Add($"{what}: {Told(results)}; {string.Join("|", account.Lines)}");
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    private static bool Unclear(Account account) =>
        account.Lines.Any(line => line.Contains(nameof(Outcome.Lost), StringComparison.Ordinal));

    // Whatever becomes of the second of three packs, the first and the third are saved, once.
    private static async Task PackOutcomes()
    {
        var faults = new List<string>();
        foreach (var (what, answer, expected, wait) in Refused.Concat(Unanswered)
            .Select(r => (r.What, r.Answer, Outcome.Changed, (TimeSpan?)null))
            .Append(("429", Paused, Outcome.Transient, Named)))
        {
            using var account = new Account
            {
                Script = (route, number, usual, _) => route == AppendBatch && number == 2
                    ? answer() : usual()
            };
            var results = await account.Upload(Items(2 * Pack + 1));
            var others = Enumerable.Range(0, Pack).Append(2 * Pack).ToArray();
            if (!results.Skip(Pack).Take(Pack).All(r => r.Outcome == expected && r.Wait == wait)
                || !others.All(i => results[i].Outcome == Outcome.Done
                    && account.Holds(i, Bytes(i))) || account.Files.Count != others.Length
                || !account.Calls.SequenceEqual([StartBatch, AppendBatch, AppendBatch, AppendBatch,
                    FinishBatch]) || Unclear(account))
                faults.Add($"{what}: {Told(results)}; {string.Join(", ", account.Calls)}");
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    // An account that has moved stops the pair and is no result of a file.
    private static async Task MovedAccount()
    {
        foreach (var at in new[] { StartBatch, AppendBatch })
        {
            using var account = new Account
            {
                Script = (route, _, usual, _) => route == at ? Refusal(
                    HttpStatusCode.UnprocessableEntity, Loop.DropboxPairWire.Moved) : usual()
            };
            try
            {
                var results = await account.Upload(Items(3));
                throw new InvalidDataException($"{at} went on: {Told(results)}");
            }
            catch (RemoteReadStoppedException) { }
        }
    }

    // Without a connection there is no token, so the request never leaves the device.
    private static async Task NotSent()
    {
        using var start = new Account(signedIn: true) { Offline = true };
        var results = await start.Upload(Items(3));
        Check.Require(results.All(r => r.Outcome == Outcome.Transient) && start.Calls.Count == 0,
            "Without a start: " + Told(results));
        using var pack = new Account(signedIn: true);
        pack.Script = (route, _, usual, _) =>
        {
            if (route != AppendBatch)
                return usual();
            pack.Offline = true;
            return Refusal(HttpStatusCode.Unauthorized);
        };
        results = await pack.Upload(Items(Pack + 1));
        Check.Require(results.Take(Pack).All(r => r.Outcome == Outcome.Changed)
            && results[Pack].Outcome == Outcome.Transient && pack.Sent(AppendBatch) == 1,
            "Without the second pack: " + Told(results));
    }

    /// <summary>A pair whose files on the PC are new to the account.</summary>
    private sealed class Folder(Account account, string directory, PairDef pair, Db db)
        : IAsyncDisposable
    {
        internal readonly ConcurrentQueue<string> Lines = [];
        /// <summary>How often the pair was asked to read Dropbox anew.</summary>
        internal int Relists;

        internal static async Task<Folder> Open(Account account, int files)
        {
            var directory = Directory.CreateTempSubdirectory().FullName;
            var root = Directory.CreateDirectory(Path.Combine(directory, "root")).FullName;
            var pair = LocalWalkChecks.Pair(root);
            var db = await Db.OpenAsync(Path.Combine(directory, "fixture.db"), default,
                account.Clock);
            await db.Pairs.AddAsync(pair, default);
            var folder = new Folder(account, directory, pair, db);
            foreach (var i in Enumerable.Range(0, files))
                File.WriteAllBytes(folder.At(i), Bytes(i));
            await folder.Observe([.. Enumerable.Range(0, files)]);
            return folder;
        }

        internal string At(int i) => Path.Combine(pair.LocalRoot, "" + i);
        internal ItemRow Row(int i) => db.Pairs.Find(pair.Id, PathNames.Key("" + i))!;
        internal ItemRow[] Rows(int count) => [.. Enumerable.Range(0, count).Select(Row)];

        internal Task Observe(params int[] files) => db.Observed.ApplyLocalAsync(pair.Id,
            [.. files.Select(i => new LocalSeen("" + i, LocalStat.Read(At(i))))], null, default);

        internal Task<bool> Turn(int count, CancellationToken ct = default)
        {
            var actor = new Actor(pair, () => new(pair, DriveType.Fixed), db.Observed, db.Base,
                Convergence.PcUser.Device(), new FakeDropbox(account.Clock), account.Provider,
                SettingsParser.Load(), new Loop.RepairChecks.Log(Lines.Enqueue), account.Clock,
                () => Relists++);
            return UploadContentChecks.Retried(actor.RunAsync([.. Rows(count).Select(row =>
                new Step(Op.Upload, row))], true, ct), account.Clock);
        }

        /// <summary>How long each file still waits.</summary>
        internal async Task<Dictionary<string, TimeSpan>> Due()
        {
            var now = account.Clock.GetUtcNow().ToUnixTimeMilliseconds();
            return await db.Observed.DirtyKeysAsync(pair.Id, default).ToDictionaryAsync(d => d.Key,
                d => TimeSpan.FromMilliseconds(d.NextTryMs - now));
        }

        internal async Task<int> Notices() =>
            await db.Notices.NoticesAsync(pair.Id, default).CountAsync();

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }

    // The first wait of the retry schedule: 1.6 s, a fifth more or less.
    private static bool Soon(TimeSpan due) =>
        due >= TimeSpan.FromSeconds(1.279) && due <= TimeSpan.FromSeconds(1.921);

    // A turn that sends none of the four files leaves them to the next one, with so many tries counted
    // in the store and without a notice.
    private static async Task AllWait(Folder folder, int tries)
    {
        await folder.Turn(4);
        var due = await folder.Due();
        Check.Require(folder.Rows(4).All(r => r is { Base: null, LastError: null }
            && r.Tries == tries) && due.Count == 4 && due.Values.All(Soon)
            && await folder.Notices() == 0, "The files did not wait: " + string.Join(", ",
            folder.Rows(4).Select(r => $"{r.Tries} {r.LastError}").Concat(
                due.Values.Select(d => d.ToString()))));
    }

    // A pack without an answer costs one try and no notice; then each of its files goes by itself.
    private static async Task UnansweredPackGoesAlone()
    {
        using var account = new Account
        {
            Script = (route, _, usual, _) => route == AppendBatch
                ? throw new HttpRequestException("cut") : usual()
        };
        await using var folder = await Folder.Open(account, 4);
        await AllWait(folder, 1);
        await folder.Turn(4);
        Check.Require(account.Calls.SequenceEqual([StartBatch, AppendBatch, Start, Start, Start,
            Start, FinishBatch]) && folder.Rows(4).All(r => r.Base != null)
            && Enumerable.Range(0, 4).All(i => account.Holds(i, Bytes(i))),
            "The files did not go one by one: " + string.Join(", ", account.Calls));
    }

    // Without an answer to the start nothing is counted, and the files go together again.
    private static async Task UnansweredStartJoinsAgain()
    {
        using var account = new Account
        {
            Script = (route, number, usual, _) => route == StartBatch && number == 1
                ? Refusal(HttpStatusCode.ServiceUnavailable) : usual()
        };
        await using var folder = await Folder.Open(account, 4);
        await AllWait(folder, 0);
        await folder.Turn(4);
        Check.Require(account.Calls.SequenceEqual([StartBatch, StartBatch, AppendBatch,
            FinishBatch]) && folder.Rows(4).All(r => r.Base != null),
            "The files did not join again: " + string.Join(", ", account.Calls));
    }

    // The pause holds up the next pack and the save. The files of the paused pack wait for as long
    // again, counted from the end of the group, like single files.
    private static async Task PausedPackDue()
    {
        using var account = new Account
        {
            Script = (route, number, usual, _) => route == AppendBatch && number == 1
                ? Paused() : usual()
        };
        await using var folder = await Folder.Open(account, Pack + 1);
        var begun = account.Clock.GetUtcNow();
        await folder.Turn(Pack + 1);
        var due = await folder.Due();
        Check.Require(account.Clock.GetUtcNow() - begun == Named && due.Count == Pack
            && due.Values.All(wait => wait == Named) && await folder.Notices() == 0
            && folder.Rows(Pack).All(r => r is { Tries: 0, Base: null, LastError: null })
            && folder.Row(Pack).Base != null, $"{account.Clock.GetUtcNow() - begun} passed, then "
            + string.Join(", ", due.Values.Distinct()) + $" for {due.Count} files");
    }

    // A stop before the save leaves every file as it was and writes no line of an unclear outcome;
    // one during the save is looked up later. Nothing is there twice afterwards.
    private static async Task Stopped()
    {
        foreach (var (at, number) in new[] { (StartBatch, 1), (AppendBatch, 1), (AppendBatch, 2),
            (FinishBatch, 1) })
        {
            using var stop = new CancellationTokenSource();
            using var account = new Account();
            account.Script = async (route, count, usual, ct) =>
            {
                if (route != at || count != number || stop.IsCancellationRequested)
                    return await usual();
                await usual();
                stop.Cancel();
                throw new OperationCanceledException(ct);
            };
            await using var folder = await Folder.Open(account, Pack + 1);
            var before = await folder.Due();
            try
            {
                await folder.Turn(Pack + 1, stop.Token);
                throw new InvalidDataException("The turn did not stop at " + at);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            var after = await folder.Due();
            Check.Require(folder.Rows(Pack + 1).All(r => r is { Tries: 0, Base: null,
                LastError: null }) && after.Count == Pack + 1
                && after.All(d => before[d.Key] == d.Value), $"A stop at {at} {number} was recorded");
            Check.Require(Unclear(account) == (at == FinishBatch)
                && folder.Relists == (at == FinishBatch ? 1 : 0),
                $"{at} {number}: {folder.Relists}, {string.Join("|", account.Lines)}");
            var saved = account.Files.ToDictionary(f => f.Key, f => f.Value.Rev);
            Check.Require(saved.Count == (at == FinishBatch ? Pack + 1 : 0), "Saved after a stop");
            await folder.Turn(Pack + 1);
            Check.Require(Enumerable.Range(0, Pack + 1).All(i => account.Holds(i, Bytes(i)))
                && account.Files.Count == Pack + 1
                && saved.All(f => account.Files[f.Key].Rev == f.Value),
                $"After a stop at {at} {number} a file is missing or was saved twice");
        }
    }

    // The first turn ends after Dropbox saved its files and before their record, and then a file is
    // edited on either side: no version is written over another.
    private static async Task NothingOverwritten()
    {
        using var account = new Account();
        using var stop = new CancellationTokenSource();
        account.Script = async (route, _, usual, ct) =>
        {
            var reply = await usual();
            if (route != FinishBatch || stop.IsCancellationRequested)
                return reply;
            stop.Cancel();
            throw new OperationCanceledException(ct);
        };
        await using var folder = await Folder.Open(account, 5);
        try
        {
            await folder.Turn(3, stop.Token);
            throw new InvalidDataException("The turn did not stop");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(Enumerable.Range(0, 3).All(i => account.Holds(i, Bytes(i)))
            && folder.Rows(3).All(r => r is { Base: null, Tries: 0 }),
            "The save was not lost between Dropbox and the record");
        byte[] there = [1, 2], here = [3, 4, 5];
        account.Put("/0", there);
        File.WriteAllBytes(folder.At(1), here);
        await folder.Observe(1);
        await folder.Turn(5);
        Check.Require(account.Holds(0, there) && account.Holds(1, Bytes(1))
            && account.Holds(2, Bytes(2)) && account.Files.Count == 5,
            "A version in Dropbox was written over");
        Check.Require(folder.Rows(3).All(r => r is { Base: null, Tries: 1, LastError: null })
            && folder.Row(3).Base != null && folder.Row(4).Base != null
            && account.Holds(3, Bytes(3)) && account.Holds(4, Bytes(4)),
            "A partly confirmed save was not recorded file by file");
    }

    // An upload keeps the number it names until more files moved bytes; each small file's row
    // stands at its size once it was read for its pack, without a name or a bar beside the plan's.
    private static async Task RowsAndHome()
    {
        var slot = PairActivitySlot.Current.Value = new();
        slot.Phase = new(PairActivityKind.Apply, PlannedChanges: 10, ProcessedChanges: 1);
        var seen = new List<string>();
        void Look(string when)
        {
            var small = slot.Files.Where(f => f.Path != "9").ToArray();
            var card = HomeActivityCard.Summary(new(new("pair", "Example", @"C:\Example",
                "/Example", "dropbox", "account", new([], []), null, null), true, "Acting", 0, null)
            {
                CurrentLog = "log",
                Activity = slot.Read()
            }, DateTimeOffset.UnixEpoch, "This PC", "PC")!;
            lock (seen)
                seen.Add($"{when}: {string.Join(" ", small.Select(f => f.Done))} "
                    + $"{card.Headline} {card.ProgressText}");
        }
        using var account = new Account { Refuses = session => session == "s2" };
        account.Script = async (route, _, usual, _) =>
        {
            if (route is StartBatch or AppendBatch or FinishBatch)
                Look(route);
            var reply = await usual();
            if (route == AppendBatch)
                Look("sent");
            return reply;
        };
        var items = Items(4);
        items[1] = Item(1, null, new LocalReadStream(() =>
        {
            Look("read");
            return new(new MemoryStream(Bytes(1)));
        }, 8));
        var large = new UploadItem(new MemoryStream(Bytes(9, Largest + 1)), "/9", null,
            new(false, 9, Largest + 1, DateTime.UnixEpoch.Ticks), "9", "9", new());
        var results = await account.Upload([.. items, large]);
        foreach (var file in slot.Files)
            file.Dispose();
        PairActivitySlot.Current.Value = null;
        string[] expected = [
            StartBatch + ": 0 0 0 0 Uploading 4 files 1 of 10",
            "read: 8 0 0 0 Uploading 4 files 1 of 10",
            AppendBatch + ": 8 8 8 8 Uploading 4 files 1 of 10",
            "sent: 8 8 8 8 Uploading 4 files 1 of 10",
            FinishBatch + ": 8 8 8 8 Finishing upload of 4 files 1 of 10"];
        Check.Require(results.Count(r => r.Outcome == Outcome.Done) == 4
            && seen.SequenceEqual(expected), string.Join(Environment.NewLine, seen));
    }

    // An upload keeps the number it names until more files moved bytes; a large file beside it
    // takes that number up by one once it moved, and no number falls before the saving begins.
    private static async Task RowsAndHomeOfPacks()
    {
        var slot = PairActivitySlot.Current.Value = new();
        int count = Routes.UploadPackFiles + 1;
        var seen = new List<string>();
        void Look(string when)
        {
            var nothing = slot.Files.Count(f => f.Done == 0);
            var whole = slot.Files.Count(f => f.Done == f.Total);
            seen.Add($"{when}: {nothing} {whole} {slot.Read()!.ItemCount}");
        }
        var moved = new TaskCompletionSource();
        using var account = new Account { Refuses = session => session == "s2" };
        account.Script = async (route, _, usual, _) =>
        {
            if (route == StartBatch)
                await moved.Task;
            if (route is StartBatch or AppendBatch or FinishBatch)
                Look(route);
            var reply = await usual();
            if (route == Start)
                moved.TrySetResult();
            if (route == AppendBatch)
                Look("sent");
            return reply;
        };
        var large = new UploadItem(new MemoryStream(Bytes(9, Largest + 1)), "/large", null,
            new(false, 9, Largest + 1, DateTime.UnixEpoch.Ticks), "large", "large", new());
        var results = await account.Upload([.. Items(count), large]);
        foreach (var file in slot.Files)
            file.Dispose();
        PairActivitySlot.Current.Value = null;
        var first = $": 1 {count} {count}";
        var next = $": 0 {count + 1} {count + 1}";
        string[] expected = [StartBatch + $": {count} 1 {count}", AppendBatch + first,
            "sent" + first, AppendBatch + next, "sent" + next,
            $"{FinishBatch}: 0 {count + 1} {count}"];
        Check.Require(results.Count(r => r.Outcome == Outcome.Done) == count
            && seen.SequenceEqual(expected), string.Join(Environment.NewLine, seen));
    }

    // At the level of one a pack and a large file wait for each other, whichever is sent first.
    private static async Task OnePermit()
    {
        var faults = new List<string>();
        foreach (var (first, second) in new[] { (AppendBatch, Start), (Start, AppendBatch) })
        {
            var opened = new TaskCompletionSource();
            var held = new TaskCompletionSource();
            using var account = new Account();
            account.Script = async (route, _, usual, _) =>
            {
                if (route == StartBatch)
                    await opened.Task;
                if (route == first)
                    await held.Task;
                return await usual();
            };
            if (first == AppendBatch)
                opened.SetResult();
            var upload = account.Provider.UploadAsync([.. Items(3),
                Item(3, Bytes(3, Largest + 1))], default);
            // Nothing here leaves this thread, so whatever does not wait for its turn is sent now.
            opened.TrySetResult();
            var early = account.Sent(second);
            var begun = account.Sent(first);
            held.SetResult();
            var results = await Arrived("the end of the upload", upload);
            if (begun != 1 || early != 0 || account.Sent(second) != 1
                || !results.All(r => r.Outcome == Outcome.Done))
                faults.Add($"{begun} {first} held, {early} {second} beside it: {Told(results)}");
        }
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    // One pack raises the level once, or not at all when every file is refused.
    private static async Task OneCredit()
    {
        foreach (var refused in new[] { false, true })
        {
            using var account = new Account { Refuses = _ => refused };
            var before = await RateLimitChecks.Capacity(account.Provider);
            await account.Upload(Items(5));
            var after = await RateLimitChecks.Capacity(account.Provider);
            Check.Require(before == 1 && after == (refused ? 1 : 2),
                $"The level went from {before} to {after}, all refused: {refused}");
        }
    }

    // Joined files are saved while a large one beside them waits to send a part again.
    private static async Task BrokenLargeFile()
    {
        var size = Routes.ContentRequestBytes + 1;
        using var account = new Account();
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        account.Script = async (route, _, usual, _) =>
        {
            if (route is Start)
                return await Json("""{"session_id":"large"}""");
            if (route == DropboxProtocol.UploadSessionAppend)
                return new(HttpStatusCode.ServiceUnavailable);
            var reply = await usual();
            if (route == FinishBatch)
                saved.TrySetResult();
            return reply;
        };
        // The clock stands still, so the broken part is not sent again before the save.
        var upload = account.Provider.UploadAsync([.. Items(3), new(
            new UploadContentChecks.SyntheticFile(size), "/9", null,
            new(false, 9, size, DateTime.UnixEpoch.Ticks), "9", "9", new())], default);
        await Check.Within("the save of the joined files", ct => saved.Task.WaitAsync(ct));
        Check.Require(!upload.IsCompleted, "The large file did not wait");
        var results = await UploadContentChecks.Retried(upload, account.Clock);
        Check.Require(results.Take(3).All(r => r.Outcome == Outcome.Done)
            && results[3].Outcome == Outcome.Transient, Told(results));
    }

    // What the user uploads by hand goes file by file.
    private static async Task ByHand()
    {
        var source = Directory.CreateTempSubdirectory();
        try
        {
            using var account = new Account();
            account.Script = (route, _, usual, _) => route == DropboxProtocol.CreateFolder
                ? Json("""{"metadata":{".tag":"folder","id":"id:to","path_display":"/to"}}""")
                : usual();
            for (int i = 0; i < 3; i++)
                File.WriteAllBytes(Path.Combine(source.FullName, "" + i), Bytes(i));
            var results = new List<WriteResult>();
            await SelectedUpload.Run(new LocalWrites(), source.FullName, "/to", null,
                account.Provider, (_, _, result) =>
                {
                    results.Add(result);
                    return Task.CompletedTask;
                }, error => error.GetType().Name, default);
            Check.Require(account.Sent(Start) == 3 && account.Sent(StartBatch) == 0
                && account.Files.Count == 3 && results.All(r => r.Outcome == Outcome.Done),
                string.Join(", ", account.Calls) + ": " + Told(results));
        }
        finally
        {
            source.Delete(true);
        }
    }
}
