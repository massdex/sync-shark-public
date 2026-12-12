using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DeletedHistoryChecks
{
    public static async Task Run()
    {
        var calls = new List<string?>();
        using var http = new HttpClient(new ReplyWire(async (request, ct) => {
            var route = Routes.NameOf(request.RequestUri); calls.Add(route);
            if (route == DropboxProtocol.ListRevisions) return await Json("""{"entries":[{"rev":"head"}],"is_deleted":false}""");
            var arg = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Check.Require(route == DropboxProtocol.Restore && arg.GetProperty("rev").GetString() == "selected", "explicit restore lost selected revision");
            return await Json("""{"id":"id:file","path_display":"/File","rev":"restored","size":1,"client_modified":"2000-01-01T00:00:00Z"}""");
        }));
        var api = BoundApi(http, TimeProvider.System); var provider = new DropboxProvider(api, new Dispatcher(api));
        var release = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = api.CommitAsync(_ => release.Task, default);
        var deleted = provider.Restore("/File", null, default);
        var explicitVersion = provider.Restore("/File", "selected", default);
        Check.Require(calls.Count == 0 && !deleted.IsCompleted && !explicitVersion.IsCompleted, "restore bypassed the namespace gate");
        release.SetResult(0); await holder;
        Check.Require((await deleted).Outcome == Outcome.Permanent && (await explicitVersion).Outcome == Outcome.Done &&
            calls.Count == 2, "deleted restore overwrote a recreated file or explicit restore was refused");
        var root = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root;
        var fixtures = Path.Combine(root, "core", "SyncShark.Core.Tests", "Dropbox", "Fixtures");
        await CheckRecording(fixtures, "deleted", "/Parent/Child/a.txt");
        await CheckRecording(fixtures, "moved", "/Parent/Child/b.txt");
        await PauseDuringHeadRead(false); await PauseDuringHeadRead(true);
    }

    // reviewer-1267 D1: A's account pauses while its deleted-head read runs under the namespace gate.
    private static async Task PauseDuringHeadRead(bool liveOnReread)
    {
        var clock = new TestDoubles.FakeTimeProvider(); var start = clock.GetUtcNow(); DropboxApi a = null!;
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); int heads = 0, restores = 0;
        using var wire = new HttpClient(new ReplyWire(async (request, ct) => {
            switch (Routes.NameOf(request.RequestUri)) {
                case DropboxProtocol.ListRevisions:
                    if (++heads == 1) { a.Limiter.Pause("one", false, TimeSpan.FromHours(1), 1); reading.SetResult(); } // a concurrent A 429
                    return await Json(heads == 2 && liveOnReread ? """{"entries":[{"rev":"x"}],"is_deleted":false}""" : """{"entries":[{"rev":"x"}],"is_deleted":true}""");
                case DropboxProtocol.Restore:
                    restores++;
                    Check.Require(JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct)).GetProperty("rev").GetString() == "x", "restore lost the head revision");
                    return await Json("""{"id":"id:file","path_display":"/File","rev":"restored","size":1,"client_modified":"2000-01-01T00:00:00Z"}""");
                case DropboxProtocol.CreateFolder: return await Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Folder"}}""");
                default: throw new InvalidOperationException();
            }
        }));
        a = BoundApi(wire, clock).CreateAccountScope(new Loop.RepairChecks.Log(), null, "one"); var b = a.CreateAccountScope(new Loop.RepairChecks.Log(), null, "one");
        var restore = new DropboxProvider(a, new Dispatcher(a)).Restore("/File", null, default);
        await reading.Task;
        Check.Require((await new DropboxProvider(b, new Dispatcher(b)).CreateFoldersAsync(["/Folder"], default).WaitAsync(TimeSpan.FromSeconds(5))).Single().Outcome == Outcome.Done &&
            clock.GetUtcNow() == start && restores == 0 && !restore.IsCompleted, "unsent restore held the namespace through its account pause");
        Check.Require(clock.AdvanceToNextTimer(), "restore did not wait for its account pause");
        var result = await restore.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Require(heads == 2 && (liveOnReread ? result.Outcome == Outcome.Permanent && restores == 0 : result.Outcome == Outcome.Done && restores == 1),
            "restore after a pause did not re-read the deleted head");
    }

    private static async Task CheckRecording(string fixtures, string name, string oldPath)
    {
        var json = await File.ReadAllTextAsync(Path.Combine(fixtures, $"list-revisions-{name}.json"));
        var calls = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) => {
            calls++;
            var arg = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Check.Require(Routes.NameOf(request.RequestUri) == DropboxProtocol.ListRevisions &&
                arg.GetProperty("path").GetString() == oldPath && arg.GetProperty("mode").GetString() == "path" &&
                arg.GetProperty("limit").GetInt32() == 1, $"{name}: expected a path-mode history head");
            return await Json(json);
        }));

        // Both recordings describe absence at the old path, not the fate of the file's identity.
        var expected = new DeletionRecord(true, new DateTimeOffset(2000, 1, 1, 0, 0, 1, TimeSpan.Zero), new string('0', 64));
        var actual = await Provider(http).LastDeletionAsync(oldPath, default);
        Check.Require(calls == 1 && actual == expected, $"{name}: expected the recorded deletion flag, server time and retained hash");
    }
}
