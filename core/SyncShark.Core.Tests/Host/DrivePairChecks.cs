using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.LocalFeed;
using Told = SyncShark.Core.Tests.Loop.BusyPairEndCheck.Told;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>A Google Drive pair through the host, its API and the command line, over a made-up Drive that answers reads only.</summary>
internal static class DrivePairChecks
{
    private static readonly string Account = Connections.CreateGoogleId("first");

    public static Task Run() => Check.All([new(nameof(WindowsPairs), WindowsPairs), new(nameof(OnePair), OnePair), new(nameof(TwoRoots), TwoRoots), new(nameof(Endpoints), Endpoints),
        new(nameof(StaleAdd), StaleAdd), new(nameof(Reconnected), Reconnected), new(nameof(FailedDisconnect), FailedDisconnect), new(nameof(NoDrivePairs), NoDrivePairs), new(nameof(SignInRefused), SignInRefused), new(nameof(LimitAtEnd), LimitAtEnd), new(nameof(LostAccess), LostAccess), new(nameof(LostDuringScan), LostDuringScan), new(nameof(OtherSubject), OtherSubject),
        new(nameof(OtherScope), OtherScope), new(nameof(LostCredential), LostCredential), new(nameof(IncompleteFacts), IncompleteFacts),
        new("No account number at the end of a file", () => IncompleteRenewal(true, "userinfo", "{}")),
        new("No access value at the end of a file", () => IncompleteRenewal(true, "token", NoAccess)),
        new("No account number during a scan", () => IncompleteRenewal(false, "userinfo", "{}")),
        new("No access value during a scan", () => IncompleteRenewal(false, "token", NoAccess)),
        ..from held in new[] { false, true } select new Check($"Back in Drive before Retry, a turn under way: {held}", () => BackInDrive(held)),
        ..from folder in new[] { false, true } from grouped in new[] { false, true } select new Check($"Readable again before Retry, folder {folder}, in a group {grouped}", () => ReadableAgain(folder, grouped)),
        new(nameof(PressesTogether), PressesTogether), new(nameof(PressRefused), PressRefused), new(nameof(PressRequests), PressRequests),
        new(nameof(Listings), Listings), new(nameof(OldRows), OldRows), new(nameof(WarmReads), WarmReads), new(nameof(SaveAcross), SaveAcross), new(nameof(SharedNameSave), SharedNameSave), new(nameof(SavedIgnores), SavedIgnores), new(nameof(LocalDiscard), LocalDiscard),
        new(nameof(Restored), Restored), new(nameof(NoRegistration), NoRegistration),
        new("Sign-in withdrawn at the opening of a file", () => LostDuringFile(false, false, d => d.Refused = true)),
        new("Sign-in withdrawn at the end of a file", () => LostDuringFile(true, false, d => d.Refused = true)),
        new("Another account at the end of a file", () => LostDuringFile(true, false, d => d.Subject = "second")),
        new("Signed in again before the last file ended", () => LostDuringFile(false, true, d => d.Refused = true))]);

    // Time that passes without the wall clock's telling it, as when that is set back meanwhile; the timers run as usual.
    private sealed class Later : TimeProvider
    {
        internal TimeSpan By;
        public override long GetTimestamp() => base.GetTimestamp() + (long)(By.TotalSeconds * TimestampFrequency);
    }

    /// <summary>One item of the made-up Drive; a folder has no content. What differs in content differs in size, as equal size and time count as equal.</summary>
    private sealed record Item(string Id, string Name, string Parent, string? Content = null);

    private sealed class Drive : IAsyncDisposable
    {
        internal readonly HostContractChecks.Fixture App;
        internal readonly CredentialStore Vault;
        private readonly ConcurrentDictionary<string, (string Value, long Stamp)> saved = new();
        private long stamp;
        internal bool UnreadableOnce;
        /// <summary>How often the saved sign-in was read.</summary>
        internal int Reads;
        internal readonly List<Item> Items = [new("A", "Same", "parent"), new("a", "Same", "parent"), new("one", "file", "A", "news"), new("two", "file", "a", "older")];
        internal readonly List<string> Asked = [];
        internal string Subject = "first";
        internal bool Refused;
        internal Func<string, CancellationToken, Task> Before = (_, _) => Task.CompletedTask;
        /// <summary>Another answer than the made-up Drive's own.</summary>
        internal Func<Uri, HttpResponseMessage?> Instead = _ => null;
        /// <summary>The access value of each request so far, in order; each sign-in and renewal gives another one.</summary>
        internal readonly List<string> Used = [];
        private int issued;
        private Task<string>? receipt;
        internal readonly HttpClient Http;
        internal readonly HostApi Api;
        internal int Tokens => Asked.Count(path => path == "/token");
        /// <summary>How often a scan of the Drive began, of the whole pair or of one item.</summary>
        internal int Scans { get { lock (Asked) return Asked.Count(path => path.EndsWith("/startPageToken", StringComparison.Ordinal)); } }

        private Drive(bool registerShellRoots, TimeProvider? clock, Func<string, Func<object?>, object?>? local)
        {
            App = new(registerShellRoots: registerShellRoots, clock: clock, observe: local == null ? null : (root, store) =>
                Told.Of<ILocalObserver>(HostContractChecks.Fixture.Observe(root, store), (name, _, real) => local(name, real)));
            Vault = new(key => {
                Interlocked.Increment(ref Reads);
                if (UnreadableOnce)
                {
                    UnreadableOnce = false;
                    throw new IOException("unreadable");
                }
                return saved.TryGetValue(key, out var entry) ? entry : null;
            }, (key, bytes) => saved[key] = (Encoding.UTF8.GetString(bytes), Interlocked.Increment(ref stamp)), key => saved.TryRemove(key, out _));
            Http = new(new DropboxProviderChecks.ReplyWire(async (request, ct) => {
                var uri = request.RequestUri!;
                lock (Asked)
                {
                    Asked.Add(uri.AbsolutePath);
                    if (request.Headers.Authorization?.Parameter is {} access) Used.Add(access);
                }
                Check.Require(request.Method == HttpMethod.Get || uri.AbsolutePath == "/token", "A request that is no read went to Google");
                await Before(uri.AbsolutePath, ct);
                if (Refused && uri.AbsolutePath == "/token") return new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"invalid_grant"}""") };
                return Instead(uri) ?? new(HttpStatusCode.OK) { Content = new StringContent(Reply(uri)) };
            }));
            // Google answers the browser with a code.
            App.Commands = HostContractChecks.GoogleCommands(App, Vault, Http, uri => {
                var query = SignInChecks.Query(uri);
                var redirect = new Uri(query["redirect_uri"]);
                receipt = SignInChecks.SendAsync(redirect.Port, $"GET {redirect.AbsolutePath}?code=marker-code&state={query["state"]} HTTP/1.1\r\nHost: localhost\r\n\r\n");
            });
            Api = SyncShark.Host.Program.CreateApi(App.Host, App.Commands);
        }

        /// <summary>With <paramref name="local"/>, the reader of the PC answers through it: it gets the member asked for and the real answer.</summary>
        internal static async Task<Drive> Open(bool registerShellRoots = false, TimeProvider? clock = null, Func<string, Func<object?>, object?>? local = null)
        {
            var drive = new Drive(registerShellRoots, clock, local);
            drive.Connect();
            await drive.App.Start();
            return drive;
        }

        internal void Connect()
        {
            var root = App.Folder.FullName;
            Vault.SaveGoogle(Account, HostContractChecks.GoogleBundle);
            App.Commands.Connections.SetConnected(root, ref root, Account, true, "Account A");
        }

        /// <summary>Signs in through the browser: with a client file for a new connection, else again for the connected account.</summary>
        internal async Task SignIn(string? file = null)
        {
            Check.Require((await Api.Call("account.connect", new ConnectAccount(Connections.GoogleService, file, file == null ? Account : null))).IsOk(), "The account did not sign in");
            await receipt!;
        }

        private string Reply(Uri uri)
        {
            var last = uri.Segments.Last();
            switch (last)
            {
                case "token": return HostContractChecks.GoogleGrant.Replace("marker-access", "access-" + Interlocked.Increment(ref issued)).Replace("}", ""","expires_in":3600}""");
                case "userinfo": return JsonSerializer.Serialize(new { sub = Subject });
                case "about": return """{"user":{"displayName":"Account A"}}""";
                case "root": return DriveApiChecks.Root;
                case "startPageToken": return """{"startPageToken":"start"}""";
                case "changes": return """{"changes":[],"newStartPageToken":"start"}""";
                case "files":
                    var parent = SignInChecks.Query(uri)["q"].Split('\'')[1];
                    return DriveInventoryChecks.Page([.. Items.Where(i => i.Parent == parent).Select(i => i.Content == null
                        ? DriveInventoryChecks.Item(i.Id, i.Name, DriveInventoryChecks.Folder, parent)
                        : new { id = i.Id, name = i.Name, mimeType = "text/plain", parents = new[] { parent }, trashed = false, version = "1",
                            size = i.Content.Length.ToString(), modifiedTime = "2026-01-01T00:00:01Z", md5Checksum = Digest(i.Content) })]);
                default:
                    var item = Items.Single(i => i.Id == last);
                    return uri.Query == "?alt=media" ? item.Content! : JsonSerializer.Serialize(new { id = item.Id, name = item.Name, parents = new[] { item.Parent },
                        mimeType = item.Content == null ? DriveInventoryChecks.Folder : "text/plain", trashed = false, version = "1", capabilities = new { canListChildren = true } });
            }
        }

        internal string Folder(string name) => App.Folder.CreateSubdirectory(name).FullName;
        internal PairDef Find(string id) => App.Host.Store!.Pairs.Find(id)!;

        /// <summary>Adds a pair on the folder with this ID by the command line and waits until it is idle.</summary>
        internal async Task<PairDef> Add(string name, string id, params string[] more)
        {
            await App.Call(0, ["pairs", "add", "--name", name, "--local", Folder(name), "--path", "/", "--parent-id", id, "--account", Account, .. more]);
            var pair = (await App.Host.List(default)).Single(p => p.Name == name);
            await HostWaits.Idle(App.Host, pair.Id);
            return pair;
        }

        internal Task Stopped(string id, TextKey reason) => HostWaits.Until(App.Host, "the pair stopped with its reason", () =>
            App.Host.Progress(id) == null && Find(id).LastError == reason.ToString());

        public async ValueTask DisposeAsync()
        {
            await App.DisposeAsync();
            Http.Dispose();
        }
    }

    private static string Digest(string content) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(content)));
    private static string Read(PairDef pair, string name) => File.ReadAllText(Path.Combine(pair.LocalRoot, name));

    private static async Task WindowsPairs()
    {
        await using var d = await Drive.Open();
        var accounts = ApiExchange.Required<AccountInfo[]>(await d.Api.Call("account.list", new AccountList()));
        Check.Require(accounts.Single() is { Pairs: true, Verified: true }, "Windows did not offer the connected Google Drive account for pairs");
        var pair = await d.Add("Drive", "A");
        Check.Require(Read(pair, "file") == "news", "The Windows pair did not read its Drive folder");
    }

    private static async Task OnePair()
    {
        await using var d = await Drive.Open();
        d.Items.Add(new("inner", "Inner", "A")); d.Items.Add(new("deep", "deep", "inner", "deep"));
        var planned = ApiExchange.Required<FolderStates>(await d.Api.Call("pair.add", new AddPair("Trial", d.Folder("Trial"), "/", Account, OneSide: "respect", Preview: true, RemoteRootId: "A")));
        Check.Require(planned.Rules.FirstSyncs.Single().OneSide == OneSidePolicy.KeepEverything, "A new pair took a file that Drive never had for a deleted one");
        // Dropbox's own mark on a folder says nothing about Google Drive.
        File.WriteAllText(Path.Combine(d.Folder("Trial/Marked")) + ":com.dropbox.ignored", "1");
        var pair = await d.Add("Trial", "A", "--one-side", "respect");
        Check.Require(pair is { Provider: PairDef.GoogleDrive, RemoteRoot: "/", RemoteRootId: "A", Roots: { RemoteRootId: "A", RemoteNamespaceId: var space } } && space == Account &&
            pair.Rules.Exclusions.Count == 0, "The saved pair lost its folder ID or left out what Dropbox's app ignores");
        Check.Require(Read(pair, "file") == "news" && Read(pair, "Inner/deep") == "deep", "Drive did not reach the PC");
        // Three folders are resolved and two listed; each took a sign-in of its own before.
        Check.Require(d.Tokens == 1, $"{d.Tokens} sign-ins served one pair");

        File.WriteAllText(Path.Combine(pair.LocalRoot, "mine"), "mine");
        await HostWaits.Until("the PC file waits with its notice", () => d.App.Host.Store!.Pairs.VisibleNotice(pair.Id, "mine")?.LastError?.StartsWith(nameof(TextKey.FailDriveReadOnly)) == true);

        await d.App.Call(0, "pause", "--pair", pair.Id);
        Check.Require(d.Find(pair.Id).Rules.Paused && d.App.Host.Progress(pair.Id) == null, "The pair did not pause");
        await d.App.Call(0, "resume", "--pair", pair.Id);
        await HostWaits.Idle(d.App.Host, pair.Id);
        Check.Require((await d.App.Call(0, "pairs", "list")).Contains(pair.Id, StringComparison.Ordinal), "The pair is not listed");
        await d.App.Call(0, "pairs", "remove", "--pair", pair.Id);
        Check.Require((await d.App.Host.List(default)).Count == 0 && Read(pair, "file") == "news" && Read(pair, "mine") == "mine", "Removing the pair took a file");
        Check.Require(d.App.Providers == 0, "A Google Drive pair opened Dropbox");
    }

    private static async Task TwoRoots()
    {
        await using var d = await Drive.Open();
        var upper = await d.Add("Upper", "A"); var lower = await d.Add("Lower", "a");
        Check.Require(Read(upper, "file") == "news" && Read(lower, "file") == "older", "Two folders of one account crossed");
        var planned = ApiExchange.Required<FolderStates>(await d.Api.Call("pair.acceptRoots", new AcceptRoots(lower.Id, OptionKeys.FirstSyncValue, OneSide: "respect", Account: Account, Remote: "/", Preview: true, RemoteRootId: "A")));
        Check.Require(planned.Rules.FirstSyncs.Single().OneSide == OneSidePolicy.KeepEverything && d.Find(lower.Id).RemoteRootId == "a", "A moved pair took a file that Drive never had for a deleted one, or its preview moved it");
        await d.App.Call(0, "pairs", "account", "--pair", lower.Id, "--account", Account, "--path", "/", "--parent-id", "A", "--differs", "dropbox", "--one-side", "respect");
        await HostWaits.Idle(d.App.Host, lower.Id);
        await HostWaits.Until("the folder of the same name began afresh", () => Read(lower, "file") == "news");
        Check.Require(d.Find(lower.Id) is { RemoteRootId: "A", Roots.RemoteRootId: "A" } && Read(upper, "file") == "news", "Another folder of the same name inherited the old agreement");
    }

    private static async Task Endpoints()
    {
        await using var d = await Drive.Open();
        var add = new AddPair("One", d.Folder("One"), "/", Account, RemoteRootId: "A");
        async Task Answers(string why, ApiResult reply, string status, TextKey? refusal)
        {
            Check.Require(reply.Status == status && reply.Refusal == refusal && (await d.App.Host.List(default)).Count == 0, $"{why}: {reply}");
        }
        await Answers("A Dropbox pair took a Drive ID", await d.Api.Call("pair.add", add with { Account = "account" }), ApiResult.Invalid, null);
        Check.Require((await d.Api.Call("pair.add", add with { Preview = true })).IsOk() && d.Asked.Count == 0, "A preview asked Google");
        await Answers("No folder ID", await d.Api.Call("pair.add", add with { RemoteRootId = null }), ApiResult.Refused, TextKey.FolderUnavailable);
        await Answers("A folder named by its path", await d.Api.Call("pair.add", add with { Remote = "/Same" }), ApiResult.Refused, TextKey.FolderUnavailable);
        d.Items.Add(new("lost", "Lost", "elsewhere")); d.Items.Add(new("elsewhere", "Elsewhere", "lost"));
        await Answers("A folder outside My Drive", await d.Api.Call("pair.add", add with { RemoteRootId = "lost" }), ApiResult.Failed, TextKey.FolderUnavailable);

        var saved = ApiExchange.Required<PairDef>(await d.Api.Call("pair.add", add));
        await HostWaits.Idle(d.App.Host, saved.Id);
        Check.Require((await d.Api.Call("pair.add", add with { Name = "Again" })).Status == ApiResult.Conflict, "One Drive folder was paired twice with one PC folder");
        var keep = AcceptRoots.For(d.Find(saved.Id), null, null);
        Check.Require((await d.Api.Call("pair.acceptRoots", keep with { RemoteRootId = "a" })).Refusal == TextKey.PairChangedDuringRequest &&
            (await d.Api.Call("pair.acceptRoots", keep)).IsOk() && d.Find(saved.Id).RemoteRootId == "A", "Keeping the folders changed the selected one");
        var dropbox = keep with { Choice = OptionKeys.FirstSyncValue, Account = "account", Remote = "/Folder", ExpectedRoots = null };
        Check.Require((await d.Api.Call("pair.acceptRoots", dropbox)).Status == ApiResult.Invalid, "A Drive ID went to a Dropbox account");
        d.App.Cloud.User.CreateFolder("/Folder");
        Check.Require((await d.Api.Call("pair.acceptRoots", dropbox with { RemoteRootId = null })).IsOk() &&
            d.Find(saved.Id) is { Provider: DropboxProtocol.ProviderId, RemoteRootId: null, RemoteRoot: "/Folder" }, "The pair did not move to Dropbox");
    }

    // The account goes while the new pair's folder is being looked up.
    private static async Task StaleAdd()
    {
        await using var d = await Drive.Open();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource();
        d.Before = (path, _) =>
        {
            if (path != "/drive/v3/files/A") return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task;
        };
        var adding = d.Api.Call("pair.add", new AddPair("One", d.Folder("One"), "/", Account, RemoteRootId: "A"));
        try {
            await HostWaits.Comes("the folder was looked up", entered.Task, adding);
            Check.Require((await d.Api.Call("account.disconnect", new AccountId(Account))).IsOk(), "The account was not disconnected");
        } finally { release.TrySetResult(); }
        var reply = await adding;
        Check.Require(reply.ShownReason() == "The Google Drive account connection changed, or Sync Shark began stopping, while the pair was being added. Nothing was added; try again.", reply.ShownReason() ?? reply.Status);
        Check.Require(reply is { Status: ApiResult.Refused, Refusal: null } && (await d.App.Host.List(default)).Count == 0, "A pair joined a disconnected account");
        var asked = d.Asked.Count;
        Check.Require(!(await d.Api.Call("pair.add", new AddPair("One", d.Folder("One"), "/", Account, RemoteRootId: "A"))).IsOk() && d.Asked.Count == asked, "A disconnected account was asked");
    }

    private static async Task Reconnected()
    {
        await using var d = await Drive.Open();
        var running = await d.Add("Running", "A"); var paused = await d.Add("Paused", "a"); var other = await d.App.Add("Other");
        await d.App.Call(0, "pause", "--pair", paused.Id);
        await HostWaits.Idle(d.App.Host, other.Id);
        var (run, before) = (d.App.Host.CurrentLog(running.Id)!.Id, d.App.Host.CurrentLog(other.Id)!.Id);

        await d.App.Call(0, "accounts", "disconnect", "--account", Account);
        Check.Require(d.App.Host.Progress(running.Id) == null && Read(running, "file") == "news" && Read(paused, "file") == "older" &&
            d.App.Host.CurrentLog(other.Id)?.Id == before, "A disconnection left the pair running, took a file or touched another account");
        var asked = d.Asked.Count;

        var file = Path.Combine(d.App.Folder.FullName, "client.json");
        File.WriteAllText(file, """{"installed":{"client_id":"marker-client","client_secret":"marker-secret"}}""");
        Check.Require(d.Asked.Count == asked, "A disconnected account was asked");
        await d.SignIn(file);
        await HostWaits.Idle(d.App.Host, running.Id);
        Check.Require(d.App.Host.CurrentLog(running.Id)!.Id != run && d.App.Host.Progress(paused.Id) == null && d.Find(paused.Id).Rules.Paused &&
            d.App.Host.CurrentLog(other.Id)?.Id == before && d.Find(running.Id).LastError == null, "The account's pairs did not go on, or another one was touched");

        // While it is connected the grant can be replaced too: the running pair ends with the old one and goes on with the new one.
        run = d.App.Host.CurrentLog(running.Id)!.Id;
        var old = d.Used.ToHashSet();
        var used = d.Used.Count;
        d.Items.Add(new("later", "later", "A", "later"));
        await d.SignIn();
        await HostWaits.Idle(d.App.Host, running.Id);
        await d.App.Call(0, "repair", "--pair", running.Id);
        await HostWaits.Until(d.App.Host, "the new file came", () => File.Exists(Path.Combine(running.LocalRoot, "later")));
        Check.Require(d.App.Host.CurrentLog(running.Id)!.Id != run && !d.Used.Skip(used).Any(old.Contains), "The pair kept reading with the replaced grant");
    }

    // The account stays when its removal cannot be saved or its sign-in cannot be read, and so do its pairs.
    private static async Task FailedDisconnect()
    {
        await using var d = await Drive.Open();
        var pair = await d.Add("One", "A");
        var paused = await d.Add("Paused", "a");
        await d.App.Call(0, "pause", "--pair", paused.Id);
        async Task Fails(string why)
        {
            var run = d.App.Host.CurrentLog(pair.Id)!.Id;
            Check.Require(!(await d.Api.Call("account.disconnect", new AccountId(Account))).IsOk() && d.App.Commands.Connections.ReadAccounts(d.App.Folder.FullName).ContainsKey(Account), why + ": the account went");
            Check.Require(d.App.Host.Progress(pair.Id) != null, why + ": its pair stayed stopped");
            await HostWaits.Idle(d.App.Host, pair.Id);
            Check.Require(d.App.Host.CurrentLog(pair.Id)!.Id != run && d.Find(pair.Id).LastError == null && d.App.Host.Progress(paused.Id) == null, why + ": the pairs did not go on as before");
        }
        using (new FileStream(Directory.GetFiles(Path.Combine(d.App.Folder.FullName, ResourceNames.StateFolder), "*connection.jsonl").Single(), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Fails("The list of accounts could not be written");
        d.UnreadableOnce = true;
        await Fails("The sign-in could not be read");
        Check.Require((await d.Api.Call("account.disconnect", new AccountId(Account))).IsOk() && d.App.Host.Progress(pair.Id) == null, "A disconnected account's pair went on");
    }

    // A program that offers no Google Drive pair has none to stop: a sign-in or a disconnection reads no pairs and tells of itself once.
    private static Task NoDrivePairs()
    {
        var lists = 0;
        var query = Sql.Get(SqlKey.ListPairs);
        return Harness.SqlTrace.TraceOpened(sql => { if (sql == query) Interlocked.Increment(ref lists); }, async () =>
        {
            foreach (var pairs in new[] { 1, 3 })
            {
                await using var d = await Drive.Open();
                d.App.Host.Providers.DrivesFor = null;
                for (var i = 0; i < pairs; i++) await HostWaits.Idle(d.App.Host, (await d.App.Add("Dropbox " + i)).Id);
                foreach (var (what, act) in new (string, Func<Task>)[] { ("sign-in", () => d.SignIn()),
                    ("disconnection", async () => Check.Require((await d.Api.Call("account.disconnect", new AccountId(Account))).IsOk(), "Not disconnected")) })
                {
                    var (read, told) = (Volatile.Read(ref lists), d.App.Host.Changes.Generation);
                    await act();
                    Check.Require(d.App.Host.Changes.Generation == told + 1 && Volatile.Read(ref lists) == read,
                        $"A Google {what} beside {pairs} Dropbox pairs told {d.App.Host.Changes.Generation - told} times and read the pairs {Volatile.Read(ref lists) - read} times");
                }
            }
        });
    }

    // A limit is reached when the content has come and is looked at once more, two times over, and then twice at the opening: the file waits each time.
    private static async Task LimitAtEnd()
    {
        await using var d = await Drive.Open();
        var pair = await d.Add("One", "A");
        d.Items.Add(new("late", "late", "A", "late"));
        int ends = 0, openings = 0, bodies = 0;
        var fetched = false;
        d.Instead = uri => {
            if (!uri.AbsolutePath.EndsWith("/late", StringComparison.Ordinal)) return null;
            var atEnd = fetched;
            fetched = uri.Query == "?alt=media";
            if (fetched) bodies++;
            else if (atEnd && ends < 2) ends++;
            else if (!atEnd && ends == 2 && openings < 2) openings++;
            else return null;
            return fetched ? null : new(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":{"errors":[{"reason":"dailyLimitExceeded"}]}}""") };
        };
        var lines = new ConcurrentQueue<RunEvent>();
        using var watching = d.App.Host.CurrentLog(pair.Id)!.Watch((line, _) => { if (line.Path == "late") lines.Enqueue(line); }, out _);
        await d.App.Call(0, "repair", "--pair", pair.Id);
        await HostWaits.Until(d.App.Host, "the file came", () => File.Exists(Path.Combine(pair.LocalRoot, "late")));
        Check.Require(Read(pair, "late") == "late", "The file came with other contents");
        Check.Require(!lines.Any(line => line.Kind == RunEventKind.Failed), "A limit was told as the file's: " + string.Join('|', lines));
        Check.Require(lines.Count(line => line is { Kind: RunEventKind.Issue, What: nameof(HttpStatusCode.TooManyRequests), Outcome: nameof(RecordKind.Waiting) }) == ends, "Not one line for each limit at the end: " + string.Join('|', lines));
        Check.Require((ends, openings, bodies) == (2, 2, 3), $"{bodies} contents were asked for {ends} limits at the end and {openings} at the opening");
    }

    // While a file is fetched the access value ends, and Google refuses the account's name: that is no answer about the file.
    private static async Task SignInRefused()
    {
        var clock = new Later();
        await using var d = await Drive.Open(clock: clock);
        var pair = await d.Add("One", "A");
        d.Items.Add(new("late", "late", "A", "late"));
        int looks = 0, refused = 0;
        var refuse = true;
        d.Instead = uri => {
            if (uri.AbsolutePath.EndsWith("/late", StringComparison.Ordinal) && Interlocked.Increment(ref looks) == 1) clock.By += TimeSpan.FromHours(1);
            if (!Volatile.Read(ref refuse) || uri.Segments.Last() != "userinfo") return null;
            Interlocked.Increment(ref refused);
            return new(HttpStatusCode.Forbidden) { Content = new StringContent("") };
        };
        await d.App.Call(0, "repair", "--pair", pair.Id);
        // The second refusal shows that the first one was recorded.
        await HostWaits.Until(d.App.Host, "the file was tried again", () => Volatile.Read(ref refused) >= 2);
        var told = d.App.Host.Store!.Pairs.VisibleNotice(pair.Id, "late")?.LastError;
        Check.Require(told == null, "A refused sign-in was told as the file's: " + told);
        Volatile.Write(ref refuse, false);
        await HostWaits.Until(d.App.Host, "the file came", () => File.Exists(Path.Combine(pair.LocalRoot, "late")));
        Check.Require(Read(pair, "late") == "late", "The file came with other contents");
    }

    private static readonly string NoAccess = HostContractChecks.GoogleGrant.Replace("marker-access", "");
    private static HttpResponseMessage Answer(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    // Google renews the access value but leaves out a field that is needed: that proves no lost sign-in, so the pair goes on and asks again.
    private static async Task IncompleteRenewal(bool atEnd, string asked, string body)
    {
        var clock = new Later();
        await using var d = await Drive.Open(clock: clock);
        var pair = await d.Add("One", "A");
        var run = d.App.Host.CurrentLog(pair.Id)!.Id;
        d.Items.Add(new("late", "late", "A", "late"));
        int ended = 0, renewals = 0;
        d.Instead = uri =>
        {
            var now = atEnd ? uri.Query == "?alt=media" : uri.AbsolutePath == "/drive/v3/files";
            if (now && Interlocked.Exchange(ref ended, 1) == 0) clock.By += TimeSpan.FromHours(1);
            if (Volatile.Read(ref ended) == 0 || uri.Segments.Last() != asked) return null;
            return Interlocked.Increment(ref renewals) == 1 ? Answer(body) : null;
        };
        var repair = d.Api.Call("pair.repair", new RepairPair(pair.Id));
        await HostWaits.Until(d.App.Host, "the file came or the pair stopped", () => d.App.Host.Progress(pair.Id) == null || File.Exists(Path.Combine(pair.LocalRoot, "late")));
        await repair;
        Check.Require(d.App.Host.Progress(pair.Id) != null, "One incomplete answer stopped the pair: " + d.Find(pair.Id).LastError);
        await HostWaits.Idle(d.App.Host, pair.Id);
        Check.Require(renewals == 2, $"The access value was renewed {renewals} times, not once more after the incomplete answer");
        Check.Require(Read(pair, "late") == "late" && d.Find(pair.Id).LastError == null && d.App.Host.CurrentLog(pair.Id)!.Id == run, "The pair did not go on as before");
    }

    // An account about which Google leaves something out is not known now; only one that is refused or is another has to be connected again.
    private static async Task IncompleteFacts()
    {
        await using var d = await Drive.Open();
        var folders = new FolderChildren(null, null, "", true, Account, ParentId: "");
        var wrong = new List<string>();
        foreach (var (asked, body) in new[] { ("token", NoAccess), ("userinfo", "{}"), ("about", "{}") })
        {
            d.Instead = uri => uri.Segments.Last() == asked ? Answer(body) : null;
            if (await Verified() is {} known) wrong.Add($"{asked}: the account was told as {known}");
            if (asked == "about") continue;
            var reply = await d.Api.Call("folder.children", folders, default, _ => Task.CompletedTask);
            if (reply is not { Status: ApiResult.Failed, Refusal: TextKey.GoogleUnavailable }) wrong.Add($"{asked}: the folders answered {reply}");
        }
        Check.Require(wrong.Count == 0, string.Join('|', wrong));
        d.Instead = _ => null;
        d.Subject = "second";
        Check.Require(await Verified() == false, "Another account was not told as one to connect again");

        async Task<bool?> Verified() => ApiExchange.Required<AccountInfo[]>(await d.Api.Call("account.list", new AccountList(Account))).Single().Verified;
    }

    // Google gives no access any more while a file comes: the pair stops, no file is blamed, and what came beside it is recorded. A file that
    // waits for its opening shows that the stop is kept; the one beside is held at its last look, where it needs no access any more.
    private static async Task LostDuringFile(bool atEnd, bool signedInMeanwhile, Action<Drive> change)
    {
        var clock = new Later();
        await using var d = await Drive.Open(clock: clock);
        d.Items.AddRange([new("first", "first", "A", "1"), new("second", "second", "A", "22")]); // After three files four may come at once.
        var pair = await d.Add("One", "A");
        d.Items.AddRange([new("late", "late", "A", "late"), new("beside", "beside", "A", "beside"), new("waiting", "waiting", "A", "waiting")]);
        static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource besideAtEnd = Signal(), waits = Signal(), kept = Signal(), cancelled = Signal(), release = Signal();
        var turns = new ConcurrentDictionary<string, int>();
        d.Before = async (path, ct) =>
        {
            switch (path.Split('/').Last(), turns.AddOrUpdate(path, 1, (_, turn) => turn + 1))
            {
                case ("beside", 3):
                    besideAtEnd.SetResult();
                    using (ct.Register(cancelled.SetResult)) await release.Task;
                    break;
                case ("waiting", 1):
                    waits.SetResult();
                    using (ct.Register(kept.SetResult)) await Task.Delay(Timeout.Infinite, ct);
                    break;
                case ("late", var turn) when turn == (atEnd ? 2 : 1):
                    await Task.WhenAll(besideAtEnd.Task, waits.Task);
                    change(d);
                    clock.By += TimeSpan.FromHours(1);
                    break;
            }
        };
        var blamed = new TaskCompletionSource<RunEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watching = d.App.Host.CurrentLog(pair.Id)!.Watch((line, _) => { if (line is { Kind: RunEventKind.Failed, Path: "late" }) blamed.TrySetResult(line); }, out _);
        var signIn = d.Vault.ObserveGoogle(Account)!.Value.Stamp;
        var repair = d.Api.Call("pair.repair", new RepairPair(pair.Id));
        try
        {
            await HostWaits.Comes("the stop was kept or the file was blamed", Task.WhenAny(kept.Task, blamed.Task));
            Check.Require(!blamed.Task.IsCompleted, "A lost sign-in was told as the file's: " + (blamed.Task.IsCompleted ? blamed.Task.Result : null));
            if (signedInMeanwhile)
            {
                d.Refused = false;
                var signing = d.SignIn();
                await HostWaits.Comes("the pair was cancelled", cancelled.Task, signing);
                release.SetResult();
                await signing;
            }
        }
        finally { release.TrySetResult(); }
        if (!signedInMeanwhile)
        {
            await d.Stopped(pair.Id, TextKey.GoogleReconnect);
            Check.Require(d.App.Host.Store!.Pairs.Find(pair.Id, PathNames.Key("beside"))?.Base != null && Read(pair, "beside") == "beside", "The file that came beside it was not recorded");
            Check.Require(new[] { "late", "waiting" }.All(name => d.App.Host.Store!.Pairs.VisibleNotice(pair.Id, name)?.LastError == null), "A file got a notice for the lost sign-in");
            d.Refused = false;
            d.Subject = "first";
            await d.SignIn();
        }
        await repair;
        Check.Require(d.Vault.ObserveGoogle(Account)!.Value.Stamp != signIn, "The new sign-in was not saved");
        await HostWaits.Idle(d.App.Host, pair.Id);
        await HostWaits.Until(d.App.Host, "every file came after the new sign-in", () => new[] { "late", "beside", "waiting" }.All(name => File.Exists(Path.Combine(pair.LocalRoot, name))));
        Check.Require(d.Find(pair.Id).LastError == null, "The pair kept its notice after the new sign-in");
    }

    // The sign-in is lost while a scan lists the Drive, and it is there again before the scan of the PC has ended: the pair ends without a problem and runs again.
    private static async Task LostDuringScan()
    {
        var clock = new Later();
        TaskCompletionSource? held = null;
        await using var d = await Drive.Open(clock: clock, local: (name, real) =>
            name == nameof(ILocalObserver.WalkAsync) && held is { } end ? EndsAfter(end.Task, (IAsyncEnumerable<WalkBatch>)real()!) : real());
        var pair = await d.Add("One", "A");
        d.Items.AddRange([new("inner", "Inner", "A"), new("late", "late", "inner", "late")]);
        d.Before = (path, _) =>
        {
            if (path != "/drive/v3/files" || clock.By != default) return Task.CompletedTask;
            d.Refused = true;
            clock.By = TimeSpan.FromHours(1);
            return Task.CompletedTask;
        };
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watching = d.App.Host.CurrentLog(pair.Id)!.Watch((line, _) => { if (line is { Kind: RunEventKind.Failed, What: nameof(TextKey.ReadDropboxFailed) }) refused.TrySetResult(); }, out _);
        held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var repair = d.Api.Call("pair.repair", new RepairPair(pair.Id));
        try
        {
            await HostWaits.Comes("the listing was refused", refused.Task);
            Check.Require(d.App.Host.Progress(pair.Id) != null, "The pair ended before its scan of the PC");
            d.Refused = false;
            var signing = d.SignIn();
            await HostWaits.Until("the pair was cancelled", () => d.App.Host.Progress(pair.Id) == null);
            held.SetResult();
            await signing;
        }
        finally { held.TrySetResult(); }
        await repair;
        await HostWaits.Until(d.App.Host, "the new file came", () => File.Exists(Path.Combine(pair.LocalRoot, "Inner", "late")));
        await HostWaits.Idle(d.App.Host, pair.Id);
        Check.Require(d.Find(pair.Id).LastError == null, "The cancelled pair saved a problem: " + d.Find(pair.Id).LastError);

        static async IAsyncEnumerable<WalkBatch> EndsAfter(Task end, IAsyncEnumerable<WalkBatch> walk)
        {
            await foreach (var batch in walk) yield return batch;
            await end;
        }
    }

    private static Task LostAccess() => Lost(d => d.Refused = true);
    private static Task OtherSubject() => Lost(d => d.Subject = "second");
    private static Task LostCredential() => Lost(d => d.Vault.RemoveGoogleObserved(Account, d.Vault.ObserveGoogle(Account)!.Value));
    private static Task OtherScope() => Lost(d => d.Instead = uri => uri.Segments.Last() == "token" ? Answer(HostContractChecks.GoogleGrant.Replace("drive.readonly", "drive.file")) : null);

    // The kept access value ends, and Google gives none for this account any more.
    private static async Task Lost(Action<Drive> change)
    {
        var clock = new Later();
        await using var d = await Drive.Open(clock: clock);
        var pair = await d.Add("One", "A");
        change(d);
        clock.By = TimeSpan.FromHours(1);
        var repair = d.Api.Call("pair.repair", new RepairPair(pair.Id));
        await d.Stopped(pair.Id, TextKey.GoogleReconnect);
        await repair;
        Check.Require(Read(pair, "file") == "news", "A lost sign-in looked like an empty Drive");
    }

    // Lets the item fail for its notice, puts its next try off for ever and changes the Drive, which reports no change: only a press can bring the item now.
    private static async Task<string> PutOff(Drive d, PairDef pair, string path, Action change)
    {
        var pairs = d.App.Host.Store!.Pairs;
        await d.App.Call(0, "repair", "--pair", pair.Id);
        await HostWaits.Until("the item failed: " + path, () => pairs.VisibleNotice(pair.Id, path)?.LastError != null);
        await d.App.Call(0, "pause", "--pair", pair.Id);
        var row = pairs.Find(pair.Id, PathNames.Key(path))!;
        await d.App.Host.Store.Base.RecordAsync(pair.Id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, row.LastError, long.MaxValue)], default);
        change();
        await d.App.Call(0, "resume", "--pair", pair.Id);
        await HostWaits.Idle(d.App.Host, pair.Id);
        Check.Require(pairs.Find(pair.Id, row.Key) == row with { Tries = row.Tries + 1 }, $"The item changed without a press: {pairs.Find(pair.Id, row.Key)}");
        return row.LastError!;
    }

    private static async Task Press(Drive d, PairDef pair, string path, string notice, bool grouped = false)
    {
        object input = grouped ? new ItemList(pair.Id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: notice) : new ItemPath(pair.Id, path, notice);
        var reply = await d.Api.Call("item.retry", input);
        Check.Require(reply.IsOk(), $"Retry was not taken: {reply}");
    }

    private static Task Settled(Drive d, PairDef pair) => HostWaits.Until("the pair settled", () =>
        Loop.RepairChecks.Quiet(d.App.Host.Loop(pair.Id)!, d.App.Host.Store!, pair, default));

    /// <summary>Holds the pair's next turn between its two looks at the rows that are due, once a folder made on the PC has started it.</summary>
    private sealed class HeldTurn : IDisposable
    {
        private readonly TaskCompletionSource began = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim release = new();
        private volatile Func<bool>? started;

        internal object? Answer(string name, Func<object?> real)
        {
            var answer = real();
            if (name == nameof(ILocalObserver.Head) && started?.Invoke() == true)
            {
                started = null;
                began.SetResult();
                release.Wait(Check.HangLimit);
            }
            return answer;
        }

        internal async Task Begin(Drive d, PairDef pair)
        {
            started = () => d.App.Host.Store!.Pairs.Find(pair.Id, PathNames.Key("made")) != null;
            Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "made"));
            await HostWaits.Comes("a turn began", began.Task);
        }

        public void Dispose() => release.Set();
    }

    // The file is deleted in Drive while it is in use on the PC, and is restored in Drive before the press: its copy stays where it is.
    private static async Task BackInDrive(bool held)
    {
        using var turn = new HeldTurn();
        await using var d = await Drive.Open(local: turn.Answer);
        var pair = await d.Add("One", "A");
        var path = Path.Combine(pair.LocalRoot, "file");
        var number = LocalStat.Read(path)!.FileId;
        var item = d.Items.Single(i => i.Id == "one");
        string notice;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            d.Items.Remove(item);
            notice = await PutOff(d, pair, "file", () => d.Items.Add(item));
        }
        // Looked at when the reading begins: a copy that went to the bin before it comes back from there as the same file.
        long? there = null;
        d.Before = (asked, _) =>
        {
            if (asked.EndsWith("/startPageToken", StringComparison.Ordinal)) there = LocalStat.Read(path)?.FileId;
            return Task.CompletedTask;
        };
        if (held) await turn.Begin(d, pair);
        await Press(d, pair, "file", notice);
        turn.Dispose();
        await Settled(d, pair);
        Check.Require(there == number, "The PC copy of a file that is back in Drive was taken away before the reading");
        Check.Require(LocalStat.Read(path)?.FileId == number, "The PC copy of a file that is back in Drive was taken away");
        Check.Require(d.App.Host.Store!.Pairs.VisibleNotice(pair.Id, "file") == null, "The file kept its notice");
    }

    // Google refused the content of a file, or the list of a folder. A press brings it, and also what else is new, as the whole pair is read.
    private static async Task ReadableAgain(bool folder, bool grouped)
    {
        await using var d = await Drive.Open();
        var pair = await d.Add("One", "A");
        d.Items.AddRange(folder ? [new("inner", "late", "A"), new("deep", "deep", "inner", "late")] : [new("late", "late", "A", "late")]);
        d.Instead = uri => uri.Query == "?alt=media" && uri.AbsolutePath.EndsWith("/late", StringComparison.Ordinal) || Uri.UnescapeDataString(uri.Query).Contains("'inner'", StringComparison.Ordinal)
            ? new(HttpStatusCode.Forbidden) { Content = new StringContent("") } : null;
        var notice = await PutOff(d, pair, "late", () =>
        {
            d.Instead = _ => null;
            d.Items.Add(new("beside", "beside", "A", "beside"));
        });
        var before = d.Scans;
        await Press(d, pair, "late", notice, grouped);
        await Settled(d, pair);
        Check.Require(File.Exists(Path.Combine(pair.LocalRoot, folder ? "late/deep" : "late")), "The item that can be read again did not come");
        Check.Require(File.Exists(Path.Combine(pair.LocalRoot, "beside")) && d.Scans == before + 1, $"One press read the whole pair {d.Scans - before} times");
    }

    // Retry All sends a call for each notice. The calls that come before the reading has begun are answered by one reading, and a press while it runs by one more.
    private static async Task PressesTogether()
    {
        using var turn = new HeldTurn();
        await using var d = await Drive.Open(local: turn.Answer);
        var pair = await d.Add("One", "A");
        string[] names = ["late1", "late2", "late3"];
        d.Items.AddRange(names.Select(name => new Item(name, name, "A", name)));
        d.Instead = uri => uri.Query == "?alt=media" ? new(HttpStatusCode.Forbidden) { Content = new StringContent("") } : null;
        var notice = await PutOff(d, pair, names[0], () => { });
        await HostWaits.Until("each file has its notice", () => names.All(name => d.App.Host.Store!.Pairs.VisibleNotice(pair.Id, name)?.LastError == notice));
        var before = d.Scans;
        TaskCompletionSource listing = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new();
        d.Before = (path, _) => path == "/drive/v3/files" && listing.TrySetResult() ? release.Task : Task.CompletedTask;
        try
        {
            await turn.Begin(d, pair);
            var told = await d.App.Call(0, "retry-all", "--pair", pair.Id, "--confirm");
            Check.Require(told.Contains("3", StringComparison.Ordinal), "Retry All did not press three notices: " + told);
            turn.Dispose();
            await HostWaits.Comes("the reading began", listing.Task);
            await Press(d, pair, names[0], notice);
        }
        finally
        {
            // A failure above is told at once: the pair cannot stop while either is held.
            turn.Dispose();
            release.SetResult();
        }
        await HostWaits.Until("the later press was answered", () => d.Scans > before + 1);
        await Settled(d, pair);
        Check.Require(d.Scans == before + 2, $"Retry All and a later press read the whole pair {d.Scans - before} times");
    }

    private static async Task PressRefused()
    {
        await using var d = await Drive.Open();
        var pair = await d.Add("One", "A");
        d.Items.Add(new("late", "late", "A", "late"));
        d.Instead = uri => uri.Query == "?alt=media" ? new(HttpStatusCode.Forbidden) { Content = new StringContent("") } : null;
        var notice = await PutOff(d, pair, "late", () => { });
        await d.App.Call(0, "pause", "--pair", pair.Id);
        var asked = d.Asked.Count;
        var reply = await d.Api.Call("item.retry", new ItemPath(pair.Id, "late", notice));
        Check.Require(reply.Status == ApiResult.Refused && d.Asked.Count == asked, $"A paused pair answered Retry with {reply} and {d.Asked.Count - asked} requests");
        var before = d.Scans;
        await d.App.Call(0, "resume", "--pair", pair.Id);
        await Settled(d, pair);
        Check.Require(d.Scans == before, "A refused press was carried out later");
    }

    // One press lists each folder once; the other requests do not grow with the folders.
    private static async Task PressRequests()
    {
        var requests = new List<int>();
        foreach (var folders in new[] { 1, 10 })
        {
            await using var d = await Drive.Open();
            for (var i = 0; i < folders; i++) d.Items.AddRange([new("folder" + i, "folder" + i, "A"), new("in" + i, "in" + i, "folder" + i, "content")]);
            var pair = await d.Add("One", "A");
            d.Items.Add(new("late", "late", "A", "late"));
            d.Instead = uri => uri.Query == "?alt=media" ? new(HttpStatusCode.Forbidden) { Content = new StringContent("") } : null;
            var notice = await PutOff(d, pair, "late", () => d.Instead = _ => null);
            var before = d.Asked.Count;
            await Press(d, pair, "late", notice);
            await Settled(d, pair);
            Check.Require(Read(pair, "late") == "late", "The file did not come");
            requests.Add(d.Asked.Count - before);
        }
        Check.Require(requests is [18, 27], $"One press sent {requests[0]} requests for 1 folder and {requests[1]} for 10");
    }

    private static async Task Listings()
    {
        await using var d = await Drive.Open();
        d.Items.AddRange([new("inner", "Inner", "A"), new("deep", "Deep", "inner"), new("twin-1", "Twin", "A"), new("twin-2", "Twin", "A"), new("slash", "L/R", "A")]);
        var rows = new List<FolderChild>();
        async Task<string[]> List(FolderChildren request, string status = ApiResult.Ok)
        {
            rows.Clear();
            var reply = await d.Api.Call("folder.children", request with { Paged = true }, default, page => { rows.AddRange(page.Deserialize<FolderChild[]>(ApiWire.Json)!); return Task.CompletedTask; });
            Check.Require(reply.Status == status, $"{request} answered {reply}");
            return [.. rows.Select(r => r.Name).Order(StringComparer.Ordinal)];
        }
        var draft = new FolderChildren(null, "remote", "", Account: Account, ParentId: "A");
        Check.Require((await List(draft)).SequenceEqual(["Inner", "file"]), "A new pair's tree offered a name that several items share: " + string.Join('|', rows));
        Check.Require((await List(draft with { Path = "Inner" })).SequenceEqual(["Deep"]) && (await List(draft with { ParentId = "a" })).SequenceEqual(["file"]), "The tree left the selected folder");
        await List(draft with { Pair = "pair" }, ApiResult.Invalid);
        var pair = await d.Add("One", "A");
        var saved = new FolderChildren(pair.Id, "remote", "");
        Check.Require((await List(saved)).SequenceEqual(["Inner", "file"]), "The saved pair's tree differs from the new one's");
        d.Refused = true;
        d.App.Host.Providers.Detach(Account);
        Check.Require((await List(saved, ApiResult.Partial)).Length == 0, "Rows came from a refused account");
    }

    // The account goes, or is signed in again, while a folder is listed: the listing gives no old rows.
    private static async Task OldRows()
    {
        await using var d = await Drive.Open();
        d.Items.AddRange([new("inner", "Inner", "A"), new("deep", "Deep", "inner")]);
        foreach (var path in new[] { "", "Inner" })
        foreach (var again in new[] { false, true })
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource();
            d.Before = (asked, _) => asked == "/drive/v3/files" && entered.TrySetResult() ? release.Task : Task.CompletedTask;
            var rows = 0;
            var listing = d.Api.Call("folder.children", new FolderChildren(null, "remote", path, Paged: true, Account: Account, ParentId: "A"), default, _ =>
            {
                rows++;
                return Task.CompletedTask;
            });
            try {
                await HostWaits.Comes("the folder was listed", entered.Task, listing);
                if (again) await d.SignIn();
                else Check.Require((await d.Api.Call("account.disconnect", new AccountId(Account))).IsOk(), "The account was not disconnected");
            } finally { release.TrySetResult(); }
            var reply = await listing;
            Check.Require(reply is { Status: ApiResult.Stale, Refusal: TextKey.AccountChangeStale } && rows == 0,
                $"Listing '{path}', signed in again: {again}, answered {reply} with {rows} pages of old rows");
            if (!again) d.Connect();
        }
    }

    // While the access value lasts, neither a scan nor a file reads the saved sign-in.
    private static async Task WarmReads()
    {
        await using var d = await Drive.Open();
        var pair = await d.Add("One", "A");
        var reads = new List<int>();
        foreach (var files in new[] { 10, 40 })
        {
            d.Items.AddRange(Enumerable.Range(0, files).Select(i => new Item($"{files}-{i}", $"{files}-{i}", "A", "content")));
            var before = Volatile.Read(ref d.Reads);
            await d.App.Call(0, "repair", "--pair", pair.Id);
            await HostWaits.Until(d.App.Host, "the files came", () => Directory.GetFiles(pair.LocalRoot, files + "-*").Length == files);
            await HostWaits.Idle(d.App.Host, pair.Id);
            reads.Add(Volatile.Read(ref d.Reads) - before);
        }
        Check.Require(reads.All(count => count == 0), $"The saved sign-in was read {reads[0]} times for 10 files and {reads[1]} times for 40");
    }

    // The account is signed in again while a Save reads the folders that it splits: old and new names are of one Drive, and the Save keeps every new sibling out.
    private static async Task SaveAcross()
    {
        await using var d = await Drive.Open();
        d.Items.AddRange([new("inner", "Inner", "A"), new("deep", "Deep", "inner"), new("leaf", "Leaf", "deep")]);
        var pair = await d.Add("One", "A");
        await d.App.Call(0, "pause", "--pair", pair.Id);
        Check.Require((await d.Api.Call("pair.setExclusion", new SetExclusion(pair.Id, [new("Inner", FolderStateChange.NotSynced)]))).IsOk(), "The folder was not left out");
        d.Items.AddRange([new("s1", "s1", "inner"), new("s2", "s2", "deep")]);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource();
        d.Before = (asked, _) => asked == "/drive/v3/files" && entered.TrySetResult() ? release.Task : Task.CompletedTask;
        var saving = d.Api.Call("pair.setExclusion", new SetExclusion(pair.Id, [new("Inner/Deep/Leaf", FolderStateChange.Synced)]));
        try
        {
            await HostWaits.Comes("the Save read a folder", entered.Task, saving);
            await d.SignIn();
        }
        finally { release.TrySetResult(); }
        var saved = await saving;
        var paths = d.Find(pair.Id).Rules.Exclusions.Select(e => e.Path).Order(StringComparer.Ordinal).ToArray();
        Check.Require(saved.IsOk() && paths.SequenceEqual(["Inner/Deep/s2", "Inner/s1"]), $"The Save answered {saved} and left out {string.Join('|', paths)}");
    }

    // Splitting a left-out folder names every sibling, the name that two items share too, so that it stays out when it is renamed apart.
    private static async Task SharedNameSave()
    {
        await using var d = await Drive.Open();
        d.Items.AddRange([new("inner", "Inner", "A"), new("deep", "Deep", "inner")]);
        var pair = await d.Add("One", "A");
        await d.App.Call(0, "pause", "--pair", pair.Id);
        Check.Require((await d.Api.Call("pair.setExclusion", new SetExclusion(pair.Id, [new("Inner", FolderStateChange.NotSynced)]))).IsOk(), "The folder was not left out");
        d.Items.AddRange([new("t1", "Both", "inner"), new("t2", "Both", "inner")]);
        // The client sends what its tree showed, which leaves the shared name out.
        var save = new SetExclusion(pair.Id, [new("Inner/Deep", FolderStateChange.Synced)], Preview: true, Siblings: new Dictionary<string, string[]> { ["Inner"] = ["Deep"] });
        var shown = ApiExchange.Required<FolderStates>(await d.Api.Call("pair.setExclusion", save)).Siblings;
        Check.Require(shown?["Inner"].Order(StringComparer.Ordinal).SequenceEqual(["Both", "Deep"]) == true, "The preview left out the name that two folders share: " + string.Join('|', shown?["Inner"] ?? []));
        var saved = await d.Api.Call("pair.setExclusion", save with { Preview = false, Siblings = shown });
        Check.Require(saved.IsOk() && d.Find(pair.Id).Rules.Exclusions.Select(e => e.Path).SequenceEqual(["Inner/Both"]), $"The Save lost the name that two folders share, or refused what was shown: {saved}");
    }

    // The ignore rules are read by the pair's Drive reader too: a session after an edit takes them as saved.
    private static async Task SavedIgnores()
    {
        await using var d = await Drive.Open();
        var pair = d.Find((await d.Add("One", "A")).Id);
        var provider = d.App.Host.Providers.ObserverProvider(pair with { Rules = pair.Rules with { Ignores = [new(IgnoreRule.KindName.FileName, "twin")] } }, () => d.Find(pair.Id));
        d.Items.AddRange([new("t1", "twin", "A", "one1"), new("t2", "twin", "A", "two2")]);
        var (reader, _) = await provider(default);
        var names = new List<string>();
        await foreach (var page in reader.ListAsync("/", false, default)) names.AddRange(page.Entries.Select(e => e.Path));
        Check.Require(names.Contains("/twin"), "The reader went on with ignore rules that are no longer saved");
        await d.App.Call(0, "pause", "--pair", pair.Id);
        await d.App.Call(0, "settings", "ignores", "--rules", "FileName:twin");
        var (filtered, _) = await provider(default);
        names.Clear();
        await foreach (var page in filtered.ListAsync("/", false, default)) names.AddRange(page.Entries.Select(e => e.Path));
        Check.Require(names.SequenceEqual(["/file"]), "Drive reported a clash for globally ignored names");
    }

    private static async Task LocalDiscard()
    {
        await using var d = await Drive.Open();
        var pair = d.Find((await d.Add("One", "A")).Id);
        await d.App.Call(0, "pause", "--pair", pair.Id);
        pair = d.Find(pair.Id);
        var db = d.App.Host.Store!; var asked = d.Asked.Count;
        async Task<string> Refuse(string digest)
        {
            var row = db.Pairs.Find(pair.Id, PathNames.Key("file"))!;
            var note = RecycleRefusal.Note(pair, row, digest);
            await db.Base.RecordAsync(pair.Id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, note, long.MaxValue)], default);
            return SavedNotice.Read(note).Detail!;
        }
        var wrong = await d.Api.Call("item.deleteRefusedVersion", new DeleteRefusedVersion(pair.Id, "file", await Refuse(Digest("older"))));
        Check.Require(!wrong.IsOk() && Read(pair, "file") == "news", "A version with other contents was deleted");
        var right = await d.Api.Call("item.deleteRefusedVersion", new DeleteRefusedVersion(pair.Id, "file", await Refuse(Digest("news"))));
        Check.Require(right.IsOk() && !File.Exists(Path.Combine(pair.LocalRoot, "file")) && d.Asked.Count == asked, $"The exact version was not deleted offline: {right}");
    }

    private static async Task Restored()
    {
        await using var old = await Drive.Open();
        var pair = await old.Add("One", "A");
        var path = Path.Combine(old.Folder("Backup"), ResourceNames.SettingsFile);
        await old.App.Call(0, "settings", "save", "--path", path);
        await old.App.Call(0, "pairs", "remove", "--pair", pair.Id);
        async Task<RestoreRow> Restore(Drive to)
        {
            var listed = ApiExchange.Required<RestoreList>(await to.Api.Call("settings.restore", new BackupRestore(path, Preview: true)));
            if (listed.Pairs.Single() is { Provider: PairDef.GoogleDrive, RemoteRootId: not null })
            {
                var line = listed.Items.Single(row => row.Pair == pair.Id).Text;
                var folder = ClientText.Format(ClientKey.DeviceDetail, ClientText.Get(ClientKey.GoogleDrive), pair.RemoteRootId);
                Check.Require(line.Contains(pair.LocalRoot + " <- ", StringComparison.Ordinal) && line.EndsWith(folder, StringComparison.Ordinal), "Drive restore: " + line);
            }
            return ApiExchange.Optional<Page<RestoreRow>>(await to.Api.Call("settings.restore", new BackupRestore(Listed: listed)))!.Items.Single();
        }
        var text = File.ReadAllText(path);
        await using (var fresh = await Drive.Open())
        {
            foreach (var (field, value) in new[] { ("remoteRootId", null), ("provider", DropboxProtocol.ProviderId) })
            {
                Check.Edit(path, root => root["pairs"]![pair.Id]![field] = value);
                Check.Require((await Restore(fresh)).Status == ApiResult.Refused && (await fresh.App.Host.List(default)).Count == 0, $"A pair with a wrong {field} came back");
                File.WriteAllText(path, text);
            }
            fresh.Items.RemoveAll(i => i.Id == "A"); fresh.Items.AddRange([new("A", "Same", "gone"), new("gone", "Gone", "A")]);
            Check.Require((await Restore(fresh)).Status == ApiResult.Failed && (await fresh.App.Host.List(default)).Count == 0, "A folder that left My Drive was paired again");
            fresh.Items.RemoveAll(i => i.Id is "A" or "gone"); fresh.Items.Add(new("A", "Renamed", "parent"));
            Check.Require((await Restore(fresh)).Status == ApiResult.Ok, "The pair did not come back");
            var restored = (await fresh.App.Host.List(default)).Single();
            Check.Require(restored is { Provider: PairDef.GoogleDrive, RemoteRootId: "A", RemoteRoot: "/" }, "The restored pair lost its Drive folder");
            await HostWaits.Idle(fresh.App.Host, restored.Id);
            Check.Require((await Restore(fresh)).Status == ApiResult.Conflict, "The pair was restored twice");
        }
        await using var absent = await Drive.Open();
        Check.Require((await absent.Api.Call("account.disconnect", new AccountId(Account))).IsOk(), "The account was not disconnected");
        var row = await Restore(absent);
        Check.Require(row.Status == ApiResult.Absent && row.Text.EndsWith(Text.Get(TextKey.GoogleReconnect), StringComparison.Ordinal), $"A pair came back without its account: {row}");
    }

    private static async Task NoRegistration()
    {
        if (!PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(DrivePairChecks))) return;
        await using var d = await Drive.Open(registerShellRoots: true);
        var outer = await d.App.Add("Outer");
        await HostWaits.Idle(d.App.Host, outer.Id);
        Check.Require(SyncRoot.Binding(outer) == true, "The Dropbox pair's folder was not registered");
        var alone = await d.Add("Alone", "A");
        Check.Require(SyncRoot.Binding(alone) == null, "Windows was told that a Google Drive pair has online-only files");
        // Inside the Dropbox pair it still counts: the folder around it gives up its registration.
        await d.App.Call(0, "pairs", "add", "--name", "Inner", "--local", Directory.CreateDirectory(Path.Combine(outer.LocalRoot, "Inner")).FullName, "--path", "/", "--parent-id", "a", "--account", Account);
        await HostWaits.Idle(d.App.Host, outer.Id);
        Check.Require(SyncRoot.Binding(outer) == null, "An overlapping Google Drive pair was not counted");
    }
}
