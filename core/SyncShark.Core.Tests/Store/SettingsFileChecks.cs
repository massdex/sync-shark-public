using System.Text.Json;

namespace SyncShark.Core.Tests.Store;

/// <summary>Settings and sync evidence commit together; interrupted replacements recover only a matching preimage.</summary>
internal static class SettingsFileChecks
{
    private static readonly DateTimeOffset Since = DateTimeOffset.UnixEpoch.AddDays(3);

    public static async Task Run()
    {
        foreach (var check in new Func<string, Task>[] { SurvivesRestart, PreservesMobileData, KeepsOtherPlatforms, RepairState, Migration, DriveTypeMigration, NoticeMigration, UnstampedPairs, Refusals, EngineMove, Remove, FailedSave, FailedCommit, InterruptedSave, StampCollision, LaunchAppearanceSaved, DefaultRulesOnce })
        {
            var temp = Directory.CreateTempSubdirectory();
            try { await check(temp.FullName); }
            finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
        }
    }

    private const string Version6 = "DROP INDEX item_notices_muted; DROP VIEW notice; ALTER TABLE item DROP COLUMN notices_muted; " +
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

    // A version 1 file left the seven names out without listing them. Read once, each pair lists them beside its own rules, whose spelling stays, and leaves
    // out the same files as before; no scan is owed. A rule the user then removes stays removed, and the version 1 backup still reads the same.
    private static async Task DefaultRulesOnce(string root)
    {
        var path = Path.Combine(root, "store.db"); var settings = SettingsPath(root); var backup = Path.Combine(root, "backup.json");
        // Other capitals, a decomposed and a composed spelling, and a default name as another kind of rule.
        IgnoreRule[] own = [new(IgnoreRule.KindName.FileExtension, ".tmp"), Name("Thumbs.db"), Name("j\u030C"), Name("\u00E9"), new(IgnoreRule.KindName.FolderName, "desktop.ini")];
        var saved = new Dictionary<string, IgnoreRule[]> { ["a"] = [], ["b"] = IgnoreRule.Ordered(own) };
        var listed = new Dictionary<string, IgnoreRule[]> { ["a"] = Seven, ["b"] = IgnoreRule.Ordered(own.Concat(Seven.Where(r => r != Name("thumbs.db")))) };
        var owed = new Dictionary<string, PendingRepair?>();
        await using (var db = await Db.OpenAsync(path, default))
            foreach (var (id, rules) in saved)
            {
                var pair = Defined(id, root);
                await db.Pairs.AddAsync(pair with { Rules = pair.Rules with { Ignores = rules } }, default);
                owed[id] = db.Pairs.RepairOwed(id);
            }
        Check.Edit(settings, file => file["version"] = 1);
        File.Copy(settings, backup);
        var before = File.ReadAllText(settings);
        await using (var db = await Db.OpenAsync(path, default))
        {
            foreach (var id in saved.Keys)
            {
                var pair = db.Pairs.Find(id)!;
                Check.Require(pair.Rules.Ignores.SequenceEqual(listed[id]), $"Pair {id} does not list each default rule once beside its own: " + string.Join(';', pair.Rules.Ignores));
                Check.Require(db.Pairs.RepairOwed(id) == owed[id], "Listing the default rules asked for a scan");
                SameLeftOut(pair, saved[id]);
            }
            Check.Require(File.ReadAllText(settings) == before, "Reading a version 1 file rewrote it");
            await db.Pairs.SetRulesAsync("a", r => r with { Ignores = [.. r.Ignores.Where(rule => rule != Name("desktop.ini"))] }, default);
        }
        await using (var db = await Db.OpenAsync(path, default))
        {
            var pair = db.Pairs.Find("a")!;
            Check.Require(pair.Rules.Ignores.SequenceEqual(Seven.Where(rule => rule != Name("desktop.ini"))) && !new PathScope(pair, DriveType.Fixed).Excludes("desktop.ini", null, false),
                "A removed default rule came back, or still leaves its file out");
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
        var former = new PathScope(pair with { Rules = pair.Rules with { Ignores = [.. Seven, .. saved] } }, DriveType.Fixed); var scope = new PathScope(pair, DriveType.Fixed);
        Check.Require(left.All(name => scope.Excludes(name, null, false) && scope.Excludes(null, name, false)), $"Pair {pair.Id} no longer leaves out every default name");
        foreach (var name in left.Concat(others))
            foreach (var folder in new[] { false, true })
                Check.Require(scope.Excludes(name, null, folder) == former.Excludes(name, null, folder) && scope.Excludes(null, name, folder) == former.Excludes(null, name, folder),
                    $"Pair {pair.Id} leaves out something else than before: {name}, folder={folder}");
    }

    private static PairDef Defined(string id, string root) => new(id, "Pair A", root, "/Parent", "dropbox", "account",
        new([new("Gone", Kept.Remote), new("Held", Kept.Both, Since)], [new(IgnoreRule.KindName.FileExtension, ".tmp")], NewFilesOnlineOnly: true, DropboxIcon: true,
            FirstSyncs: [new FirstSyncRange("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Scanned: true)], FixWindowsNames: false), null, null);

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
        Check.Require(new[] { "theme", "statusIcons", "recycleBinTrimDays", "mobileData", "pinFilesHeader", "magicCapsule" }.All(key => !document.RootElement.TryGetProperty(key, out _)),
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
            Check.Require(!state.Contains("Pair A") && !state.Contains(".tmp") && !state.Contains("Gone") && state.Contains("Held"), "The state column holds definition, or lost an exclusion's since");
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
            Check.Require(file.RootElement.GetProperty("version").GetInt32() == 2 &&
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
                $"\"theme\":\"dark\",\"statusIcons\":\"symbol\",\"recycleBinTrimDays\":7,\"mobileData\":true,\"pinFilesHeader\":{(pinned ? "true" : "false")},\"magicCapsule\":{(pinned ? "false" : "true")}}}");
            await using (var db = await Db.OpenAsync(path, default))
            {
                Check.Require(db.AppSettings is { Theme: ThemeMode.Dark, StatusIcons: StatusIconStyle.Symbol, RecycleBinTrimDays: 7, MobileData: true, Drives.Count: 1 } all &&
                    all.PinFilesHeader == pinned && all.MagicCapsule == !pinned, "A settings file with the choices of every platform was not read whole");
                await db.SetAppSettingsAsync(true, null, null, null, default);
            }
            using var file = JsonDocument.Parse(await File.ReadAllTextAsync(settings));
            Check.Require(file.RootElement.GetProperty("pinFilesHeader").GetBoolean() == pinned && file.RootElement.GetProperty("magicCapsule").GetBoolean() == !pinned && file.RootElement.GetProperty("mobileData").GetBoolean() &&
                file.RootElement.GetProperty("drives").GetProperty("a").GetProperty("title").GetString() == "Drive" && file.RootElement.GetProperty("fixWindowsNames").GetBoolean(),
                "An unrelated settings save lost another platform's choice");
            await using (var db = await Db.OpenAsync(path, default))
                await db.SetAppSettingsAsync(true, null, null, null, default, pinFilesHeader: !pinned, magicCapsule: pinned);
            await using var reopened = await Db.OpenAsync(path, default);
            Check.Require(reopened.AppSettings is { MobileData: true } kept && kept.PinFilesHeader == !pinned && kept.MagicCapsule == pinned, "An explicit pin or pill choice did not survive restart");
        }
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
        var newer = Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, settings), (TextArg.Value, "3"));
        var unreadable = Text.Get(TextKey.SettingsFileUnreadable, (TextArg.Path, settings), (TextArg.Reason, ""));
        foreach (var (text, refusal) in new[] {
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":\"bad\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"theme\":\"Missing\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"statusIcons\":1}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"recycleBinTrimDays\":0}", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"mobileData":"false"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"pinFilesHeader":"true"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"magicCapsule":"true"}""", settings),
            ("""{"version":1,"fixWindowsNames":false,"pairs":{},"unknown":false}""", settings),
            (NullRule("exclusions"), settings), (NullRule("ignores"), settings),
            ("{}", settings), ("{\"version\":2,\"fixWindowsNames\":true}", unreadable), ("{\"version\":3,\"fixWindowsNames\":true}", newer), ("{\"version\":1,\"fixWindowsNames\":false}", settings), ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":null}}", settings), ("{\"version\":\"one\",\"fixWindowsNames\":false,\"pairs\":{}}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":{\"name\":\"Pair A\"}}}", settings),
            ("{\"version\":3,\"fixWindowsNames\":false,\"pairs\":{}}", newer), ("{\"Version\":3,\"fixWindowsNames\":false,\"pairs\":{}}", newer),
            ("""{"version":2,"fixWindowsNames":false,"pairs":{},"later":{"a":1}}""", unreadable), ("""{"version":3,"fixWindowsNames":false,"pairs":{},"later":{"a":1}}""", newer), ("""{"later":true,"version":3,"pairs":[]}""", newer),
            ("""{"version":0,"fixWindowsNames":false,"pairs":{}}""", settings), ("""{"version":2,"later":""", settings), ("{ not json", settings) })
        {
            System.IO.File.WriteAllText(settings, text);
            try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException($"A settings file of {text} opened"); }
            catch (InvalidDataException e) { Check.Require(e.Message.Contains(refusal, StringComparison.Ordinal), $"The refusal of {text} does not explain the settings file: {e.Message}"); }
            Check.Require(System.IO.File.ReadAllText(settings) == text, $"A refused settings file of {text} was replaced");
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

    private static async Task InterruptedSave(string root)
    {
        var path = Path.Combine(root, "store.db"); var file = SettingsPath(root); var previous = file + ".previous";
        await using (var db = await Db.OpenAsync(path, default)) await db.SetAppSettingsAsync(true, null, null, null, default);
        var original = File.ReadAllText(file);
        var stamp = JsonDocument.Parse(original).RootElement.GetProperty("saveTimestamp").GetString()!;
        Check.Require(stamp.EndsWith('Z'), "Stamp was not UTC");
        var torn = original.Replace(stamp, DateTime.UnixEpoch.ToString("O", System.Globalization.CultureInfo.InvariantCulture)).Replace("true", "false");
        File.WriteAllText(previous, torn);
        await using (var db = await Db.OpenAsync(path, default)) Check.Require(db.FixWindowsNames && File.Exists(previous), "Equal stamps read stale backup");
        File.WriteAllText(file, torn);
        try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException("Wrong-stamped backup was trusted"); }
        catch (InvalidDataException) { Check.Require(File.ReadAllText(file) == torn && File.ReadAllText(previous) == torn, "Refusal lost evidence"); }
        File.WriteAllText(previous, original);
        await using (var db = await Db.OpenAsync(path, default)) Check.Require(db.FixWindowsNames && File.ReadAllText(file) == original && !File.Exists(previous), "Startup did not restore the exact committed file");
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
}
