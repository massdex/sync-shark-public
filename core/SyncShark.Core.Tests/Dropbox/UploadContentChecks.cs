using System.Net;
using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class UploadContentChecks
{
    // Python hashlib, as in ContentHashChecks, over bytes that name their own MiB.
    private const string LargeDigest =
        "bdaccb8862e27449a605b1d5b636b4901acc5b6f4d265fbfc999751f338733d8";
    private static readonly long LargeSize = 2 * Routes.ContentRequestBytes + 1;

    private static UploadItem Large(Stream content) => new(content, "/Large", null,
        new(false, 1, content.Length, DateTime.UnixEpoch.Ticks), "Large", "Large", new());
    private static string Written(long size, string digest = LargeDigest, string path = "/Large",
        string tag = "file") => JsonSerializer.Serialize(
        new Dictionary<string, object>
        {
            [".tag"] = tag,
            ["id"] = "f",
            ["rev"] = "new",
            ["size"] = size,
            ["client_modified"] = "1970-01-01T00:00:00Z",
            ["content_hash"] = digest,
            ["path_display"] = path
        });

    // A file above one request's limit: each piece at its own offset, only the last one closing,
    // then one commit of the whole.
    private static async Task SeveralPieces()
    {
        var piece = Routes.ContentRequestBytes;
        var size = LargeSize;
        var sent = new List<(string Route, string Argument, long Bytes)>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            using var body = new SyntheticFile(0);
            await request.Content!.CopyToAsync(body, ct);
            sent.Add((route, request.Headers.GetValues(DropboxProtocol.ArgHeader).Single(),
                body.Position));
            return await Json(route == DropboxProtocol.UploadSessionStart ? """{"session_id":"s"}"""
                : route == DropboxProtocol.UploadSessionAppend ? "null"
                : Written(size));
        }));
        var result = (await Provider(http).UploadAsync([Large(new SyntheticFile(size))], default))
            .Single();
        Check.Require(result.Outcome == Outcome.Done,
            "A file in several pieces was not verified by its whole digest: " + result.Error);
        Check.Require(sent.Take(3).SequenceEqual([
            ("files/upload_session/start", """{"close":false}""", piece),
            ("files/upload_session/append_v2",
                JsonSerializer.Serialize(new { cursor = new { session_id = "s", offset = piece },
                close = false }), piece),
            ("files/upload_session/append_v2",
                JsonSerializer.Serialize(new { cursor =
                new { session_id = "s", offset = 2 * piece }, close = true }), 1L)]),
            "A piece had the wrong offset, length or close");
        using var commit = JsonDocument.Parse(sent[3].Argument);
        Check.Require(sent.Count == 4 && sent[3].Route == "files/upload_session/finish"
            && sent[3].Bytes == 0 &&
            commit.RootElement.GetProperty("cursor").GetProperty("offset").GetInt64() == size,
                "The commit did not cover every byte once");
    }

    private static async Task<WriteResult> Uploaded(HttpClient http, FakeTimeProvider clock,
        Stream content)
    {
        var upload = Provider(BoundApi(http, clock)).UploadAsync([Large(content)], default);
        return (await Retried(upload, clock)).Single();
    }
    internal static async Task<T> Retried<T>(Task<T> upload, FakeTimeProvider clock)
    {
        await Check.Within("the end of a broken upload", async ct =>
        {
            while (!upload.IsCompleted)
            {
                clock.AdvanceToNextTimer();
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
            }
        });
        return await upload;
    }

    // A small file is committed while the large one beside it still waits to send a part again.
    private static async Task BrokenBesideReady()
    {
        using var hash = new ContentHash();
        hash.Append([1]);
        var digest = hash.Finish();
        var clock = new FakeTimeProvider();
        var small = new TaskCompletionSource<int>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int appends = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri);
            await request.Content!.CopyToAsync(new SyntheticFile(0), ct);
            if (route == DropboxProtocol.UploadSessionStart)
                return await Json("""{"session_id":"s"}""");
            if (route == DropboxProtocol.UploadSessionAppend)
                return Interlocked.Increment(ref appends) == 1
                    ? new(HttpStatusCode.ServiceUnavailable) : await Json("null");
            var path = JsonSerializer.Deserialize<JsonElement>(request.Headers.GetValues(
                DropboxProtocol.ArgHeader).Single()).GetProperty("commit").GetProperty("path")
                .GetString()!;
            if (path == "/Large")
                return await Json(Written(LargeSize));
            small.TrySetResult(Volatile.Read(ref appends));
            return await Json(Written(1, digest, path));
        }));
        var upload = Provider(BoundApi(http, clock)).UploadAsync([
            Large(new SyntheticFile(LargeSize)), Large(new MemoryStream([1])) with {
                RemotePath = "/Small" }], default);
        // The clock stands still, so the broken part is not sent again before the commit.
        var before = await Arrived("the commit of the small file", small.Task);
        var results = await Retried(upload, clock);
        Check.Require(before == 1 && appends == 3
            && results is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Done }],
            $"{before} parts before the commit of the small file, {appends} in all: "
            + string.Join(", ", results.Select(r => r.Error)));
    }

    // The first try of the second part does not arrive, the answer to the next one is lost and the
    // one after it hears how much Dropbox has: nothing before the second part is sent again.
    private static async Task BrokenPart()
    {
        var piece = Routes.ContentRequestBytes;
        var clock = new FakeTimeProvider();
        var offsets = new List<long>();
        var starts = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            if (route == DropboxProtocol.UploadSessionAppend)
            {
                offsets.Add(JsonSerializer.Deserialize<JsonElement>(
                    request.Headers.GetValues(DropboxProtocol.ArgHeader).Single())
                    .GetProperty("cursor").GetProperty("offset").GetInt64());
                if (offsets.Count == 1)
                    return new(HttpStatusCode.ServiceUnavailable);
                if (offsets.Count == 3)
                    return new(HttpStatusCode.Conflict)
                    {
                        Content = new StringContent(JsonSerializer.Serialize(new
                        {
                            error_summary = "incorrect_offset/..",
                            error = new Dictionary<string, object>
                            {
                                [".tag"] = "incorrect_offset",
                                ["correct_offset"] = 2 * piece,
                                ["detail"] = new string('x',
                                    SettingsParser.Load().LogReadBufferBytes)
                            }
                        }))
                    };
            }
            await request.Content!.CopyToAsync(new SyntheticFile(0), ct);
            if (route == DropboxProtocol.UploadSessionStart)
                starts++;
            else if (offsets.Count == 2)
                throw new HttpRequestException("lost reply");
            return await Json(route == DropboxProtocol.UploadSessionStart ? """{"session_id":"s"}"""
                : route == DropboxProtocol.UploadSessionAppend ? "null" : Written(LargeSize));
        }));
        var result = await Uploaded(http, clock, new SyntheticFile(LargeSize));
        Check.Require(result.Outcome == Outcome.Done && starts == 1
            && offsets.SequenceEqual([piece, piece, piece, 2 * piece]),
            $"A broken part did not go on from what Dropbox has: {result.Error}, {starts} starts, "
            + string.Join(" ", offsets));
    }

    // A part that never arrives ends the upload as a passing failure. Also the last part is tried
    // again, and its end is checked each time. A reader whose proof was for one check has let go of
    // the file: one try, and not reported as unreadable.
    private static async Task LostPart()
    {
        var size = Routes.ContentRequestBytes + 1;
        foreach (var (local, released) in new[] { (false, false), (true, false), (true, true) })
        {
            int parts = 0, ends = 0;
            using var http = new HttpClient(new ReplyWire(async (request, ct) =>
            {
                bool start = Routes.NameOf(request.RequestUri) == DropboxProtocol.UploadSessionStart;
                if (start || local)
                    await request.Content!.CopyToAsync(new SyntheticFile(0), ct);
                if (start)
                    return await Json("""{"session_id":"s"}""");
                parts++;
                return new(HttpStatusCode.ServiceUnavailable);
            }));
            Stream file = new SyntheticFile(size);
            var result = await Uploaded(http, new FakeTimeProvider(),
                local ? new LocalReadStream(file, () => ends++, released ? new MemoryStream() : null)
                    : file);
            Check.Require(result.Outcome == Outcome.Transient
                && result.Error != nameof(TextKey.FailLocalUnreadable)
                && (released ? parts == 1 : parts > 1) && ends == (local ? parts : 0),
                $"A part that never arrived ended as {result.Outcome} {result.Error} after {parts}, "
                + $"with {ends} checks of the end");
        }
    }

    // A file in several parts is let go after each one, also after a part that broke, and opened and
    // checked again for the next. A file whose first opening has a proof stays open to its end. One
    // that has changed, by its facts or only by its change time, or that another program has opened
    // since, is not read on.
    private static async Task ReleasedBetweenParts()
    {
        foreach (var (first, next, opened, changed) in new[] { (false, "", 4, 0L), (true, "", 1, 1L),
            (false, nameof(ChangedUnderneathException), 2, 0L),
            (false, nameof(ChangedUnderneathException), 2, 1L),
            (false, nameof(TextKey.FailLocalInUse), 2, 0L) })
        {
            int open = 0, opens = 0, held = 0, appends = 0;
            using var http = new HttpClient(new ReplyWire(async (request, ct) =>
            {
                var route = Routes.NameOf(request.RequestUri)!;
                held = Math.Max(held, open);
                await request.Content!.CopyToAsync(new SyntheticFile(0), ct);
                held = Math.Max(held, open);
                if (route == DropboxProtocol.UploadSessionAppend && ++appends == 1)
                    return new(HttpStatusCode.ServiceUnavailable);
                return await Json(route == DropboxProtocol.UploadSessionStart
                    ? """{"session_id":"s"}""" : route == DropboxProtocol.UploadSessionAppend
                    ? "null" : Written(LargeSize));
            }));
            var file = new LocalReadStream(() =>
            {
                if (++opens > 1 && next == nameof(ChangedUnderneathException)
                    && changed == 0)
                    throw new ChangedUnderneathException("Large");
                open++;
                var proof = first || opens > 1 && next == nameof(TextKey.FailLocalInUse);
                return new(new SyntheticFile(LargeSize, () => open--), null,
                    proof ? new MemoryStream() : null, ("Large", opens > 1 ? changed : 0));
            }, LargeSize);
            var result = await Uploaded(http, new FakeTimeProvider(), file);
            Check.Require(opens == opened && open == 0 && held == (first ? 1 : 0),
                $"{opens} openings, {held} held between the parts, {open} left open");
            Check.Require(next.Length == 0 ? result.Outcome == Outcome.Done
                : result.Outcome == Outcome.Permanent && (file.Failure is ChangedUnderneathException
                    ? nameof(ChangedUnderneathException) : LocalErrors.Cause(file.Failure!,
                    TextKey.FailLocalUnreadable).ToString()) == next,
                $"{next}: {result.Outcome} {result.Error} {file.Failure}");
        }
    }

    /// <summary>A file of any size without its bytes in memory: each byte is the number of its MiB.
    /// Written bytes are only counted.</summary>
    internal sealed class SyntheticFile(long size, Action? closed = null) : Stream
    {
        private Action? _closed = closed;
        protected override void Dispose(bool disposing)
        {
            Interlocked.Exchange(ref _closed, null)?.Invoke();
            base.Dispose(disposing);
        }
        private const int MiB = 1024 * 1024;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => true;
        public override long Length => size;
        public override long Position
        {
            get; set;
        }
        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(Math.Min(buffer.Length, size - Position),
                MiB - Position % MiB);
            buffer[..count].Fill((byte)(Position / MiB));
            Position += count;
            return count;
        }
        public override void Write(byte[] buffer, int offset, int count) => Position += count;
        public override void Write(ReadOnlySpan<byte> buffer) => Position += buffer.Length;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    // The reply Dropbox sends when one edited file meets a full account: known, and never "outcome
    // unknown".
    private static async Task RefusedSingle()
    {
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            await request.Content!.CopyToAsync(Stream.Null, ct);
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.UploadSessionStart)
                return await Json("""{"session_id":"s"}""");
            Check.Require(Routes.NameOf(request.RequestUri) == DropboxProtocol.UploadSessionFinish,
                "One small file was committed by another route");
            return new(System.Net.HttpStatusCode.Conflict)
            {
                Content = new StringContent(
                """{"error_summary":"path/insufficient_space/","error":{".tag":"path","path":{".tag":"insufficient_space"}}}""")
            };
        }));
        var item = new UploadItem(new MemoryStream([1]), "/A", "seen",
            new(false, 1, 1, DateTime.UnixEpoch.Ticks), "A", "A", new());
        var result = (await Provider(http).UploadAsync([item], default)).Single();
        Check.Require(result is { Outcome: Outcome.Permanent,
            Error: nameof(TextKey.FailDropboxNoSpace) },
            "A full account was reported as " + result.Error);
    }

    // Only the commit of a file needs the namespace: a new folder does not wait for the bytes of one
    // file.
    private static async Task FolderDuringUpload()
    {
        var sending = new TaskCompletionSource<HttpResponseMessage>();
        using var http = new HttpClient(new ReplyWire((request, _) =>
            Routes.NameOf(request.RequestUri) == DropboxProtocol.CreateFolder ? Json(FolderReply)
                : sending.Task));
        var provider = Provider(http);
        var upload = provider.UploadAsync([new(new MemoryStream([1]), "/A", null,
            new(false, 1, 1, DateTime.UnixEpoch.Ticks), "A", "A", new())], default);
        var folder = provider.CreateFoldersAsync(["/File"], default);
        var waited = !folder.IsCompleted;
        sending.SetResult(new(System.Net.HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{}")
        });
        await Arrived("the end of the refused upload", upload);
        Check.Require((await Arrived("the folder", folder)).Single().Outcome == Outcome.Done
            && !waited, "A new folder waited for the bytes of one file");
    }

    // Transfers queue up while the one part of a file is sent, so they hold every slot when it is
    // finished: the finish has no bytes and does not wait for one, nor does the move behind it.
    private static async Task CommitBehindTransfers()
    {
        using var hash = new ContentHash();
        hash.Append([1]);
        var digest = hash.Finish();
        using var stop = new CancellationTokenSource();
        var transfers = new List<Task<bool>>();
        DropboxProvider provider = null!;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri);
            if (route == DropboxProtocol.Move)
                return await Json(FolderReply);
            await request.Content!.CopyToAsync(Stream.Null, ct);
            if (route == DropboxProtocol.UploadSessionStart)
            {
                // The sent part raises the level from one to two; the third transfer keeps the
                // queue filled.
                for (var i = 0; i < 3; i++)
                    transfers.Add(provider.WithTransferAsync(async () =>
                    {
                        await Task.Delay(Timeout.Infinite, stop.Token);
                        return true;
                    }, stop.Token));
                return await Json("""{"session_id":"s"}""");
            }
            return await Json(Written(1, digest));
        }));
        provider = Provider(http);
        try
        {
            var upload = provider.UploadAsync([Large(new MemoryStream([1]))], default);
            var move = provider.MoveAsync([new("/Old", "/File")], default);
            Check.Require((await Arrived("the end of one uploaded file", upload)).Single().Outcome
                == Outcome.Done && (await Arrived("the move", move)).Single().Outcome
                == Outcome.Done && transfers.Count == 3 && transfers.All(t => !t.IsCompleted),
                "A finished file or a move failed beside running transfers");
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(transfers.Select(t => t.ContinueWith(static _ => { },
                TaskScheduler.Default)));
        }
    }

    // Empty files take transfer slots like any other: at the first level the second one waits for
    // the first.
    private static async Task EmptyFiles()
    {
        using var hash = new ContentHash();
        var digest = hash.Finish();
        var first = new TaskCompletionSource<HttpResponseMessage>();
        int starts = 0;
        using var http = new HttpClient(new ReplyWire((request, _) =>
            Routes.NameOf(request.RequestUri) != DropboxProtocol.UploadSessionStart
                ? Json($"{{\"entries\":[{Written(0, digest, "/0", "success")},"
                    + $"{Written(0, digest, "/1", "success")}]}}")
                : Interlocked.Increment(ref starts) == 1 ? first.Task
                : Json("""{"session_id":"s"}""")));
        var upload = Provider(http).UploadAsync([.. new[] { "0", "1" }.Select(name =>
            new UploadItem(new MemoryStream(), "/" + name, null,
                new(false, 1, 0, DateTime.UnixEpoch.Ticks), name, name, new()))], default);
        var sent = starts;
        first.SetResult(await Json("""{"session_id":"s"}"""));
        var results = await Arrived("the end of two empty files", upload);
        Check.Require(sent == 1 && starts == 2 && results is [{ Outcome: Outcome.Done },
            { Outcome: Outcome.Done }],
            $"{sent} empty files were sent at the level of one, {starts} in all: "
            + string.Join(", ", results.Select(r => r.Error)));
    }

    // The time sent for a file is its own second and the clock difference, one file alone or in a
    // batch. A right clock moves nothing, nor is a time moved that is unset or later than now.
    internal static async Task SentClockDifference()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var edited = now.AddMinutes(-2);
        foreach (var (ahead, added) in new[] { (68, 68), (-68, -67), (-1, 0) })
        {
            var sent = edited.AddSeconds(added);
            Check.Require((await SentTimes(now, ahead, edited)).SequenceEqual([sent])
                && (await SentTimes(now, ahead, edited, edited)).SequenceEqual([sent, sent]),
                $"Dropbox's clock {ahead} s ahead: the files were not sent {added} s later");
        }
        var future = new DateTimeOffset(9999, 12, 31, 23, 59, 50, TimeSpan.Zero);
        var unset = new DateTimeOffset(DateTime.FromFileTimeUtc(0));
        Check.Require((await SentTimes(now, 68, future, unset, edited))
            .SequenceEqual([future, unset, edited.AddSeconds(68)]),
            "A time that is unset or later than now was moved, or the one beside it was not");
    }

    // Uploads files with these times while Dropbox's clock is so many seconds ahead.
    private static async Task<List<DateTimeOffset>> SentTimes(DateTimeOffset now, int ahead,
        params DateTimeOffset[] files)
    {
        using var hash = new ContentHash();
        hash.Append([1]);
        var digest = hash.Finish();
        var sent = new List<DateTimeOffset>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var route = Routes.NameOf(request.RequestUri);
            string Committed(JsonElement commit, string tag)
            {
                sent.Add(commit.GetProperty("client_modified").GetDateTimeOffset());
                return Written(1, digest, commit.GetProperty("path").GetString()!, tag);
            }
            var reply = await Json(route switch
            {
                DropboxProtocol.UploadSessionStart => """{"session_id":"s"}""",
                DropboxProtocol.UploadSessionFinish => Committed(
                    JsonSerializer.Deserialize<JsonElement>(request.Headers.GetValues(
                        DropboxProtocol.ArgHeader).Single()).GetProperty("commit"), "file"),
                _ => "{\"entries\":[" + string.Join(",",
                    JsonSerializer.Deserialize<JsonElement>(body).GetProperty("entries")
                    .EnumerateArray().Select(e => Committed(e.GetProperty("commit"), "success")))
                    + "]}"
            });
            reply.Headers.Date = now.AddSeconds(ahead);
            return reply;
        }));
        var results = await Provider(BoundApi(http, new RateLimitChecks.Clock { Utc = now }))
            .UploadAsync([.. files.Select((time, i) => new UploadItem(new MemoryStream([1]),
                "/" + i, null, new(false, 1, 1, time.UtcTicks), "" + i, "" + i, new()))], default);
        Check.Require(results.All(r => r.Outcome == Outcome.Done),
            "An upload failed: " + string.Join(", ", results.Select(r => r.Error)));
        return sent;
    }

    public static async Task Run()
    {
        byte[] bytes = [1, 2, 3];
        using var hash = new ContentHash();
        hash.Append(bytes);
        var digest = hash.Finish();
        var slot = PairActivitySlot.Current.Value = new();
        var routes = new List<string?>();
        var grouped = false;
        using var http = new HttpClient(new ReplyWire(async (r, ct) =>
        {
            var route = Routes.NameOf(r.RequestUri);
            lock (routes)
                routes.Add(route);
            if (route == DropboxProtocol.UploadSessionFinishBatch)
            {
                Check.Require(slot.Files.Count(f => f.Done == bytes.Length) == 2,
                    "Staged files lost their measured bytes");
                Check.Require(slot.Operation is { Kind: PairActivityKind.FinishUpload,
                    WritePath: null, Reason: null, ItemCount: 2, BytesTotal: null }
                    && slot.BytesDone == null, "Grouped commit claimed a single file or cause");
                using var args = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
                return await Json(JsonSerializer.Serialize(new
                {
                    entries = args.RootElement.GetProperty("entries").EnumerateArray().Select(a =>
                        Metadata(a.GetProperty("commit"), "success"))
                }));
            }
            if (route == DropboxProtocol.UploadSessionStart && !grouped)
                Check.Require(slot.Operation is { Kind: PairActivityKind.Upload, ReadPath: "Source",
                    WritePath: "Target", BytesTotal: 3 }
                    && slot.Operation.Reason == Text.Get(TextKey.ReasonUpdateRemote)
                    && slot.BytesDone == 0,
                    "One upload must report its endpoints before the first byte");
            var payload = await r.Content!.ReadAsByteArrayAsync(ct);
            Check.Require(payload.SequenceEqual(route == DropboxProtocol.UploadSessionStart ? bytes
                : []), "source bytes");
            if (route == DropboxProtocol.UploadSessionStart)
                return await Json("""{"session_id":"s"}""");
            Check.Require(slot.Files.Single().Done == bytes.Length, "One body's progress missing");
            Check.Require(slot.Operation is { Kind: PairActivityKind.FinishUpload,
                ReadPath: "Source", WritePath: "Target", BytesTotal: 3 } && slot.BytesDone == 3,
                "Sending the request body is not verified completion");
            var arg = JsonSerializer.Deserialize<JsonElement>(
                r.Headers.GetValues(DropboxProtocol.ArgHeader).Single()).GetProperty("commit");
            Check.Require(arg.GetProperty("mode").GetProperty("update").GetString() == "seen"
                && arg.GetProperty("client_modified").GetString() == "1970-01-01T00:00:00Z",
                "observed revision/mtime");
            return await Json(JsonSerializer.Serialize(Metadata(arg, "file")));
        }));
        Dictionary<string, object> Metadata(JsonElement arg, string tag) =>
            new() { { ".tag", tag }, { "id", "f" }, { "rev", "new" }, { "size", bytes.Length },
            { "client_modified", "1970-01-01T00:00:00Z" }, { "content_hash", digest },
            { "path_display", arg.GetProperty("path").GetString()! } };
        var p = Provider(http);
        UploadItem Item(string path) =>
            new(new MemoryStream(bytes), path, "seen",
            new(false, 1, bytes.Length, DateTime.UnixEpoch.Ticks), "Source", "Target", new());
        var one = await p.UploadAsync([Item("/A")], default);
        slot.Files.Single().Dispose();
        var beforeBatch = await RateLimitChecks.Capacity(p);
        grouped = true;
        var many = await p.UploadAsync([Item("/A"), Item("/B")], default);
        foreach (var file in slot.Files)
            file.Dispose();
        Check.Require(await RateLimitChecks.Capacity(p) > beforeBatch,
            "Staged uploads did not grow transfer capacity");
        Check.Require(slot.Operation == null && slot.BytesDone == null,
            "Completed upload leaked a file");
        var changed = await p.UploadAsync([Item("/C") with { Content = new MemoryStream() }],
            default);
        Check.Require(slot.Files.Length == 0, "Invalid source appeared in progress");
        Check.Require(one is [{ Outcome: Outcome.Done }]
            && many is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Done }]
            && changed is [{ Outcome: Outcome.Permanent }] &&
            routes.SequenceEqual(new[] { "files/upload_session/start",
                "files/upload_session/finish", "files/upload_session/start",
                "files/upload_session/start", "files/upload_session/finish_batch_v2" }),
                "upload grouping, digest, or source error");
        // A source the device reports changed at its end fails only its own entry and keeps the
        // local cause for the engine.
        var edited = new LocalReadStream(new MemoryStream(bytes), () =>
            throw new ChangedUnderneathException("B"));
        var mixed = await p.UploadAsync(
            [Item("/A"), Item("/B") with { Content = edited }, Item("/C")], default);
        Check.Require(mixed is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Permanent },
            { Outcome: Outcome.Done }] && edited.Failure is ChangedUnderneathException,
            "A source changed at its end failed the other entry or lost its local cause");
        await RefusedSingle();
        await FolderDuringUpload();
        await CommitBehindTransfers();
        await EmptyFiles();
        await SeveralPieces();
        await BrokenPart();
        await BrokenBesideReady();
        await LostPart();
        await ReleasedBetweenParts();
        await JoinedUploadChecks.Run();
    }
}
