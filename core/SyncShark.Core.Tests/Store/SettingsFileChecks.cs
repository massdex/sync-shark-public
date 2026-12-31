using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Core.Tests.Store;

/// <summary>Settings and sync evidence commit together; interrupted replacements recover only a matching preimage.</summary>
internal static class SettingsFileChecks
{
    private static readonly DateTimeOffset Since = DateTimeOffset.UnixEpoch.AddDays(3);

    public static Task Run() => Check.All([.. new Func<string, Task>[] { DefaultRulesOnce, Selection, SurvivesRestart, PreservesMobileData, KeepsOtherPlatforms, ReadsHarmonyOsFile, RepairState, Migration, DriveTypeMigration, NoticeMigration, UnstampedPairs, Refusals, EngineMove, FileMove, Remove, FailedSave, FailedCommit, CommitWithAnError, SavedWithAnError, AddedWithAnError, SavedCost, InterruptedSave, StampCollision, UnknownStamp, LaunchAppearanceSaved }.Select(check => new Check(check.Method.Name, async () =>
        {
            var temp = Directory.CreateTempSubdirectory();
            try { await check(temp.FullName); }
            finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
        }))]);

    private static async Task Selection(string root)
    {
        var plain = new PairDef("a", "Pair A", "local", "/Parent", "dropbox", "account", new([], []), null, null);
        var pair = plain with { RemoteRootId = "Id", Roots = new(1, "file", "bound", "space") };
        Check.Require(pair.SameEndpoints(pair with { RemoteRoot = "/Renamed" }) && !pair.SameEndpoints(pair with { RemoteRootId = "id" }) &&
            !pair.SameEndpoints(plain) && !plain.SameEndpoints(pair) && plain.SameEndpoints(plain with { RemoteRoot = "/parent" }) &&
            !pair.SameEndpoints(pair with { ConnectionId = "other" }), "A label or different account replaced the chosen ID");
        Frames(plain, pair);
        var path = Path.Combine(root, "store.db"); var backup = Path.Combine(root, "backup.json");
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(plain, default);
            await using (var output = File.Create(backup)) await SettingsBackup.WriteAsync(db, output, default);
            var bytes = await File.ReadAllBytesAsync(SettingsPath(root));
            var stamp = JsonDocument.Parse(bytes).RootElement.GetProperty("saveTimestamp").GetString();
            var expected = new { version = 3, fixWindowsNames = false, pairs = new { a = new { name = plain.Name, localRoot = plain.LocalRoot,
                remoteRoot = plain.RemoteRoot, provider = plain.Provider, connectionId = plain.ConnectionId, exclusions = Array.Empty<object>(), ignores = Array.Empty<object>() } },
                ignores = IgnoreRule.Ordered(Seven.Concat([new(IgnoreRule.KindName.FolderName, "node_modules"), new(IgnoreRule.KindName.FolderName, "__pycache__")]))
                    .Select(rule => new { kind = rule.Kind.ToString(), value = rule.Value }), saveTimestamp = stamp };
            var backupBytes = await File.ReadAllBytesAsync(backup);
            Check.Require(bytes.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(expected, new JsonSerializerOptions { WriteIndented = true })) &&
                bytes.SequenceEqual(backupBytes), "Unselected settings or backup bytes changed");
            await db.Pairs.AcceptRootsAsync(pair, pair.Roots!, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), default);
            await using var saved = File.Create(backup);
            await SettingsBackup.WriteAsync(db, saved, default);
        }
        await using var reopened = await Db.OpenAsync(path, default);
        var copy = await SettingsBackup.ReadAsync(backup, default);
        Check.Require(reopened.Pairs.Find("a") is { RemoteRootId: "Id", Roots.RemoteRootId: "bound" } &&
            SettingsBackup.Validate(copy.App, copy.Pairs) is [{ RemoteRootId: "Id", Roots: null }], "Selection lost without runtime roots");
    }

    private static void Frames(PairDef plain, PairDef pair)
    {
        var add = new AddPair(plain.Name, plain.LocalRoot, plain.RemoteRoot, plain.ConnectionId);
        var keep = AcceptRoots.For(plain, null, null);
        byte[] Frame(object value) => ApiWire.Frame(PipeFrame.Call, value);
        Check.Require(Frame(add).SequenceEqual(Frame(new { add.Name, add.Local, add.Remote, add.Account, add.FirstSync, add.OneSide })) &&
            Frame(keep).SequenceEqual(Frame(new { keep.Id, keep.Choice, keep.Differs, keep.OneSide })) &&
            Frame(plain).SequenceEqual(Frame(new { plain.Id, plain.Name, plain.LocalRoot, plain.RemoteRoot, plain.Provider,
                plain.ConnectionId, plain.Rules, plain.Roots, plain.LastError, plain.FirstSyncDone })), "Legacy frame bytes changed");
        T RoundTrip<T>(T value) where T : class => ApiWire.Input<T>(JsonDocument.Parse(Frame(value).AsMemory(1)).RootElement);
        var chosen = AcceptRoots.For(pair, null, null);
        Check.Require(RoundTrip(add with { RemoteRootId = "Id" }).RemoteRootId == "Id" && RoundTrip(chosen).RemoteRootId == "Id" &&
            RoundTrip(new AcceptRoots(pair.Id, OptionKeys.FirstSyncValue, Account: "other", Remote: "/Parent", RemoteRootId: "id")).RemoteRootId == "id" &&
            RoundTrip(pair).RemoteRootId == "Id", "A selection changed in transit");
    }

    private const string Version6 = "ALTER TABLE item DROP COLUMN base_missed; DROP INDEX item_notices_muted; DROP VIEW notice; ALTER TABLE item DROP COLUMN notices_muted; " +
        "CREATE VIEW notice AS SELECT pair_id,key,path,last_error,tries,next_try FROM item WHERE last_error IS NOT NULL AND ignored=0 " +
        "UNION ALL SELECT id,NULL,NULL,last_error,0,0 FROM pair WHERE last_error IS NOT NULL; PRAGMA user_version=6;";

    private static async Task NoticeMigration(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using (var old = await Db.OpenAsync(path, default)) {
            await old.Pairs.AddAsync(Defined("a", root), default);
            Raw(old, Version6 + "INSERT INTO item(pair_id,key,path,last_error,ignored) VALUES('a','A','a','FailLocalInUse',1),('a','B','b','FailSkipped',0)");
        }
        await using (var db = await Db.OpenAsync(path, default)) {
            using (var c = db.Connect()) Check.Require((long)c.Scalar(SqlKey.Version)! == Db.CurrentVersion, "The upgrade stopped before the current version");
            Check.Require((await db.Notices.NoticeCountsAsync("a", true, default))![nameof(TextKey.FailLocalInUse)] == 1 &&
                await db.Pairs.IgnoreAsync("a", "b", default, mute:true), "Upgrade lost an ignore or failed to add mute");
        }
        await using var reopened = await Db.OpenAsync(path, default);
        var hidden = await reopened.Notices.NoticeCountsAsync("a", true, default);
        Check.Require(hidden!.Count == 2 && hidden[nameof(TextKey.MutedItem)] == 1 &&
            !await reopened.Notices.NoticesAsync("a",default).AnyAsync(), "Reopening lost the mute or the upgraded view showed it");
    }

    // Before the host starts, a choice that was never saved is told apart from a saved one that is the default.
    private static Task LaunchAppearanceSaved(string root)
    {
        var path = SettingsPath(Path.GetDirectoryName(ResourceNames.DatabasePath(root))!);
        (object? Theme, object? Icons) Read() { var saved = LaunchAppearance.Read(root); return (saved.Theme, saved.Icons); }
        Check.Require(Read() is (null, null), "Without a settings file a choice counts as saved: " + Read());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, """{"version":1,"fixWindowsNames":false,"pairs":{},"theme":"System"}""");
        Check.Require(Read() is (ThemeMode.System, null), "Only the theme was saved, read " + Read());
        return Task.CompletedTask;
    }

    private static IgnoreRule Name(string value) => new(IgnoreRule.KindName.FileName, value);

    /// <summary>The seven default rules, written out, in the order of a saved list.</summary>
    internal static readonly IgnoreRule[] Seven = [Name(".dropbox"), Name(".dropbox.attr"), Name(".ds_store"), Name("desktop.ini"), Name("thumbs.db"),
        new(IgnoreRule.KindName.FileNamePrefix, ".~"), new(IgnoreRule.KindName.FileNamePrefix, "~$")];

    // Both old formats inherit the shipped defaults, including any a pair lacked. Only the former seven leave the pair itself.
    private static async Task DefaultRulesOnce(string root)
    {
        var path = Path.Combine(root, "store.db"); var settings = SettingsPath(root); var backup = Path.Combine(root, "backup.json");
        // Other capitals, a decomposed and a composed spelling, and a default name as another kind of rule.
        IgnoreRule[] own = [new(IgnoreRule.KindName.FileExtension, ".tmp"), Name("Thumbs.db"), Name("j\u030C"), Name("\u00E9"), new(IgnoreRule.KindName.FolderName, "desktop.ini"), new(IgnoreRule.KindName.FolderName, "node_modules")];
        var saved = new Dictionary<string, IgnoreRule[]> { ["a"] = [], ["b"] = IgnoreRule.Ordered(own) };
        var listed = new Dictionary<string, IgnoreRule[]> { ["a"] = [], ["b"] = IgnoreRule.Ordered(own.Where(r => r != Name("Thumbs.db"))) };
        var owed = new Dictionary<string, PendingRepair?>();
        await using (var db = await Db.OpenAsync(path, default))
            foreach (var (id, rules) in saved)
            {
                var pair = Defined(id, root);
                await db.Pairs.AddAsync(pair with { Rules = pair.Rules with { Ignores = rules } }, default);
                owed[id] = db.Pairs.RepairOwed(id);
            }
        Check.Edit(settings, file =>
        {
            file["version"] = 1;
            file.AsObject().Remove("ignores");
        });
        File.Copy(settings, backup);
        var before = File.ReadAllText(settings);
        await using (var db = await Db.OpenAsync(path, default))
        {
            foreach (var id in saved.Keys)
            {
                var pair = db.Pairs.Find(id)!;
                Check.Require(pair.Rules.Ignores.SequenceEqual(listed[id]) && new PathScope(pair).Hides("a/__pycache__/b", null, false), $"Pair {id} inherited the wrong rules: " + string.Join(';', pair.Rules.Ignores));
                Check.Require(db.Pairs.RepairOwed(id) == owed[id], "Listing the default rules asked for a scan");
                SameLeftOut(pair, saved[id]);
            }
            Check.Require(File.ReadAllText(settings) == before, "Reading a version 1 file rewrote it");
            await db.Pairs.SetNameAsync("a", "Renamed", default);
        }
        await using (var db = await Db.OpenAsync(path, default))
        {
            var pair = db.Pairs.Find("a")!;
            Check.Require(pair.Rules.Ignores.Count == 0 && new PathScope(pair, DriveType.Fixed).Excludes("desktop.ini", null, false),
                "A rename lost or copied the global rules");
            Check.Require(db.Pairs.Find("b")!.Rules.Ignores.SequenceEqual(listed["b"]), "The save of one pair changed the rules of another");
        }
        var (_, copy) = await SettingsBackup.ReadAsync(backup, default);
        Check.Require(copy.Count == saved.Count && copy.All(pair => pair.Rules.Ignores.SequenceEqual(listed[pair.Id])), "A version 1 backup does not list what the pair of that file lists");
    }

    // The pair leaves out every default name, and otherwise what version 1 left out: the seven names, then the pair's own saved rules.
    private static void SameLeftOut(PairDef pair, IgnoreRule[] saved)
    {
        string[] left = [".DS_Store", ".dropbox", ".dropbox.attr", "Desktop.INI", "THUMBS.DB", "~$draft.docx", "docs/.~lock"];
        string[] others = ["j\u030C", "\u01F0", "e\u0301", "\u00E9", "own.tmp", "kept.txt", "desktop.ini/child", "thumbs.db/child"];
        var former = new PathScope(pair with { Rules = pair.Rules with { GlobalIgnores = [], Ignores = [.. Seven, .. saved] } }, DriveType.Fixed);
        var scope = new PathScope(pair, DriveType.Fixed);
        Check.Require(left.All(name => scope.Excludes(name, null, false) && scope.Excludes(null, name, false)), $"Pair {pair.Id} no longer leaves out every default name");
        foreach (var name in left.Concat(others))
            foreach (var folder in new[] { false, true })
                Check.Require(scope.Excludes(name, null, folder) == former.Excludes(name, null, folder) && scope.Excludes(null, name, folder) == former.Excludes(null, name, folder),
                    $"Pair {pair.Id} leaves out something else than before: {name}, folder={folder}");
    }

    private static PairDef Defined(string id, string root) => new(id, "Pair A", root, "/Parent", "dropbox", "account",
        new([new("Gone", Kept.Remote), new("Held", Kept.Both, Since)], [new(IgnoreRule.KindName.FileExtension, ".tmp")], NewFilesOnlineOnly: true, DropboxIcon: true,
            FirstSyncs: [new FirstSyncRange("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Scanned: true)], FixWindowsNames: false) { GlobalIgnores = IgnoreRule.Defaults }, null, null);

    private static string Json(PairDef pair) => JsonSerializer.Serialize(pair, PairStore.Json);
    private static string SettingsPath(string root) => Path.Combine(root, ResourceNames.SettingsFile);
    private static JsonElement Pairs(string root) => JsonDocument.Parse(System.IO.File.ReadAllText(SettingsPath(root))).RootElement.GetProperty("pairs");
    internal static void Raw(Db db, string sql) { using var c = db.Connect(); using var cmd = c.Connection.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
    private static string Column(Db db, string column, string id)
    {
        using var c = db.Connect(); using var cmd = c.Connection.CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM pair WHERE id='{id}'";
        return (string)cmd.ExecuteScalar()!;
    }

    private static async Task RepairState(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
        var pair = Defined("a", root); var store = db.Pairs;
        var roots = new RootIds(1, "file", "root", "space");
        var first = pair.Rules.FirstSyncs.Single() with { Scanned = false };
        await store.AddAsync(pair, default);
        await store.AddAsync(Defined("b", root), default);
        await store.AcceptRootsAsync(pair, roots, null, default);
        Check.Require(store.RepairOwed("a") == null, "Keep created a request on an old row");
        var request = new PendingRepair(true, "first", UserOnly:true);
        await store.SetRepairOwedAsync("a", () => request, false, default);
        Raw(db, "UPDATE pair SET state_json=json_set(state_json,'$.obsolete',1) WHERE id='a'");
        await store.SetPausedAsync(["a"], true, default);
        await store.SetNameAsync("a", "Renamed", default);
        await store.SaveRulesAsync("a", null, (p, _, _) => (p.Rules, Array.Empty<RangeEffect>(), true), default);
        await store.AcceptRootsAsync(pair, roots, null, default);
        await store.AcceptRootsAsync(pair, roots, first, default);
        await store.MarkScannedAsync("a", first, default);
        Check.Require(Column(db, "json_type(state_json,'$.repairOwed')", "a") == "object" && !Column(db, "state_json", "a").Contains("obsolete") &&
            store.RepairOwed("a") == request && store.RepairOwed("b") == null && !Json(store.Find("a")!).Contains("repairOwed") &&
            !System.IO.File.ReadAllText(SettingsPath(root)).Contains("repairOwed"), "Pair edits lost, quoted, copied or exposed pending work");
        await store.AcceptRootsAsync(pair with { RemoteRoot = "/Other" }, roots, first, default);
        Check.Require(store.RepairOwed("a") == null, "Remapped pair inherited a scan");
        await store.SetRepairOwedAsync("a", () => request, false, default);
        await store.RemoveAsync("a", default);
        await store.SetRepairOwedAsync("a", () => request, false, default);
        var published = false;
        await store.SetRulesAsync("a", _ => pair.Rules, default, _ => throw new InvalidOperationException(), _ => published = true);
        await store.AddAsync(pair, default);
        Check.Require(!published && store.RepairOwed("a") == null, "A removed pair published an edit or left work for its replacement");
    }

    // The whole definition comes back after a restart; the file holds no sync state, the state column no definition, and the columns kept
    // from before version 5 stay empty. A timed pause keeps its resume time in the store; only the pause with none is in the file.
    private static async Task SurvivesRestart(string root)
    {
        var path = Path.Combine(root, "store.db");
        var pair = Defined("a", root);
        var timed = Defined("b", root) with { Rules = Defined("b", root).Rules with { Paused = true, ResumeAt = Since } };
        var paused = Defined("c", root) with { Rules = Defined("c", root).Rules with { Paused = true } };
        await using (var db = await Db.OpenAsync(path, default))
            foreach (var p in new[] { pair, timed, paused }) await db.Pairs.AddAsync(p, default);
        var text = System.IO.File.ReadAllText(SettingsPath(root));
        using var document = JsonDocument.Parse(text);
        Check.Require(new[] { "theme", "statusIcons", "recycleBinTrimDays", "recycleBinMaxGigabytes", "mobileData", "pinFilesHeader", "magicCapsule", "deviceName" }.All(key => !document.RootElement.TryGetProperty(key, out _)),
            "Unset app settings must be omitted");
        Check.Require(text.Contains("\"Pair A\"") && text.Contains(".tmp") && !text.Contains("since") && !text.Contains("firstSyncs") && !text.Contains("resumeAt"),
            "The settings file lacks the definition or holds sync state");
        Check.Require(!Pairs(root).GetProperty("b").TryGetProperty("paused", out _) && Pairs(root).GetProperty("c").GetProperty("paused").GetBoolean(),
            "A timed pause was saved as the user's standing pause, or a pause with no resume time was not");
        await using (var db = await Db.OpenAsync(path, default))
        {
            foreach (var p in new[] { pair, timed, paused })
                Check.Require(db.Pairs.Find(p.Id) is {} back && Json(back) == Json(p), $"Pair {p.Id} did not survive a restart whole");
            var state = Column(db, "state_json", "a");
            Check.Require(!state.Contains("Pair A") && !state.Contains("globalIgnores") && !state.Contains(".tmp") && !state.Contains("Gone") && state.Contains("Held"), "The state column holds definition, or lost an exclusion's since");
            Check.Require(Column(db, "name", "a") == "" && Column(db, "local_root", "a") == "", "A pair added since version 5 wrote the columns kept from before it");
        }
    }

    private static async Task PreservesMobileData(string root)
    {
        var path = Path.Combine(root, "store.db");
        var settings = SettingsPath(root);
        foreach (var allowed in new[] { false, true })
        {
            var saved = File.Exists(settings) ? System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(settings))!
                : System.Text.Json.Nodes.JsonNode.Parse("""{"version":1,"fixWindowsNames":false,"pairs":{}}""")!;
            saved["mobileData"] = allowed;
            await File.WriteAllTextAsync(settings, saved.ToJsonString());
            await using (var db = await Db.OpenAsync(path, default))
            {
                Check.Require(db.AppSettings.MobileData == allowed, "The committed app settings lost the saved mobile data choice");
                await db.SetAppSettingsAsync(!db.AppSettings.FixWindowsNames, ThemeMode.Dark, null, null, default);
            }
            using var file = JsonDocument.Parse(await File.ReadAllTextAsync(settings));
            Check.Require(file.RootElement.GetProperty("version").GetInt32() == 3 &&
                file.RootElement.GetProperty("mobileData").GetBoolean() == allowed, "An unrelated settings save lost the saved mobile data choice");
            await using (var db = await Db.OpenAsync(path, default))
                await db.SetAppSettingsAsync(db.AppSettings.FixWindowsNames, db.AppSettings.Theme, null, null, default, mobileData: !allowed);
            await using var reopened = await Db.OpenAsync(path, default);
            Check.Require(reopened.AppSettings.MobileData == !allowed, "An explicit mobile data choice did not survive restart");
        }
    }

    // A file with every platform's choices is accepted whole, and a save that is not about them writes them back as they were.
    private static async Task KeepsOtherPlatforms(string root)
    {
        foreach (var pinned in new[] { false, true })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, pinned.ToString())).FullName;
            var path = Path.Combine(folder, "store.db");
            var settings = SettingsPath(folder);
            await File.WriteAllTextAsync(settings, "{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{},\"drives\":{\"a\":{\"letter\":\"X\",\"title\":\"Drive\"}}," +
                $"\"theme\":\"dark\",\"statusIcons\":\"symbol\",\"recycleBinTrimDays\":7,\"recycleBinMaxGigabytes\":0,\"mobileData\":true,\"pinFilesHeader\":{(pinned ? "true" : "false")},\"magicCapsule\":{(pinned ? "false" : "true")},\"deviceName\":\"Desk\"}}");
            await using (var db = await Db.OpenAsync(path, default))
            {
                Check.Require(db.AppSettings is { Theme: ThemeMode.Dark, StatusIcons: StatusIconStyle.Symbol, RecycleBinTrimDays: 7, MobileData: true, Drives.Count: 1 } all &&
                    all.PinFilesHeader == pinned && all.MagicCapsule == !pinned && all.DeviceName == "Desk", "A settings file with the choices of every platform was not read whole");
                await db.SetAppSettingsAsync(true, null, null, null, default);
            }
            using var file = JsonDocument.Parse(await File.ReadAllTextAsync(settings));
            Check.Require(file.RootElement.GetProperty("pinFilesHeader").GetBoolean() == pinned && file.RootElement.GetProperty("magicCapsule").GetBoolean() == !pinned && file.RootElement.GetProperty("mobileData").GetBoolean() &&
                file.RootElement.GetProperty("drives").GetProperty("a").GetProperty("title").GetString() == "Drive" && file.RootElement.GetProperty("deviceName").GetString() == "Desk" && file.RootElement.GetProperty("fixWindowsNames").GetBoolean(),
                "An unrelated settings save lost another platform's choice");
            Check.Require(file.RootElement.GetProperty("recycleBinMaxGigabytes").GetInt32() == 0, "An unrelated settings save lost that the bin has no limit");
            await using (var db = await Db.OpenAsync(path, default))
                await db.SetAppSettingsAsync(true, null, null, null, default, pinFilesHeader: !pinned, magicCapsule: pinned);
            await using var reopened = await Db.OpenAsync(path, default);
            Check.Require(reopened.AppSettings is { MobileData: true } kept && kept.PinFilesHeader == !pinned && kept.MagicCapsule == pinned, "An explicit pin or pill choice did not survive restart");
        }
    }

    // A file as the HarmonyOS app writes it. Its choices and pairs are read as written, and a save of one choice writes back all the others.
    private static async Task ReadsHarmonyOsFile(string root)
    {
        const string written = """
            {"deviceName":"Device A","theme":"Light","statusIcons":"Combined","recycleBinTrimDays":14,"mobileData":true,"drives":{"account-a":{"letter":"X","title":"Drive A"},"account-b":{"letter":"Y","title":"Drive B"}},"pinFilesHeader":true,"magicCapsule":true,"fixWindowsNames":true,"version":2,"pairs":{"a":{"name":"Pair A","localRoot":"C:/Local/Parent","remoteRoot":"/Parent/Child","provider":"dropbox","connectionId":"account-a","exclusions":[],"ignores":[]},"b":{"name":"Pair B","localRoot":"%USERPROFILE%/C:/Local/Parent","remoteRoot":"/Parent/Child","provider":"dropbox","connectionId":"account-a","exclusions":[{"path":"Held","kept":"Both"},{"path":"Local only","kept":"Local"},{"path":"Remote only","kept":"Remote"}],"ignores":[{"kind":"FileExtension","value":".tmp"},{"kind":"FileName","value":"caf\u00E9"},{"kind":"FileName","value":"cafe\u0301"},{"kind":"FolderName","value":".git"},{"kind":"FileNamePrefix","value":".~"}],"newFilesOnlineOnly":true,"dropboxIcon":true,"paused":true,"fixWindowsNames":true}},"saveTimestamp":"1970-01-02T00:00:00.0000000Z"}
            """;
        var settings = SettingsPath(root);
        await File.WriteAllTextAsync(settings, written);
        var (app, pairs) = await SettingsBackup.ReadAsync(settings, default);
        Check.Require(app is { DeviceName: "Device A", Theme: ThemeMode.Light, StatusIcons: StatusIconStyle.Combined, RecycleBinTrimDays: 14, MobileData: true, PinFilesHeader: true, MagicCapsule: true, FixWindowsNames: true },
            "A general choice was not read as written: " + app);
        Check.Require(app.Drives is { Count: 2 } drives && drives["account-a"] == new DrivePreference('X', "Drive A") && drives["account-b"] == new DrivePreference('Y', "Drive B"), "The drives were not read as written");
        PairDef plain = new("a", "Pair A", "C:/Local/Parent", "/Parent/Child", "dropbox", "account-a", new([], []) { GlobalIgnores = IgnoreRule.Defaults }, null, null);
        var full = plain with { Id = "b", Name = "Pair B", LocalRoot = "%USERPROFILE%/C:/Local/Parent", Rules = new(
            [new("Held", Kept.Both), new("Local only", Kept.Local), new("Remote only", Kept.Remote)],
            [new(IgnoreRule.KindName.FileExtension, ".tmp"), Name("caf\u00E9"), Name("cafe\u0301"), new(IgnoreRule.KindName.FolderName, ".git")],
            NewFilesOnlineOnly: true, DropboxIcon: true, Paused: true, FixWindowsNames: true) { GlobalIgnores = IgnoreRule.Defaults } };
        Check.Require(pairs.Count == 2 && PairDef.SameValues(pairs.Single(p => p.Id == "a"), plain) && PairDef.SameValues(pairs.Single(p => p.Id == "b"), full), "A pair was not read as written: " + string.Join("; ", pairs));
        await using (var db = await Db.OpenAsync(Path.Combine(root, "store.db"), default))
        {
            Check.Require(db.AppSettings with { Drives = null } == app with { Drives = null }, "The app starts with other choices than the file has: " + db.AppSettings);
            await db.SetAppSettingsAsync(true, ThemeMode.Dark, null, null, default);
        }
        var expected = System.Text.Json.Nodes.JsonNode.Parse(written)!;
        var saved = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(settings))!;
        expected["theme"] = nameof(ThemeMode.Dark);
        expected["version"] = 3;
        expected["pairs"]!["b"]!["ignores"]!.AsArray().RemoveAt(full.Rules.Ignores.Count);
        expected["ignores"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(IgnoreRule.Defaults, ApiWire.Json));
        expected["saveTimestamp"] = saved["saveTimestamp"]!.DeepClone();
        Check.Require(System.Text.Json.Nodes.JsonNode.DeepEquals(saved, expected), "A save of the theme changed something else in the file: " + saved.ToJsonString());
    }

    // A store with the one pair "a" that act changed before it was closed; returns its path.
    private static async Task<string> Closed(string root, Func<Db, Task> act)
    {
        var path = Path.Combine(root, "store.db");
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(Defined("a", root), default);
        await act(db);
        return path;
    }

    private static Task<string> Closed(string root, string sql) => Closed(root, db => { Raw(db, sql); return Task.CompletedTask; });

    // A store from below version 5 or from a later version is refused and left as it was.
    private static async Task Migration(string root)
    {
        foreach (var version in new[] { 1, 2, 3, 4, Db.CurrentVersion + 1 })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"v{version}")).FullName;
            var path = await Closed(folder, $"PRAGMA user_version={version}");
            var before = File.ReadAllBytes(path);
            try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException($"A version {version} store opened"); }
            catch (InvalidDataException e) { Check.Require(e.Message == Text.Get(TextKey.UnsupportedStoreVersion, (TextArg.Value, version.ToString())), $"The refusal of version {version} did not name it"); }
            Check.Require(before.SequenceEqual(File.ReadAllBytes(path)), $"The refusal changed the version {version} store");
        }
    }

    // A pair added since version 5 has no definition in its row, so without its file and a stamp it must not vanish silently.
    private static async Task UnstampedPairs(string root)
    {
        var path = await Closed(root, "DROP TABLE settings_save");
        File.Delete(SettingsPath(root));
        try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException("A store with pairs opened without their settings"); }
        catch (InvalidDataException e) { Check.Require(e.Message.Contains(SettingsPath(root)) && !File.Exists(SettingsPath(root)), "The refusal lost its path or created the file"); }
    }

    private static async Task DriveTypeMigration(string root)
    {
        var path = Path.Combine(root, "store.db");
        var roots = new RootIds(1, "2", "folder", "space");
        var pair = Defined("a", root) with { Roots = roots };
        await using (var old = await Db.OpenAsync(path, default)) {
            await old.Pairs.AddAsync(pair, default);
            Raw(old, Version6 + "ALTER TABLE pair DROP COLUMN local_drive_type; PRAGMA user_version=5;");
        }
        var settings = System.IO.File.ReadAllText(SettingsPath(root));
        await using var db = await Db.OpenAsync(path, default);
        using (var c = db.Connect()) Check.Require((long)c.Scalar(SqlKey.Version)! == Db.CurrentVersion, "The version 5 upgrade stopped before the current version");
        var fixedPair = pair with { LocalDriveType = DriveType.Fixed };
        await db.Pairs.AcceptRootsAsync(fixedPair, roots, null, default);
        Check.Require(db.Pairs.Find(pair.Id) is { LocalDriveType: null } &&
            !await db.Pairs.SeedDriveTypeAsync(pair.Id, roots with { LocalRootFileId = "3" }, DriveType.Fixed, default) &&
            await db.Pairs.SeedDriveTypeAsync(pair.Id, roots, DriveType.Removable, default) &&
            !await db.Pairs.SeedDriveTypeAsync(pair.Id, roots, DriveType.Fixed, default), "Legacy classification was not bound once to the exact root");
        await db.Pairs.AcceptRootsAsync(fixedPair, roots, null, default);
        var saved = db.Pairs.Find(pair.Id)!;
        Check.Require(saved.LocalDriveType == DriveType.Removable && PairDef.SameValues(pair, saved) && Json(saved) == Json(pair) &&
            settings == System.IO.File.ReadAllText(SettingsPath(root)), "Unchanged roots rewrote the fact or exposed it on the wire or in settings");
        await db.Pairs.AcceptRootsAsync(fixedPair, roots with { RemoteRootId = "other" }, null, default);
        var rebound = db.Pairs.Find(pair.Id)!;
        Check.Require(rebound.LocalDriveType == DriveType.Fixed, "A physical rebind kept the former drive type");
        await db.Pairs.AcceptRootsAsync(rebound with { RemoteRoot = "/Other", LocalDriveType = DriveType.Removable }, rebound.Roots!,
            new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), default);
        Check.Require(db.Pairs.Find(pair.Id)!.LocalDriveType == DriveType.Removable, "A new endpoint with the same identities kept the old type");
    }

    // On a current store, a file that is not a well-formed settings snapshot,
    // one from a newer version whatever the key's case, and one that is not JSON all refuse the open, naming the file; the file stays.
    private static async Task Refusals(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using (var db = await Db.OpenAsync(path, default)) await db.Pairs.AddAsync(Defined("a", root), default);
        var settings = SettingsPath(root);
        var original = System.IO.File.ReadAllText(settings);
        var newer = Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, settings), (TextArg.Value, "4"));
        var unreadable = Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, settings));
        foreach (var (text, refusal) in new[] {
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":\"bad\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"theme\":\"Missing\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"statusIcons\":1}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"recycleBinTrimDays\":0}", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"mobileData":"false"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"pinFilesHeader":"true"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"magicCapsule":"true"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"deviceName":" "}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"unknown":false}""", settings),
            ("""{"version":3,"fixWindowsNames":false,"pairs":{}}""", unreadable),
            ("""{"version":3,"fixWindowsNames":false,"pairs":{},"ignores":[null]}""", unreadable),
            (NullRule("exclusions"), settings), (NullRule("ignores"), settings),
            ("{}", settings), ("{\"version\":2,\"fixWindowsNames\":true}", unreadable), ("{\"version\":4,\"fixWindowsNames\":true}", newer), ("{\"version\":1,\"fixWindowsNames\":false}", settings), ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":null}}", settings), ("{\"version\":\"one\",\"fixWindowsNames\":false,\"pairs\":{}}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":{\"name\":\"Pair A\"}}}", settings),
            ("{\"version\":4,\"fixWindowsNames\":false,\"pairs\":{}}", newer), ("{\"Version\":4,\"fixWindowsNames\":false,\"pairs\":{}}", newer),
            ("""{"version":2,"fixWindowsNames":false,"pairs":{},"later":{"a":1}}""", unreadable), ("""{"version":4,"fixWindowsNames":false,"pairs":{},"later":{"a":1}}""", newer), ("""{"later":true,"version":4,"pairs":[]}""", newer),
            ("""{"version":0,"fixWindowsNames":false,"pairs":{}}""", settings), ("""{"version":2,"later":""", settings), ("{ not json", settings) })
        {
            System.IO.File.WriteAllText(settings, text);
            try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException($"A settings file of {text} opened"); }
            catch (InvalidDataException e) { Check.Require(e.Message.Contains(refusal, StringComparison.Ordinal), $"The refusal of {text} does not explain the settings file: {e.Message}"); }
            Check.Require(System.IO.File.ReadAllText(settings) == text, $"A refused settings file of {text} was replaced");
        }
        // Without a store no stamp is missed, so the number alone decides.
        foreach (var gigabytes in new[] { 0, -1 })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, gigabytes.ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName;
            System.IO.File.WriteAllText(SettingsPath(folder), $"{{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{{}},\"recycleBinMaxGigabytes\":{gigabytes}}}");
            var opened = true;
            try { await using var db = await Db.OpenAsync(Path.Combine(folder, "store.db"), default); }
            catch (InvalidDataException) { opened = false; }
            Check.Require(opened == (gigabytes == 0), $"A settings file with a largest bin of {gigabytes} GB was {(opened ? "read" : "refused")}");
        }

        string NullRule(string property)
        {
            var doc = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            doc["pairs"]!["a"]![property]![0] = null;
            return doc.ToJsonString();
        }
    }

    // A folder the PC user moved, as the engine observes and records it, carries the exclusion inside it into the file, with the time
    // of the move kept in the store.
    private static async Task EngineMove(string root)
    {
        var path = Path.Combine(root, "store.db");
        var folder = new LocalFacts(true, 40, 0, 1); var file = new LocalFacts(false, 41, 2, 3);
        var cloudFolder = new RemoteFacts(true, "f", null, null, 0, 1); var cloudFile = new RemoteFacts(false, "g", "r", "h", 2, 3);
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(new("m", "Pair A", root, "", "dropbox", "account", new([new("Old/Held", Kept.Both, Since)], []), null, null), default);
            foreach (var (name, local, remote) in new[] { ("Old", folder, cloudFolder), ("Old/child", file, cloudFile) })
            {
                await db.Observed.ApplyLocalAsync("m", [new(name, local)], null, default);
                await db.Observed.ApplyRemoteAsync("m", [new(name, remote)], null, default);
                await db.Base.RecordAsync("m", [new(db.Pairs.Find("m", PathNames.Key(name))!, RecordKind.Synced, local, remote, null, null, 0)], default);
            }
            var blocked = Directory.CreateDirectory(SettingsPath(root) + ".new");
            Task Move() => db.Observed.ApplyLocalAsync("m", [new("Old", null), new("New", folder), new("New/child", file)], new(1, 2), default);
            await Refused(Move);
            await Refused(Move);
            Check.Require(await db.Notices.NoticesAsync("m", default).ToListAsync() is [{ Path: "Old", Error: nameof(TextKey.SettingsSaveFailed) }]
                && (await db.Pairs.RetryAsync("m", "Old", default, nameof(TextKey.SettingsSaveFailed))).Found, "Move failure did not leave one retryable item notice");
            Check.Require(db.Pairs.Find("m")!.Rules.Exclusions.Single().Path == "Old/Held" &&
                db.Pairs.Find("m", PathNames.Key("Old"))!.Local == folder && await db.Observed.LocalCursorAsync("m", default) == null,
                "Failed replacement published a moved exclusion, observation or cursor");
            blocked.Delete();
            await Move();
            Check.Require(db.Pairs.VisibleNotice("m", "Old") == null, "Successful replay kept the failure notice");
            var source = db.Pairs.Find("m", PathNames.Key("Old"))!; var target = db.Pairs.Find("m", PathNames.Key("New"))!;
            await db.Base.RecordAsync("m", [new(source, RecordKind.Synced, folder, cloudFolder, "New", null, 0, target)], default);
        }
        Check.Require(Pairs(root).GetProperty("m").GetProperty("exclusions")[0].GetProperty("path").GetString() == "New/Held", "The folder move did not update the exclusion in the settings file");
        await using (var db = await Db.OpenAsync(path, default))
            Check.Require(db.Pairs.Find("m")!.Rules.Exclusions is [{ Path: "New/Held", Kept: Kept.Both, Since: { } moved }] && moved > Since, "The moved exclusion lost its path or the time of its move after a restart");
    }

    // The same for a file, whose new name takes no rule along but its own: what is left out in a folder of its old name stays left out there.
    private static readonly Exclusion Inside = new("A/private.txt", Kept.Both, Since);
    private static Task FileMove(string root)
    {
        Side[] sides = [Side.Local, Side.Remote]; bool[] either = [true, false];
        Check Case(string name, Func<string, Task> run) => new(name, () => run(Directory.CreateDirectory(Path.Combine(root, name)).FullName));
        return Check.All([
            .. from side in sides from child in either from listed in either
               select Case($"{side} file, child recorded {child}, listed {listed}", folder => FileBesideFolder(folder, side, child, listed)),
            .. from side in sides from tree in either select Case($"{side} in two writes, folder {tree}", folder => InTwoWrites(folder, side, tree)),
            .. from side in sides from tree in either select Case($"{side} result, folder {tree}", folder => RecordedMove(folder, side, tree)),
            .. from side in sides select Case($"{side} file with a rule of its own", folder => OwnRule(folder, side))]);
    }

    private static LocalFacts OnPc(bool folder, long id) => new(folder, id, folder ? 0 : 2, 1);
    private static RemoteFacts InDropbox(bool folder, long id) => new(folder, "id" + id, folder ? null : "r", folder ? null : "h", folder ? 0 : 2, 1);
    private static Side Other(Side side) => side == Side.Local ? Side.Remote : Side.Local;

    // The number 0 says that nothing has the name any more.
    private static Task See(Db db, Side side, params (string Path, bool Folder, long Id)[] items) => side == Side.Local
        ? db.Observed.ApplyLocalAsync("m", [.. items.Select(i => new LocalSeen(i.Path, i.Id == 0 ? null : OnPc(i.Folder, i.Id)))], null, default)
        : db.Observed.ApplyRemoteAsync("m", [.. items.Select(i => new RemoteSeen(i.Path, i.Id == 0 ? null : InDropbox(i.Folder, i.Id)))], null, default);
    private static ItemRow? Row(Db db, string path) => db.Pairs.Find("m", PathNames.Key(path));
    private static bool Has(Db db, Side side, string path, bool folder, long id) =>
        side == Side.Local ? Row(db, path)?.Local == OnPc(folder, id) : Row(db, path)?.Remote == InDropbox(folder, id);
    private static bool Gone(Db db, Side side, string path) => (side == Side.Local ? Row(db, path)?.Local : (object?)Row(db, path)?.Remote) == null;

    // Runs on a pair with these rules, and gives the rules a restart finds.
    private static async Task<IReadOnlyList<Exclusion>> Rules(string root, Exclusion[] rules, Func<Db, Task> run)
    {
        var path = Path.Combine(root, "store.db");
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(new("m", "Pair A", root, "", "dropbox", "account", new(rules, []), null, null), default);
            await run(db);
        }
        await using var again = await Db.OpenAsync(path, default);
        return again.Pairs.Find("m")!.Rules.Exclusions;
    }
    private static void Stayed(IReadOnlyList<Exclusion> rules) =>
        Check.Require(rules.SequenceEqual([Inside]), "The rule in the folder did not stay as it was: " + string.Join(", ", rules));
    private static void Followed(IReadOnlyList<Exclusion> rules, string path) =>
        Check.Require(rules is [{ Kept: Kept.Both, Since: { } moved } rule] && rule.Path == path && moved > Since, $"The rule did not follow to {path} with the time of the move: {string.Join(", ", rules)}");

    // The file is on one side, a folder of its name with the left-out item on the other.
    private static async Task FileBesideFolder(string root, Side side, bool child, bool listed) => Stayed(await Rules(root, [Inside], async db =>
    {
        await See(db, Other(side), ("A", true, 40));
        if (child) await See(db, Other(side), (Inside.Path, false, 42));
        await See(db, side, ("A", false, 41));
        var rows = await db.Observed.SubtreeAsync("m", "", default).ToListAsync(); var before = Row(db, Inside.Path);
        Check.Require(Has(db, side, "A", false, 41) && Has(db, Other(side), "A", true, 40) && (before != null) == child && (!child || Has(db, Other(side), Inside.Path, false, 42)) &&
            rows.Count(r => side == Side.Local ? r.Local?.FileId == 41 : r.Remote?.Id == "id41") == 1, "Setup: the file, the folder or the item in it is not as meant");
        if (!listed) await See(db, side, ("A", false, 0), ("B", false, 41));
        else
        {
            await using var repair = await db.Observed.OpenRepairAsync("m", false, null, default);
            if (side == Side.Local) await repair.AddLocalAsync([new("B", OnPc(false, 41))], default); else await repair.AddRemoteAsync([new("B", InDropbox(false, 41))], default);
            await repair.MergeAsync(side == Side.Local, side == Side.Remote, default);
        }
        var after = Row(db, Inside.Path);
        Check.Require(Has(db, side, "B", false, 41) && Gone(db, side, "A") && (after?.Local, after?.Remote) == (before?.Local, before?.Remote), "The file did not arrive at its new name, or the item in the folder changed");
    }));

    private static async Task<ItemRow> SyncedBeforeMove(Db db, Side side, bool folder)
    {
        await See(db, Other(side), ("A", folder, 40));
        await See(db, side, ("A", folder, 41));
        var synced = Row(db, "A")!;
        await db.Base.RecordAsync("m", [new(synced, RecordKind.Synced, synced.Local, synced.Remote, null, null, 0)], default);
        return synced;
    }

    // The old name goes in one write and the new one comes in the next: only the last sync still tells whether a file or a folder moved.
    private static async Task InTwoWrites(string root, Side side, bool folder)
    {
        var rules = await Rules(root, [Inside], async db =>
        {
            await SyncedBeforeMove(db, side, folder);
            if (!folder) await See(db, Other(side), ("A", true, 43)); // After the record, which else would call the synced item a folder.
            await See(db, side, ("A", folder, 0));
            Check.Require(Gone(db, side, "A") && Row(db, "A")!.Base is { } last && last.IsFolder == folder && (side == Side.Local ? last.LocalFileId == 41 : last.RemoteId == "id41") &&
                Row(db, Inside.Path) == null && db.Pairs.Find("m")!.Rules.Exclusions.SequenceEqual([Inside]), "The old name alone changed the rule or the last sync");
            await See(db, side, ("B", folder, 41));
            Check.Require(Has(db, side, "B", folder, 41), "The new name did not arrive");
        });
        if (folder) Followed(rules, "B/private.txt"); else Stayed(rules);
    }

    // The other side has made the move too; the rule came after both names were seen, so only the recorded result can move it.
    private static async Task RecordedMove(string root, Side side, bool folder)
    {
        var rules = await Rules(root, [], async db =>
        {
            var synced = await SyncedBeforeMove(db, side, folder);
            await See(db, side, ("A", folder, 0), ("B", folder, 41));
            await db.Pairs.SetRulesAsync("m", r => r with { Exclusions = [Inside] }, default);
            await db.Base.RecordAsync("m", [new(Row(db, "A")!, RecordKind.Synced, synced.Local, synced.Remote, "B", null, 0, Row(db, "B"))], default);
            Check.Require(Has(db, Side.Local, "B", folder, side == Side.Local ? 41 : 40) && Has(db, Side.Remote, "B", folder, side == Side.Local ? 40 : 41) && Row(db, "B")!.Base?.IsFolder == folder, "The move was not recorded");
        });
        if (folder) Followed(rules, "B/private.txt"); else Stayed(rules);
    }

    // A left-out file takes its own rule along, also when the first save of the move fails.
    private static async Task OwnRule(string root, Side side) => Followed(await Rules(root, [new("A", Kept.Both, Since)], async db =>
    {
        await See(db, side, ("A", false, 41));
        var blocked = Directory.CreateDirectory(SettingsPath(root) + ".new");
        Task Move() => See(db, side, ("A", false, 0), ("B", false, 41));
        await Refused(Move);
        Check.Require(db.Pairs.Find("m")!.Rules.Exclusions is [{ Path: "A" }] && Has(db, side, "A", false, 41), "A failed save kept a part of the move");
        blocked.Delete();
        await Move();
    }), "B");

    // Removing a pair removes its entry from the file and leaves the others.
    private static async Task Remove(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using (var db = await Db.OpenAsync(path, default))
        {
            foreach (var id in new[] { "a", "b" }) await db.Pairs.AddAsync(Defined(id, root), default);
            await db.Pairs.RemoveAsync("a", default);
        }
        Check.Require(Pairs(root).EnumerateObject().Select(p => p.Name).SequenceEqual(["b"]), "Removing a pair left its entry in the settings file or removed another");
        await using (var db = await Db.OpenAsync(path, default))
            Check.Require((await db.Pairs.ListAsync(default)).Select(p => p.Id).SequenceEqual(["b"]), "A removed pair came back after a restart");
    }

    private static async Task Refused(Func<Task> save)
    {
        try { await save(); throw new InvalidOperationException("Expected the settings save to fail"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.SettingsSaveFailed) { }
    }

    private static async Task FailedSave(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(Defined("a", root), default);
        var original = File.ReadAllBytes(SettingsPath(root));
        var blocker = Directory.CreateDirectory(SettingsPath(root) + ".new");
        var published = false;
        await Refused(() => db.Pairs.SetRulesAsync("a", r => r with { Ignores = [] }, default, _ => new(true, "rules"), _ => published = true));
        blocker.Delete();
        Raw(db, "CREATE TRIGGER refuse BEFORE UPDATE ON settings_save BEGIN SELECT RAISE(ABORT,'refuse'); END");
        await Refused(() => db.Pairs.SetPausedAsync(["a"], true, default));
        Raw(db, "DROP TRIGGER refuse");
        await db.Pairs.SetPairErrorAsync("a", null, default);
        Check.Require(!published && db.Pairs.RepairOwed("a") == null && db.Pairs.Find("a")!.Rules is { Paused:false, Ignores.Count:1 }
            && original.SequenceEqual(File.ReadAllBytes(SettingsPath(root))), "Failed save leaked settings, debt, a publication or a retry");
        await using var old = await Db.OpenAsync(path, default);
        Check.Require(!old.Pairs.Find("a")!.Rules.Paused && old.Pairs.RepairOwed("a") == null, "Failed changes survived restart");
    }

    // A commit that fails after the file was replaced leaves the old settings everywhere, so a second failed save has nothing to destroy.
    private static async Task FailedCommit(string root)
    {
        var path = await Closed(root, async db =>
        {
            var original = File.ReadAllBytes(SettingsPath(root));
            Task Pause() => db.Pairs.SetPausedAsync(["a"], true, default);
            void Unchanged(string cause) => Check.Require(!db.Pairs.Find("a")!.Rules.Paused && original.SequenceEqual(File.ReadAllBytes(SettingsPath(root))),
                $"A commit that failed for {cause} changed the settings");
            Raw(db, "CREATE TABLE refused(id TEXT REFERENCES pair(id) DEFERRABLE INITIALLY DEFERRED);" +
                "CREATE TRIGGER refuse AFTER UPDATE ON settings_save BEGIN INSERT INTO refused VALUES('absent'); END");
            await Refused(Pause);
            Unchanged("a constraint");
            Raw(db, "DROP TRIGGER refuse;" + FullDiskChecks.FillAtCommit("UPDATE ON settings_save"));
            await FullDiskChecks.DiskFull(Pause);
            Unchanged("a full disk");
            var blocker = Directory.CreateDirectory(SettingsPath(root) + ".new");
            await Refused(Pause);
            blocker.Delete();
            Unchanged("the save after it");
        });
        await using var reopened = await Db.OpenAsync(path, default);
        Check.Require(reopened.Pairs.Find("a") is { Rules.Paused: false }, "Two failed saves lost the pair");
    }

    // The fault of the checks below by itself: the commit reports an error, its transaction is over, and another connection reads what it saved.
    private static async Task CommitWithAnError(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "store.db"), default);
        foreach (var unread in new[] { false, true })
        {
            var stamp = unread.ToString();
            await Harness.SqlTrace.LoseAnswer(() =>
            {
                using var c = db.Connect();
                using var tx = c.Connection.BeginTransaction();
                c.Transaction = tx;
                c.Exec(SqlKey.SetSettingsSaveTimestamp, ("v", stamp));
                Check.Require(Fails(tx.Commit), "The commit reported no error");
                Check.Require(SQLitePCL.raw.sqlite3_get_autocommit(c.Connection.Handle!) != 0 && Fails(tx.Rollback), "The transaction was still open");
                c.Transaction = null;
                using (var other = db.Connect()) Check.Require((string?)other.Scalar(SqlKey.SettingsSaveTimestamp) == stamp, "The commit did not stand");
                string? read = null;
                Check.Require(Fails(() => read = (string?)c.Scalar(SqlKey.SettingsSaveTimestamp)) == unread && read == (unread ? null : stamp), "The next read did not go as asked");
                return Task.CompletedTask;
            }, unread);
        }

        static bool Fails(Action act)
        {
            try
            {
                act();
                return false;
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { return true; }
        }
    }

    // A save that took effect ends as any other: one publication, the new settings live and in the file, no old file left.
    private static async Task SavedWithAnError(string root)
    {
        var path = await Closed(root, _ => Task.CompletedTask);
        var lines = new List<string>();
        var published = 0;
        await using (var db = await Db.OpenAsync(path, default, TimeProvider.System, log: new Loop.RepairChecks.Log(lines.Add)))
        {
            await Harness.SqlTrace.LoseAnswer(() => db.Pairs.SetRulesAsync("a", r => r with { Ignores = [] }, default, _ => new(true, "rules"), _ => published++));
            Check.Require(published == 1 && db.Pairs.Find("a")!.Rules.Ignores.Count == 0 && db.Pairs.RepairOwed("a") != null, "A save that took effect was not published once");
            Check.Require(lines.Count == 1 && lines[0].Contains("CommitSettings", StringComparison.Ordinal), "The lost answer was not told in one line: " + string.Join(" | ", lines));
            Check.Require(!File.Exists(SettingsPath(root) + ".previous"), "The old settings stayed beside the saved ones");
        }
        await using var reopened = await Db.OpenAsync(path, default);
        Check.Require(reopened.Pairs.Find("a")!.Rules.Ignores.Count == 0, "A restart lost the save");
    }

    private static async Task AddedWithAnError(string _)
    {
        await using var f = new Host.HostContractChecks.Fixture();
        await f.Start();
        PairDef? added = null;
        await Harness.SqlTrace.LoseAnswer(async () => added = await f.Add("A"));
        Check.Require(f.Host.Store!.Pairs.Find(added!.Id) != null && f.Host.Progress(added.Id) != null, "The added pair is not known or does not run");
        var again = await f.Call(2, "pairs", "add", "--name", "Again", "--path", added.RemoteRoot, "--local", added.LocalRoot, "--account", "account", "--first-sync", "pc");
        Check.Require(again.Contains(SyncShark.Host.Presentation.ClientText.AlreadyPaired, StringComparison.Ordinal) && (await f.Host.List(default)).Count == 1, "The same folders were paired twice");
    }

    // One changed settings save and one save without a change, at 10,000 and 100,000 item rows (RangeCostChecks) with 1,000 and 2,000
    // pair settings (LeftOutRenameChecks). Both cost the same at both sizes, and any added read shows.
    // The numbers are what this check itself counted, with SQLitePCLRaw.bundle_e_sqlite3 3.0.5; another SQLite can take other steps.
    private static readonly (int Statements, int Steps, int Reads) ChangedCost = (9, 273, 1), SameCost = (7, 240, 0);

    private static async Task SavedCost(string root)
    {
        var changed = new List<(int Statements, int Steps, int Reads)>();
        var same = new List<(int Statements, int Steps, int Reads)>();
        foreach (var (items, settings) in new[] { (10_000, 1_000), (100_000, 2_000) })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"{items}-{settings}")).FullName;
            await using var db = await Db.OpenAsync(Path.Combine(folder, "store.db"), default);
            var pair = Defined("a", folder) with { Rules = new([.. Enumerable.Range(0, settings).Select(i => new Exclusion("Rule" + i))], []) };
            await db.Pairs.AddAsync(pair, default);
            Raw(db, $"WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<{items}) INSERT INTO item(pair_id,key,path) SELECT 'a','k'||printf('%06d',i),'k'||i FROM n");
            var plain = await SaveCost(() => db.Pairs.SetNameAsync("a", pair.Name, default));
            var cost = await SaveCost(() => db.Pairs.SetNameAsync("a", "Renamed", default));
            var timed = await SaveCost(() => db.Pairs.SetPausedAsync(["a"], true, default, Since));
            Check.Require(timed.Statements == plain.Statements && timed.Reads == 0, $"A timed pause ran {timed.Statements} statements, a save without a change {plain.Statements}");
            Console.WriteLine($"Settings save cost with {items} items and {settings} pair settings: changed (statements, steps, stamp reads)={cost}, without change={plain}, timed pause={timed}");
            changed.Add(cost);
            same.Add(plain);
        }
        Check.Require(changed.All(c => c == ChangedCost) && same.All(c => c == SameCost),
            $"A changed settings save cost {string.Join(" ", changed)} instead of {ChangedCost}, one without a change {string.Join(" ", same)} instead of {SameCost}");
    }

    private static async Task<(int Statements, int Steps, int Reads)> SaveCost(Func<Task> save)
    {
        var statements = 0;
        var steps = 0;
        var reads = 0;
        Harness.SqlTrace.Progress step = _ =>
        {
            steps++;
            return 0;
        };
        await Harness.SqlTrace.TraceOpened(sql =>
        {
            statements++;
            if (sql.StartsWith("SELECT save_timestamp FROM settings_save", StringComparison.Ordinal)) reads++;
        }, save, handle => Harness.SqlTrace.sqlite3_progress_handler(handle, 1, step, 0));
        return (statements, steps, reads);
    }

    private static async Task InterruptedSave(string root)
    {
        var path = Path.Combine(root, "store.db"); var file = SettingsPath(root); var previous = file + ".previous";
        await using (var db = await Db.OpenAsync(path, default)) await db.SetAppSettingsAsync(true, null, null, null, default, mobileData: true);
        var original = File.ReadAllText(file);
        var stamp = JsonDocument.Parse(original).RootElement.GetProperty("saveTimestamp").GetString()!;
        Check.Require(stamp.EndsWith('Z'), "Stamp was not UTC");
        var torn = original.Replace(stamp, DateTime.UnixEpoch.ToString("O", System.Globalization.CultureInfo.InvariantCulture)).Replace("true", "false");
        File.WriteAllText(previous, torn);
        await using (var db = await Db.OpenAsync(path, default)) Check.Require(db.FixWindowsNames && File.Exists(previous), "Equal stamps read stale backup");
        File.WriteAllText(file, torn);
        try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException("Wrong-stamped backup was trusted"); }
        catch (InvalidDataException e) { Check.Require(e.Message == $"Sync Shark can't use {file} and couldn't restore the previous settings." && File.ReadAllText(file) == torn && File.ReadAllText(previous) == torn, "Refusal lost evidence"); }
        File.WriteAllText(previous, original);
        await using (var db = await Db.OpenAsync(path, default)) Check.Require(db.FixWindowsNames && db.AppSettings.MobileData == true && File.ReadAllText(file) == original && !File.Exists(previous), "Startup did not restore the exact committed file");
        // A first start stopped before it made the tables leaves an empty file, which is as good as none.
        foreach (var prepare in new Action[] { () => File.Delete(path), () => { }, () => File.WriteAllBytes(path, []) })
        {
            prepare();
            await using var db = await Db.OpenAsync(path, default);
            using var c = db.Connect();
            Check.Require(db.FixWindowsNames && (string?)c.Scalar(SqlKey.SettingsSaveTimestamp) == stamp, "A missing or empty database did not adopt the stamp across restarts");
        }
    }

    private static async Task StampCollision(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "store.db"), default, new FakeTimeProvider());
        await db.SetAppSettingsAsync(true, null, null, null, default);
        await db.SetAppSettingsAsync(true, null, null, null, default);
        await Refused(() => db.SetAppSettingsAsync(false, null, null, null, default));
        Check.Require(db.FixWindowsNames, "A repeated clock value replaced committed settings");
    }

    // A is live, B took effect without the app knowing, and C comes at B's clock value: its stamp would prove nothing.
    private static async Task UnknownStamp(string root)
    {
        var path = Path.Combine(root, "store.db");
        var clock = new FakeTimeProvider();
        await using (var db = await Db.OpenAsync(path, default, clock))
        {
            await db.SetAppSettingsAsync(true, null, null, null, default);
            clock.AdvanceSave();
            await Harness.SqlTrace.LoseAnswer(async () =>
            {
                try
                {
                    await db.SetAppSettingsAsync(false, null, null, null, default);
                    throw new InvalidOperationException("An unknown save was told as good");
                }
                catch (ItemFailedException e) when (e.Cause == TextKey.RequestFailed) { }
            }, unread: true);
            byte[][] Files() => [.. new[] { "", ".previous" }.Select(suffix => File.ReadAllBytes(SettingsPath(root) + suffix))];
            var before = Files();
            Check.Require(db.FixWindowsNames && SettingsFile.Read(SettingsPath(root)) is { FixWindowsNames: false }, "The first save was not the unknown one");
            await Refused(() => db.SetAppSettingsAsync(true, ThemeMode.Dark, null, null, default));
            Check.Require(Files().Zip(before).All(f => f.First.SequenceEqual(f.Second)) && db.AppSettings.Theme == null, "A save at a stamp of the database replaced something or went live");
        }
        await using var reopened = await Db.OpenAsync(path, default);
        Check.Require(reopened.AppSettings is { FixWindowsNames: false, Theme: null }, "The save that took effect was lost");
    }
}
