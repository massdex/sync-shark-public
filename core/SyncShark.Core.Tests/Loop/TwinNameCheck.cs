using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Dropbox takes a dotted capital I and an ordinary i for one letter; this device does not. An item whose name Dropbox takes for that of another item has
/// the notice of a refused name from the first refusal on, and that notice names the refused name, also when the item has another one in Dropbox. A place that another device took first is refused in the same words, and has no notice.</summary>
internal static class TwinNameCheck
{
    private const string Dotted = "\u0130";
    private const string Rejected = nameof(TextKey.FailDropboxNameRejected);

    public static Task Run() => Check.All([
        .. from kind in Enum.GetValues<Kind>() select new Check($"{kind} with a twin name", () => Twin(kind, Dotted)),
        new("the letter written as two characters", () => Twin(Kind.File, "I\u0307")),
        .. from kind in Enum.GetValues<Kind>() select new Check($"{kind} with a name that Dropbox never takes", () => Twin(kind, "never ", never: true)),
        .. from folder in new[] { false, true } from full in new[] { false, true } select new Check($"race; folder {folder}, after a full Dropbox {full}", () => Race(folder, full)),
        .. from lookup in new[] { LookUp.Fails, LookUp.FindsNothing, LookUp.FindsDeleted } select new Check($"no answer to the question: {lookup}", () => Unanswered(lookup)),
        new(nameof(NewFileBelowRefusedCapitals), NewFileBelowRefusedCapitals),
        new(nameof(InBatches), InBatches)]);

    private enum Kind { File, Folder, FolderAboveNewFile, Rename, MoveIntoFolder }
    private enum LookUp { Answers, Fails, FindsNothing, FindsDeleted }

    private static async Task Twin(Kind kind, string letter, bool never = false)
    {
        await using var f = await SyncedPair.Synced("izmir.txt", "istanbul/izmir.txt", "beside");
        using var dropbox = new Account(f.cloud) { Never = never ? letter : null }; f.Writer = dropbox.Writer;
        // What is due is read by a clock that stands before every next try, so only a press makes an item due again.
        await f.db.DisposeAsync(); f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default, new FakeTimeProvider());
        async Task<IReadOnlyList<RemoteFacts?>> Others() => [await f.InDropbox("izmir.txt"), await f.InDropbox("istanbul"), await f.InDropbox("istanbul/izmir.txt")];
        var others = await Others();
        var (name, good) = kind switch
        {
            Kind.File or Kind.Rename => (letter + "zmir.txt", "good.txt"),
            Kind.MoveIntoFolder => ($"istanbul/{letter}zmir.txt", "istanbul/good.txt"),
            _ => (letter + "stanbul", "good")
        };
        string Item(string top) => kind == Kind.FolderAboveNewFile ? top + "/f" : top;
        var moved = kind is Kind.Rename or Kind.MoveIntoFolder;
        if (moved) File.Move(f.At("beside"), f.At(name));
        else if (kind == Kind.File) File.WriteAllBytes(f.At(name), [5]);
        else Directory.CreateDirectory(f.At(name));
        if (kind == Kind.FolderAboveNewFile) File.WriteAllBytes(f.At(Item(name)), [5]);
        await f.Observe(moved ? [new("beside", null), f.Seen(name)] : [f.Seen(Item(name))]);
        // The notice belongs to the item that Dropbox has under its old name, and to the new item where there is none.
        var owner = moved ? "beside" : Item(name);
        async Task Require(int refusals, bool shown, string when)
        {
            var notices = await Notices(f);
            Check.Require(dropbox.Refused == refusals && dropbox.Asked.Count == (never ? 0 : refusals) && dropbox.Asked.All(path => PathNames.Same(path, "/Parent/" + name)) &&
                (shown ? notices is [{ Code: Rejected } one] && one.Path == PathNames.Composed(owner) && one.Text == $"Dropbox does not allow the name {PathNames.Composed(Item(name))}. Rename the item before retrying." &&
                    one.Actions!.SequenceEqual([NoticeOffer.Exclude, NoticeOffer.Ignore, NoticeOffer.Mute]) : notices is []),
                $"{when}: {dropbox.Refused} refusals, questions [{string.Join(", ", dropbox.Asked)}], notices " + string.Join("; ", notices.Select(n => $"{n.Path}: {n.Text} {string.Join(',', n.Actions!)}")));
        }
        await f.Turns();
        await Require(1, true, "After the first refusal");
        Check.Require((await f.db.Pairs.RetryAsync(f.pair.Id, owner, default)).Found, "The Retry did not find the item");
        await f.Turns();
        await Require(2, true, "After the second refusal");
        Check.Require(Path.Exists(f.At(Item(name))) && others.SequenceEqual(await Others()), "The refused item or the other one did not stay");
        Directory.Move(f.At(name), f.At(good));
        await f.Observe([new(Item(name), null), .. new[] { good, Item(good) }.Distinct().Select(f.Seen)]);
        if (moved) await f.db.Pairs.RetryAsync(f.pair.Id, owner, default); // The synced item goes on at its next try, as after any refused name.
        await f.Turns();
        await Require(2, false, "After the rename");
        Check.Require(await f.InDropbox(Item(good)) != null && f.Row(Item(good)) is { Base: not null, LastError: null }, "The renamed item did not sync");
        Check.Require(others.SequenceEqual(await Others()), "The other item changed");
    }

    // Dropbox refuses the new capitals of a folder, and the folder's notice names them. A new file in it gives the same reason without that name.
    private static async Task NewFileBelowRefusedCapitals()
    {
        await using var f = await SyncedPair.Synced("beside/old");
        using var dropbox = new Account(f.cloud) { Never = "beside" };
        f.Writer = dropbox.Writer;
        await f.db.DisposeAsync();
        f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default, new FakeTimeProvider());
        Directory.Move(f.At("beside"), f.At("Beside"));
        File.WriteAllBytes(f.At("Beside/new"), [5]);
        await f.Observe(f.Seen("Beside"), f.Seen("Beside/new"));
        await f.Turns();
        var (folder, file) = (f.Row("Beside")?.LastError, f.Row("Beside/new")?.LastError);
        Check.Require(dropbox.Refused == 1 && folder == SavedNotice.Of(Rejected, "Beside") && file == Rejected && await f.InDropbox("beside/new") == null,
            $"{dropbox.Refused} refusals; the folder says {folder ?? "nothing"}, the new file {file ?? "nothing"}");
    }

    // The notices as the app and the command line list them; no pair of this host runs.
    private static async Task<IReadOnlyList<ItemInfo>> Notices(SyncedPair f)
    {
        var host = new SyncShark.Host.Host(_ => throw new InvalidOperationException(), Convergence.PcUser.Device(), Host.HostContractChecks.Fixture.Observe) { PublishTopology = _ => { } };
        // The host closes its store when it stops.
        host.Attach(await Db.OpenAsync(f.pc.At("fixture.db"), default), null, f.pc.At("fixture.db"), f.pc.At("logs"), () => { });
        try
        {
            await host.SetRunnersHeldAsync(true, default);
            await host.StartAsync(default);
            return ApiExchange.Required<Page<ItemInfo>>(await new HostApi(host, new()).Call("item.list", new ItemList(f.pair.Id, ItemList.Notices))).Items;
        }
        finally { await host.StopAsync(default); }
    }

    // Another device takes the place between the look and the write; its item arrives with the next look.
    private static async Task Race(bool folder, bool full)
    {
        await using var f = await SyncedPair.Synced("beside");
        using var dropbox = new Account(f.cloud) { Full = full }; f.Writer = dropbox.Writer;
        dropbox.BeforeWrite = path =>
        {
            dropbox.BeforeWrite = null;
            if (folder) f.cloud.User.CreateFolder(path); else f.cloud.User.Create(path, [9]);
        };
        var notices = new List<string?>();
        f.AfterTurn = () => { notices.Add(f.Row("New")?.LastError); return Task.CompletedTask; };
        if (folder) Directory.CreateDirectory(f.At("New")); else File.WriteAllBytes(f.At("New"), [5]);
        await f.Observe(f.Seen("New")); await f.Settled();
        var seen = string.Join(" > ", notices.Select(n => n ?? "none"));
        Check.Require(!notices.Contains(Rejected) && notices.Contains(nameof(TextKey.FailDropboxNoSpace)) == full, "The notices of a race: " + seen);
        Check.Require(dropbox.Refused == 1 && dropbox.Asked.SequenceEqual(["/Parent/New"]) && f.Row("New") is { Base: not null }, $"{dropbox.Refused} refusals, {dropbox.Asked.Count} questions, then {f.Row("New")}");
    }

    private static async Task Unanswered(LookUp lookup)
    {
        await using var f = await SyncedPair.Synced("izmir.txt");
        using var dropbox = new Account(f.cloud) { LookUp = lookup }; f.Writer = dropbox.Writer;
        await f.db.DisposeAsync(); f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default, new FakeTimeProvider());
        const string name = Dotted + "zmir.txt";
        File.WriteAllBytes(f.At(name), [5]); await f.Observe(f.Seen(name)); await f.Turns();
        Check.Require(f.Row(name) is { LastError: null, Tries: 1, Base: null } && dropbox.Refused == 1 && dropbox.Asked.Count == 1, $"{dropbox.Refused} refusals, {dropbox.Asked.Count} questions, then {f.Row(name)}");
        RequireTold(dropbox.Lines, lookup == LookUp.Fails ? "500" : null);
    }

    // A question that failed leaves one line with its route and the kind of failure, and no name. An answer, also that nothing is there, leaves none.
    private static void RequireTold(ConcurrentQueue<string> lines, string? failure) =>
        Check.Require(lines.Where(line => line.Contains(DropboxProtocol.GetMetadata, StringComparison.Ordinal)).SequenceEqual(
            failure == null ? [] : [LogLine.Of(LogLine.StageKind, DropboxProtocol.GetMetadata, "", failure, nameof(Outcome.Lost))]), "The log of the question: " + string.Join(" | ", lines));

    // Only what is refused is asked about, and a stop during the questions does not lose what the batch did.
    private static async Task InBatches()
    {
        using var stop = new CancellationTokenSource();
        var refuses = false; Func<string, Task<HttpResponseMessage>?>? during = null; var asked = new ConcurrentQueue<string>();
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)); var argument = body.RootElement;
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.GetMetadata)
            {
                var path = argument.GetProperty("path").GetString()!;
                asked.Enqueue(path);
                if (during?.Invoke(path) is { } other) return await other;
                ct.ThrowIfCancellationRequested();
                return await Account.Json(Account.Folder(path.Replace(Dotted, "i")));
            }
            var paths = argument.TryGetProperty("paths", out var folders) ? folders.EnumerateArray().Select(p => p.GetString()!) : argument.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("to_path").GetString()!);
            return await Account.Json(new Dictionary<string, object> { [".tag"] = "complete", ["entries"] = paths.Select(path => refuses && path != "/new"
                ? new Dictionary<string, object> { [".tag"] = "failure", ["failure"] = folders.ValueKind == JsonValueKind.Array ? Account.Taken("path", "folder") : Account.Tagged("relocation_error", Account.Taken("to", "folder")) }
                : new() { [".tag"] = "success", ["metadata"] = Account.Folder(path), ["success"] = Account.Folder(path) }) });
        }));
        var lines = new ConcurrentQueue<string>();
        var provider = Client(http, lines);
        string[] names = ["/new", "/" + Dotted + "zmir", "/raced"];
        var moves = names.Select(name => new MoveItem("/from" + name, name)).ToArray();
        foreach (var (route, send) in new (string, Func<Task<IReadOnlyList<WriteResult>>>)[] {
            ("new folders", () => provider.CreateFoldersAsync(names, stop.Token)), ("moves", () => provider.MoveAsync(moves, stop.Token)), ("copies", () => provider.Relocate(moves, true, stop.Token)) })
        {
            refuses = false; asked.Clear();
            Check.Require((await send()).All(r => r.Outcome == Outcome.Done) && asked.IsEmpty, $"{route}: without a refusal {asked.Count} questions were asked");
            refuses = true;
            var replies = await send();
            Check.Require(replies.Select(r => (r.Outcome, r.Error)).SequenceEqual([(Outcome.Done, null), (Outcome.Permanent, Rejected), (Outcome.Changed, nameof(TextKey.ClashNameTaken))]) &&
                asked.Order(StringComparer.Ordinal).SequenceEqual(names[1..].Order(StringComparer.Ordinal)), $"{route}: {string.Join(", ", replies)} after the questions {string.Join(", ", asked)}");
        }
        RequireTold(lines, null);
        // One question fails, in words that hold a name: the other one is answered, and the replies are whole.
        during = path => path == "/raced" ? throw new HttpRequestException(path) : null;
        Check.Require((await provider.CreateFoldersAsync(names, stop.Token)).Select(r => r.Outcome).SequenceEqual([Outcome.Done, Outcome.Permanent, Outcome.Changed]), "A failed question changed the other replies");
        RequireTold(lines, nameof(HttpRequestException));
        lines.Clear();
        // The account has moved: that ends the call, as at any other look-up.
        during = _ => DropboxPairWire.Reply(HttpStatusCode.UnprocessableEntity, DropboxPairWire.Moved);
        foreach (var (what, call) in new (string, Func<Task>)[] { ("a look-up", () => provider.ReadOneAsync("/raced", stop.Token)), ("the question", () => provider.CreateFoldersAsync(names, stop.Token)) })
        {
            Exception? thrown = null;
            try { await call(); } catch (Exception e) { thrown = e; }
            Check.Require(thrown != null && RemoteReadStoppedException.StopsPair(thrown), $"After the account moved, {what} ended with {thrown?.GetType().Name ?? "an answer"}");
        }
        // Dropbox asks for a pause while both names are asked: the pause is told once, and the questions add nothing.
        var both = new TaskCompletionSource();
        during = async _ =>
        {
            if (asked.Count == names.Length - 1) both.TrySetResult();
            await both.Task;
            return DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
        };
        asked.Clear();
        lines.Clear();
        var client = Client(http, lines);
        await Check.Within("the pause of both names", async ct =>
        {
            var calls = names[1..].Select(name => client.CreateFoldersAsync([names[0], name], ct)).ToArray();
            await Task.WhenAll(calls).WaitAsync(ct);
            Check.Require(calls.All(call => call.Result is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Changed, Error: nameof(TextKey.ClashNameTaken) }]), "A pause changed a reply");
        });
        Check.Require(lines.SequenceEqual([LogLine.Of("Wait", "", "", Text.Get(TextKey.WaitTooManyRequests, (TextArg.Seconds, "7")), "")]), "The log of one pause: " + string.Join(" | ", lines));
        during = _ =>
        {
            stop.Cancel();
            return null;
        };
        lines.Clear();
        Check.Require((await provider.CreateFoldersAsync(names, stop.Token)).Select(r => r.Outcome).SequenceEqual([Outcome.Done, Outcome.Changed, Outcome.Changed]), "A stop during the questions lost what the batch did");
        RequireTold(lines, null);
    }

    private static DropboxProvider Client(HttpClient http, ConcurrentQueue<string> lines) =>
        DropboxProviderChecks.Provider(new DropboxApi(http, TimeProvider.System, SettingsParser.Load(), new RepairChecks.Log(lines.Enqueue)));

    /// <summary>The account behind the real client. It refuses a name that is taken as Dropbox does, and finds an item by any name that Dropbox takes for its own.</summary>
    private sealed class Account : IDisposable
    {
        private readonly FakeDropbox cloud;
        private readonly HttpClient http;
        private byte[] sent = [];
        internal readonly List<string> Asked = [];
        internal readonly ConcurrentQueue<string> Lines = [];
        internal int Refused;
        internal LookUp LookUp;
        /// <summary>The next write is refused for want of space.</summary>
        internal bool Full;
        /// <summary>Dropbox takes no name that begins with this.</summary>
        internal string? Never;
        /// <summary>What another device does with the path right before a write that Dropbox has room for.</summary>
        internal Action<string>? BeforeWrite;
        internal IRemoteWriter Writer { get; }

        internal Account(FakeDropbox cloud)
        {
            this.cloud = cloud; http = new(new DropboxProviderChecks.ReplyWire(Answer));
            Writer = Client(http, Lines);
        }

        internal static Task<HttpResponseMessage> Json(object body) => DropboxProviderChecks.Json(JsonSerializer.Serialize(body));
        internal static Dictionary<string, object> Tagged(string tag, object inner) => new() { [".tag"] = tag, [tag] = inner };
        internal static Dictionary<string, object> Taken(string place, string by) => Tagged(place, Tagged("conflict", new Dictionary<string, object> { [".tag"] = by }));
        internal static Dictionary<string, object> Folder(string path) => new() { [".tag"] = "folder", ["id"] = "id:" + path, ["path_display"] = path };
        private static HttpResponseMessage Refusal(object error) => new(HttpStatusCode.Conflict) { Content = new StringContent(JsonSerializer.Serialize(new { error })) };
        private static Dictionary<string, object> Entry(string path, RemoteFacts item)
        {
            var entry = Folder(path); entry["id"] = item.Id;
            if (item.IsFolder) return entry;
            (entry[".tag"], entry["rev"], entry["size"], entry["content_hash"]) = ("file", item.Rev!, item.Size, item.Hash!);
            entry["client_modified"] = DateTimeOffset.FromUnixTimeSeconds(item.Modified).ToString(DropboxProtocol.ClientModifiedFormat, CultureInfo.InvariantCulture);
            return entry;
        }
        private RemoteSeen? Held(string path)
        {
            static string Same(string name) => PathNames.Key(name).Replace(PathNames.Key(Dotted), "I");
            return cloud.Snapshot("/Parent").Entries.FirstOrDefault(e => e.Facts != null && Same(e.Path) == Same(path));
        }

        private async Task<HttpResponseMessage> Answer(HttpRequestMessage request, CancellationToken ct)
        {
            var route = Routes.NameOf(request.RequestUri);
            if (route == DropboxProtocol.UploadSessionStart)
            {
                sent = await request.Content!.ReadAsByteArrayAsync(ct);
                return await Json(new { session_id = "s" });
            }
            var commits = route == DropboxProtocol.UploadSessionFinish;
            using var body = JsonDocument.Parse(commits ? request.Headers.GetValues(DropboxProtocol.ArgHeader).Single() : await request.Content!.ReadAsStringAsync(ct));
            var argument = commits ? body.RootElement.GetProperty("commit") : body.RootElement;
            var moves = route == DropboxProtocol.Move;
            var path = argument.GetProperty(moves ? "to_path" : "path").GetString()!;
            if (route == DropboxProtocol.GetMetadata) { Asked.Add(path); return await Found(path); }
            if (Full) { Full = false; return Refusal(Tagged("path", new Dictionary<string, object> { [".tag"] = "insufficient_space" })); }
            if (Never != null && PathNames.Name(path).StartsWith(Never, StringComparison.Ordinal))
            {
                Refused++;
                return Refusal(Tagged(moves ? "to" : "path", new Dictionary<string, object> { [".tag"] = "disallowed_name" }));
            }
            BeforeWrite?.Invoke(path);
            var rev = commits && argument.GetProperty("mode") is { ValueKind: JsonValueKind.Object } mode ? mode.GetProperty("update").GetString() : null;
            if (Held(path) is { Facts: { } holder } && (rev == null || holder.Rev != rev)) { Refused++; return Refusal(Taken(moves ? "to" : "path", holder.IsFolder ? "folder" : "file")); }
            var done = (await (moves ? cloud.MoveAsync([new(argument.GetProperty("from_path").GetString()!, path)], ct)
                : commits ? cloud.UploadAsync([new(new MemoryStream(sent), path, rev, new(false, 1, sent.Length, argument.GetProperty("client_modified").GetDateTimeOffset().UtcTicks))], ct)
                : cloud.CreateFoldersAsync([path], ct))).Single();
            Check.Require(done is { Outcome: Outcome.Done, Facts: not null }, $"The account answered {route} for {path} with {done}");
            var entry = Entry(path, done.Facts!);
            return await Json(commits ? entry : new { metadata = entry });
        }

        private Task<HttpResponseMessage> Found(string path) => LookUp switch
        {
            LookUp.Fails => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
            LookUp.FindsDeleted => Json(new Dictionary<string, object> { [".tag"] = "deleted", ["path_display"] = Held(path)!.Path }),
            LookUp.Answers when Held(path) is { Facts: { } item } there => Json(Entry(there.Path, item)),
            _ => Task.FromResult(Refusal(Tagged("path", new Dictionary<string, object> { [".tag"] = "not_found" })))
        };

        public void Dispose() => http.Dispose();
    }
}
