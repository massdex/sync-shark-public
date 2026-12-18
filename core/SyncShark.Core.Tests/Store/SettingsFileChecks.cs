using System.Text.Json;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>Each pair's definition lives in the settings file beside the store and its sync state in the store: a definition survives a
/// restart, a version 4 store copies its definitions into the file and keeps them as the source a missing file is made again from, an
/// engine folder move carries an exclusion's path into the file, removing a pair removes its entry, and a failed replacement retries the committed snapshot.
/// A file of another shape, a newer one, or one that cannot be read refuses the open.</summary>
internal static class SettingsFileChecks
{
    private static readonly DateTimeOffset Since = DateTimeOffset.UnixEpoch.AddDays(3);

    public static async Task Run()
    {
        foreach (var check in new Func<string, Task>[] { SurvivesRestart, RepairState, Migration, DriveTypeMigration, NoticeMigration, Refusals, EngineMove, Remove, FailedSave })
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
            Check.Require((await db.Pairs.NoticeCountsAsync("a", true, default))![nameof(TextKey.FailLocalInUse)] == 1 &&
                await db.Pairs.IgnoreAsync("a", "b", default, mute:true), "Upgrade lost an ignore or failed to add mute");
        }
        await using var reopened = await Db.OpenAsync(path, default);
        var hidden = await reopened.Pairs.NoticeCountsAsync("a", true, default);
        Check.Require(hidden!.Count == 2 && hidden[nameof(TextKey.MutedItem)] == 1 &&
            !await reopened.Pairs.NoticesAsync("a",default).AnyAsync(), "Reopening lost the mute or the upgraded view showed it");
    }

    /// <summary>Turns a store made by this version into a version 4 one, whose pair rows hold the given definition and their rules, for
    /// checks that build an older store; the caller sets the older version.</summary>
    internal static string Version4(string name, string root, string remote) => Version6 +
        $"UPDATE pair SET name='{name}', local_root='{root.Replace("'", "''")}', remote_root='{remote}', provider='dropbox', connection_id='account', rules_json=state_json; " +
        "ALTER TABLE pair DROP COLUMN local_drive_type; ALTER TABLE pair DROP COLUMN state_json;";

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

    // Upgrade from the pre-file database, including retry after a failed save and recovery from kept columns.
    private static async Task Migration(string root)
    {
        var path = Path.Combine(root, "store.db");
        var pair = Defined("a", root);
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(pair, default);
            Raw(db, Version4("Pair A", root, "/Parent") + $"UPDATE pair SET rules_json='{JsonSerializer.Serialize(pair.Rules, PairStore.Json)}'; PRAGMA user_version=4;");
        }
        System.IO.File.Delete(SettingsPath(root));
        var blocked = Directory.CreateDirectory(SettingsPath(root) + ".new");
        await using (var attempt = await Db.OpenAsync(path, default))
            Check.Require(attempt.Pairs.Find("a") != null && !System.IO.File.Exists(SettingsPath(root)),
                "Failed migration save discarded the in-memory definition or left a partial file");
        blocked.Delete();
        await using (var db = await Db.OpenAsync(path, default))
        {
            using (var c = db.Connect()) Check.Require((long)c.Scalar(SqlKey.Version)! == 7, "The upgrade did not reach version 7");
            Check.Require(Column(db, "name", "a") == "Pair A" && Column(db, "rules_json", "a").Contains(".tmp"), "The upgrade did not keep the definition columns");
            Check.Require(db.Pairs.Find("a") is {} back && Json(back) == Json(pair), "The upgrade changed the pair");
            Check.Require(!db.FixWindowsNames && Pairs(root).GetProperty("a").GetProperty("name").GetString() == "Pair A", "The upgrade changed the default app setting or did not write the definition");
        }
        System.IO.File.Delete(SettingsPath(root));
        var lines = new List<string>();
        await using (var db = await Db.OpenAsync(path, default, TimeProvider.System, null, new Loop.RepairChecks.Log(lines.Add)))
            Check.Require(db.Pairs.Find("a") is {} back && Json(back) == Json(pair) && lines.SequenceEqual([Text.Get(TextKey.SettingsFileMissing, (TextArg.Path, SettingsPath(root)))])
                && System.IO.File.Exists(SettingsPath(root)), "A missing settings file was not made again from the kept columns with one log line");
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
        var newer = Text.Get(TextKey.SettingsFileNewer, (TextArg.Path, settings), (TextArg.Value, "2"));
        foreach (var (text, refusal) in new[] {
            (NullRule("exclusions"), settings), (NullRule("ignores"), settings),
            ("{}", settings), ("{\"version\":2,\"fixWindowsNames\":true}", settings), ("{\"version\":1,\"fixWindowsNames\":false}", settings), ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":null}}", settings), ("{\"version\":\"one\",\"fixWindowsNames\":false,\"pairs\":{}}", settings),
            ("{\"version\":1,\"fixWindowsNames\":false,\"pairs\":{\"a\":{\"name\":\"Pair A\"}}}", settings),
            ("{\"version\":2,\"fixWindowsNames\":false,\"pairs\":{}}", newer), ("{\"Version\":2,\"fixWindowsNames\":false,\"pairs\":{}}", newer), ("{ not json", settings) })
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

    // A folder the PC user moved, as the engine observes and records it, carries the exclusion inside it into the file, with its since
    // kept in the store.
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
            foreach (var (name, local) in new[] { ("Old", (LocalFacts?)null), ("New", folder), ("New/child", file) }) await db.Observed.ApplyLocalAsync("m", [new(name, local)], null, default);
            var source = db.Pairs.Find("m", PathNames.Key("Old"))!; var target = db.Pairs.Find("m", PathNames.Key("New"))!;
            var blocked = Directory.CreateDirectory(SettingsPath(root) + ".new");
            await db.Base.RecordAsync("m", [new(source, RecordKind.Synced, folder, cloudFolder, "New", null, 0, target)], default);
            Check.Require(db.Pairs.Find("m")!.Rules.Exclusions.Single().Path == "New/Held", "Failed replacement discarded a committed move");
            await db.RetrySettingsAsync();
            blocked.Delete();
            await db.RetrySettingsAsync();
        }
        Check.Require(Pairs(root).GetProperty("m").GetProperty("exclusions")[0].GetProperty("path").GetString() == "New/Held", "The folder move did not update the exclusion in the settings file");
        await using (var db = await Db.OpenAsync(path, default))
            Check.Require(db.Pairs.Find("m")!.Rules.Exclusions.SequenceEqual([new Exclusion("New/Held", Kept.Both, Since)]), "The moved exclusion lost its since or its path after a restart");
    }

    // Removing a pair removes its entry from the file and leaves the others.
    private static async Task Remove(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(Defined("a", root), default);
            await db.Pairs.AddAsync(Defined("b", root), default);
            await db.Pairs.RemoveAsync("a", default);
        }
        Check.Require(Pairs(root).EnumerateObject().Select(p => p.Name).SequenceEqual(["b"]), "Removing a pair left its entry in the settings file or removed another");
        await using (var db = await Db.OpenAsync(path, default))
            Check.Require((await db.Pairs.ListAsync(default)).Select(p => p.Id).SequenceEqual(["b"]), "A removed pair came back after a restart");
    }

    // A failed replacement does not undo the pause; retry needs no second pause command.
    private static async Task FailedSave(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(Defined("a", root), default);
        var blocker = Directory.CreateDirectory(SettingsPath(root) + ".new"); // the save's temporary file cannot be created
        var request = new PendingRepair(true, "rules");
        await db.Pairs.SetRulesAsync("a", r => r with { Ignores = [] }, default, _ => request);
        await using (var old = await Db.OpenAsync(path, default))
            Check.Require(old.Pairs.Find("a")!.Rules.Ignores.Count == 1 && old.Pairs.RepairOwed("a") == request,
                "Failed replacement should leave the old definition and committed request on disk");
        await db.Pairs.SetPausedAsync(["a"], true, default);
        Check.Require(db.Pairs.Find("a")!.Rules.Paused && !Pairs(root).GetProperty("a").TryGetProperty("paused", out _), "Failed replacement discarded the pause or changed the old file");
        blocker.Delete();
        await db.RetrySettingsAsync();
        Check.Require(db.Pairs.Find("a")!.Rules.Paused && Pairs(root).GetProperty("a").GetProperty("paused").GetBoolean(), "Retry did not persist the pause");
    }
}
