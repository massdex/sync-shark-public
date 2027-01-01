using SQLitePCL;

namespace SyncShark.Core.Tests.Store;

/// <summary>Counted work of folder-range statements: SQLite VM steps at two pair sizes, with many sibling keys that sort between a folder and
/// its children, as many new files in Dropbox that belong to none of its items, a fixed-size folder, nested pending ranges and one failing row
/// late in key order. Every statement finds rows to work on, and its work must not grow with the pair.</summary>
internal static class RangeCostChecks
{
    private const int Folder = 200;
    private static readonly SqlKey[] Statements = [SqlKey.MarkDue, SqlKey.LeaveAside, SqlKey.ClearBase, SqlKey.RangeDirty, SqlKey.FolderCounts, SqlKey.RangeWaits, SqlKey.RemovalTargets, SqlKey.Subtree, SqlKey.ClearNames, SqlKey.MarkMissed, SqlKey.ScannedChanged, SqlKey.ScannedBase, SqlKey.MovedInDropbox, SqlKey.RefusedNameGone];

    public static async Task Run()
    {
        var small = await Measure(10_000);
        var large = await Measure(100_000);
        foreach (var key in Statements)
        {
            Console.WriteLine($"RangeCost {key}: VM steps 10k={small.Steps[key]} 100k={large.Steps[key]}, found {small.Found[key]}");
            Check.Require(small.Steps[key] > 0 && small.Found[key] > 0 && small.Found[key] == large.Found[key], $"{key} was not counted or found no work: {small.Steps[key]} steps, found {small.Found[key]} and {large.Found[key]}");
            Check.Require(small.Steps[key] == large.Steps[key], $"{key} work grew with rows outside the folder: {small.Steps[key]} -> {large.Steps[key]}");
        }
        // A file that one side alone has, one found different on both sides, one found the same, one moved in Dropbox, and one whose refused new name is gone, with the folder above it.
        foreach (var (key, found) in new[] { (SqlKey.LeaveAside, Folder), (SqlKey.MarkMissed, Folder + Folder + 1), (SqlKey.ScannedChanged, Folder + 1), (SqlKey.ScannedBase, Folder), (SqlKey.MovedInDropbox, Folder), (SqlKey.RefusedNameGone, Folder / 2 + 1) })
            Check.Require(small.Found[key] == found, $"{key} found {small.Found[key]} rows instead of {found}");
        Console.WriteLine($"RangeCost whole-pair settle with one failing tail row: VM steps 10k={small.Settle} 100k={large.Settle}");
        Check.Require(small.Settle > 0 && small.Settle == large.Settle, $"Settle work grew with clean rows: {small.Settle} -> {large.Settle}");
        Check.Require(small.Unrelated == 0 && large.Unrelated == 0, "A range statement changed a row outside its range");
    }

    private sealed record Cost(Dictionary<SqlKey, long> Steps, Dictionary<SqlKey, long> Found, long Settle, long Unrelated);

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
                    INSERT INTO first_sync_deleted SELECT 'p',key FROM item WHERE key='WORK' OR key LIKE 'WORK/%';
                    -- In the folder: files that the scan found the same on both sides, and files whose new place in Dropbox is outside it.
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,local_name,remote_name,local_exists,local_size,local_mtime,remote_exists,remote_size,remote_modified,dirty,next_try) SELECT 'p','WORK/SAME'||i,'Work/same'||i,'same'||i,'same'||i,1,10,$epoch,1,10,0,1,9223372036854775807-1 FROM n;
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,base_exists,base_remote_id,dirty,next_try) SELECT 'p','WORK/MOVED'||i,'Work/moved'||i,1,10,1,'moved'||i,1,9223372036854775807-1 FROM n;
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,remote_exists,remote_size,remote_id,dirty,next_try) SELECT 'p','ARRIVED/'||i,'Arrived/'||i,1,10,'moved'||i,1,9223372036854775807-1 FROM n;
                    -- In the folder: files that only Dropbox has, without a record.
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,remote_exists,remote_size,dirty,next_try) SELECT 'p','WORK/ALONE'||i,'Work/alone'||i,1,10,1,9223372036854775807-1 FROM n;
                    -- Files whose new name in Dropbox was refused; every second one still has that name there.
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,base_exists,base_remote_id,dirty,last_error,next_try) SELECT 'p','REFUSED/'||i,'Refused/'||i,1,10,1,'refused'||i,1,$reason||char(9)||'Named/'||i,9223372036854775807-1 FROM n;
                    INSERT INTO item(pair_id,key,path,local_exists,local_is_folder,base_exists,base_is_folder,dirty,next_try) VALUES('p','REFUSED','Refused',1,1,1,1,1,9223372036854775807-1);
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,remote_exists,remote_size,remote_id,dirty,next_try) SELECT 'p','NAMED/'||i,'Named/'||i,1,10,'refused'||i,1,9223372036854775807-1 FROM n WHERE i%2=0;
                    -- New in Dropbox under IDs that no item had before: whoever looks for the new place of an item must not read them all.
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $size)
                    INSERT INTO item(pair_id,key,path,remote_exists,remote_size,remote_id,dirty,next_try) SELECT 'p','YEARS/'||i,'Years/'||i,1,10,'new'||i,1,9223372036854775807-1 FROM n;
                    CREATE TABLE unrelated(k TEXT);
                    CREATE TRIGGER outside AFTER UPDATE ON item WHEN old.key LIKE 'WORK %' BEGIN INSERT INTO unrelated VALUES(old.key); END;
                    CREATE TRIGGER names AFTER DELETE ON first_sync_deleted WHEN old.key LIKE 'WORK %' BEGIN INSERT INTO unrelated VALUES(old.key); END;
                    """;
                cmd.Parameters.AddWithValue("$size", population); cmd.Parameters.AddWithValue("$folder", Folder);
                cmd.Parameters.AddWithValue("$epoch", DateTimeOffset.UnixEpoch.Ticks); cmd.Parameters.AddWithValue("$reason", nameof(TextKey.FailNameForbidden)); cmd.ExecuteNonQuery();
            }
            ObservedStore.Scope(c, "p");
            c.DueAt = 0;
            BaseStore.ScannedBase(c, "p", PathNames.Key("Absent"), first: false); // Adds its function to the connection; nothing is there to change.
            (long Steps, long Found) Count(SqlKey sql, string key)
            {
                using var cmd = c.Cmd(sql, ("p", "p"), ("k", key), ("all", false), ("skipped", true), ("side", 0), ("after", ""), ("reason", nameof(TextKey.FailNameForbidden)));
                long steps = 0, found = 0;
                raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { steps++; return 0; }, null);
                try
                {
                    using var rows = cmd.ExecuteReader();
                    while (rows.Read()) found += rows.GetValue(0) is long answer ? answer : 1; // A count or an answer, or a row that begins with its key.
                    found = Math.Max(found, rows.RecordsAffected);
                }
                finally { raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null); }
                return (steps, found);
            }
            var work = PathNames.Key("Work");
            using var plain = c.Connection.CreateCommand();
            object? Sql(string text) { plain.CommandText = text; return plain.ExecuteScalar(); }
            Dictionary<SqlKey, long> steps = [], found = []; long unrelated = 0;
            foreach (var key in Statements)
            {
                Sql("SAVEPOINT one");
                (steps[key], found[key]) = Count(key, work);
                unrelated += (long)Sql("SELECT count(*) FROM unrelated")!;
                // Each statement meets the folder as it became due, not what the statement before it left.
                if (key != SqlKey.MarkDue) Sql("ROLLBACK TO one");
                Sql("RELEASE one");
            }
            var settle = Count(SqlKey.RangeDirty, "").Steps;
            c.DueAt = null;
            return new(steps, found, settle, unrelated);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }
}
