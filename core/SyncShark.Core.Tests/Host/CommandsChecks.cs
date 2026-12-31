using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.Harness;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Host;

internal static class CommandsChecks
{
    // A refused token exchange reaches the caller as the sign-in's own display-safe reason and the log as its failure tag.
    private static async Task RefusedExchangeAsync()
    {
        const string secret = "fixture-secret";
        var lines = new List<string>();
        SyncShark.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { Content = new StringContent(secret) })));
        var browser = new LoopbackBrowser();
        var commands = new SyncShark.Host.Commands(Path.GetTempPath(), DropboxProviderChecks.BoundApi(http, TimeProvider.System),
            new CredentialStoreChecks.Vault().Store(), new SignInCallback(browser.Open));
        var result = await commands.Connect(null!, default);
        Check.Require(result.Status == ApiResult.Failed && result.Refusal == TextKey.SignInReturnRetry &&
            result.Reason?.StartsWith(nameof(TextKey.SignInReturnRetry) + "; " + nameof(HttpRequestException), StringComparison.Ordinal) == true && lines.SequenceEqual([result.Reason]) &&
            !result.Reason.Contains(secret, StringComparison.Ordinal) && !result.ShownReason()!.Contains(secret, StringComparison.Ordinal),
            "A refused token exchange did not reach the caller and the log as its own sanitized reason");
        // The platform ending the person's step (the SDK's null credential) is named in both the refusal and the log.
        lines.Clear();
        var cancelled = await new SyncShark.Host.Commands(Path.GetTempPath(), DropboxProviderChecks.BoundApi(http, TimeProvider.System),
            new CredentialStoreChecks.Vault().Store(), new PlatformCancel()).Connect(null!, default);
        Check.Require(cancelled.Refusal == TextKey.SignInCancelled && lines.Single().StartsWith(nameof(TextKey.SignInCancelled) + "; ", StringComparison.Ordinal),
            "A platform-cancelled sign-in did not reach the caller and the log as its own reason");
    }

    private sealed class PlatformCancel : SignIn.IAuthorizer
    {
        public Task<(string AccessToken, string? RefreshToken, DateTime ExpiresUtc, string? AccountId, IReadOnlyList<string> Scopes)>
            AuthorizeAsync(DropboxApi api, CancellationToken ct) => Task.FromCanceled<(string, string?, DateTime, string?, IReadOnlyList<string>)>(new CancellationToken(true));
    }

    public static async Task Run()
    {
        await FailedLaunchClosesLog();
        await RefusedExchangeAsync();
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe = new(cloud)); await f.Start();
        var pair = await f.AddPaused("A"); var id = pair.Id; var db = f.Host.Store!;
        await f.Call(2, "unknown"); await f.Call(0, "pairs", "exclude", "--pair", id, "--rel", "kept");
        Check.Require((await f.Call(0, "pairs", "exclusions", "--pair", id)).Contains("kept"), "Exclusion missing");
        Check.Require((await f.Call(2, "make", "online-only", "--pair", id, "--rel", "KEPT")).TrimEnd() == Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, "KEPT")) &&
            (await f.Call(2, "keep", "on", "this", "pc", "--pair", id, "--rel", "kept/child")).TrimEnd() == Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, "kept/child")), "Excluded paths must refuse both pin commands");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", "KEPT");
        Check.Require((await f.Call(0, "pairs", "exclusions", "--pair", id)).Length == 0, "Include did not remove the matching rule");
        await f.Call(0, "pairs", "exclude", "--pair", id, "--rel", "Café");
        const string child = "cafe\u0301/child";
        Check.Require((await f.Call(2, "make", "online-only", "--pair", id, "--rel", child)).TrimEnd() == Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, child)) &&
            (await f.Call(2, "keep", "on", "this", "pc", "--pair", id, "--rel", child)).TrimEnd() == Text.Get(TextKey.OnlineOnlyPathExcluded, (TextArg.Path, child)), "Decomposed child bypassed exclusion");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", "Café");
        await f.Call(0, "ignores", "set", "--pair", id, "--rules", "FileExtension:TMP");
        var ignores = await f.Call(0, "ignores", "list", "--pair", id);
        Check.Require(ignores.StartsWith(Text.Get(TextKey.ResultIgnoreRulesHeader, (TextArg.Pair, pair.Name)), StringComparison.Ordinal) && ignores.Contains(".tmp"), "Pair name or normalized ignore missing");
        await f.Call(0, "pairs", "new-files", "--pair", id, "--choice", "online-only");
        Check.Require((await db.Pairs.ListAsync(default)).Single().Rules.NewFilesOnlineOnly &&
            (await f.Call(0, "ignores", "list", "--pair", id)).Contains(".tmp"), "New-files lost the choice or replaced other rules");
        await f.Call(0, "pairs", "explorer-icon", "--pair", id, "--choice", "dropbox");
        Check.Require(db.Pairs.Find(id)!.Rules is { DropboxIcon: true, NewFilesOnlineOnly: true }, "Icon edit lost another pair rule");
        await f.Call(2, "pairs", "explorer-icon", "--pair", id, "--choice", "download");
        await f.Call(0, "pairs", "explorer-icon", "--pair", id, "--choice", "sync-shark");
        Check.Require(!db.Pairs.Find(id)!.Rules.DropboxIcon, "Default icon was not restored");
        await f.Call(0, "pairs", "fix-names", "--pair", id, "--choice", "on");
        Check.Require(db.Pairs.Find(id)!.Rules is { FixWindowsNames: true, NewFilesOnlineOnly: true }, "Fix-names on was not stored, or lost another pair rule");
        await f.Call(2, "pairs", "fix-names", "--pair", id, "--choice", "download");
        await f.Call(0, "pairs", "fix-names", "--pair", id, "--choice", "app");
        Check.Require(db.Pairs.Find(id)!.Rules.FixWindowsNames == null, "Fix-names app did not store no choice");
        var before = DateTimeOffset.Now;
        await f.Call(0, "pause", "--pair", id, "--for", "half-hour");
        Check.Require(db.Pairs.Find(id)!.Rules is { Paused: true, ResumeAt: { } resume } && resume >= before.AddMinutes(30) && resume <= DateTimeOffset.Now.AddMinutes(30),
            "Pause --for half-hour did not resume after half an hour");
        await f.Call(2, "pause", "--pair", id, "--for", "week");
        await f.Call(2, "resume", "--pair", id, "--for", "tomorrow");
        await f.Call(0, "pause", "--pair", id);
        Check.Require(db.Pairs.Find(id)!.Rules is { Paused: true, ResumeAt: null }, "Pause without --for kept a resume time");
        await f.Call(2, "pairs", "new-files", "--pair", id, "--choice", "cancel");
        await f.Call(0, "pairs", "new-files", "--pair", id, "--choice", "download");
        Check.Require(!(await db.Pairs.ListAsync(default)).Single().Rules.NewFilesOnlineOnly, "Download did not clear online-only arrivals");
        await f.Call(2, "ignores", "set", "--pair", id, "--rules", "bad");
        await f.Call(0, "ignores", "set", "--pair", id, "--rules", "none");
        var defaults = await f.Call(0, "settings", "ignores");
        Check.Require(defaults.Contains("FolderName:node_modules") && defaults.Contains("FolderName:__pycache__"), "Missing global defaults");
        await f.Call(0, "settings", "ignores", "--rules", "FolderName:Cache");
        await f.Call(2, "settings", "ignores", "--rules", "bad");
        var inherited = await f.Call(0, "ignores", "list", "--pair", id);
        Check.Require(inherited.Contains("FolderName:cache") && inherited.Contains("settings ignores") &&
            (await f.Call(0, "settings", "ignores")).Trim() == "FolderName:cache", "The pair did not identify inherited rules");
        await f.Call(0, "settings", "ignores", "--rules", "none");
        Check.Require((await f.Call(0, "settings", "ignores")).Trim() == "", "An empty global list was not kept");
        string reserved = IgnoreRule.Reserved.Value;
        Check.Require((await f.Call(0, "ignores", "list", "--pair", id)).TrimEnd() == Text.Get(TextKey.ResultIgnoreRulesHeader, (TextArg.Pair, pair.Name)) + Environment.NewLine +
            Text.Get(TextKey.ResultIgnoreRuleLine, (TextArg.Value, "FolderName:" + reserved + "  " + Text.Get(TextKey.ReservedFolderReason))) &&
            db.Pairs.Find(id)!.Rules.Ignores.Count == 0, "The list must end with the reserved folder and its reason, and the pair must not store it");
        // Excluded and included again, the reserved folder is stored as one that a rule of the user hides.
        await f.Call(0, "ignores", "set", "--pair", id, "--rules", "FolderName:cache");
        foreach (var name in new[] { "cache", reserved }) { await f.Call(0, "pairs", "exclude", "--pair", id, "--rel", name); await f.Call(0, "pairs", "include", "--pair", id, "--rel", name); }
        FirstSyncRange Again(string name) => db.Pairs.Find(id)!.Rules.FirstSyncs.Single(r => r.Path == name) with { Path = "", Since = null };
        Check.Require(Again("cache") == Again(reserved) && db.Pairs.Find(id)!.Rules.Exclusions.Count == 0, "Including the reserved folder must store what including any ignored folder stores");
        await f.Call(0, "ignores", "set", "--pair", id, "--rules", "none");
        var facts = new LocalFacts(false, 1, 1, 1);
        await db.Observed.ApplyLocalAsync(id, [new("blocked", facts)], null, default);
        var row = DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single();
        await db.Base.RecordAsync(id, [new(row, RecordKind.Failed, facts, null, null, nameof(TextKey.FailLocalInUse) + "\tEditor", long.MaxValue)], default);
        var notice = await f.Call(0, "notices", "--pair", id);
        Check.Require(notice.Contains("blocked") && notice.Contains("Editor"), "Notice omitted its path or holder");
        await f.Call(0, "ignore", "--pair", id, "--rel", "blocked");
        Check.Require(!(await f.Call(0, "notices", "--pair", id)).Contains("blocked"), "Ignore did not hide notice");
        await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootChanged), default);
        await probe!.BeforeFirstTurn(f, id, () => f.Call(0, "retry", "--pair", id, "--rel", "blocked"));
        Check.Require(DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().Key == row.Key && (await db.Pairs.ListAsync(default)).Single().LastError == nameof(TextKey.FailRootChanged), "Retry did not make row due, or admitted a root");
        await f.Call(2, "retry", "--pair", id, "--rel", "absent");
        await f.Call(2, "ignore", "--pair", id, "--rel", "absent");
        await db.Pairs.SetRulesAsync(id, r => r with { FirstSyncs = [] }, default); // The root choices below need a pair whose first sync is over.
        await f.Call(2, "pairs", "root", "--pair", id, "--choice", "now");
        await f.Call(2, "pairs", "remove", "--pair", id, "--choice", "first-sync");
        await f.Call(0, "pairs", "root", "--pair", id, "--choice", "keep");
        var kept = (await db.Pairs.ListAsync(default)).Single(); Check.Require(kept.FirstSyncDone && kept.Roots == pair.Roots && kept.LastError == null, "Keep changed baseline or retained pair error");
        await f.Call(0, "pairs", "root", "--pair", id, "--choice", "first-sync");
        Check.Require(!(await db.Pairs.ListAsync(default)).Single().FirstSyncDone, "First-sync did not reset the pair");
        Check.Require((await f.Call(0, "pairs", "remove", "--pair", id, "--choice", "cancel")).TrimEnd() == "Pair A was not removed.", "Cancelled removal did not name the pair");
        Check.Require((await f.Call(0, "pairs", "remove", "--pair", id)).TrimEnd() == "Pair A was removed. Your files were not deleted.", "Removal did not name the pair");
        await Accounts();
        await Reconnect();
        await Reconnect("last_error");
        await Reconnect("state_json");
        await AddRefusals();
        await SamePairOnce();
        await MovedOntoAnotherPair();
    }

    private static async Task FailedLaunchClosesLog()
    {
        using var pc = new Convergence.PcUser();
        var path = pc.At("fixture.db");
        var logs = pc.At("logs");
        var failure = new IOException("Observer unavailable");
        var host = new SyncShark.Host.Host(_ => throw new InvalidOperationException(), pc.Files, (_, _) => throw failure) {
            PublishTopology = _ => { }
        };
        var db = await Db.OpenAsync(path, default);
        host.Attach(db, null, path, logs, () => { });
        try {
            var pair = new PairDef(ResourceNames.NewId(), "Pair A", Directory.CreateDirectory(pc.At("pair")).FullName, "/Pair", "fixture", "account", new([], []), null, null);
            await db.Pairs.AddAsync(pair, default);
            await host.StartAsync(default);
            Check.Require(host.Progress(pair.Id) == null && db.Pairs.Find(pair.Id) is { LastError: nameof(TextKey.PairNotSyncing), Rules.Paused: true },
                "A pair that could not start was not switched Off with its problem");
            // The failed launch lets go of its log at once: while the host runs, only readers, which allow writing, may hold one.
            foreach (var log in Directory.GetFiles(logs).Where(p => !p.EndsWith(ResourceNames.ActivitySuffix, StringComparison.Ordinal)))
                using (File.Open(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { }
            await HostWaits.Comes("the host stopped", host.StopAsync(default)); // The activity index reads the logs until the host stops.
            var written = Directory.GetFiles(logs);
            Check.Require(written.Length != 0, "The failed launch wrote no log");
            foreach (var log in written) using (File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        } finally { await HostWaits.Comes("the host stopped", host.StopAsync(default)); }
    }

    internal sealed class LaunchFailures(ILocalFiles files, Dictionary<string, Exception> stages) : TestDoubles.PortableNames(files)
    {
        public override LocalFacts? Read(PairDef pair, string path) =>
            stages.TryGetValue(path, out var failure) ? throw failure : base.Read(pair, path);
    }

    private static async Task Reconnect(string? rejectedColumn = null)
    {
        var stages = new Dictionary<string, Exception>();
        await using var f = new HostContractChecks.Fixture(wrapLocal: files => new LaunchFailures(files, stages), databaseName: "reconnect.db");
        await f.Start();
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) =>
            DropboxProviderChecks.Json("""{"account_id":"fixture","root_info":{"root_namespace_id":"root","home_namespace_id":"home"}}""")));
        f.Commands = new(f.Folder.FullName, DropboxProviderChecks.BoundApi(http, TimeProvider.System),
            new CredentialStoreChecks.Vault().Store(), new SignInChecks.FakeAuthorizer("fixture"));
        var id = (await f.Call(0, "accounts", "connect")).Trim();
        var off = await CatchesUp(f, id);
        var pairs = await RunningPairs(f, id, off);
        var typed = pairs.First(); var untyped = pairs[1];
        await FailedLaunches(f, id, stages, pairs, rejectedColumn);
        if (rejectedColumn != null) {
            Check.Require(f.Host.Progress(off.Id) == null && f.Host.Store!.Pairs.Find(off.Id)!.Rules.Paused, "Store failure enabled an Off pair");
            await Problem(f, typed, rejectedColumn == "last_error" ? null : TextKey.FailRootChanged, paused: rejectedColumn != "state_json");
            await Problem(f, untyped, TextKey.PairNotSyncing);
            return;
        }
        await ProblemsSurvive(f, stages, pairs);
    }

    /// <summary>A change made while the account was away arrives from the saved cursors, without a Repair; an Off pair stays off.</summary>
    private static async Task<PairDef> CatchesUp(HostContractChecks.Fixture f, string id)
    {
        var enabled = await f.AddPaused("Enabled", id); var off = await f.AddPaused("Off", id);
        await f.Call(0, "resume", "--pair", enabled.Id);
        await Watching(f, enabled);
        await f.Call(0, "accounts", "disconnect", "--account", id);
        Check.Require(f.Host.Progress(enabled.Id) == null, "Disconnect left the pair running");
        var globals = IgnoreRule.Defaults.Select(IgnoreRule.Format);
        await f.Call(0, "settings", "ignores", "--rules", string.Join(';', globals.Append("FileName:away")));
        Check.Require(f.Host.Store!.Pairs.RepairOwed(enabled.Id) == null && new PathScope(f.Host.Store.Pairs.Find(enabled.Id)!).Hides("away", null, false),
            "An addition while signed out was missed or requested a scan");
        f.Cloud.User.Create(enabled.RemoteRoot + "/item", [1]);
        await f.Call(0, "accounts", "connect");
        await Watching(f, enabled);
        Check.Require(File.ReadAllBytes(Path.Combine(enabled.LocalRoot, "item")) is [1] && f.Host.Progress(enabled.Id)?.LastRepairEnd == null,
            "Reconnect did not sync the offline change from the saved cursors without Repair");
        Check.Require(f.Host.Progress(off.Id) == null && f.Host.Store!.Pairs.Find(off.Id)!.Rules.Paused, "Reconnect enabled an Off pair");
        return off;
    }

    private static async Task<PairDef[]> RunningPairs(HostContractChecks.Fixture f, string id, PairDef off)
    {
        await f.AddPaused("First", id);
        await f.AddPaused("Second", id);
        var pairs = (await f.Host.List(default)).Where(p => p.Id != off.Id).ToArray();
        foreach (var pair in pairs.Where(p => p.Rules.Paused)) {
            await f.Call(0, "resume", "--pair", pair.Id);
            await Watching(f, pair);
        }
        return pairs;
    }

    /// <summary>Two pairs that cannot start leave a sanitized diagnostic each and do not hold back the pair after them.</summary>
    private static async Task FailedLaunches(HostContractChecks.Fixture f, string id, Dictionary<string, Exception> stages, PairDef[] pairs, string? rejectedColumn)
    {
        await f.Call(0, "accounts", "disconnect", "--account", id);
        var later = pairs.Last();
        f.Cloud.User.Create(later.RemoteRoot + "/later", [2]);
        var typed = pairs.First();
        var untyped = pairs[1];
        Stage(stages, typed, new RemoteReadStoppedException(TextKey.FailRootChanged, "fixture detail"));
        Stage(stages, untyped, new InvalidOperationException("fixture detail"));
        var lines = new List<string>();
        SyncShark.Host.DiagnosticLog.PairLog.Value = new Loop.RepairChecks.Log(lines.Add);
        if (rejectedColumn != null) {
            Store.SettingsFileChecks.Raw(f.Host.Store!, $"CREATE TRIGGER refuse BEFORE UPDATE OF {rejectedColumn} ON pair WHEN OLD.id='{typed.Id}' BEGIN SELECT RAISE(ABORT,'store detail'); END");
        }
        var reply = await f.Commands.Connect(f.Host, default);
        var started = f.Host.Progress(later.Id) != null;
        var saved = f.Commands.Connections.Read(f.Folder.FullName).Contains(id);
        Check.Require(saved && reply.IsOk() && reply.Value is AccountId account && account.Id == id && started,
            $"Reconnect rejected={rejectedColumn}, saved={saved}, reply={reply.Status}, later started={started}, first paused={f.Host.Store!.Pairs.Find(typed.Id)!.Rules.Paused}, problem={f.Host.Store.Pairs.Find(typed.Id)!.LastError}");
        await Watching(f, later);
        Check.Require(File.ReadAllBytes(Path.Combine(later.LocalRoot, "later")) is [2] && f.Host.Progress(later.Id)?.LastRepairEnd == null,
            "A failed launch prevented normal catch-up or triggered Repair");
        foreach (var failure in stages.Values)
            Check.Require(lines.Any(line => line.StartsWith(failure.GetType().Name + "; ") && !line.Contains(failure.Message)), "Missing sanitized launch diagnostic");
        if (rejectedColumn != null) {
            Check.Require(lines.Any(line => line.StartsWith(nameof(Microsoft.Data.Sqlite.SqliteException) + "; ")) && lines.All(line => !line.Contains("store detail")),
                "Missing or unsanitized store diagnostic");
        }
    }

    /// <summary>The stored problems outlast another connect and a restart, until the user turns a pair on.</summary>
    private static async Task ProblemsSurvive(HostContractChecks.Fixture f, Dictionary<string, Exception> stages, PairDef[] pairs)
    {
        var typed = pairs.First(); var untyped = pairs[1];
        await f.Call(0, "accounts", "connect");
        await Problem(f, typed, TextKey.FailRootChanged);
        await Problem(f, untyped, TextKey.PairNotSyncing);
        foreach (var name in stages.Keys) {
            var stage = pairs.Select(p => Path.Combine(p.LocalRoot, name)).Single(File.Exists);
            Check.Require(File.ReadAllBytes(stage) is [1], "Failed launch changed the stage");
            File.Move(stage, Path.Combine(f.Folder.FullName, name));
        }
        await f.Restart();
        await Problem(f, typed, TextKey.FailRootChanged);
        await Problem(f, untyped, TextKey.PairNotSyncing);
        await f.Call(0, "resume", "--pair", untyped.Id);
        await Watching(f, untyped);
        Check.Require(f.Host.Store!.Pairs.Find(untyped.Id)!.LastError == null && f.Host.Progress(untyped.Id)?.LastRepairEnd == null,
            "Switching On retained the launch problem or triggered Repair");
        await f.Call(0, "resume", "--pair", typed.Id);
        Check.Require(f.Host.Store.Pairs.Find(typed.Id)!.LastError == nameof(TextKey.FailRootChanged), "On cleared a typed root problem");
    }

    /// <summary>Leaves an unfinished stage that fails the next launch of the pair when it is read.</summary>
    internal static void Stage(Dictionary<string, Exception> stages, PairDef pair, Exception failure)
    {
        var path = StageNames.For(pair);
        File.WriteAllBytes(path, [1]);
        stages.Add(Path.GetFileName(path), failure);
    }

    private static async Task Problem(HostContractChecks.Fixture f, PairDef pair, TextKey? key, bool paused = true)
    {
        var api = new SyncShark.Host.HostApi(f.Host, f.Commands);
        var info = ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(pair.Id)));
        var notices = ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", new ItemList(pair.Id, ItemList.Notices)));
        Check.Require(!info.Running && info.Definition.Rules.Paused == paused && info.Definition.Rules.ResumeAt == null && info.Definition.LastError == key?.ToString(),
            $"Failed launch did not leave paused={paused}, problem={key}");
        if (key == null) {
            Check.Require(info.Notices == 0 && info.ProblemText == null && notices.Items is [], "Rejected problem appeared as saved");
            return;
        }
        var text = Text.Get(key.Value, (TextArg.Pair, pair.Name));
        Check.Require((await f.Call(0, "status", "--pair", pair.Id)).Contains(text), "Status did not show the stored problem");
        if (paused) Check.Require((await f.Call(2, "repair", "--pair", pair.Id)).TrimEnd() == text, "Refused Repair did not show the stored problem");
        Check.Require(info.Notices == 1 && info.ProblemText == text && notices.Items is [{ Path: null, Actions: [] } notice] && notice.Text == text,
            $"Failed launch did not leave one {key} notice");
    }

    private static Task Watching(HostContractChecks.Fixture f, PairDef pair) => HostWaits.Until(f.Host, $"{pair.Name} was idle and watching its folders",
        () => HostWaits.Running(f.Host, pair.Id) is { Phase: PairPhase.Idle, ObservationAttached: true });

    internal static async Task Accounts()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var vault = new CredentialStoreChecks.Vault(); var credentials = vault.Store(); var browser = new LoopbackBrowser();
        const string account = "fixture-account";
        var id = Connections.CreateConnectionId(account); var other = Connections.CreateConnectionId("other-account");
        bool grant = false; int accountReads = 0, quotaReads = 0; var returnedAccount = account;
        using var http = new HttpClient(new DropboxProviderChecks.ReplyWire((request, _) => {
            if (request.RequestUri == Routes.Endpoint("oauth2/token"))
                return DropboxProviderChecks.Json(JsonSerializer.Serialize(new {access_token = "fixture-access", refresh_token = "fixture-refresh",
                    scope = string.Join(' ', grant ? SignIn.RequiredScopes : SignIn.RequiredScopes.Skip(1)), account_id = returnedAccount}));
            if (request.RequestUri == Routes.Endpoint(DropboxProtocol.GetSpaceUsage)) {
                Interlocked.Increment(ref quotaReads);
                return DropboxProviderChecks.Json("{}");
            }
            DropboxProviderChecks.CheckAccountRequest(request, "fixture-access");
            Interlocked.Increment(ref accountReads);
            return DropboxProviderChecks.Json(JsonSerializer.Serialize(new {account_id = returnedAccount, name = new { display_name = returnedAccount == account ? "Pair A account" : "Pair B account" }, root_info = new {root_namespace_id = "root", home_namespace_id = "home"}}));
        }));
        var root = f.Folder.FullName;
        f.Commands = new SyncShark.Host.Commands(root, DropboxProviderChecks.BoundApi(http, TimeProvider.System), credentials, new SignInCallback(browser.Open));
        var connections = f.Commands.Connections; connections.SetConnected(root, ref root, other, true); credentials.Save(other, "other-fixture");
        await f.Call(2, "accounts", "connect"); await HostWaits.Comes("the browser got its sign-in page", browser.Receipt!);
        Check.Require(credentials.ReadOwn(id) == null && connections.Read(root).SequenceEqual([other]), "Rejected grant published membership or credentials");
        grant = true;
        Check.Require((await f.Call(0, "accounts", "connect")).Trim() == id, "Connect did not return just its verified connection id"); await HostWaits.Comes("the browser got its sign-in page", browser.Receipt!);
        Check.Require(credentials.ReadOwn(id) != null && connections.Read(root).Contains(id) && f.Commands.Verified[id] == (account, "root", "home"), "Verified account was not bound");
        Check.Require(new Connections().ReadAccounts(root)[id] == "Pair A account", "Connect discarded the verified display name");
        int before = accountReads;
        var mismatch = (AccountInfo[])(await f.Commands.Accounts(default)).Value!;
        Check.Require(mismatch.Contains(new(id,"Pair A account",Provider: DropboxProtocol.ProviderId,Verified: true)) && mismatch.Contains(new(other,null,Provider: DropboxProtocol.ProviderId,Verified: false)), "Failed identity lookup lost the id or borrowed a label");
        returnedAccount = "other-account";
        var filled = (AccountInfo[])(await f.Commands.Accounts(default)).Value!;
        Check.Require(filled.Contains(new(other,"Pair B account",Provider: DropboxProtocol.ProviderId,Verified: true)) && new Connections().ReadAccounts(root)[other] == "Pair B account", "Legacy connection was not filled durably on retry");
        await f.Commands.Accounts(default);
        Check.Require(accountReads == before + 6 && quotaReads == 3,
            "Each list must read both identities and quota only for the matching credential");
        returnedAccount = account;
        vault.Put(CredentialStore.RegisteredTarget, "legacy-fixture");
        await f.Call(0, "accounts", "disconnect", "--account", id);
        Check.Require(connections.Read(root).SequenceEqual([other]) && !f.Commands.Verified.ContainsKey(id) && credentials.ReadOwn(id) == null &&
            credentials.ReadLegacy() == null && credentials.ReadOwn(other) != null, "Disconnect failed to isolate membership, identity or credentials");
        // A file cannot be used as the parent folder of the connection list.
        var blocked = Path.Combine(root,"blocked"); await File.WriteAllTextAsync(blocked,"");
        var result = await new SyncShark.Host.Commands(blocked,DropboxProviderChecks.BoundApi(http,TimeProvider.System),credentials,new SignInCallback(browser.Open)).Connect(f.Host,default);
        await HostWaits.Comes("the browser got its sign-in page", browser.Receipt!);
        Check.Require(result.Status == "partial" && result.Value is SyncShark.Cli.Shared.Api.AccountId saved && saved.Id == id && credentials.ReadOwn(id) != null &&
            result.Refusal == TextKey.SignInReturnRetry && result.Reason?.StartsWith(nameof(TextKey.SignInReturnRetry) + "; ", StringComparison.Ordinal) == true,
            "Saved grant and failed membership publication were not distinguished");
        Check.Require(!File.Exists(f.PathToStore), "Account commands created a pair database");
    }

    // The API of a started host whose fake account can hold a call.
    private static async Task<(HostContractChecks.Fixture Fixture, FakeDropbox Cloud, HostChecks.Probe Probe, SyncShark.Host.HostApi Api)> Started()
    {
        var cloud = new FakeDropbox(TimeProvider.System); var probe = new HostChecks.Probe(cloud);
        var f = new HostContractChecks.Fixture(_ => probe, cloud);
        try { await f.Start(); }
        catch { await f.DisposeAsync(); throw; }
        return (f, cloud, probe, new(f.Host, f.Commands));
    }

    /// <summary>The same account and folders are added once, however they are written and when two requests meet; pairs that share only a part are added.</summary>
    private static async Task SamePairOnce()
    {
        var (f, cloud, probe, api) = await Started(); await using var host = f;
        var faults = new List<string>();
        var pc = f.Folder.CreateSubdirectory("Parent").FullName; var inner = Directory.CreateDirectory(Path.Combine(pc, "Child")).FullName;
        foreach (var folder in new[] { "/Parent", "/Parent/Child" }) cloud.User.CreateFolder(folder);
        var request = new AddPair("Pair A", pc, "/Parent", "account");
        async Task Adds(string what, AddPair add, bool added)
        {
            var before = (await f.Host.List(default)).Count;
            var asked = probe.Hold(nameof(IRemoteReader.RootIdAsync)); asked.Release.SetResult();
            var reply = await api.Call("pair.add", add); var more = (await f.Host.List(default)).Count - before;
            if (added ? !reply.IsOk() || more != 1 : reply is not { Status: ApiResult.Conflict } || reply.ShownReason() != "Already paired" || more != 0 || asked.Entered.Task.IsCompleted)
                faults.Add($"{what}: {reply.Status} {reply.ShownReason()}, {more} more, Dropbox asked: {asked.Entered.Task.IsCompleted}");
        }

        var root = probe.Hold(nameof(IRemoteReader.RootIdAsync));
        var first = api.Call("pair.add", request); ApiResult second;
        try {
            await HostWaits.Comes("the first request read the Dropbox folder", root.Entered.Task, first);
            second = await HostWaits.Comes("the second request was answered", api.Call("pair.add", request));
        } finally { root.Release.TrySetResult(); }
        var held = await HostWaits.Comes("the first request was answered", first);
        if (!second.IsOk() || held.Status != ApiResult.Conflict || held.ShownReason() != "Already paired" || (await f.Host.List(default)).Count != 1)
            faults.Add($"two requests at the same time: {held.Status} and {second.Status}, {(await f.Host.List(default)).Count} pairs");

        // Paused, so that only the requests below ask Dropbox about the folder.
        foreach (var pair in await f.Host.List(default))
            Check.Require((await api.Call("pair.setPaused", new SetPaused(true, pair.Id, null))).IsOk(), "Setup: the pair was not paused");
        await Adds("the same", request with { Name = "Pair B" }, false);
        await Adds("PC folder in another case", request with { Local = pc.ToUpperInvariant() }, false);
        await Adds("PC folder with a separator at the end", request with { Local = pc + Path.DirectorySeparatorChar }, false);
        await Adds("Dropbox folder in another case and with a separator", request with { Remote = "/PARENT/" }, false);
        await Adds("another account", request with { Account = "other" }, true);
        await Adds("another PC folder", request with { Local = f.Folder.CreateSubdirectory("Other").FullName }, true);
        await Adds("another Dropbox folder", request with { Remote = "/Parent/Child" }, true);
        await Adds("both folders inside", request with { Local = inner, Remote = "/Parent/Child" }, true);
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    /// <summary>A pair does not get the account and folders of another one, also when that one comes while the request runs; a pair that shares only a part does.</summary>
    private static async Task MovedOntoAnotherPair()
    {
        var (f, cloud, probe, api) = await Started(); await using var host = f;
        var faults = new List<string>();
        var one = await f.AddPaused("One"); var two = await f.AddPaused("Two"); var three = await f.AddPaused("Three");
        AcceptRoots To(PairDef pair, PairDef target) => new(pair.Id, OptionKeys.FirstSyncValue, Account: target.ConnectionId, Remote: target.RemoteRoot, Local: target.LocalRoot);
        void Refused(string what, ApiResult reply, PairDef before)
        {
            var now = f.Host.Store!.Pairs.Find(before.Id)!;
            if (reply is not { Status: ApiResult.Conflict } || reply.ShownReason() != "Already paired" || !PairDef.SameValues(now, before))
                faults.Add($"{what}: {reply.Status} {reply.ShownReason()}, now {now.ConnectionId} {now.LocalRoot} {now.RemoteRoot}");
        }
        async Task Stays(string what, PairDef pair, PairDef target)
        {
            var asked = probe.Hold(nameof(IRemoteReader.RootIdAsync)); asked.Release.SetResult();
            Refused(what, await api.Call("pair.acceptRoots", To(pair, target)), pair);
            if (asked.Entered.Task.IsCompleted) faults.Add(what + ": Dropbox was asked");
        }
        async Task<PairDef> Moves(string what, PairDef pair, PairDef target)
        {
            var reply = await api.Call("pair.acceptRoots", To(pair, target)); var now = f.Host.Store!.Pairs.Find(pair.Id)!;
            if (!reply.IsOk() || !now.SameEndpoints(target)) faults.Add($"{what}: {reply.Status} {reply.ShownReason()}");
            return now;
        }

        await Stays("both folders of another pair", two, one);
        await Stays("the same in another case", two, one with { LocalRoot = one.LocalRoot.ToUpperInvariant(), RemoteRoot = one.RemoteRoot.ToUpperInvariant() });
        three = await Moves("the folders of another pair in another account", three, one with { ConnectionId = "other" });
        await Stays("only the account differed", three, one);
        two = await Moves("only the Dropbox folder of another pair", two, two with { RemoteRoot = one.RemoteRoot });

        var free = two with { LocalRoot = f.Folder.CreateSubdirectory("Free").FullName };
        var root = probe.Hold(nameof(IRemoteReader.RootIdAsync));
        var late = api.Call("pair.acceptRoots", To(two, free));
        try {
            await HostWaits.Comes("the first request read the Dropbox folder", root.Entered.Task, late);
            three = await Moves("the second request, sent meanwhile", three, free);
        } finally { root.Release.TrySetResult(); }
        Refused("another pair got the folders meanwhile", await HostWaits.Comes("the first request was answered", late), two);
        Check.Require(faults.Count == 0, string.Join(Environment.NewLine, faults));
    }

    /// <summary>A malformed ignore row, a folder replaced after the root read and an account detached before the gate, are refused with catalog text, add nothing, and a retry adds the pair.</summary>
    internal static async Task AddRefusals()
    {
        var (f, cloud, probe, api) = await Started(); await using var host = f;
        var pc = f.Folder.CreateSubdirectory("Added").FullName; f.Cloud.User.CreateFolder("/Added");
        var request = new AddPair("Added", pc, "/Added", "account");
        var preview = request with { Preview = true };
        Check.Require((await api.Call("pair.add", preview with { Local = Path.Combine(pc, "Missing") })).Status == ApiResult.Refused &&
            (await api.Call("pair.add", preview)).IsOk() && f.Providers == 0, "Preview missed a missing root or authenticated the account");
        foreach (var add in new[]{preview,request}) {
            var invalid = await api.Call("pair.add", add with { Ignores = [new(IgnoreRule.KindName.FileName,"bad/path")] });
            Check.Require(invalid is { Status: ApiResult.Refused, Refusal: TextKey.InvalidIgnoreValue } && (await f.Host.List(default)).Count==0 && f.Providers==0,
                "An invalid ignore reached the provider or lost its refusal key");
        }
        var malformed = await api.Call("pair.add", request with { Ignores = [new(IgnoreRule.KindName.FileName, null!)] });
        Check.Require(malformed is { Status: ApiResult.Invalid, Refusal: TextKey.InvalidIgnoreValue } && malformed.ShownReason() == Text.Get(TextKey.InvalidIgnoreValue), "A malformed ignore row was not refused with catalog text");
        using var log = LogFiles.OpenApp(f.Folder.FullName);
        foreach (var reason in new[] { TextKey.PairChangedDuringRequest, TextKey.PairAddInterrupted }) {
            var root = probe.Hold(nameof(IRemoteReader.RootIdAsync));
            var adding = api.Call("pair.add", request);
            try {
                await HostWaits.Comes("the new pair's Dropbox folder was read", root.Entered.Task, adding);
                if (reason == TextKey.PairAddInterrupted) f.Host.Providers.Detach("account");
                else { cloud.User.Delete(request.Remote); cloud.User.CreateFolder(request.Remote); }
            } finally { root.Release.TrySetResult(); }
            var interrupted = await HostWaits.Comes("the interrupted add answered its client", adding);
            Check.Require(interrupted.Status == ApiResult.Refused && interrupted.Refusal == reason && interrupted.ShownReason() == Text.Get(reason) &&
                (await f.Host.List(default)).Count == 0 && RunLogChecks.ProcessLines(f.Folder.FullName).Last().Contains(reason.ToString(), StringComparison.Ordinal),
                $"A change during add lost {reason} or added the pair: {interrupted}");
        }
        Check.Require((await api.Call("pair.add", request)).Status == ApiResult.Ok && (await f.Host.List(default)).Count == 1, "A retry after the refused add did not add the pair");
    }
}
