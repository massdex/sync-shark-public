using System.Net;
using System.Text;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>What a refusal costs to read, and that the reason in it reaches the log.</summary>
internal static class DropboxRefusalChecks
{
    // An answer that begins as given and then goes on for much longer than any reason; it counts
    // what is taken from it. Its last bytes are the end given with it.
    private sealed class LongAnswer(string start, string end) : MemoryStream
    {
        private const int Size = 16 * 1024 * 1024;
        private readonly byte[] head = Encoding.UTF8.GetBytes(start);
        private readonly byte[] tail = Encoding.UTF8.GetBytes(end);
        internal int Taken;
        public override int Read(byte[] buffer, int offset, int count)
        {
            count = Math.Min(count, Size - Taken);
            for (int i = 0; i < count; i++, Taken++)
                buffer[offset + i] = Taken < head.Length ? head[Taken]
                    : Taken < Size - tail.Length ? (byte)'x' : tail[Taken - Size + tail.Length];
            return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var bytes = new byte[buffer.Length];
            int count = Read(bytes, 0, bytes.Length);
            bytes.AsMemory(0, count).CopyTo(buffer);
            return ValueTask.FromResult(count);
        }
        public override bool CanSeek => false;
    }

    private static DropboxProvider Account(HttpClient http, ILog log) =>
        Provider(BoundApi(http, new FakeTimeProvider())
            .CreateAccountScope(log, null, "one").WithFixedToken("fixture", "one"));

    private static Task<HttpResponseMessage> Refuse(HttpStatusCode status, string type,
        LongAnswer answer)
    {
        var content = new StreamContent(answer);
        content.Headers.ContentType = new(type);
        return Task.FromResult(new HttpResponseMessage(status) { Content = content });
    }

    private const string LongRequest =
        "{\"error_summary\":\"too_many_requests/..\",\"error\":{\"reason\":{\".tag\":\"too_many_requests\"}},\"user_message\":{\"text\":\"";

    internal static async Task LongRefusal()
    {
        var limit = SettingsParser.Load().LogReadBufferBytes;
        var failures = new List<string>();
        void Bounded(string name, LongAnswer answer)
        {
            // One byte behind the limit shows that the answer goes on.
            if (answer.Taken <= 0 || answer.Taken > limit + 1)
                failures.Add($"{name}: {answer.Taken} bytes read before the refusal took effect");
        }
        foreach (var (name, type, start, end) in new[] {
            ("page", "text/html", "<", ""),
            ("plain text", "text/plain", "", ""),
            ("valid JSON", "application/json", LongRequest, "\"}}"),
            ("JSON without its end", "application/json", LongRequest, "") })
        {
            var answer = new LongAnswer(start, end);
            int calls = 0;
            using var http = new HttpClient(new ReplyWire((_, _) =>
            {
                calls++;
                return Refuse(HttpStatusCode.TooManyRequests, type, answer);
            }));
            var account = Account(http, new Loop.RepairChecks.Log());
            var refused = await account.DeleteAsync([new("/Parent/Child", "rev")], default);
            if (refused is not [{ Outcome: Outcome.Transient }]
                || !await HeldBack(ct => account.ReadOneAsync("/Parent", ct)) || calls != 1)
                failures.Add(name + ": the refusal did not pause the account");
            Bounded(name, answer);
        }
        // The meaning and the reason of a long answer stay, and a reason that is cut says so.
        const string Error = "\"error\":{\".tag\":\"path_lookup\",\"path_lookup\":{\".tag\":\"not_found\"}}";
        const string NoSpace =
            "\"error\":{\".tag\":\"path\",\"reason\":{\".tag\":\"insufficient_space\"}}";
        const string First = "{\"a\":\"", Next = "\",";
        foreach (var (name, start, reason, outcome, key) in new[] {
            ("long detail", "{\"error_summary\":\"path_lookup/not_found/..\"," + Error + ",\"detail\":\"",
                "path_lookup/not_found/..", Outcome.Changed, TextKey.FailChanged),
            ("long reason", "{" + Error + ",\"error_summary\":\"",
                "xxx; Truncated", Outcome.Changed, TextKey.FailChanged),
            ("long detail inside the error", "{\"error_summary\":\"path/insufficient_space/..\",\"error\":{\".tag\":\"path\",\"path\":{\".tag\":\"insufficient_space\"},\"detail\":\"",
                "path/insufficient_space/..", Outcome.Permanent,
                TextKey.FailDropboxNoSpace),
            ("error up to the last byte read", First
                + new string('x', limit + 1 - First.Length - Next.Length - NoSpace.Length) + Next
                + NoSpace + ",\"b\":\"", "; Truncated", Outcome.Permanent,
                TextKey.FailDropboxNoSpace) })
        {
            var answer = new LongAnswer(start, "\"}");
            using var http = new HttpClient(new ReplyWire((_, _) =>
                Refuse(HttpStatusCode.Conflict, "application/json", answer)));
            var lines = new List<string>();
            var refused = await Account(http, new Loop.RepairChecks.Log(lines.Add))
                .DeleteAsync([new("/Parent/Child", "rev")], default);
            if (refused is not [{ } result] || result.Outcome != outcome
                || result.Error != key.ToString())
                failures.Add(name + ": the refusal lost its meaning");
            if (lines.Count(line => RunEvent.Parse(line).Detail.EndsWith(reason,
                StringComparison.Ordinal)) != 1)
                failures.Add(name + ": the log does not name the reason, or not that it is cut");
            Bounded(name, answer);
        }
        await LongErrors(Bounded, failures);
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // A long text inside the error hides neither a folder that is busy, nor a list that starts
    // anew, and the refusal of a staged part is not read to its end either.
    private static async Task LongErrors(Action<string, LongAnswer> bounded, List<string> failures)
    {
        const string Busy = "too_many_write_operations";
        foreach (var (name, start) in new[] {
            ("busy folder", "{\"error\":{\"reason\":{\".tag\":\"" + Busy + "\"},\"detail\":\""),
            ("busy folder in the summary", "{\"error_summary\":\"" + Busy
                + "/..\",\"error\":{\"retry_after\":7,\"detail\":\"") })
        {
            var answer = new LongAnswer(start, "\"}}");
            int calls = 0;
            using var http = new HttpClient(new ReplyWire((_, _) => ++calls == 1
                ? Refuse(HttpStatusCode.TooManyRequests, "application/json", answer)
                : Json(FolderReply)));
            var account = Account(http, new Loop.RepairChecks.Log());
            var refused = await account.DeleteAsync([new("/Parent/Child", "rev")], default);
            // Only writes wait for the busy folder: a read of the same account goes at once.
            if (refused is not [{ Error: nameof(TextKey.WaitTooManyWrites) }]
                || await HeldBack(ct => account.ReadOneAsync("/File", ct)) || calls != 2)
                failures.Add(name + ": the whole account was paused");
            bounded(name, answer);
        }
        var reset = new LongAnswer("{\"error\":{\".tag\":\"reset\",\"detail\":\"", "\"}}");
        using var feed = new HttpClient(new ReplyWire((_, _) =>
            Refuse(HttpStatusCode.Conflict, "application/json", reset)));
        try
        {
            await foreach (var _ in Account(feed, new Loop.RepairChecks.Log())
                .Changes("cursor", default)) { }
            failures.Add("reset: a refused list was accepted");
        }
        catch (ListingCursorResetException) { /* The list starts anew. */ }
        catch (HttpRequestException error)
        {
            failures.Add("reset: the refusal lost its meaning: " + error.Message);
        }
        bounded("reset", reset);
        var part = new LongAnswer("{\"error\":{\".tag\":\"other\",\"detail\":\"", "\"}}");
        using var staging = new HttpClient(new ReplyWire((_, _) =>
            Refuse(HttpStatusCode.Conflict, "application/json", part)));
        var sent = await Account(staging, new Loop.RepairChecks.Log()).UploadAsync([new(
            new MemoryStream([1]), "/A", null, new(false, 1, 1, DateTime.UnixEpoch.Ticks), "A", "A",
            new())], default);
        if (sent is not [{ Outcome: Outcome.Permanent }])
            failures.Add("staged part: the refusal lost its meaning");
        bounded("staged part", part);
    }

    // The look at the pair's folder, the feed and a download: Activity says in our words that it is
    // tried again, and the log keeps what Dropbox said.
    internal static async Task ReasonOfARefusedRead()
    {
        const string reason = "internal_error/..", status = "HTTP 500";
        var failures = new List<string>();
        foreach (var route in new[] { DropboxProtocol.GetMetadata,
            DropboxProtocol.ListFolderContinue, DropboxProtocol.Download })
        {
            await using var wire = new Loop.DropboxPairWire();
            await wire.Synced(deleted: false);
            wire.Script = asked => asked != route ? null : Loop.DropboxPairWire.Reply(
                HttpStatusCode.InternalServerError, """{"error_summary":"internal_error/.."}""");
            await wire.Session("space", _ => wire.Lines.Any(line => line.Contains(reason)));
            var lines = wire.Lines.Select(RunEvent.Parse).ToArray();
            var shown = lines.Where(line => ActivityMatch.Shown(ActivityFilter.AllActivity,
                line.Kind, false, false)).ToArray();
            if (shown.Any(line => line.Detail.Contains(reason) || line.Detail.Contains(status)))
                failures.Add(route + ": Activity shows the technical text of the refusal");
            if (!shown.Any(line => line.Detail == Text.Get(TextKey.WaitItemRetry)))
                failures.Add(route + ": Activity does not say that it is tried again");
            if (!lines.Any(line => line.Kind == RunEventKind.Stage && line.Detail.Contains(reason)
                && line.Detail.Contains(status)))
                failures.Add(route + ": the log does not name the status and the reason");
        }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    // Asks the projection behind the activity on Home and in the tray.
    private static bool InActivity(string line) => new ActivityHistory<RunLine>(current: true)
        .Project(new RunLine(0, "p", "log", DateTimeOffset.UnixEpoch, RunEvent.Parse(line)),
            ActivityFilter.AllActivity, (row, _) => row, [], row => row, out _) != null;

    internal static async Task ReasonOfARefusedWrite()
    {
        var failures = new List<string>();
        foreach (var (status, body, reason, outcome, key) in new[] {
            (HttpStatusCode.BadRequest, "request body: path: did not match pattern",
                "request body: path: did not match pattern", Outcome.Permanent,
                TextKey.DropboxRefused),
            (HttpStatusCode.BadRequest, "123", "123", Outcome.Permanent, TextKey.DropboxRefused),
            (HttpStatusCode.Conflict,
                """{"error_summary":"other/unlisted/..","error":{".tag":"other"}}""",
                "other/unlisted/..", Outcome.Permanent, TextKey.DropboxRefused),
            (HttpStatusCode.Conflict,
                """{"error_summary":"path/too_many_write_operations/..","error":{".tag":"path","reason":{".tag":"too_many_write_operations"}}}""",
                "path/too_many_write_operations/..", Outcome.Transient, TextKey.WaitTooManyWrites),
            (HttpStatusCode.InternalServerError, """{"error_summary":"internal_error/.."}""",
                "internal_error/..", Outcome.Lost, TextKey.FailDropboxOutcomeUnknown) })
        {
            var lines = new List<string>();
            using var http = new HttpClient(new ReplyWire((_, _) =>
                Task.FromResult(new HttpResponseMessage(status)
                {
                    Content = new StringContent(body)
                })));
            var account = Account(http, new Loop.RepairChecks.Log(lines.Add));
            var write = await account.DeleteAsync([new("/Parent/Child", "rev")], default);
            if (write is not [{ } result] || result.Outcome != outcome
                || result.Error != key.ToString())
                failures.Add(body + ": the outcome of the write changed");
            // An unclear outcome has one line of its step and answer, without Dropbox's text: that
            // can name a path.
            string[]? unclear = outcome == Outcome.Lost ? [LogLine.Of("Stage", DropboxProtocol.Delete,
                "", "500", nameof(Outcome.Lost))] : null;
            if (unclear == null ? lines.Count(line => line.Contains(reason)
                && line.Contains("/Parent/Child")) != 1 : !lines.SequenceEqual(unclear))
                failures.Add(body + ": the log does not name the reason once");
            if (lines.Any(InActivity))
                failures.Add(body + ": Activity shows the technical text of the refusal");
            lines.Clear();
            await account.CallRouteAsync(DropboxProtocol.Delete, "{}", null, 0, null, default);
            if (unclear == null ? lines.Count(line => line.Contains(reason)) != 1
                : !lines.SequenceEqual(unclear))
                failures.Add(body + ": the log does not name the reason of a raw write once");
            if (lines.Any(InActivity))
                failures.Add(body + ": Activity shows the technical text of a raw refusal");
            try
            {
                await account.ReadOneAsync("/Parent", default);
                failures.Add(body + ": a refused read was accepted");
            }
            catch (HttpRequestException error)
            {
                if (!error.Message.EndsWith(reason, StringComparison.Ordinal))
                    failures.Add(body + ": the read lost the reason: " + error.Message);
            }
        }
        // A pause keeps its one line, in our words.
        var pause = new List<string>();
        using var busy = new HttpClient(new ReplyWire((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("""{"error_summary":"too_many_write_operations/..","error":{"reason":{".tag":"too_many_write_operations"}}}""")
            })));
        await Account(busy, new Loop.RepairChecks.Log(pause.Add))
            .DeleteAsync([new("/Parent/Child", "rev")], default);
        if (pause is not [var only] || RunEvent.Parse(only) is not { Kind: RunEventKind.Wait } wait
            || wait.Detail != Text.Get(TextKey.WaitTooManyWrites) || !InActivity(only))
            failures.Add("the pause has not its one line, also in Activity: " + string.Join(" | ", pause));
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
