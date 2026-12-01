using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Import;

namespace SyncShark.Core.Tests.Import;

internal static class ImporterChecks
{
    public static async Task Run()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var final = Path.Combine(folder.FullName, ResourceNames.DatabaseFile);
            var stage = final + ".import";
            var old = Path.Combine(folder.FullName, Importer.SourceFile);
            Task<string?> Start() => ImportStep.RunAsync(folder.FullName, default);
            Check.Require(await Start() == null && !folder.EnumerateFileSystemInfos().Any(), "Fresh start created a store");
            using (var db = Open(old)) Exec(db, "PRAGMA user_version=17");
            var before = Digest(old);
            Check.Require((await Start())?.Contains("17", StringComparison.Ordinal) == true && !File.Exists(final) && Digest(old) == before,
                "Wrong schema was not refused without touching its source");
            using (var db = Open(old)) Seed(db, folder.FullName);
            before = Digest(old);
            // Fail inside pair B after A committed: the durable stage is the same prefix a killed import leaves.
            Check.Require(await Start() != null && File.Exists(stage) && !File.Exists(final) && Digest(old) == before, "Partial stage published or source changed");
            await using (var partial = await Db.OpenAsync(stage, default))
                Check.Require((await partial.Pairs.ListAsync(default)).Select(p => p.Id).SequenceEqual(["a"]), "Pair B did not roll back as a unit");
            using (var db = Open(old))
            {
                Exec(db, "UPDATE synced_entry SET local_size=8 WHERE id=4");
                Exec(db, "UPDATE pair SET def_json=$json WHERE id=1", PairJson("a", "Replayed", folder.FullName));
            }
            before = Digest(old);
            var errors = Console.Error;
            using var report = new StringWriter();
            string? refusal;
            File.SetAttributes(old, FileAttributes.ReadOnly);
            try
            {
                Console.SetError(report);
                refusal = await Start();
            }
            finally
            {
                Console.SetError(errors);
                File.SetAttributes(old, FileAttributes.Normal);
            }
            Check.Require(refusal == null && File.Exists(final) && !File.Exists(stage) && Digest(old) == before, "Restart did not publish a fresh import");
            Check.Require(report.ToString().Contains("dropbox_key_delta=1", StringComparison.Ordinal), "Skipped rows not reported");
            await using (var db = await Db.OpenAsync(final, default))
            {
                var pairs = await db.Pairs.ListAsync(default);
                Check.Require(pairs.Select(p => p.Id).SequenceEqual(["a", "b"]) && pairs[0].Name == "Replayed", "Restart did not re-import both pairs");
                var p = pairs[0];
                Check.Require(p.LocalRoot == folder.FullName && p.Roots == new RootIds(-1, "0:2", "folder", "namespace") && p.FirstSyncDone && pairs[1].Roots == null &&
                    !pairs[1].FirstSyncDone && p.FirstSyncPolicy == FirstRunPolicy.LocalWins && p.Enabled && p.ConnectionId == "connection", "Legacy pair mapping changed");
                Check.Require(p.Rules.Ignores.Single() == new IgnoreRule(IgnoreRule.KindName.FileExtension, ".tmp") && p.Rules.Exclusions.Count == 4 &&
                    p.Rules.Exclusions.Contains(new(Side.Remote, "explicit")) && p.Rules.Exclusions.Contains(new(Side.Local, "Dir/Leaf/tail")) &&
                    p.Rules.Exclusions.Contains(new(Side.Remote, "DIR/LEAF/tail")) && p.Rules.Exclusions.Contains(new(Side.Remote, "fixed")), "Configured or KEEP exclusions lost");
                var items = new List<ItemRow>();
                await foreach (var row in db.Observed.SubtreeAsync("a", PathNames.Key("Dir"), default)) items.Add(row);
                var item = items.Single();
                Check.Require(item.Path == "Dir/Leaf" && item.LocalName == "Leaf" && item.RemoteName == "LEAF" && item.Local == null && item.Remote == null &&
                    item.Base == new BaseFacts(false, 42, 8, 9, "remote", null, "01af", null, null), "Baseline, path spelling, or skipped row mapping changed");
                Check.Require(await db.Observed.LocalCursorAsync("a", default) == null && await db.Observed.RemoteCursorAsync("a", default) == null &&
                    await db.Observed.NextDueAsync("a", default) == null, "Imported cursor or dirty work");
                await foreach (var _ in db.Pairs.NoticesAsync(null, default)) throw new InvalidDataException("Imported a notice");
            }
            using (var db = Open(old)) Exec(db, "PRAGMA user_version=17");
            Check.Require(await Start() == null, "Existing final database did not take precedence");
        }
        finally { folder.Delete(true); }
    }

    private static string Digest(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        db.Open();
        return db;
    }

    private static void Exec(SqliteConnection db, string sql, string? json = null)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        if (json != null) cmd.Parameters.AddWithValue("$json", json);
        cmd.ExecuteNonQuery();
    }

    private static string PairJson(string id, string name, string root) => JsonSerializer.Serialize(new
    {
        PairId = id, Name = name, LocalRoot = root, DropboxRoot = "/remote", ConnectionId = "connection", Enabled = true, FirstRun = 1,
        IgnoreRules = new[] { "FileExtension:TMP" }, Exclusions = new[] { new { Side = 1, Path = "explicit", Keep = false } },
        Roots = id != "a" ? null : new { LocalRoot = root, DropboxRoot = "/remote", ConnectionId = "connection",
            Local = new { VolumeSerialNumber = ulong.MaxValue, FileId = 2, FileIdHigh = 0 },
            Dropbox = new { AccountId = "account", RootNamespaceId = "namespace", HomeNamespaceId = "home", FolderId = "folder" } }
    });

    private static void Seed(SqliteConnection db, string root)
    {
        Exec(db, """
            PRAGMA user_version=18;
            CREATE TABLE pair(id INTEGER PRIMARY KEY,pair_id TEXT,def_json TEXT,first_repair_done INTEGER);
            CREATE TABLE folder(id INTEGER PRIMARY KEY,path TEXT);
            CREATE TABLE synced_entry(id INTEGER PRIMARY KEY,pair_id INTEGER,folder_id INTEGER,name TEXT,dropbox_key_delta TEXT,dropbox_path_delta TEXT,
              is_folder INTEGER,local_id ANY,local_size INTEGER,local_mtime INTEGER,dropbox_id TEXT,dropbox_hash ANY,keep TEXT) STRICT;
            INSERT INTO folder VALUES(1,'Dir/');
            INSERT INTO synced_entry VALUES(1,1,1,'Leaf',NULL,'DIR/LEAF',0,42,8,9,'remote',X'01AF','["tail",{"Id":"rule","Tail":"","Origin":0,"Endpoint":1,"FixedPath":"fixed"}]'),
              (2,1,1,'Skip','other',NULL,0,'opaque',0,0,'','','[]'),(3,2,1,'First',NULL,NULL,0,0,0,0,'','',NULL),
              (4,2,1,'Broken',NULL,NULL,0,0,NULL,0,'','',NULL);
            """);
        Exec(db, "INSERT INTO pair VALUES(1,'a',$json,1)", PairJson("a", "Pair A", root));
        Exec(db, "INSERT INTO pair VALUES(2,'b',$json,0)", PairJson("b", "Pair B", root));
    }
}
