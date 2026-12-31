extern alias cli;
using System.Text.Json.Nodes;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Host;

/// <summary>A saved copy of the settings comes back through the ordinary admissions: nothing existing changes, nothing is deleted, and
/// each pair's failure is its own.</summary>
internal static class BackupChecks
{
    private static readonly string Account = Connections.CreateConnectionId("fixture-account");
    private static readonly string Other = Connections.CreateConnectionId("other-account");
    private static readonly HttpClient Offline = new(new DropboxProviderChecks.ReplyWire((_, _) => throw new InvalidOperationException()));

    public static async Task Run()
    {
        await GlobalRules();
        await WholeCopy();
        await KeepsWhatEachSideHas();
        await MissingFolders();
        await UnusableFiles();
        await MixedAccountRestore();
        await PairsAndDrivesFailAlone();
        await FailedSettingsStop();
        await PhoneChoicesComeBack();
        await DeviceKeepsItsName();
        await LostDatabase();
        await OneAtATime();
        await SavedPairAddedMeanwhile();
        await AppliesTheConfirmedList();
        await RefusedPreviewsAreLogged();
        await RemovedLinkStaysOnItsDevice();
    }

    // A device still has to end the Windows link of a pair that was removed. Notices a copy that takes that along, a restore that loses it, and an older
    // database that has no place for it.
    private static async Task RemovedLinkStaysOnItsDevice()
    {
        const string id = "removed";
        await using var f = await App(new FakeDropbox(TimeProvider.System));
        var pair = await f.AddPaused("One", Account);
        Store.SettingsFileChecks.Raw(f.Host.Store!, "DROP TABLE removed_link");
        await f.Restart();
        Store.SettingsFileChecks.Raw(f.Host.Store!, $"INSERT INTO removed_link(pair_id,local_root) VALUES('{id}','Gone')");
        var path = await Save(f);
        Check.Require(!File.ReadAllText(path).Contains(id, StringComparison.Ordinal), "The copy holds the link of a removed pair");
        await f.Host.Remove(pair.Id, null, default);
        Check.Require((await Restore(f, path)).IsOk() && (await f.Host.List(default)).Count == 1, "Setup: the pair was not restored");
        using var c = f.Host.Store!.Connect();
        using var kept = c.Connection.CreateCommand();
        kept.CommandText = "SELECT pair_id FROM removed_link";
        Check.Require((string?)kept.ExecuteScalar() == id, "The restore lost the link that is still to be ended");
    }

    // A command that its first call refuses is one line in the log of the command line, and in the host's only the cause of an unusable file. A restore that is carried out is logged by the host alone.
    private static async Task RefusedPreviewsAreLogged()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud); await old.AddPaused("One", Account); var path = await Save(old);
        await using var fresh = await App(cloud);
        var damaged = Path.Combine(fresh.Folder.FullName, "damaged.json"); File.WriteAllText(damaged, "{ not json");
        var client = fresh.Folder.CreateSubdirectory("Client").FullName;
        using var clientLog = cli::SyncShark.Cli.Shared.LogFiles.OpenApp(client); using var hostLog = LogFiles.OpenApp(fresh.Folder.FullName);
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "restore", "--path", "chosen.json");
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "restore", "--path", damaged);
        await fresh.Call(0, "settings", "restore", "--path", path);
        await fresh.Call(CliSyntax.UsageExitCode, "pairs", "exclude", "--pair", "missing", "--rel", "A");
        static string[] Logged(string root) => [.. RunLogChecks.ProcessLines(root).Select(line => line.Split(LogLine.FieldSeparator)).Select(fields => fields[2] + " " + fields[^1])];
        var (commands, host) = (Logged(client), Logged(fresh.Folder.FullName));
        Check.Require(commands.SequenceEqual([$"{CommandKeys.SettingsRestore} {ApiResult.Invalid}", $"{CommandKeys.SettingsRestore} {ApiResult.Refused}", $"{CommandKeys.PairsExclude} {ApiResult.Absent}"]),
            "A refused preview is not one line, or a completed restore has one too: " + string.Join(" | ", commands));
        // One line for its pair and one for the whole restore.
        Check.Require(host.Where(line => line.StartsWith(nameof(BackupRestore), StringComparison.Ordinal)).SequenceEqual([$"{nameof(BackupRestore)} {ApiResult.Ok}", $"{nameof(BackupRestore)} {ApiResult.Ok}"]) &&
            !host.Any(line => line.StartsWith(HostDispatch.PairSetExclusion, StringComparison.Ordinal)), "The host logged a preview, or not the restore: " + string.Join(" | ", host));
    }

    // The database is lost and the pair is added again: its old definition leaves the settings, and so the next copy. One of other folders stays.
    private static async Task LostDatabase()
    {
        await using var f = await App(new FakeDropbox(TimeProvider.System));
        var lost = await f.AddPaused("One", Account); var other = await f.AddPaused("Two", Account);
        await f.Stop();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(f.Folder.FullName, Path.GetFileName(f.PathToStore) + "*")) File.Delete(file);
        await f.Restart();
        Check.Require((await f.Host.List(default)).Count == 0, "Setup: the pairs survived their database");
        var again = lost with { Id = ResourceNames.NewId() }; var twice = lost with { Id = ResourceNames.NewId() };
        await f.Host.Add(again, default);
        await f.Host.Add(twice, default); // A pair that is there keeps its definition beside another of the same folders.
        var (_, saved) = await SettingsBackup.ReadAsync(await Save(f), default);
        Check.Require(saved.Select(pair => pair.Id).ToHashSet().SetEquals([again.Id, twice.Id, other.Id]), "The copy holds " + string.Join(", ", saved.Select(pair => pair.Name + " " + pair.Id)));
    }

    // A save sent while a restore runs waits for it, so its copy holds what the restore added. The list before a restore does not wait.
    private static async Task OneAtATime()
    {
        var cloud = new FakeDropbox(TimeProvider.System); var probe = new HostChecks.Probe(cloud);
        await using var old = await App(cloud); await old.AddPaused("One", Account);
        var path = await Save(old);
        await using var fresh = await App(cloud, reader: probe);
        var api = new HostApi(fresh.Host, fresh.Commands); var copy = Path.Combine(fresh.Folder.CreateSubdirectory("Backup").FullName, ResourceNames.SettingsFile);
        var root = probe.Hold(nameof(IRemoteReader.RootIdAsync));
        var confirmed = ApiExchange.Required<RestoreList>(await api.Call("settings.restore", new BackupRestore(path, Preview: true)));
        var restore = api.Call("settings.restore", new BackupRestore(Listed: confirmed)); Task<ApiResult> save;
        try {
            await HostWaits.Comes("the restore read the Dropbox folder of its pair", root.Entered.Task, restore);
            save = api.Call(ApiWire.CallFrame("settings.save", new BackupSave(copy), api.instance), default); // A frame is dispatched on this thread: the save has come to its wait.
            var listed = await HostWaits.Comes("the list was answered while the restore ran", api.Call("settings.restore", new BackupRestore(path, Preview: true)));
            Check.Require(listed.IsOk() && !save.IsCompleted && !File.Exists(copy), "A save did not wait for the restore, or the list was refused");
        } finally { root.Release.TrySetResult(); }
        Check.Require((await HostWaits.Comes("the restore was answered", restore)).IsOk() && (await HostWaits.Comes("the save was answered", save)).IsOk(), "The restore or the save that waited for it failed");
        var (_, saved) = await SettingsBackup.ReadAsync(copy, default);
        Check.Require(saved.Count == 1 && saved[0].Name == "One", $"The copy saved after the restore holds {saved.Count} pairs");
    }

    // A saved pair is restored into another folder, and while Dropbox is asked about it another request adds the saved pair itself: it is not added a second time.
    private static async Task SavedPairAddedMeanwhile()
    {
        var cloud = new FakeDropbox(TimeProvider.System); var probe = new HostChecks.Probe(cloud);
        await using var old = await App(cloud); var saved = await old.AddPaused("One", Account);
        var path = await Save(old);
        await using var fresh = await App(cloud, reader: probe);
        var chosen = fresh.Folder.CreateSubdirectory("Chosen").FullName; var listed = await List(fresh, path);
        var root = probe.Hold(nameof(IRemoteReader.RootIdAsync));
        var restore = Send(fresh, new(Pair: saved.Id, Local: chosen, Listed: listed));
        try {
            await HostWaits.Comes("the restore read the Dropbox folder of its pair", root.Entered.Task, restore);
            Check.Require((await PairEndpoints.Add(fresh.Host, new("Added", saved.LocalRoot, saved.RemoteRoot, Account), default)).IsOk(), "The other request did not add the pair");
        } finally { root.Release.TrySetResult(); }
        var row = Rows(await HostWaits.Comes("the restore was answered", restore)).Items.Single();
        var pairs = await fresh.Host.List(default);
        Check.Require(pairs.Select(p => (p.Name, p.LocalRoot)).SequenceEqual([("Added", saved.LocalRoot)]), "Both pairs are there: " + string.Join(", ", pairs.Select(p => p.Name + " " + p.LocalRoot)));
        Check.Require(row is { Status: ApiResult.Conflict, Text: "One: Already paired" }, $"The restore was answered with {row}");
    }

    private static async Task<HostContractChecks.Fixture> App(FakeDropbox cloud, bool onlineOnly = false, IRemoteReader? reader = null)
    {
        var f = new HostContractChecks.Fixture(own => reader ?? own, cloud, registerShellRoots: onlineOnly);
        var root = f.Folder.FullName;
        f.Commands = new(root, DropboxProviderChecks.BoundApi(Offline, TimeProvider.System), new CredentialStoreChecks.Vault().Store(), new SignInChecks.FakeAuthorizer("fixture"));
        f.Commands.Connections.SetConnected(root, ref root, Account, true, "Account A");
        await f.Start();
        return f;
    }

    private static string Live(HostContractChecks.Fixture f) => Path.Combine(f.Folder.FullName, ResourceNames.SettingsFile);

    private static async Task<string> Save(HostContractChecks.Fixture f, string name = "Backup")
    {
        var path = Path.Combine(f.Folder.CreateSubdirectory(name).FullName, ResourceNames.SettingsFile);
        Check.Require((await f.Call(0, "settings", "save", "--path", path)).Trim() == path, "Save did not print the path it wrote");
        return path;
    }

    private static string[] Lines(string output) => output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    private static Task<ApiResult> Send(HostContractChecks.Fixture f, BackupRestore request) => new HostApi(f.Host, f.Commands).Call("settings.restore", request);
    private static async Task<RestoreList> List(HostContractChecks.Fixture f, string path) => ApiExchange.Required<RestoreList>(await Send(f, new(path, Preview: true)));
    // As the clients do: the file is listed, and the list restored. A file that cannot be listed ends there.
    private static async Task<ApiResult> Restore(HostContractChecks.Fixture f, string path, string? pair = null, string? local = null)
    {
        var listed = await Send(f, new(path, Preview: true));
        return listed.IsOk() ? await Send(f, new(Pair: pair, Local: local, Listed: ApiExchange.Required<RestoreList>(listed))) : listed;
    }
    private static Page<RestoreRow> Rows(ApiResult reply) => ApiExchange.Optional<Page<RestoreRow>>(reply) ?? throw new InvalidDataException(reply.Status);

    // How often the work reads the whole pair list from the store.
    private static async Task<int> PairLists(Func<Task> work)
    {
        var lists = 0; var query = Sql.Get(SqlKey.ListPairs);
        await TraceOpened(sql => { if (sql == query) Interlocked.Increment(ref lists); }, work);
        return lists;
    }

    private static async Task GlobalRules()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        Check.Require(await old.Call(0, "settings", "ignores", "--rules", "FolderName:cache;FileName:desktop.ini") == "",
            "The command printed the settings reply instead of saving silently");
        var pair = await old.AddPaused("Saved", Account);
        var path = await Save(old);
        var previous = await Save(old, "Previous");
        Check.Edit(previous, root =>
        {
            root["version"] = 2;
            root.AsObject().Remove("ignores");
        });
        await old.Call(0, "settings", "ignores", "--rules", "none");
        var cleared = await Save(old, "Cleared");
        const string global = "Ignore Rules for All Pairs: ";
        const string added = "Ignore Rules Added to Restored Pairs: ";
        await Check.All(
            new("No pairs", () => Verify(path, false, global + "File name: desktop.ini; Folder name: cache")),
            new("Existing pair", () => Verify(path, true, added + "Folder name: cache")),
            new("Empty list", () => Verify(cleared, false, global + "No ignore rules")),
            new("Already inherited", () => Verify(previous, true, null)),
            new("Older copy", () => Verify(previous, false, global + string.Join("; ", IgnoreRule.Defaults.Select(rule =>
                $"{ClientText.Get(rule.Kind.ToString())}: {rule.Value}")))));

        async Task Verify(string copy, bool hasPair, string? expected)
        {
            await using var fresh = await App(cloud);
            var existing = hasPair ? await fresh.AddPaused(ResourceNames.NewId(), Account) : null;
            var listed = await List(fresh, copy);
            var reply = await Send(fresh, new(Listed: listed));
            Check.Require(reply.IsOk(), "Could not restore ignore rules");
            var restored = (await fresh.Host.List(default)).Single(p => p.Name == pair.Name);
            var globals = hasPair ? IgnoreRule.Defaults : listed.App.Ignores;
            IgnoreRule[] own = hasPair && copy == path ? [new(IgnoreRule.KindName.FolderName, "cache")] : [];
            Check.Require(restored.Rules.Ignores.SequenceEqual(own) && fresh.Host.AppSettings!.Ignores.SequenceEqual(globals) &&
                new PathScope(restored).Hides("cache/file", null, false) == (copy == path) &&
                (existing == null || PairDef.SameValues(existing, fresh.Host.Store!.Pairs.Find(existing.Id))), "Restore changed the destination or lost a backup rule");
            var again = await List(fresh, copy);
            Check.Require(Rows(await Send(fresh, new(Listed: again))).Items.Single().Status == ApiResult.Conflict &&
                PairDef.SameValues(restored, fresh.Host.Store!.Pairs.Find(restored.Id)), "An already paired folder changed");
            static IEnumerable<string> Rules(RestoreList list) => list.Items.Select(row => row.Text).Where(text => text.StartsWith("Ignore Rules", StringComparison.Ordinal));
            Check.Require(Rules(listed).SequenceEqual(expected == null ? [] : new[] { expected }) && !Rules(again).Any(),
                $"Expected {expected}, listed {string.Join(" | ", Rules(listed))}, repeated {string.Join(" | ", Rules(again))}");
        }
    }

    // Cases 1, 3 (a paused pair), 4, 10 and 11.
    private static async Task WholeCopy()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        await old.Call(0, "settings", "theme", "--choice", "dark");
        await old.Call(0, "settings", "bin-days", "--days", "7");
        Check.Require((await new HostApi(old.Host, old.Commands).Call("host.setSettings", new { recycleBinMaxGigabytes = 0 })).IsOk(), "Setup: no limit was not saved");
        var one = await old.AddPaused("One", Account);
        await old.AddPaused("Two", Account);
        await old.Host.Store!.Pairs.SetRulesAsync(one.Id, r => r with { Exclusions = [new("Held"), new("Kept", Kept.Local), new("Cloud", Kept.Remote)],
            // The saved form of a typed J with a caron; preparing it again would compose the two characters.
            Ignores = [new(IgnoreRule.KindName.FileExtension, ".tmp"), new(IgnoreRule.KindName.FileName, "j\u030C")],
            NewFilesOnlineOnly = true, DropboxIcon = true, FixWindowsNames = true }, default);
        // Dropbox's own app ignores this folder too; the saved choice for it stays the one kept on the PC.
        File.WriteAllText(Directory.CreateDirectory(Path.Combine(one.LocalRoot, "Kept")).FullName + ":com.dropbox.ignored", "1");
        var saved = await old.Host.List(default);
        var path = await Save(old);
        var bytes = File.ReadAllBytes(path);
        Check.Require(bytes.SequenceEqual(File.ReadAllBytes(Live(old))), "The copy differs from the committed settings");
        async Task<string[]> Limits(HostContractChecks.Fixture app, string copy) =>
            [.. (await List(app, copy)).Items.Select(row => row.Text).Where(text => text.StartsWith("Maximum size of the bin", StringComparison.Ordinal))];
        var unlimited = await Limits(old, path);
        Check.Require(unlimited is ["Maximum size of the bin: No limit"], "The list names no missing limit: " + string.Join(" | ", unlimited));
        bool Reserved(byte[] file) => System.Text.Encoding.UTF8.GetString(file).Contains(IgnoreRule.Reserved.Value, StringComparison.OrdinalIgnoreCase);
        Check.Require(!Reserved(bytes), "The settings or their backup store the entry of the reserved folder");
        await old.Call(0, "settings", "theme", "--choice", "light");
        Check.Require((await new HostApi(old.Host, old.Commands).Call("host.setSettings", new { recycleBinMaxGigabytes = 2500 })).IsOk(), "Setup: the limit was not saved");
        var numbered = (await old.Call(0, "settings", "save", "--path", path)).Trim();
        var limited = await Limits(old, numbered);
        Check.Require(limited is ["Maximum size of the bin: 2500 GB"], "The list names another limit: " + string.Join(" | ", limited));
        Check.Require(Path.GetFileName(numbered) == "settings (2).json" && File.ReadAllBytes(path).SequenceEqual(bytes) && !File.ReadAllBytes(numbered).SequenceEqual(bytes),
            "A taken name was replaced or not numbered");
        var live = File.ReadAllBytes(Live(old));
        Check.Require((await old.Call(0, "settings", "save", "--path", Live(old))).Trim() == Path.Combine(old.Folder.FullName, "settings (2).json") &&
            File.ReadAllBytes(Live(old)).SequenceEqual(live), "Saving into the app's own folder touched the live settings");

        // When an exclusion began is history of the PC that saved it, even if the file names a date.
        Check.Edit(path, root => root["pairs"]![one.Id]!["exclusions"]![0]!["since"] = "2020-01-01T00:00:00+00:00");
        await using var fresh = await App(cloud);
        await fresh.Call(0, "settings", "status-icons", "--choice", "symbol");
        var output = "";
        var lists = await PairLists(async () => output = await fresh.Call(0, "settings", "restore", "--path", path));
        Check.Require(Lines(output).ToHashSet().SetEquals(saved.Select(p => $"{p.Id} {p.Name}: Pair added")),
            "Restore did not print each pair's id and outcome");
        var restored = await fresh.Host.List(default);
        Check.Require(restored.Count == saved.Count && fresh.Host.AppSettings is { Theme: ThemeMode.Dark, RecycleBinTrimDays: 7, StatusIcons: StatusIconStyle.Symbol },
            "An app setting was lost, or one missing from the file changed");
        Check.Require(JsonNode.Parse(File.ReadAllText(Live(fresh)))!["recycleBinMaxGigabytes"]?.GetValue<int>() == 0, "The restore lost that the bin has no limit");
        foreach (var before in saved)
        {
            var after = restored.Single(p => p.Name == before.Name);
            Check.Require(after.Id != before.Id && PairDef.SameValues(after, before with { Id = after.Id, Roots = after.Roots, Rules = before.Rules with { FirstSyncs = after.Rules.FirstSyncs } }) &&
                after.Rules.FirstSyncs.Single() is { Path: "", Differs: FirstRunPolicy.NewestWins, OneSide: OneSidePolicy.KeepEverything } && after.Rules.Removals.Count == 0,
                "A restored pair lost a choice, reused its id or did not start with Keep everything");
            Check.Require(fresh.Host.Progress(after.Id) == null, "A paused pair started");
        }
        Check.Require(await PairLists(async () => output = await fresh.Call(0, "settings", "restore", "--path", path)) == 0 &&
            Lines(output).ToHashSet().SetEquals(saved.Select(p => $"{p.Id} {p.Name}: Already paired")),
            "Restoring again read the pair list or did not report the pairs as already here");
        Check.Require(!Reserved(File.ReadAllBytes(Live(fresh))) && !restored.Any(p => p.Rules.Ignores.Any(rule => PathNames.Same(rule.Value, IgnoreRule.Reserved.Value))),
            "A restore stored the entry of the reserved folder");
        var again = await fresh.Host.List(default);
        Check.Require(again.Count == restored.Count && again.All(p => PairDef.SameValues(p, restored.Single(r => r.Id == p.Id))), "Restoring again changed an existing pair");
        // An ordinary Add of the same folders is answered as a restore is; a folder inside is another pair.
        Task<string> Add(int expected, string local) => fresh.Call(expected, "pairs", "add", "--name", "Twice", "--local", local, "--path", one.RemoteRoot, "--account", Account);
        Check.Require((await Add(CliSyntax.UsageExitCode, one.LocalRoot)).Trim() == "Already paired", "Adding a restored pair again was not refused in the words of a restore");
        var ordinary = await PairLists(() => Add(0, Path.Combine(one.LocalRoot, "Kept")));
        Check.Require(ordinary > 0 && lists == saved.Count * ordinary, $"Restoring {saved.Count} pairs read the pair list {lists} times, an ordinary Add {ordinary} times");
        Check.Require((await fresh.Host.List(default)).Count == saved.Count + 1, "An ordinary Add added the same folders again, or not the folder inside");

        await using var empty = await App(cloud);
        var none = await Save(empty);
        Check.Require(empty.Host.Store == null && !File.Exists(empty.PathToStore) && (await List(empty, none)).Items.Last().Text == ClientText.Get(ClientKey.EmptyPairs),
            "Saving with no store created one or wrote a file that does not read as empty");
        Check.Require(await Limits(empty, none) is [], "The list names a limit that the backup does not have");
    }

    // Cases 2 and 3: a PC file that Dropbox history shows as deleted stays and is uploaded; excluded and ignored copies are left alone in
    // both directions, and a new Dropbox file arrives online-only when the pair says so.
    private static async Task KeepsWhatEachSideHas()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        var pair = await old.AddPaused("One", Account);
        await old.Host.Store!.Pairs.SetRulesAsync(pair.Id, r => r with { Exclusions = [new("Held"), new("Kept", Kept.Local), new("Cloud", Kept.Remote)],
            Ignores = [new(IgnoreRule.KindName.FileExtension, ".tmp")], NewFilesOnlineOnly = true }, default);
        await old.Host.Store.Pairs.SetPausedAsync([pair.Id], false, default);
        await using var fresh = await App(cloud, onlineOnly: true);
        var folder = fresh.Folder.CreateSubdirectory("One").FullName; // the app that registers the folder also removes it
        string At(string name) => Path.Combine(folder, name);
        async Task<bool> InCloud(string name) => (await cloud.ReadOneAsync(pair.RemoteRoot + "/" + name, default)).Facts != null;
        cloud.User.Create(pair.RemoteRoot + "/gone.txt", [1]); File.WriteAllBytes(At("gone.txt"), [1]);
        File.SetLastWriteTimeUtc(At("gone.txt"), DateTime.UtcNow.AddDays(-1)); cloud.User.Delete(pair.RemoteRoot + "/gone.txt");
        Directory.CreateDirectory(At("Held")); File.WriteAllBytes(At("Held/pc.txt"), [2]);
        cloud.User.CreateFolder(pair.RemoteRoot + "/Held"); cloud.User.Create(pair.RemoteRoot + "/Held/cloud.txt", [3]);
        Directory.CreateDirectory(At("Kept")); File.WriteAllBytes(At("Kept/pc.txt"), [4]);
        cloud.User.CreateFolder(pair.RemoteRoot + "/Cloud"); cloud.User.Create(pair.RemoteRoot + "/Cloud/cloud.txt", [5]);
        File.WriteAllBytes(At("pc.tmp"), [6]); cloud.User.Create(pair.RemoteRoot + "/cloud.tmp", [7]); cloud.User.Create(pair.RemoteRoot + "/new.txt", [8]);
        var path = await Save(old); Check.Edit(path, root => root["pairs"]![pair.Id]!["localRoot"] = folder);
        await fresh.Call(0, "settings", "restore", "--path", path);
        var id = (await fresh.Host.List(default)).Single().Id;
        using var stop = new CancellationTokenSource(Check.HangLimit);
        while (fresh.Host.Store!.Pairs.Find(id) is { FirstSyncDone: false } || fresh.Host.Progress(id)?.Phase != PairPhase.Idle) { stop.Token.ThrowIfCancellationRequested(); await Task.Yield(); }
        Check.Require(File.ReadAllBytes(At("gone.txt")) is [1] && await InCloud("gone.txt"), "A file on the PC only was deleted or not uploaded");
        Check.Require(File.Exists(At("Held/pc.txt")) && !File.Exists(At("Held/cloud.txt")) && await InCloud("Held/cloud.txt") && !await InCloud("Held/pc.txt") &&
            File.Exists(At("Kept/pc.txt")) && !await InCloud("Kept/pc.txt") && !File.Exists(At("Cloud/cloud.txt")) && await InCloud("Cloud/cloud.txt"), "An excluded copy moved or was removed");
        Check.Require(File.Exists(At("pc.tmp")) && !await InCloud("pc.tmp") && !File.Exists(At("cloud.tmp")) && await InCloud("cloud.tmp"), "An ignored file moved or was removed");
        Check.Require(LocalFacts.IsOnlineOnlyAttributes(File.GetAttributes(At("new.txt"))), "A Dropbox file was downloaded into an online-only pair");
    }

    // Cases 4 (an unplugged drive), 5, 6 and 7.
    private static async Task MissingFolders()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        var pairs = new[] { await old.AddPaused("One", Account), await old.AddPaused("Two", Account), await old.AddPaused("Three", Account) };
        await old.Call(0, "settings", "theme", "--choice", "dark");
        var path = await Save(old);
        foreach (var pair in pairs.Take(2)) Directory.Delete(pair.LocalRoot);
        try {
            var definitions = File.ReadAllBytes(Live(old));
            Check.Require(Rows(await Restore(old, path)).Items.Select(r => (r.Pair, r.Status)).ToHashSet().SetEquals(pairs.Select(p => ((string?)p.Id, ApiResult.Conflict))), "A pair on an unplugged drive was not recognised");
            using (var before = System.Text.Json.JsonDocument.Parse(definitions)) using (var after = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Live(old))))
                Check.Require(System.Text.Json.JsonElement.DeepEquals(before.RootElement.GetProperty("pairs"), after.RootElement.GetProperty("pairs")), "Restore changed an existing definition");
        }
        finally { foreach (var pair in pairs.Take(2)) Directory.CreateDirectory(pair.LocalRoot); }

        // A path with no drive is another platform's, even where Windows would find that folder on the current drive.
        var foreign = Environment.CurrentDirectory[Path.GetPathRoot(Environment.CurrentDirectory)!.TrimEnd('\\').Length..].Replace('\\', '/');
        Check.Require(Directory.Exists(foreign), "Setup: the foreign path must exist on the current drive");
        Check.Edit(path, root => {
            foreach (var pair in pairs.Take(2)) root["pairs"]![pair.Id]!["localRoot"] = Path.Combine(old.Folder.FullName, "Absent", pair.Name);
            root["pairs"]![pairs[2].Id]!["localRoot"] = foreign;
        });
        await using var fresh = await App(cloud);
        var listed = await List(fresh, path);
        string Saved(PairDef pair) => pair == pairs[2] ? foreign : Path.Combine(old.Folder.FullName, "Absent", pair.Name);
        Check.Require(fresh.Host.Store == null && fresh.Providers == 0 && listed.Items.Where(r => r.Pair != null).Select(r => (r.Pair, r.Text)).ToHashSet()
            .SetEquals(pairs.Select(p => ((string?)p.Id, $"{p.Name}: {Saved(p)} <-> Account A {p.RemoteRoot}"))), "The list changed something, or a line lost its pair or folders");
        var reply = await Restore(fresh, path);
        Check.Require(reply.Status == ApiResult.Partial && Rows(reply).Items is { Count: 3 } asked && asked.All(r => r.Status == ApiResult.Missing && r.Text == $"{r.Name}: choose a folder before saving.") &&
            (await fresh.Host.List(default)).Count == 0, "A missing or foreign folder was not asked for");
        await fresh.Call(0, "settings", "theme", "--choice", "light");
        // The first pair's saved folder comes back before the answer; the chosen one still wins.
        Directory.CreateDirectory(Saved(pairs[0]));
        var chosen = fresh.Folder.CreateSubdirectory("Chosen").FullName; var expected = new HashSet<(string, string, string, string)>();
        for (var i = 0; i < 2; i++)
        {
            var folder = i == 0 ? chosen : fresh.Folder.CreateSubdirectory("Second").FullName;
            expected.Add((pairs[i].Name, folder, pairs[i].RemoteRoot, Account));
            Check.Require((await Restore(fresh, path, pairs[i].Id, folder)).IsOk() &&
                (await fresh.Host.List(default)).Select(p => (p.Name, p.LocalRoot, p.RemoteRoot, p.ConnectionId)).ToHashSet().SetEquals(expected), "A folder answer added more or less than its own pair, or not in the chosen folder");
        }
        Check.Require(fresh.Host.AppSettings!.Theme == ThemeMode.Light, "A folder answer applied the app settings again");
        foreach (var same in new[] { chosen, chosen + Path.DirectorySeparatorChar })
            Check.Require(Rows(await Restore(fresh, path, pairs[0].Id, same)).Items.Single() is { Status: ApiResult.Conflict, Text: "One: Already paired" } &&
                (await fresh.Host.List(default)).Count == 2, "A folder that is already paired was paired again");
    }

    // Case 9, and the refused command forms of case 12.
    private static async Task UnusableFiles()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud); await old.AddPaused("One", Account); await old.Call(0, "settings", "theme", "--choice", "dark");
        var good = await Save(old); var text = File.ReadAllText(good);
        await using var fresh = await App(cloud);
        var path = Path.Combine(fresh.Folder.FullName, "chosen.json");
        async Task Refused(string reason) {
            var reply = await Restore(fresh, path);
            Check.Require(reply.Status == ApiResult.Refused && reply.ShownReason() == reason &&
                fresh.Host.Store == null, $"An unusable file was applied, or its reason was lost: {reply.Status} {reply.ShownReason()}");
        }
        using var log = LogFiles.OpenApp(fresh.Folder.FullName);
        var unreadable = $"The settings file {path} cannot be read.";
        var newer = Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, path), (TextArg.Value, "4"));
        await Refused(unreadable);
        File.WriteAllText(path, "{ not json"); await Refused(unreadable);
        Check.Require(RunLogChecks.ProcessLines(fresh.Folder.FullName).Any(line => line.Contains("JsonException: ", StringComparison.Ordinal)), "The log lost the reader's reason");
        File.WriteAllText(path, text);
        Check.Edit(path, root => root["version"] = 4);
        await Refused(newer);
        Check.Edit(path, root => root["later"] = true);
        await Refused(newer);
        File.WriteAllText(path, text); Check.Edit(path, root => root["later"] = true); await Refused(unreadable);
        foreach (var drive in new JsonNode?[] { null, new JsonObject { ["letter"] = "X", ["title"] = "" } })
        {
            File.WriteAllText(path, text); Check.Edit(path, root => root["drives"] = new JsonObject { [Account] = drive });
            await Refused(unreadable);
        }
        File.WriteAllText(path, text); Check.Edit(path, root => root["pairs"]!.AsObject().Single().Value!["exclusions"] = new JsonArray(new JsonObject { ["path"] = @"A\B" }));
        await Refused(unreadable);
        async Task Cancelled(Func<CancellationToken, Task> work) {
            try { await work(new(true)); } catch (OperationCanceledException) { return; }
            throw new InvalidOperationException("A cancelled backup went on");
        }
        await Cancelled(ct => SettingsBackup.ReadAsync(good, ct));
        await using (var copy = File.Create(Path.Combine(fresh.Folder.FullName, "cancelled.json"))) await Cancelled(ct => SettingsBackup.WriteAsync(old.Host.Store, copy, ct));
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "restore", "--path", path, "--pair", "x");
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "restore", "--path", path, "--local", fresh.Folder.FullName);
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "restore", "--path", "chosen.json");
        await fresh.Call(CliSyntax.UsageExitCode, "settings", "save", "--path", "chosen.json");
        Check.Require(fresh.Host.Store == null, "A refused command changed the settings");
    }

    internal static async Task GooglePrivacy(HostContractChecks.Fixture f, Commands commands, CancellationToken ct)
    {
        var root = f.Folder.FullName;
        f.Commands = commands;
        var api = new HostApi(f.Host, commands);
        Check.Require((await api.Call("host.setSettings", new HostSettings(FixWindowsNames: true), ct)).IsOk(), "No settings saved");
        var backup = await Save(f);
        var lines = RunLogChecks.ProcessLines(root);
        Check.Require(lines.Any(line => line.Contains(HostDispatch.AccountConnect) && line.Contains(nameof(TextKey.GoogleSignInFailed)) &&
            line.EndsWith(LogLine.FieldSeparator + ApiResult.Failed, StringComparison.Ordinal)), "Failed sign-in not logged");
        var registry = File.ReadAllText(Path.Combine(root, "state", "dropbox-connection.jsonl"));
        Check.Require(registry.Contains(Connections.CreateGoogleId("first")) && lines.Append(registry).Append(File.ReadAllText(Live(f)))
            .Append(File.ReadAllText(backup)).All(text => !text.Contains("marker-") && !text.Contains("accounts.google.com")),
            "Private Google material escaped into diagnostics, membership, settings or the backup");
    }

    private static async Task MixedAccountRestore()
    {
        var google = Connections.CreateGoogleId("fixture-one");
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        var skipped = await old.AddPaused("One", google);
        var good = await old.AddPaused("Two", Account);
        await old.Host.Store!.SetDriveAsync(google, new('X', "Saved"), default);
        var path = await Save(old);
        await using var fresh = await App(cloud);
        var root = fresh.Folder.FullName;
        fresh.Commands.Connections.SetConnected(root, ref root, google, true);
        var reply = await Restore(fresh, path);
        var rows = Rows(reply).Items;
        Check.Require(rows.Where(r => r.Pair != good.Id).All(r => r.Text.EndsWith(Text.Get(TextKey.GoogleFoldersOnly), StringComparison.Ordinal)),
            "A connected Google account was described as missing during restore");
        Check.Require(reply.Status == ApiResult.Partial && rows.Single(r => r.Pair == skipped.Id).Status == ApiResult.Absent &&
            rows.Single(r => r.Pair == null).Status == ApiResult.Absent && rows.Single(r => r.Pair == good.Id).Status == ApiResult.Ok &&
            (await fresh.Host.List(default)) is [{ ConnectionId: var account, Name: "Two" }] && account == Account &&
            fresh.Providers == 1 && fresh.Host.AppSettings!.Drives == null && !File.ReadAllText(Live(fresh)).Contains(google),
            "A Google pair or drive entered the restored settings or prevented the Dropbox pair from being restored");
    }

    // Cases 8, 11 (drives) and 12 (the log).
    private static async Task PairsAndDrivesFailAlone()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        var unsigned = await old.AddPaused("One", Other); var unnamed = await old.AddPaused("Two", Account); var good = await old.AddPaused("Three", Account);
        await old.Host.Store!.SetDriveAsync(Account, new('Y', "Saved"), default); await old.Host.Store!.SetDriveAsync(Other, new('Z', "Unsigned"), default);
        var path = await Save(old); Check.Edit(path, root => root["pairs"]![unnamed.Id]!["name"] = " ");
        await using var fresh = await App(cloud);
        await fresh.Host.OpenStore(default);
        await fresh.Host.Store!.SetDriveAsync(Account, new('X', "Mine"), default);
        // An account saved under an email address is listed by its ID, for its drive and for both its pairs.
        var product = fresh.Folder.FullName; fresh.Commands.Connections.SetConnected(product, ref product, Account, true, "person@example.com");
        var listed = (await List(fresh, path)).Items;
        Check.Require(listed.Count(r => r.Text.Contains(Account) || r.Text.Contains(Other)) == 5 && !listed.Any(r => r.Text.Contains('@')), "The list showed an email address or lost an account's ID: " + string.Join(" | ", listed.Select(r => r.Text)));
        using var log = LogFiles.OpenApp(fresh.Folder.FullName);
        var lines = Lines(await fresh.Call(CliSyntax.TransientExitCode, "settings", "restore", "--path", path));
        var missing = Text.Get(TextKey.AccountMissing, (TextArg.Account, Other));
        Check.Require(lines.ToHashSet().SetEquals([$"Unsigned: {missing}", $"{unsigned.Id} One: {missing}", $"{unnamed.Id}  : {Text.Get(TextKey.PairNameRequired)}", $"{good.Id} Three: Pair added"]) &&
            (await fresh.Host.List(default)).Single().Name == "Three", "One pair's failure stopped the others or lost its reason: " + string.Join('|', lines));
        Check.Require(fresh.Host.AppSettings!.Drives is { Count: 1 } drives && drives[Account] == new DrivePreference('X', "Mine"), "A configured drive changed");
        var logged = RunLogChecks.ProcessLines(fresh.Folder.FullName);
        Check.Require(new[] { (unsigned.Id, ApiResult.Absent), (unnamed.Id, ApiResult.Invalid), (good.Id, ApiResult.Ok) }.All(p => logged.Any(line =>
            line.Contains(nameof(BackupRestore)) && line.Contains(p.Id) && line.EndsWith(LogLine.FieldSeparator + p.Item2, StringComparison.Ordinal))), "A pair's outcome is not in the app log");
    }

    // The file changes while the question is open: the confirmed list is restored, for the whole copy and for a folder answer. A path is no confirmation, and a list
    // with a rule that no file could hold changes nothing; a removal or a finished first sync that a client adds to it is not stored.
    private static async Task AppliesTheConfirmedList()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud); await old.Call(0, "settings", "theme", "--choice", "dark");
        var one = await old.AddPaused("One", Account); var two = await old.AddPaused("Two", Account);
        var path = await Save(old); Check.Edit(path, root => root["pairs"]![two.Id]!["localRoot"] = Path.Combine(old.Folder.FullName, "Absent"));
        await using var fresh = await App(cloud);
        var listed = await List(fresh, path);
        Check.Edit(path, root => { root["theme"] = "light"; foreach (var pair in new[] { one, two }) root["pairs"]![pair.Id]!["remoteRoot"] = "/Unseen"; });
        var first = listed.Pairs[0];
        var wrong = listed with { Pairs = [first with { Rules = first.Rules with { Exclusions = [new(@"A\B")] } }] };
        Check.Require((await Send(fresh, new(path))).Status == ApiResult.Invalid && !(await Send(fresh, new(Listed: wrong))).IsOk() && fresh.Host.Store == null,
            "A path alone or a wrong list was restored");
        var carrying = listed with { Pairs = [.. listed.Pairs.Select(pair => pair with { Rules = pair.Rules with { Removals = [new("Held", Side.Local)], FirstSynced = true } })] };
        var reply = await Send(fresh, new(Listed: carrying));
        var answer = await Send(fresh, new(Pair: two.Id, Local: fresh.Folder.CreateSubdirectory("Chosen").FullName, Listed: carrying));
        Check.Require(reply.Status == ApiResult.Partial && answer.IsOk() && fresh.Host.AppSettings!.Theme == ThemeMode.Dark &&
            (await fresh.Host.List(default)).Select(pair => (pair.Name, pair.RemoteRoot)).ToHashSet().SetEquals([("One", one.RemoteRoot), ("Two", two.RemoteRoot)]),
            "The changed file was restored instead of the confirmed list");
        Check.Require((await fresh.Host.List(default)).All(pair => pair.Rules is { Removals.Count: 0, FirstSynced: false }), "A restore stored a removal or a finished first sync");
    }

    private static async Task FailedSettingsStop()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud); await old.AddPaused("One", Account); await old.Call(0, "settings", "theme", "--choice", "dark");
        var path = await Save(old);
        await using var fresh = await App(cloud); await fresh.Call(0, "settings", "theme", "--choice", "light");
        var blocked = Directory.CreateDirectory(Live(fresh) + ".new");
        Check.Require(await Restore(fresh, path) is { Status: ApiResult.Failed, Refusal: TextKey.SettingsSaveFailed } && fresh.Providers == 0 && (await fresh.Host.List(default)).Count == 0,
            "Pairs were tried after the app settings could not be saved");
        blocked.Delete();

        // Reject the save after file replacement, with a database stamp that cannot match the backup.
        var db = fresh.Host.Store!;
        Store.SettingsFileChecks.Raw(db, "UPDATE settings_save SET save_timestamp='unmatched';" +
            "CREATE TRIGGER refuse BEFORE UPDATE ON settings_save BEGIN SELECT RAISE(ABORT,'save refused'); END");
        using var log = LogFiles.OpenApp(fresh.Folder.FullName);
        try
        {
            await db.SetAppSettingsAsync(db.FixWindowsNames, ThemeMode.Dark, null, null, default);
            throw new InvalidOperationException("The settings save should have failed");
        }
        catch (ItemFailedException e) when (e.Cause == TextKey.RequestFailed)
        {
            Check.Require(e.InnerException is AggregateException { InnerExceptions: [Microsoft.Data.Sqlite.SqliteException save, InvalidDataException recovery] }
                && save.Message.Contains("save refused") && recovery.Message == Text.Get(TextKey.SettingsSaveMismatch, (TextArg.Path, Live(fresh)))
                && RunLogChecks.ProcessLines(fresh.Folder.FullName).Any(line => line.Contains("save refused")),
                "Failed settings recovery lost the original save error or the recovery failure");
        }
    }

    // A copy holds the name that its device was given. Another device takes the settings of the copy and keeps its own name, chosen or not, and the question before does not name one.
    private static async Task DeviceKeepsItsName()
    {
        var cloud = new FakeDropbox(TimeProvider.System);
        await using var old = await App(cloud);
        await old.Call(0, "settings", "device-name", "--name", "Desk");
        await old.Call(0, "settings", "theme", "--choice", "dark");
        var path = await Save(old);
        foreach (var chosen in new[] { "Mine", null })
        {
            await using var fresh = await App(cloud);
            if (chosen != null) await fresh.Call(0, "settings", "device-name", "--name", chosen);
            var listed = await List(fresh, path);
            Check.Require(listed.App.DeviceName == "Desk", "The copy does not hold the name of its device");
            var restored = await Restore(fresh, path); var now = fresh.Host.AppSettings!;
            Check.Require(restored.IsOk() && now.DeviceName == chosen && now.Theme == ThemeMode.Dark && !listed.Items.Any(row => row.Text.Contains("Desk")),
                $"A device named {chosen ?? "by its system"} is now {now.DeviceName ?? "named by its system"} with the theme {now.Theme}, after the question: {string.Join('|', listed.Items.Select(row => row.Text))}");
        }
    }

    // The choices of the phone app are saved as they stand, named before a restore and come back with it; one missing from the file is not
    // named and stays as it is.
    private static async Task PhoneChoicesComeBack()
    {
        static async Task Choose(HostContractChecks.Fixture f, bool? allowed) =>
            Check.Require((await new HostApi(f.Host, f.Commands).Call("host.setSettings", new HostSettings(MobileData: allowed, PinFilesHeader: allowed, MagicCapsule: allowed))).IsOk(), "Could not save the choices of the phone app");
        static bool Holds(string path, bool? allowed) => JsonNode.Parse(File.ReadAllText(path))!.AsObject() is var root &&
            new[] { "mobileData", "pinFilesHeader", "magicCapsule" }.All(name => root.ContainsKey(name) == allowed.HasValue && root[name]?.GetValue<bool>() == allowed);
        foreach (var saved in new bool?[] { null, true, false })
        {
            var cloud = new FakeDropbox(TimeProvider.System);
            await using var old = await App(cloud);
            await Choose(old, saved);
            await old.AddPaused("One", Account); await old.Call(0, "settings", "theme", "--choice", "dark");
            var path = await Save(old);
            Check.Require(Holds(Live(old), saved) && Holds(path, saved), $"The copy does not hold the choices of the phone app {saved}");

            var own = saved != true; var expected = saved ?? own;
            await using var fresh = await App(cloud);
            await Choose(fresh, own);
            await fresh.Host.Store!.SetDriveAsync(Account, new('X', "Mine"), default);
            var word = saved == true ? "On" : "Off";
            string[] named = saved == null ? [] : ["Allow Sync on Mobile Data: " + word, "Pin the Files toolbar: " + word, "Show sync in Magic Capsule: " + word];
            var listed = (await List(fresh, path)).Items.Select(r => r.Text).ToArray();
            Check.Require(listed.Where(line => line.Contains("Mobile Data") || line.Contains("Files toolbar") || line.Contains("Magic Capsule")).SequenceEqual(named),
                $"The question before a restore did not name the choice {saved}: {string.Join('|', listed)}");
            Check.Require((await Restore(fresh, path)).IsOk() && (await fresh.Host.List(default)).Count == 1 &&
                fresh.Host.AppSettings is { Theme: ThemeMode.Dark, Drives.Count: 1 } now && now.MobileData == expected && now.PinFilesHeader == expected && now.MagicCapsule == expected && Holds(await Save(fresh), expected),
                $"Restoring the choice {saved} over {own} did not leave {expected}");
        }
    }
}
