using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A stand-in for Dropbox behind the real client: one synced folder, an account in one space, and a script for the other routes.</summary>
internal sealed class DropboxPairWire : IAsyncDisposable
{
    internal const string Moved = """{"error_summary":"invalid_root/..","error":{".tag":"invalid_root","invalid_root":{".tag":"team","root_namespace_id":"other","home_namespace_id":"home"}}}""";
    internal readonly ConcurrentQueue<string> Calls = [], Lines = [];
    internal readonly Convergence.PcUser Pc = new();
    internal readonly FakeTimeProvider Clock = new();
    internal readonly HttpClient Http;
    private readonly ILog log;
    /// <summary>The account's root namespace; a request bound to another one is refused as Dropbox refuses it.</summary>
    internal volatile string Space = "space";
    /// <summary>Answers a route before the usual replies do; null leaves it to them.</summary>
    internal Func<string, Task<HttpResponseMessage>?> Script = _ => null;
    /// <summary>One release lets one longpoll report a change.</summary>
    internal readonly SemaphoreSlim Changes = new(0);
    internal PairDef Pair { get; private set; } = null!;
    internal Db Db { get; private set; } = null!;

    internal DropboxPairWire() => (log, Http) = (new RepairChecks.Log(Lines.Enqueue), new(new DropboxProviderChecks.ReplyWire(Answer)));
    internal static Task<HttpResponseMessage> Reply(HttpStatusCode status, string body) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });

    private async Task<HttpResponseMessage> Answer(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri == Routes.Endpoint("oauth2/token")) return await DropboxProviderChecks.Json("""{"access_token":"fixture-access"}""");
        var route = Routes.NameOf(request.RequestUri)!;
        Calls.Enqueue(route);
        if (route == DropboxProtocol.GetCurrentAccount)
            return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new { account_id = "fixture", root_info = new { root_namespace_id = Space, home_namespace_id = "home" } }));
        if (route == DropboxProtocol.ListFolderLongpoll)
        {
            await Changes.WaitAsync(ct);
            return await DropboxProviderChecks.Json("""{"changes":true}""");
        }
        using var root = JsonDocument.Parse(request.Headers.GetValues(DropboxProtocol.PathRootHeader).Single());
        if (root.RootElement.GetProperty("root").GetString() != Space) return await Reply(HttpStatusCode.UnprocessableEntity, Moved);
        return await (Script(route)?.WaitAsync(ct) ?? route switch {
            DropboxProtocol.GetMetadata => Metadata(request, ct),
            DropboxProtocol.ListFolderContinue => DropboxProviderChecks.Json("""{"entries":[],"cursor":"next","has_more":false}"""),
            _ => throw new InvalidOperationException(route) });
    }

    private static async Task<HttpResponseMessage> Metadata(HttpRequestMessage request, CancellationToken ct)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var path = body.RootElement.GetProperty("path").GetString()!;
        return await DropboxProviderChecks.Json(JsonSerializer.Serialize(new Dictionary<string, string> { [".tag"] = "folder", ["id"] = "id:" + PathNames.Name(path), ["path_display"] = path }));
    }

    /// <summary>Saves a pair of that folder with its cursors: the items were synced and then deleted on the PC, or are new Dropbox files.</summary>
    internal async Task Synced(bool deleted, bool folder = false)
    {
        var root = Directory.CreateDirectory(Pc.At("pair")).FullName;
        var (ids, _) = await SyncShark.Host.Host.ReadRootsAsync(Convergence.PcUser.Device(), root, "/Parent", Provider(Space), default);
        Pair = new("pair", "Pair", root, "/Parent", DropboxProtocol.ProviderId, "account", new([], []), ids, null);
        Db = await Db.OpenAsync(Pc.At("wire.db"), default, Clock);
        await Db.Pairs.AddAsync(Pair, default);
        await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, Db.Observed, log);
        var local = new LocalFacts(folder, 7, 1, DateTimeOffset.UnixEpoch.Ticks);
        foreach (var name in folder ? ["a"] : new[] { "a", "b" })
        {
            var remote = folder ? new RemoteFacts(true, "id:" + name, null, null, 0, 0) : new RemoteFacts(false, "id:" + name, "rev" + name, new string('0', 64), 1, 0);
            await Db.Observed.ApplyRemoteAsync(Pair.Id, [new(name, remote)], "saved", default);
            if (!deleted) continue;
            await Db.Observed.ApplyLocalAsync(Pair.Id, [new(name, local)], null, default);
            await Db.Base.RecordAsync(Pair.Id, [new(Row(name)!, RecordKind.Synced, local, remote, null, null, 0)], default);
            await Db.Observed.ApplyLocalAsync(Pair.Id, [new(name, null)], null, default);
        }
        await Db.Observed.ApplyLocalAsync(Pair.Id, [], volume.Head(), default);
    }

    internal ItemRow? Row(string name) => Db.Pairs.Find(Pair.Id, PathNames.Key(name));

    internal DropboxProvider Provider(string space)
    {
        var api = DropboxProviderChecks.BoundApi(Http, Clock).CreateAccountScope(log, null, space);
        return new(api, new Dispatcher(api));
    }

    /// <summary>Runs the pair's loop on an account bound to the space until the condition holds, or until the loop ends by itself.</summary>
    internal async Task Session(string space, Func<PairLoop, bool>? until = null)
    {
        await using var volume = new VolumeFeed(Path.GetPathRoot(Pair.LocalRoot)!, Db.Observed, log);
        using var stop = new CancellationTokenSource(Check.HangLimit); using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var provider = Provider(space); var pump = volume.RunAsync(stop.Token);
        var loop = new PairLoop(Pair, Db, volume, Convergence.PcUser.Device(), _ => new((provider, provider)), SettingsParser.Load(), log, Clock);
        var running = loop.RunAsync(ended.Token);
        try
        {
            while (!running.IsCompleted && until?.Invoke(loop) != true && !stop.IsCancellationRequested) await Task.Yield();
            Check.Require(!stop.IsCancellationRequested, "The pair did not stop: " + string.Join(",", Calls));
            await ended.CancelAsync();
            try { await running.WaitAsync(Check.HangLimit); } catch (OperationCanceledException) when (until != null) { }
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(running, pump).WaitAsync(Check.HangLimit); } catch (OperationCanceledException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Db != null) await Db.DisposeAsync();
        Http.Dispose(); Pc.Dispose();
    }
}
