using System.Net;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Host;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Dropbox;

/// <summary>Ten items are moved into three folders, and the question about the second folder ends in different ways.</summary>
internal static class MoveTargetsCheck
{
    private const string Second = "id:second";
    private static readonly string[] Targets =
        [.. Enumerable.Repeat("id:first", 4), .. Enumerable.Repeat(Second, 3), .. Enumerable.Repeat("id:third", 3)];

    private static Task<HttpResponseMessage> Reply(object body) => Json(JsonSerializer.Serialize(body));

    private static Dictionary<string, object> Tagged(string tag, params (string Name, object Value)[] values)
    {
        var reply = new Dictionary<string, object> { [".tag"] = tag };
        foreach (var (name, value) in values) reply[name] = value;
        return reply;
    }

    public static async Task Run()
    {
        var calls = new List<string>();
        Func<HttpResponseMessage> second = null!;
        using var http = new HttpClient(new ReplyWire(async (request, ct) =>
        {
            var route = Routes.NameOf(request.RequestUri)!;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            if (route == DropboxProtocol.GetMetadata)
            {
                var id = body.RootElement.GetProperty("path").GetString()!;
                calls.Add("ask " + id);
                if (id == Second) return second();
                return await Reply(Tagged("folder", ("id", id), ("path_display", "/" + id[3..])));
            }
            Check.Require(route == DropboxProtocol.MoveBatch, "Unexpected call " + route);
            var entries = body.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            calls.Add("move " + entries.Length);
            return await Reply(Tagged("complete", ("entries", entries.Select(entry => Tagged("success",
                ("success", Tagged("folder", ("id", entry.GetProperty("from_path").GetString()!),
                    ("path_display", entry.GetProperty("to_path").GetString()!)))))
                .ToArray())));
        }));
        var (fixture, _, api, _, account) = await HostContractChecks.OverWire(http);
        await using var host = fixture;
        var move = new ItemMove(account, [.. Targets.Select((target, i) =>
            new MoveEntry(new("item" + i, "id:item" + i), new(target[3..], target), "item" + i))]);
        var failures = new List<string>();
        async Task Case(string name, Func<HttpResponseMessage> answer, string[] sent,
            string secondStatus, string? reason, string thirdStatus, CancellationToken ct = default)
        {
            calls.Clear();
            second = answer;
            var rows = new List<ItemOutcome>();
            var ended = "";
            try
            {
                ended = (await api.Call("item.move", move, ct, row =>
                {
                    rows.Add(row.Deserialize<ItemOutcome>(ApiWire.Json)!);
                    return Task.CompletedTask;
                })).Status;
            }
            catch (Exception error) { ended = error.GetType().Name; }
            var expected = Targets.Select((target, i) => target == Second
                ? $"item{i} {secondStatus} {reason}" : target == "id:third"
                ? $"item{i} {thirdStatus} " : $"item{i} {ApiResult.Ok} ");
            var shown = rows.Select(row => $"{row.Path} {row.Status} {row.Reason}").ToArray();
            if (ended != ApiResult.Partial || !calls.SequenceEqual(sent) || !shown.SequenceEqual(expected))
                failures.Add($"{name}: {ended}; {calls.Count} calls: {string.Join(", ", calls)}; "
                    + $"{shown.Length} answers: {string.Join(" | ", shown)}");
        }
        string[] all = ["ask id:first", "move 4", "ask id:second", "ask id:third", "move 3"];
        var failed = Text.Get(TextKey.RequestFailed);
        await Case("refused", () => new(HttpStatusCode.BadRequest) { Content = new StringContent("no") },
            all, ApiResult.Failed, failed, ApiResult.Ok);
        // A sentence that our code wrote reaches the user as it is.
        await Case("own reason", () => throw new IOException("own reason"),
            all, ApiResult.Failed, "own reason", ApiResult.Ok);
        using var stop = new CancellationTokenSource();
        await Case("cancelled", () => { stop.Cancel(); throw new OperationCanceledException(stop.Token); },
            all[..3], ApiResult.Cancelled, null, ApiResult.Cancelled, stop.Token);
        calls.Clear();
        second = () => throw new OutOfMemoryException();
        Exception? thrown = null;
        try { await api.Call("item.move", move, default, _ => Task.CompletedTask); }
        catch (Exception error) { thrown = error; }
        if (thrown is not OutOfMemoryException || !calls.SequenceEqual(all[..3]))
            failures.Add($"out of memory: {thrown?.GetType().Name}, {string.Join(", ", calls)}");
        Check.Require(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }
}
