using System.Text.Json;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

internal static class DeletedHistoryChecks
{
    public static async Task Run()
    {
        var calls = new List<string?>();
        var held = new TaskCompletionSource<HttpResponseMessage>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri);
            if (route == DropboxProtocol.CreateFolder)
                return await held.Task;
            calls.Add(route);
            if (route == DropboxProtocol.ListRevisions)
                return await Json("""{"entries":[{"rev":"head"}],"is_deleted":false}""");
            var arg = JsonSerializer.Deserialize<JsonElement>(
                await request.Content!.ReadAsStringAsync(ct));
            Check.Require(route == DropboxProtocol.Restore
                && arg.GetProperty("rev").GetString() == "selected",
                "explicit restore lost selected revision");
            return await Json("""{"id":"id:file","path_display":"/File","rev":"restored","size":1,"client_modified":"2000-01-01T00:00:00Z"}""");
        }));
        var provider = Provider(http);
        var holder = provider.CreateFoldersAsync(["/File"], default);
        var deleted = provider.Restore("/File", null, default);
        var explicitVersion = provider.Restore("/File", "selected", default);
        Check.Require(calls.Count == 0 && !deleted.IsCompleted && !explicitVersion.IsCompleted,
            "restore bypassed the namespace gate");
        held.SetResult(await Json(FolderReply));
        await Arrived("the folder that held the namespace", holder);
        Check.Require(await Arrived("the refused restore", deleted) is { Outcome: Outcome.Permanent,
                Error: nameof(TextKey.FilesRestoreLive) }
            && (await Arrived("the chosen version", explicitVersion)).Outcome == Outcome.Done &&
            calls.Count == 2,
                "deleted restore overwrote a recreated file or explicit restore was refused");
        var root = CheckArguments.Parse(Environment.GetCommandLineArgs()[1..]).Root;
        var fixtures = Path.Combine(root, "core", "SyncShark.Core.Tests", "Dropbox", "Fixtures");
        await CheckRecording(fixtures, "deleted", "/Parent/Child/a.txt");
        await CheckRecording(fixtures, "moved", "/Parent/Child/b.txt");
        await PauseDuringHeadRead(false);
        await PauseDuringHeadRead(true);
        await UnusableAnswer();
    }

    // A restore or a new link whose success reply cannot be used has one line of its step and answer.
    private static async Task UnusableAnswer()
    {
        var lines = new List<string>();
        var reply = "{}";
        using var http = new HttpClient(new ReplyWire((request, _) => Json(
            Routes.NameOf(request.RequestUri) == DropboxProtocol.ListLinks
                ? """{"links":[],"has_more":false}""" : reply)));
        var provider = Provider(BoundApi(http, TimeProvider.System)
            .CreateAccountScope(new Loop.RepairChecks.Log(lines.Add), null, "one"));
        var restored = await provider.Restore("/File", "selected", default);
        var link = await provider.Link("/File", default);
        reply = """{"id":"id:file","path_display":"/Other","rev":"restored","size":1,"client_modified":"2000-01-01T00:00:00Z"}""";
        var elsewhere = await provider.Restore("/File", "selected", default);
        Check.Require(restored.Outcome == Outcome.Lost && link.Failure?.Outcome == Outcome.Lost
            && elsewhere.Outcome == Outcome.Lost && lines.SequenceEqual(new[] {
                (DropboxProtocol.Restore, nameof(InvalidDataException)),
                (DropboxProtocol.CreateLink, nameof(InvalidDataException)),
                (DropboxProtocol.Restore, "200") }.Select(line => LogLine.Of(LogLine.StageKind,
                    line.Item1, "", line.Item2, nameof(Outcome.Lost)))),
            "An unusable answer has not its one line: " + string.Join(" | ", lines));
    }

    // A's account pauses while its deleted-head read runs under the namespace gate.
    private static async Task PauseDuringHeadRead(bool liveOnReread)
    {
        var clock = new FakeTimeProvider();
        var start = clock.GetUtcNow();
        DropboxProvider provider = null!;
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int heads = 0, restores = 0;
        using var wire = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            switch (Routes.NameOf(request.RequestUri))
            {
                case DropboxProtocol.ListRevisions:
                    if (++heads == 1)
                    {
                        // Another call of the same account is asked to slow down meanwhile.
                        await provider.CallRouteAsync(DropboxProtocol.GetSpaceUsage, "null", null, 0,
                            null, ct);
                        reading.SetResult();
                    }
                    return await Json(heads == 2 && liveOnReread
                        ? """{"entries":[{"rev":"x"}],"is_deleted":false}"""
                        : """{"entries":[{"rev":"x"}],"is_deleted":true}""");
                case DropboxProtocol.GetSpaceUsage:
                    return DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
                case DropboxProtocol.Restore:
                    restores++;
                    Check.Require(JsonSerializer.Deserialize<JsonElement>(
                        await request.Content!.ReadAsStringAsync(ct)).GetProperty("rev")
                        .GetString() == "x", "restore lost the head revision");
                    return await Json("""{"id":"id:file","path_display":"/File","rev":"restored","size":1,"client_modified":"2000-01-01T00:00:00Z"}""");
                case DropboxProtocol.CreateFolder:
                    return await Json("""{"metadata":{".tag":"folder","id":"id:f","path_display":"/Folder"}}""");
                default:
                    throw new InvalidOperationException();
            }
        }));
        var a = BoundApi(wire, clock).CreateAccountScope(new Loop.RepairChecks.Log(), null, "one");
        var peer = Provider(a.CreateAccountScope(new Loop.RepairChecks.Log(), null, "one"));
        provider = Provider(a);
        var restore = provider.Restore("/File", null, default);
        await Check.Within("the read of the deleted head", ct => reading.Task.WaitAsync(ct));
        Check.Require((await Arrived("the other account's folder",
            peer.CreateFoldersAsync(["/Folder"], default))).Single().Outcome == Outcome.Done &&
            clock.GetUtcNow() == start && restores == 0 && !restore.IsCompleted,
                "unsent restore held the namespace through its account pause");
        Check.Require(clock.AdvanceToNextTimer(), "restore did not wait for its account pause");
        var result = await Arrived("the end of the restore", restore);
        Check.Require(heads == 2 && (liveOnReread ? result.Outcome == Outcome.Permanent
            && restores == 0 : result.Outcome == Outcome.Done && restores == 1),
            "restore after a pause did not re-read the deleted head");
    }

    private static async Task CheckRecording(string fixtures, string name, string oldPath)
    {
        var json = await File.ReadAllTextAsync(
            Path.Combine(fixtures, $"list-revisions-{name}.json"));
        var calls = 0;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            calls++;
            var arg = JsonSerializer.Deserialize<JsonElement>(
                await request.Content!.ReadAsStringAsync(ct));
            Check.Require(Routes.NameOf(request.RequestUri) == DropboxProtocol.ListRevisions &&
                arg.GetProperty("path").GetString() == oldPath
                    && arg.GetProperty("mode").GetString() == "path" &&
                arg.GetProperty("limit").GetInt32() == 1,
                    $"{name}: expected a path-mode history head");
            return await Json(json);
        }));

        // Both recordings describe absence at the old path, not the fate of the file's identity.
        var expected = new DeletionRecord(true,
            new DateTimeOffset(2000, 1, 1, 0, 0, 1, TimeSpan.Zero), new string('0', 64));
        var actual = await Provider(http).LastDeletionAsync(oldPath, default);
        Check.Require(calls == 1 && actual == expected,
            $"{name}: expected the recorded deletion flag, server time and retained hash");
    }
}
