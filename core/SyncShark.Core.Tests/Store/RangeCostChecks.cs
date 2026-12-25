using SQLitePCL;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>Counted work of folder-range statements: SQLite VM steps at two pair sizes, with many sibling keys that sort between a folder and
/// its children, a fixed-size folder, nested pending ranges and one failing row late in key order. Work must not grow with the pair.</summary>
internal static class RangeCostChecks
{
    private const int Folder = 200;
    private static readonly SqlKey[] Statements = [SqlKey.MarkDue, SqlKey.ClearBase, SqlKey.RangeDirty, SqlKey.FolderCounts, SqlKey.RangeWaits, SqlKey.RemovalTargets, SqlKey.Subtree, SqlKey.ClearNames, SqlKey.ScannedChanged, SqlKey.ScannedBase, SqlKey.MovedInDropbox, SqlKey.RefusedNameGone];

    public static async Task Run()
    {
        var small = await Measure(10_000);
        var large = await Measure(100_000);
        foreach (var key in Statements)
        {
            Console.WriteLine($"RangeCost {key}: VM steps 10k={small.Steps[key]} 100k={large.Steps[key]}");
            Check.Require(small.Steps[key] == large.Steps[key], $"{key} work grew with rows outside the folder: {small.Steps[key]} -> {large.Steps[key]}");
        }
        Console.WriteLine($"RangeCost whole-pair settle with one failing tail row: VM steps 10k={small.Settle} 100k={large.Settle}");
        Check.Require(small.Settle == large.Settle, $"Settle work grew with clean rows: {small.Settle} -> {large.Settle}");
        Check.Require(small.Unrelated == 0 && large.Unrelated == 0, "A range statement changed a row outside its range");
    }

    private sealed record Cost(Dictionary<SqlKey, int> Steps, int Settle, long Unrelated);

    private static async Task<Cost> Measure(int population)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "cost.db"), default);
            FirstSyncRange[] ranges = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Scanned: true), new("Work", FirstRunPolicy.LocalWins, OneSidePolicy.KeepEverything, DateTimeOffset.UnixEpoch, true)];
            await db.Pairs.AddAsync(new("p", "Pair A", temp.FullName, "", "dropbox", "account", new([], [], FirstSyncs: ranges), null, null), default);
            using var c = db.Connect();
            using (var cmd = c.Connection.CreateCommand())
            {
                // 'WORK 000001' rows sort between 'WORK' and 'WORK/…', are dirty with staged deleted names, and half are unread; 'ZZZ' is a failing row late in key order.
                cmd.CommandText = """
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $size)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,remote_exists,remote_size,base_exists,dirty,next_try) SELECT 'p','WORK '||printf('%06d',i),'Work '||i,1,CASE WHEN i%2=0 THEN -1 ELSE 10 END,1,10,1,1,9223372036854775807-1 FROM n;
                    CREATE TABLE first_sync_deleted(pair_id TEXT NOT NULL,key TEXT NOT NULL,PRIMARY KEY(pair_id,key)) WITHOUT ROWID;
                    INSERT INTO first_sync_deleted SELECT 'p',key FROM item WHERE key LIKE 'WORK %';
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,remote_exists,remote_size,base_exists,dirty,next_try) SELECT 'p','WORK/'||i,'Work/'||i,1,10,1,10,1,i%2,9223372036854775807-1 FROM n;
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,remote_exists,remote_size,base_exists,dirty,last_error,next_try) VALUES('p','WORK','Work',1,0,1,0,1,0,NULL,0),('p','ZZZ','zzz',1,10,0,0,0,1,'FailLocalInUse',9223372036854775807-1);
                    UPDATE item SET local_mtime=0,remote_modified=0;
                    CREATE TABLE unrelated(k TEXT);
                    CREATE TRIGGER outside AFTER UPDATE ON item WHEN old.key LIKE 'WORK %' BEGIN INSERT INTO unrelated VALUES(old.key); END;
                    CREATE TRIGGER names AFTER DELETE ON first_sync_deleted WHEN old.key LIKE 'WORK %' BEGIN INSERT INTO unrelated VALUES(old.key); END;
                    """;
                cmd.Parameters.AddWithValue("$size", population); cmd.Parameters.AddWithValue("$folder", Folder); cmd.ExecuteNonQuery();
            }
            ObservedStore.Scope(c, "p");
            c.DueAt = 0;
            BaseStore.ScannedBase(c, "p", PathNames.Key("Work"), first: false); // Adds its function to the connection; every row here has a base.
            int Steps(SqlKey sql, string key)
            {
                using var cmd = c.Cmd(sql, ("p", "p"), ("k", key), ("all", false), ("side", 0), ("after", ""), ("reason", nameof(TextKey.FailNameForbidden)));
                var steps = 0;
                raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { steps++; return 0; }, null);
                try { using var rows = cmd.ExecuteReader(); while (rows.Read()) { } }
                finally { raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null); }
                return steps;
            }
            var work = PathNames.Key("Work");
            var steps = Statements.ToDictionary(k => k, k => Steps(k, work));
            var settle = Steps(SqlKey.RangeDirty, "");
            using var check = c.Connection.CreateCommand(); check.CommandText = "SELECT count(*) FROM unrelated";
            c.DueAt = null;
            return new(steps, settle, (long)check.ExecuteScalar()!);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }
}
