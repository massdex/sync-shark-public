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
        internal int Asked;
        public override int Read(byte[] buffer, int offset, int count)
        {
            Asked = Math.Max(Asked, count);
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
        foreach (var (name, start, reason, outcome) in new[] {
            ("long detail", "{\"error_summary\":\"path_lookup/not_found/..\"," + Error + ",\"detail\":\"",
                "path_lookup/not_found/..", Outcome.Changed),
            ("long reason", "{" + Error + ",\"error_summary\":\"",
                "xxx; Truncated", Outcome.Changed) })
        {
            var answer = new LongAnswer(start, "\"}");
            using var http = new HttpClient(new ReplyWire((_, _) =>
                Refuse(HttpStatusCode.Conflict, "application/json", answer)));
            var lines = new List<string>();
            var refused = await Account(http, new Loop.RepairChecks.Log(lines.Add))
                .DeleteAsync([new("/Parent/Child", "rev")], default);
            if (refused is not [{ } result] || result.Outcome != outcome)
                failures.Add(name + ": the refusal lost its meaning");
            if (lines.Count(line => RunEvent.Parse(line).Detail.EndsWith(reason,
                StringComparison.Ordinal)) != 1)
                failures.Add(name + ": the log does not name the reason, or not that it is cut");
            Bounded(name, answer);
        }
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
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

    private const string NoSpace =
        "\"error\":{\".tag\":\"path\",\"reason\":{\".tag\":\"insufficient_space\"}}";
    private const string BusyFolder =
        "\"error\":{\"retry_after\":7,\"reason\":{\".tag\":\"too_many_write_operations\"}}";

    // What a refusal means does not depend on its length or on the order of its fields.
    internal static async Task LateMeaning()
    {
        var limit = SettingsParser.Load().LogReadBufferBytes;
        var failures = new List<string>();
        async Task<(string[] Details, TimeSpan? Wait)> Refused(string name, string start, string end, TextKey key,
            HttpStatusCode status = HttpStatusCode.Conflict)
        {
            var answer = new LongAnswer(start, end);
            using var http = new HttpClient(new ReplyWire((_, _) =>
                Refuse(status, "application/json", answer)));
            var lines = new List<string>();
            var refused = await Account(http, new Loop.RepairChecks.Log(lines.Add))
                .DeleteAsync([new("/Parent/Child", "rev")], default);
            if (refused is not [{ } result] || result.Error != key.ToString())
                failures.Add(name + ": the refusal lost its meaning: " + string.Join(" | ", refused));
            // No read asks for more than the log reads at a time, whatever the length of the answer.
            if (answer.Asked <= 0 || answer.Asked > limit + 1)
                failures.Add($"{name}: {answer.Asked} bytes asked for at once");
            return ([.. lines.Select(line => RunEvent.Parse(line).Detail)], refused[0].Wait);
        }
        const string Summary = "\"error_summary\":\"path/insufficient_space/..\",";
        var fields = string.Concat(Enumerable.Repeat("\"x\",", limit));
        foreach (var (name, start, end, reason) in new[] {
            ("long reason first", "{\"error_summary\":\"path/insufficient_space/",
                "\"," + NoSpace + "}", "xxx; Truncated"),
            ("long detail first", "{\"user_message\":{\"text\":\"",
                "\"}," + Summary + NoSpace + "}", "path/insufficient_space/.."),
            ("escapes in the detail", "{\"user_message\":{\"text\":\"a \\\" b \\\\",
                "\\\"x\\\\\"}," + Summary + NoSpace + "}", "path/insufficient_space/.."),
            ("many values first", "{\"list\":[" + fields + "\"",
                "\"]," + Summary + NoSpace + "}", "path/insufficient_space/.."),
            ("no end behind the error", "{\"user_message\":{\"text\":\"",
                "\"}," + Summary + NoSpace + ",", "path/insufficient_space/.."),
            ("long detail inside the error", "{" + Summary + "\"error\":{\"text\":\"",
                "\"," + NoSpace["\"error\":{".Length..] + "}", "path/insufficient_space/..") })
        {
            var (details, _) = await Refused(name, start, end, TextKey.FailDropboxNoSpace);
            if (details.Count(detail => detail.EndsWith(reason, StringComparison.Ordinal)
                && detail.Length <= limit + "; Truncated".Length) != 1)
                failures.Add(name + ": the log does not name the reason once, or keeps too much");
        }
        var busy = await Refused("busy folder", "{\"user_message\":{\"text\":\"",
            "\"}," + BusyFolder + "}", TextKey.WaitTooManyWrites, HttpStatusCode.TooManyRequests);
        if (busy.Wait != TimeSpan.FromSeconds(7))
            failures.Add("busy folder: the refusal lost its wait: " + busy.Wait);
        await Refused("busy folder named only by a long reason",
            "{\"error_summary\":\"too_many_write_operations/", "\"}",
            TextKey.WaitTooManyWrites, HttpStatusCode.TooManyRequests);
        // The first read can end behind any byte of the error.
        const string First = "{\"a\":\"", Next = "\",";
        for (int cut = 0; cut <= NoSpace.Length; cut++)
            await Refused("read cut at " + cut,
                First + new string('x', limit + 1 - First.Length - Next.Length - cut) + Next
                + NoSpace + ",\"b\":\"", "\"}", TextKey.FailDropboxNoSpace);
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
