using System.Text.Json;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>An account that moved to another space stops its pair with one notice and no further request, until it is connected again.</summary>
internal static class AccountMovedCheck
{
    private const string Notice = "AccountMoved", Words = "Your Dropbox account has moved to another space. Reconnect it to go on syncing this folder pair.";
    // Another folder at the pair's path.
    private const string Another = """{".tag":"folder","id":"id:another","path_display":"/Parent"}""";

    internal static async Task Run()
    {
        await Stops(deleted: true, DropboxProtocol.ListFolderContinue);
        await Stops(deleted: true, DropboxProtocol.DeleteBatch);
        await Stops(deleted: true, DropboxProtocol.Delete, folder: true);
        await Stops(deleted: false, DropboxProtocol.Download);
        await WholeAccount();
    }

    // The account was not connected. It is connected again: the notice goes. It still is not: the notice stays, and nothing else is asked.
    internal static async Task ConnectedAgain()
    {
        await using var wire = new DropboxPairWire();
        await wire.Synced(deleted: true);
        const string missing = nameof(TextKey.AccountMissing);
        string? Problem() => wire.Db.Pairs.Find(wire.Pair.Id)!.LastError;
        await wire.Db.Pairs.SetPairErrorAsync(wire.Pair.Id, missing, default);
        wire.Script = route => route == DropboxProtocol.GetMetadata ? Task.FromException<HttpResponseMessage>(new DropboxCredentialUnavailableException("account")) : null;
        await wire.Session("space");
        Check.Require(Problem() == missing && !wire.Calls.Contains(DropboxProtocol.ListFolderContinue), $"Without an account: {Problem()}, " + string.Join(",", wire.Calls));
        wire.Script = route => route == DropboxProtocol.DeleteBatch ? new TaskCompletionSource<HttpResponseMessage>().Task : null;
        await wire.Session("space", loop => loop.Status is { ObservationAttached: true, Phase: PairPhase.Acting });
        Check.Require(Problem() == null, "The notice of the missing account stayed after it was connected again: " + Problem());
    }

    // Connected again in the new space, after the pair was stopped with the notice.
    internal static Task ConnectedInNewSpace() => Moves(Notice);

    // The account moved while Sync Shark was closed: no notice says so.
    internal static Task MovedWhileClosed() => Moves(null);

    // Two deletions on the PC wait to be sent when the pair starts in the new space.
    private static async Task Moves(string? notice)
    {
        await AnotherFolder(notice);
        await using var wire = new DropboxPairWire();
        await wire.Synced(deleted: true);
        await wire.Db.Pairs.SetPairErrorAsync(wire.Pair.Id, notice, default);
        wire.Space = "other";
        int Sent(string route) => wire.Calls.Count(call => call == route);
        // Stopped during the comparison: nothing was sent, and the next start compares again.
        wire.Script = route => route == DropboxProtocol.ListFolder ? new TaskCompletionSource<HttpResponseMessage>().Task : null;
        await wire.Session("other", _ => Sent(DropboxProtocol.ListFolder) != 0);
        Check.Require(Sent(DropboxProtocol.DeleteBatch) == 0, "A deletion was sent before the comparison");
        wire.Script = route => route switch {
            DropboxProtocol.ListFolder => DropboxProviderChecks.Json(Listing()),
            DropboxProtocol.DeleteBatch => DropboxProviderChecks.Json("""{".tag":"async_job_id","async_job_id":"job"}"""),
            DropboxProtocol.DeleteBatchCheck => DropboxProviderChecks.Json("""{".tag":"complete","entries":[{".tag":"success","metadata":{"path_display":"/Parent/a"}},{".tag":"success","metadata":{"path_display":"/Parent/b"}}]}"""),
            _ => null };
        async Task Settle() { wire.Calls.Clear(); await wire.Session("other", loop => RepairChecks.Quiet(loop, wire.Db, wire.Pair, default)); }
        await Settle();
        var asked = wire.Calls.ToArray(); var pair = wire.Db.Pairs.Find(wire.Pair.Id)!;
        Check.Require(Sent(DropboxProtocol.ListFolder) == 1 && Sent(DropboxProtocol.DeleteBatch) == 1 &&
            Array.IndexOf(asked, DropboxProtocol.ListFolder) < Array.IndexOf(asked, DropboxProtocol.DeleteBatch) && wire.Row("a") == null && wire.Row("b") == null,
            "The pair did not compare once and then send its deletions: " + string.Join(",", asked));
        Check.Require(pair.LastError == null && pair.Roots == wire.Pair.Roots! with { RemoteNamespaceId = "other" }, $"Wrong notice or root in the new space: {pair.LastError}, {pair.Roots}");
        await Settle();
        Check.Require(Sent(DropboxProtocol.ListFolder) == 0 && Sent(DropboxProtocol.ListFolderContinue) != 0, "The next start compared again: " + string.Join(",", wire.Calls));
    }

    // Another folder at the path in the new space: the user is asked, and nothing but the two lookups is sent.
    private static async Task AnotherFolder(string? notice)
    {
        await using var wire = new DropboxPairWire();
        await wire.Synced(deleted: true);
        await wire.Db.Pairs.SetPairErrorAsync(wire.Pair.Id, notice, default);
        wire.Space = "other";
        wire.Script = route => route == DropboxProtocol.GetMetadata ? DropboxProviderChecks.Json(Another) : null;
        // The next start asks again; it does not go on with the other folder.
        for (int start = 0; start < 2; start++)
        {
            wire.Calls.Clear();
            await wire.Session("other");
            var pair = wire.Db.Pairs.Find(wire.Pair.Id)!;
            Check.Require(pair.LastError == nameof(TextKey.FailRootChanged) && pair.Roots == wire.Pair.Roots && wire.Calls.SequenceEqual([DropboxProtocol.GetCurrentAccount, DropboxProtocol.GetMetadata]),
                $"Another folder in the new space: {pair.LastError}, " + string.Join(",", wire.Calls));
        }
    }

    // The two synced files as the new space lists them.
    private static string Listing() => JsonSerializer.Serialize(new { entries = new[] { "a", "b" }.Select(name => new Dictionary<string, object> {
        [".tag"] = "file", ["id"] = "id:" + name, ["path_display"] = "/Parent/" + name, ["rev"] = "rev" + name, ["size"] = 1,
        ["content_hash"] = new string('0', 64), ["client_modified"] = "1970-01-01T00:00:00Z" }), cursor = "fresh", has_more = false });

    // A pair of the whole account has no folder to read, so its start is refused by the space the account itself reports.
    private static async Task WholeAccount()
    {
        await using var wire = new DropboxPairWire { Space = "other" };
        try
        {
            await wire.Provider("space").RootIdAsync("/", default);
            throw new InvalidDataException("A moved account gave a root");
        }
        catch (RemoteReadStoppedException e) when (e.Cause.ToString() == Notice) { }
    }

    // The account moves just before the named request, a read of the feed, a write of files, of a folder, or a download.
    private static async Task Stops(bool deleted, string at, bool folder = false)
    {
        await using var wire = new DropboxPairWire();
        await wire.Synced(deleted, folder);
        wire.Script = route => {
            if (route != at) return null;
            wire.Space = "other";
            return DropboxPairWire.Reply(System.Net.HttpStatusCode.UnprocessableEntity, DropboxPairWire.Moved);
        };
        await wire.Session("space");
        var asked = wire.Calls.ToArray();
        var first = Array.IndexOf(asked, at);
        // Downloads run side by side: the second may be on its way when the first is refused.
        Check.Require(first >= 0 && asked[(first + 1)..].All(route => route == at && at == DropboxProtocol.Download || route == DropboxProtocol.ListFolderLongpoll),
            $"The pair went on asking after its account moved at {at}: " + string.Join(",", asked));
        var notices = new List<string?>();
        await foreach (var notice in wire.Db.Pairs.NoticesAsync(wire.Pair.Id, default)) notices.Add(notice.Path + notice.Error);
        Check.Require(notices.SequenceEqual([Notice]) && Text.Get(Enum.Parse<TextKey>(Notice)) == Words, $"Wrong notices after a move at {at}: " + string.Join(",", notices));
        Check.Require(!wire.Lines.Any(line => line.Contains("Relist", StringComparison.Ordinal)), $"A move at {at} was taken for an unclear outcome");
        // The same space again: the notice goes. Another space with another folder at the path: it is not taken for the saved one.
        string? Problem() => wire.Db.Pairs.Find(wire.Pair.Id)!.LastError;
        foreach (var (space, left) in new[] { ("space", (string?)null), ("other", nameof(TextKey.FailRootChanged)) })
        {
            await wire.Db.Pairs.SetPairErrorAsync(wire.Pair.Id, Notice, default);
            wire.Script = route => route == DropboxProtocol.GetMetadata && left != null ? DropboxProviderChecks.Json(Another) : route is DropboxProtocol.DeleteBatch or DropboxProtocol.Delete or DropboxProtocol.Download ? new TaskCompletionSource<HttpResponseMessage>().Task : null;
            wire.Space = space; wire.Calls.Clear();
            await wire.Session(space, _ => Problem() != Notice);
            Check.Require(Problem() == left && (left == null || !wire.Calls.Contains(DropboxProtocol.ListFolderContinue)),
                $"Wrong notice or request after the account came back in '{space}': {Problem()}, " + string.Join(",", wire.Calls));
        }
    }

    // The whole way through the app: connect, move, connect again.
    internal static async Task Reconnect()
    {
        await using var wire = new DropboxPairWire(); var pc = wire.Pc;
        var folder = Directory.CreateDirectory(pc.At("app")).FullName;
        var commands = new Commands(folder, DropboxProviderChecks.BoundApi(wire.Http, TimeProvider.System), new CredentialStoreChecks.Vault().Store(), new SignInChecks.FakeAuthorizer("fixture"));
        var host = new SyncShark.Host.Host(account => commands.ProviderFor(account, default), Convergence.PcUser.Device(), (root, store) => new VolumeFeed(root, store, new RepairChecks.Log())) {
            PublishTopology = _ => { }, EligibleRoot = (_, _) => false };
        host.Attach(await Db.OpenAsync(pc.At("app.db"), default), null, pc.At("app.db"), pc.At("logs"), () => { });
        try
        {
            await host.StartAsync(default);
            async Task Connect() => Check.Require((await commands.Connect(host, default)).IsOk(), "Connect failed");
            await Connect();
            var account = Connections.CreateConnectionId("fixture");
            var pair = new PairDef(ResourceNames.NewId(), "Pair", Directory.CreateDirectory(pc.At("pair")).FullName, "/Parent", DropboxProtocol.ProviderId, account, new([], [], Paused: true), null, null);
            var (roots, type) = await host.ReadRoots(pair, default);
            await host.Add(pair with { Roots = roots, LocalDriveType = type }, default);
            pair = host.Store!.Pairs.Find(pair.Id)!;
            await using (var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, host.Store.Observed, new RepairChecks.Log()))
                await host.Store.Observed.ApplyLocalAsync(pair.Id, [], volume.Head(), default);
            await host.Store.Observed.ApplyRemoteAsync(pair.Id, [], "saved", default);
            string? Problem() => host.Store.Pairs.Find(pair.Id)!.LastError;
            async Task Until(Func<bool> done, string what)
            {
                using var stop = new CancellationTokenSource(Check.HangLimit);
                while (!done()) { Check.Require(!stop.IsCancellationRequested, $"{what}: {Problem()}, " + string.Join(",", wire.Calls)); await Task.Yield(); }
            }
            bool Watching() => host.Progress(pair.Id) is { Phase: PairPhase.Idle, ObservationAttached: true };
            await host.Pause(pair, false, default);
            await Until(Watching, "The pair did not start");
            wire.Space = "other"; wire.Changes.Release();
            await Until(() => host.Progress(pair.Id) == null, "The pair did not stop after the move");
            var asked = wire.Calls.Count;
            Check.Require(Problem() == Notice && wire.Calls.Last() == DropboxProtocol.ListFolderContinue, "Wrong stop: " + Problem());
            // The account is in its old space again, and connected: the pair goes on and the notice is gone.
            Check.Require(wire.Calls.Count == asked, "The stopped pair went on asking");
            wire.Space = "space";
            await Connect();
            await Until(() => Problem() == null && host.Progress(pair.Id) is { ObservationAttached: true }, "The notice stayed after a new connection");
            // Connected in the other space while the pair still runs for the old one: the folder is the same, so one listing brings the pair there.
            wire.Space = "other";
            wire.Script = route => route == DropboxProtocol.ListFolder ? DropboxProviderChecks.Json("""{"entries":[],"cursor":"fresh","has_more":false}""") : null;
            await Connect();
            await Until(() => host.Store.Pairs.Find(pair.Id)!.Roots!.RemoteNamespaceId == "other" && Watching(), "The pair did not go on in the new space");
            Check.Require(Problem() == null && wire.Calls.Count(route => route == DropboxProtocol.ListFolder) == 1, "Wrong notice or comparison in the new space: " + Problem());
            // In a third space the path names another folder: the pair stops and asks.
            wire.Space = "third";
            wire.Script = route => route == DropboxProtocol.GetMetadata ? DropboxProviderChecks.Json(Another) : null;
            await Connect();
            await Until(() => Problem() == nameof(TextKey.FailRootChanged) && host.Progress(pair.Id) == null, "The pair kept the space the account had before");
        }
        finally { await host.StopAsync(default); }
    }
}
