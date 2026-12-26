using System.Text.Json;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>Settings and sync evidence commit together; interrupted replacements recover only a matching preimage.</summary>
internal static class SettingsFileChecks
{
    private static readonly DateTimeOffset Since = DateTimeOffset.UnixEpoch.AddDays(3);

    public static async Task Run()
    {
        foreach (var check in new Func<string, Task>[] { SurvivesRestart, RepairState, Migration, DriveTypeMigration, NoticeMigration, Refusals, EngineMove, Remove, FailedSave, InterruptedSave, StampCollision })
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
        using var document = JsonDocument.Parse(text);
        Check.Require(new[] { "theme", "statusIcons", "recycleBinTrimDays" }.All(key => !document.RootElement.TryGetProperty(key, out _)),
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

    private static async Task Migration(string root)
    {
        var path = Path.Combine(root, "store.db");
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(Defined("a", root), default);
            Raw(db, Version4("Pair A", root, "/Parent") + "DROP TABLE settings_save; PRAGMA user_version=4;");
        }
        File.Delete(SettingsPath(root));
        try { await using var db = await Db.OpenAsync(path, default); throw new InvalidOperationException("Legacy-only definitions imported"); }
        catch (InvalidDataException e) { Check.Require(e.Message.Contains(SettingsPath(root)) && !File.Exists(SettingsPath(root)), "Legacy refusal lost its path or recreated the file"); }
        using var source = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        source.Open(); using var command = source.CreateCommand(); command.CommandText = "PRAGMA user_version";
        Check.Require((long)command.ExecuteScalar()! == 4, "Legacy refusal changed the source");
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
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":null}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"saveTimestamp\":\"bad\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"theme\":\"Missing\"}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"statusIcons\":1}", settings),
            ("{\"version\":1,\"fixWindowsNames\":true,\"pairs\":{},\"recycleBinTrimDays\":0}", settings),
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
            var blocked = Directory.CreateDirectory(SettingsPath(root) + ".new");
            Task Move() => db.Observed.ApplyLocalAsync("m", [new("Old", null), new("New", folder), new("New/child", file)], new(1, 2), default);
            await Refused(Move);
            await Refused(Move);
            Check.Require(await db.Pairs.NoticesAsync("m", default).ToListAsync() is [{ Path: "Old", Error: nameof(TextKey.SettingsSaveFailed) }]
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
            Check.Require(db.Pairs.Find("m")!.Rules.Exclusions.SequenceEqual([new Exclusion("New/Held", Kept.Both, Since)]), "The moved exclusion lost its since or its path after a restart");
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
        File.Delete(path);
        for (var start = 0; start < 2; start++)
        {
            await using var db = await Db.OpenAsync(path, default);
            using var c = db.Connect();
            Check.Require(db.FixWindowsNames && (string?)c.Scalar(SqlKey.SettingsSaveTimestamp) == stamp, "Missing database did not adopt the stamp across restarts");
        }
    }

    private static async Task StampCollision(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "store.db"), default, new TestDoubles.FakeTimeProvider());
        await db.SetAppSettingsAsync(true, null, null, null, default);
        await db.SetAppSettingsAsync(true, null, null, null, default);
        await Refused(() => db.SetAppSettingsAsync(false, null, null, null, default));
        Check.Require(db.FixWindowsNames, "A repeated clock value replaced committed settings");
    }
}
