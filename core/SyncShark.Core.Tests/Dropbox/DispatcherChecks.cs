using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
namespace SyncShark.Core.Tests.Dropbox;

internal static class DispatcherChecks
{
    public static async Task Run()
    {
        await AccountFilesChecks.Run();
        var calls = new List<string?>();
        using var http = new HttpClient(new ReplyWire(async (r, ct) =>
        {
            var route = Routes.NameOf(r.RequestUri);
            calls.Add(route);
            using var doc = JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
            var arg = doc.RootElement;
            if (route == DropboxProtocol.DeleteBatch)
            {
                var rows = arg.GetProperty("entries");
                Check.Require(rows[0].GetProperty("parent_rev").GetString() == "r"
                    && !rows[1].TryGetProperty("parent_rev", out _), "delete preconditions");
                return await Json("""{".tag":"async_job_id","async_job_id":"job"}""");
            }
            if (route == DropboxProtocol.DeleteBatchCheck)
                return await Json("""{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/File"}},{".tag":"failure","failure":{".tag":"no_write_permission"}}]}""");
            Check.Require(route == DropboxProtocol.Move, "unexpected move route");
            var dest = arg.GetProperty("to_path").GetString();
            if (calls.Count(route => route == DropboxProtocol.Move) == 1)
                Check.Require(dest == "/File.fixture-hop", "case rename ignored composed suffix");
            return await Json(JsonSerializer.Serialize(new
            {
                metadata = new Dictionary<string, string> { { ".tag", "folder" }, { "id", "f" },
                    { "path_display", dest! } }
            }));
        }));
        var settings = SettingsParser.Load() with
        {
            CaseRenameSuffix = ".fixture-hop"
        };
        var scope = new DropboxApi(http, TimeProvider.System, settings,
            new Loop.RepairChecks.Log());
        var p = new DropboxProvider(scope, new Dispatcher(scope));
        var deletes = await p.DeleteAsync([new("/File", "r"), new("/Folder", null)], default);
        var moved = await p.MoveAsync([new("/File", "/file")], default);
        Check.Require(deletes is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Permanent }]
            && moved is [{ Outcome: Outcome.Done }] &&
            calls.SequenceEqual(new[] { DropboxProtocol.DeleteBatch,
                DropboxProtocol.DeleteBatchCheck, DropboxProtocol.Move, DropboxProtocol.Move }),
                "batch order, async job or case hop");
        await ConfirmFollowsWaits();
        await SplitTooManyFiles();
        await SlowDownKeepsTheJob();
        await UnclearOutcomes();
    }
    // Dropbox has accepted the job when it asks to slow down: one pause, then the same job is asked
    // about again, whichever of the two limits the refusal names. The change is sent, so the wait is
    // one to read.
    private static async Task SlowDownKeepsTheJob()
    {
        var wrong = new List<string>();
        foreach (var reason in new[] { DropboxProtocol.TooManyRequests,
            DropboxProtocol.TooManyWriteOperations })
        {
            var clock = new FakeTimeProvider();
            var calls = new List<(string? Route, DateTimeOffset At)>();
            var jobs = new List<string?>();
            var lines = new List<string>();
            using var http = new HttpClient(new ReplyWire(async (request, ct) =>
            {
                var route = Routes.NameOf(request.RequestUri);
                calls.Add((route, clock.GetUtcNow()));
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (route == DropboxProtocol.DeleteBatch)
                    return await Json("{\".tag\":\"async_job_id\",\"async_job_id\":\"job\"}");
                jobs.Add(body.RootElement.GetProperty("async_job_id").GetString());
                return jobs.Count switch
                {
                    1 => SlowDown(reason),
                    2 => await Json("{\".tag\":\"in_progress\"}"),
                    _ => await Json("{\".tag\":\"complete\",\"entries\":[" +
                        "{\".tag\":\"success\",\"metadata\":{\"path_display\":\"/A\"}}," +
                        "{\".tag\":\"failure\",\"failure\":{\".tag\":\"no_write_permission\"}}]}")
                };
            }));
            var api = new DropboxApi(http, clock, SettingsParser.Load(),
                new Loop.RepairChecks.Log(lines.Add));
            var slot = PairActivitySlot.Current.Value = new();
            var deleting = new DropboxProvider(api, new Dispatcher(api))
                .DeleteAsync([new("/A", "r"), new("/B", "r")], default);
            Check.Require(!deleting.IsCompleted && calls.Count == 2,
                $"The check of a job did not pause after {reason}: {calls.Count} calls");
            if (slot.Wait != new PairActivityInfo(PairActivityKind.WaitForDropbox,
                RetryAtUtc: clock.GetUtcNow() + Named))
                wrong.Add($"{reason}: {slot.Wait}");
            Check.Require(clock.AdvanceToNextTimer(), "Missing pause");
            var results = await Arrived("the end of the job", deleting);
            Check.Require(results is [{ Outcome: Outcome.Done }, { Outcome: Outcome.Permanent,
                Error: nameof(TextKey.FailDropboxNoPermission) }], "A result was lost or changed");
            Check.Require(calls.Select(call => call.Route).SequenceEqual([
                DropboxProtocol.DeleteBatch, DropboxProtocol.DeleteBatchCheck,
                DropboxProtocol.DeleteBatchCheck, DropboxProtocol.DeleteBatchCheck])
                && jobs.All(job => job == "job"), "The job was sent again or another was asked about");
            Check.Require(calls[2].At - calls[1].At == Named && calls[3].At == calls[2].At
                && !clock.AdvanceToNextTimer(), "The pause was not the one Dropbox named, once");
            Check.Require(lines.Count(line => line.StartsWith("Wait\t", StringComparison.Ordinal))
                == 1 && lines.Count == 1, "Unexpected log lines: " + string.Join("|", lines));
        }
        Check.Require(wrong.Count == 0, "The question is told as: " + string.Join("|", wrong));
    }
    internal static readonly TimeSpan Named = TimeSpan.FromSeconds(7);
    internal static HttpResponseMessage SlowDown(string reason) =>
        new(System.Net.HttpStatusCode.TooManyRequests)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { error_summary = reason + "/",
                error = new Dictionary<string, object> { ["reason"] =
                    new Dictionary<string, string> { [".tag"] = reason } } })),
            Headers = { RetryAfter = new(Named) }
        };

    // One line for a job whose outcome is unclear, with its step and answer and without a name.
    private static async Task UnclearOutcomes()
    {
        const string accepted = "{\".tag\":\"async_job_id\",\"async_job_id\":\"job\"}";
        const string text = "{\"error_summary\":\"/Private/Name\"}";
        static HttpResponseMessage Status(int status, string body) =>
            new((System.Net.HttpStatusCode)status) { Content = new StringContent(body) };
        foreach (var (step, answer, submit, check) in new (string, string,
            Func<HttpResponseMessage>, Func<HttpResponseMessage>?)[] {
            (DropboxProtocol.DeleteBatch, "503", () => Status(503, text), null),
            (DropboxProtocol.DeleteBatch, nameof(HttpRequestException),
                () => throw new HttpRequestException("/Private/Name"), null),
            (DropboxProtocol.DeleteBatch, "200/complete",
                () => Status(200, "{\".tag\":\"complete\",\"entries\":[]}"), null),
            (DropboxProtocol.DeleteBatchCheck, "500", () => Status(200, accepted),
                () => Status(500, text)),
            (DropboxProtocol.DeleteBatchCheck, "409/internal_error", () => Status(200, accepted),
                () => Status(409, "{\"error\":{\".tag\":\"internal_error\"}}")),
            (DropboxProtocol.DeleteBatchCheck, "200/failed/too_many_write_operations",
                () => Status(200, accepted), () => Status(200,
                "{\".tag\":\"failed\",\"failed\":{\".tag\":\"too_many_write_operations\"}}")) })
        {
            var lines = new List<string>();
            using var http = new HttpClient(new ReplyWire((request, _) => Task.FromResult(
                Routes.NameOf(request.RequestUri) == DropboxProtocol.DeleteBatch
                    ? submit() : check!())));
            var api = new DropboxApi(http, TimeProvider.System, SettingsParser.Load(),
                new Loop.RepairChecks.Log(lines.Add));
            var results = await new DropboxProvider(api, new Dispatcher(api)).DeleteAsync(
                [new("/Private/Name", "r"), new("/Private/Other", "r")], default);
            Check.Require(results is [{ Outcome: Outcome.Lost }, { Outcome: Outcome.Lost }]
                && lines.SequenceEqual([LogLine.Of("Stage", step, "", answer, "Lost")]),
                $"Wrong line for an unclear {step}, {answer}: " + string.Join("|", lines));
        }
        // A reply that names no job leaves nothing to check, so the line names the call itself.
        var raw = new List<string>();
        using var wire = new HttpClient(new ReplyWire((_, _) =>
            Json("""{".tag":"async_job_id"}""")));
        var scope = new DropboxApi(wire, TimeProvider.System, SettingsParser.Load(),
            new Loop.RepairChecks.Log(raw.Add));
        var unnamed = await new DropboxProvider(scope, new Dispatcher(scope)).CallRouteAsync(
            DropboxProtocol.DeleteBatch, """{"entries":[]}""", null, 0, null, default);
        Check.Require(unnamed.Outcome == Outcome.Lost && raw.SequenceEqual([LogLine.Of("Stage",
            DropboxProtocol.DeleteBatch, "", "200/async_job_id", "Lost")]),
            "Wrong line for a job without a number: " + string.Join("|", raw));
    }
    // Dropbox refuses a whole batch that holds too many files: each half is sent again, and only a
    // lone item keeps the refusal.
    private static async Task SplitTooManyFiles()
    {
        var sizes = new List<int>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var batch = Routes.NameOf(request.RequestUri) == DropboxProtocol.MoveBatch;
            JsonElement[] rows = batch ? [.. body.RootElement.GetProperty("entries")
                .EnumerateArray()] : [body.RootElement];
            sizes.Add(rows.Length);
            var targets = rows.Select(row => row.GetProperty("to_path").GetString()!).ToArray();
            if (targets.Contains("/To/Large"))
                return new(System.Net.HttpStatusCode.Conflict)
                {
                    Content =
                        new StringContent("""{"error_summary":"too_many_files/","error":{".tag":"too_many_files"}}""")
                };
            object Moved(string path) => new Dictionary<string, string> { [".tag"] = "folder",
                ["id"] = "id:" + path, ["path_display"] = path };
            return await Json(batch ? JsonSerializer.Serialize(new Dictionary<string, object>
            {
                [".tag"] = "complete",
                ["entries"] = targets.Select(path =>
                    new Dictionary<string, object> { [".tag"] = "success",
                    ["success"] = Moved(path) })
            }) :
                JsonSerializer.Serialize(new
                {
                    metadata = Moved(targets[0])
                }));
        }));
        var moved = await Provider(http).MoveAsync(
            [new("/A", "/To/A"), new("/B", "/To/B"), new("/Large", "/To/Large"),
            new("/C", "/To/C")], default);
        Check.Require(moved.Select(r => r.Outcome)
            .SequenceEqual([Outcome.Done, Outcome.Done, Outcome.Permanent, Outcome.Done]) &&
            moved[2].Error == nameof(TextKey.FailDropboxTooManyFiles)
                && sizes.SequenceEqual([4, 2, 2, 1, 1]),
            "A batch with too many files was not halved in order, or lost a result");
    }
    // The confirm answers for the moment of the send: it runs after another commit and a provider
    // pause, not before them.
    private static async Task ConfirmFollowsWaits()
    {
        var clock = new FakeTimeProvider();
        int sent = 0;
        // The other commit, which a delete waits for: still under way, or asked to slow down.
        Task<HttpResponseMessage> other = null!;
        using var http = new HttpClient(new ReplyWire((r, _) =>
        {
            if (Routes.NameOf(r.RequestUri) == DropboxProtocol.CreateFolder)
                return other;
            Check.Require(Routes.NameOf(r.RequestUri) == DropboxProtocol.Delete,
                "unexpected confirm route");
            sent++;
            return Json("""{"metadata":{"id":"id:f","path_display":"/Folder"}}""");
        }));
        var provider = Provider(BoundApi(http, clock));
        async Task<Outcome> Delete(bool commit, Func<bool> atPlace, Action whileWaiting)
        {
            var held = new TaskCompletionSource<HttpResponseMessage>();
            other = commit ? held.Task
                : Task.FromResult(SlowDown(DropboxProtocol.TooManyWriteOperations));
            var holder = provider.CreateFoldersAsync(["/File"], default);
            var before = sent;
            var waiting = provider.DeleteAsync(
                [new("/Folder", null, "id:f", _ => Task.FromResult(atPlace()))], default);
            Check.Require(!waiting.IsCompleted && sent == before, "delete did not wait");
            whileWaiting();
            if (commit)
                held.SetResult(await Json(FolderReply));
            else
                Check.Require(clock.AdvanceToNextTimer(), "missing delete pause");
            await Arrived("the other commit", holder);
            return (await Arrived("the delete behind it", waiting)).Single().Outcome;
        }
        foreach (var commit in new[] { true, false })
        {
            var moved = false;
            sent = 0;
            Check.Require(await Delete(commit, () => !moved, () => moved = true) == Outcome.Changed
                && sent == 0, "a folder moved during the wait was deleted");
            Check.Require(await Delete(commit, () => true, () => { }) == Outcome.Done && sent == 1,
                "a confirmed folder was not deleted once");
        }
        Task<bool> Yes(CancellationToken _) => Task.FromResult(true);
        bool together = false;
        try
        {
            await provider.DeleteAsync([new("/Folder", null, "id:f", Yes),
                new("/Other", null, "id:o", _ => Task.FromResult(true))], default);
        }
        catch (InvalidOperationException)
        {
            together = true;
        }
        Check.Require(together && sent == 1, "different confirmations were sent together");
        int asked = 0;
        Task<bool> Stop(CancellationToken _) { asked++; return Task.FromResult(false); }
        var refused = await provider.DeleteAsync([new("/A", "a", Confirm: Stop), new("/B", "b", Confirm: Stop)], default);
        Check.Require(asked == 1 && sent == 1 && refused is [{ Outcome: Outcome.Changed }, { Outcome: Outcome.Changed }],
            "One refusal did not stop both files");
        using var stop = new CancellationTokenSource();
        var cancelled = await provider.DeleteAsync(
            [new("/Folder", null, "id:f", token =>
            { stop.Cancel(); return Task.FromCanceled<bool>(token); })], stop.Token);
        Check.Require(cancelled.Single() == WriteResult.Cancelled && sent == 1,
            "a delete cancelled during its confirm was sent or reported as lost");
        other = Json(FolderReply);
        Check.Require((await Arrived("the next commit", provider.CreateFoldersAsync(["/File"],
            default))).Single().Outcome == Outcome.Done,
            "a failed confirm kept the commit slot");
    }
}
