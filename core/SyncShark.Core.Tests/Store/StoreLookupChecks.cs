using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>Which state a lookup reads, and the index it seeks.</summary>
internal static class StoreLookupChecks
{
    // A preview reads one committed state: a row committed after its first Load is not seen through a later key.
    internal static async Task PreviewSnapshot(Db db, string p)
    {
        await db.Observed.ApplyLocalAsync(p, [new("snap-a.txt", new LocalFacts(false, 9041, 1, 1))], null, default);
        var late = db.Pairs.Lookup(p, (find, _, load) =>
        {
            load([PathNames.Key("snap-a.txt")]);
            db.Observed.ApplyLocalAsync(p, [new("snap-b.txt", new LocalFacts(false, 9042, 1, 1))], null, default).GetAwaiter().GetResult();
            return find(PathNames.Key("snap-b.txt"));
        });
        Check.Require(late == null && db.Pairs.Find(p, PathNames.Key("snap-b.txt")) != null, "A preview read a row committed after its snapshot began");
    }

    // Arrival probes must seek by identity, not scan all due rows for every departure. The next try and the question whether another item has one
    // each seek the due rows by time.
    internal static void LookupPlans(Db db, string p)
    {
        using var c = db.Connect();
        ObservedStore.Scope(c, p);
        c.Exec(SqlKey.CreateTemp);
        c.DueAt = 0;
        BaseStore.ScannedBase(c, p, PathNames.Key("Absent"), first: false); // Adds its function to the connection; nothing is there to change.
        foreach (var (key, lookup) in new[] { (SqlKey.MissingLocal, "SEARCH u USING INDEX local_key (key=?)"), (SqlKey.MissingRemote, "SEARCH u USING INDEX remote_key (key=?)"),
            (SqlKey.DueLocalArrival, "SEARCH item USING INDEX item_local_id (pair_id=? AND local_file_id=?)"),
            (SqlKey.DueRemoteArrival, "SEARCH item USING INDEX item_remote_id (pair_id=? AND remote_id=?)"),
            (SqlKey.Due, "SEARCH u USING INDEX item_local_id (pair_id=? AND local_file_id=?)"),
            (SqlKey.NextDue, "SEARCH item USING INDEX item_due (pair_id=? AND next_try>?)"),
            (SqlKey.NextDue, "SEARCH o USING COVERING INDEX item_due (pair_id=? AND next_try>? AND next_try<?)"),
            (SqlKey.ScannedChanged, "SEARCH g USING INDEX sqlite_autoindex_item_1 (pair_id=? AND key=?)"),
            (SqlKey.ScannedBase, "SEARCH g USING INDEX sqlite_autoindex_item_1 (pair_id=? AND key=?)"),
            (SqlKey.RetireIgnoredFailures, "SEARCH u USING INDEX sqlite_autoindex_item_1 (pair_id=? AND key=?)") })
        {
            using var plan = c.Connection.CreateCommand();
            plan.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(key);
            foreach (var name in System.Text.RegularExpressions.Regex.Matches(plan.CommandText, @"\$\w+").Select(m => m.Value).Distinct()) plan.Parameters.AddWithValue(name, DBNull.Value);
            using var steps = plan.ExecuteReader();
            var detail = new List<string>();
            while (steps.Read()) detail.Add(steps.GetString(steps.GetOrdinal("detail")));
            Check.Require(detail.Contains(lookup), $"{key} did not use {lookup}: {string.Join(" | ", detail)}");
        }
    }

    // The file-ID lookup keeps its connection between calls and still sees later commits.
    internal static async Task PathsById(Db db, string p, string path)
    {
        long[] ids = [12345];
        Check.Require(!(await db.Observed.PathsByLocalIdAsync(p, ids, default)).Any(), "Expected an unknown file ID");
        Check.Require(File.Exists(path + "-wal"), "File-ID lookup closed the last WAL connection");
        await Local(db, p, "later", new(false, ids[0], 1, 1));
        Check.Require((await db.Observed.PathsByLocalIdAsync(p, ids, default))[ids[0]].Single() == "later", "File-ID lookup missed a later commit");
    }
}
