using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>counted work: range statements at two pair sizes with a fixed-size folder and several pending ranges.
/// Counts operations and plans, not time; unrelated rows touched must be zero at both sizes.</summary>
internal static class RangeCostChecks
{
    private const int Folder = 200;

    public static async Task Run()
    {
        var a = await Measure(10_000);
        var b = await Measure(100_000);
        Console.WriteLine($"RangeCost 10k: {a}");
        Console.WriteLine($"RangeCost 100k: {b}");
        Check.Require(a.Unrelated == 0 && b.Unrelated == 0, "A range statement touched a row outside its range");
        Check.Require(a.Statements == b.Statements && a.Changes == b.Changes, "Range work grew with rows outside the range");
        Check.Require(a.Seeks && b.Seeks, "A range statement did not seek the (pair_id, key) primary key");
    }

    private sealed record Cost(int Statements, int Changes, long Unrelated, bool Seeks);

    private static async Task<Cost> Measure(int population)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "cost.db"), default);
            FirstSyncRange[] ranges = [new("Work", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, DateTimeOffset.UnixEpoch), new("Work/Inner", FirstRunPolicy.LocalWins, OneSidePolicy.KeepEverything), new("Elsewhere", FirstRunPolicy.NewestWins, OneSidePolicy.CopyOnly)];
            await db.Pairs.AddAsync(new("p", "Pair A", true, temp.FullName, "", "dropbox", "account", new([], [], FirstSyncs: ranges), null, null), default);
            using var c = db.Connect();
            using (var cmd = c.Connection.CreateCommand())
            {
                cmd.CommandText = """
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $size)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,remote_exists,remote_size,base_exists,dirty) SELECT 'p','CLEAN/'||i,'clean/'||i,1,10,1,10,1,0 FROM n;
                    WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i < $folder)
                    INSERT INTO item(pair_id,key,path,local_exists,local_size,remote_exists,remote_size,base_exists,dirty) SELECT 'p','WORK/'||i,'Work/'||i,1,10,1,10,1,i%2 FROM n;
                    CREATE TABLE unrelated(k TEXT);
                    CREATE TRIGGER outside AFTER UPDATE ON item WHEN old.key LIKE 'CLEAN/%' BEGIN INSERT INTO unrelated VALUES(old.key); END;
                    """;
                cmd.Parameters.AddWithValue("$size", population); cmd.Parameters.AddWithValue("$folder", Folder); cmd.ExecuteNonQuery();
            }
            ObservedStore.Scope(c, "p");
            var key = PathNames.Key("Work");
            bool seeks = true;
            foreach (var sql in new[] { SqlKey.MarkDue, SqlKey.ClearBase, SqlKey.RangeDirty, SqlKey.FolderCounts, SqlKey.RemovalTargets })
            {
                using var plan = c.Connection.CreateCommand(); plan.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(sql);
                foreach (var name in new[] { "$p", "$k", "$all", "$due", "$side" }) if (plan.CommandText.Contains(name, StringComparison.Ordinal)) plan.Parameters.AddWithValue(name, name == "$p" ? "p" : name == "$k" ? key : 0);
                using var rows = plan.ExecuteReader(); var text = "";
                while (rows.Read()) text += rows.GetString(3) + ";";
                seeks &= text.Contains("sqlite_autoindex_item_1 (pair_id=? AND key>? AND key<?)", StringComparison.Ordinal);
                Console.WriteLine($"RangeCost {population} {sql}: {text}");
            }
            var trace = Harness.SqlTrace.Attach(c.Connection);
            try
            {
                c.DueAt = 0;
                BaseStore.ClearBase(c, "p", key, false);
                c.Exec(SqlKey.MarkDue, ("p", "p"), ("k", key));
                c.Scalar(SqlKey.RangeDirty, ("p", "p"), ("k", key));
                _ = db.Pairs.Counts("p", key, Side.Local);
                using var check = c.Connection.CreateCommand(); check.CommandText = "SELECT count(*) FROM unrelated";
                return new(trace.Statements, trace.TotalChanges, (long)check.ExecuteScalar()!, seeks);
            }
            finally { trace.Detach(); c.DueAt = null; }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }
}
