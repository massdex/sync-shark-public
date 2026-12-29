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
            (SqlKey.Notices, "SEARCH item USING INDEX item_notice_reason (pair_id=? AND ignored=?)"), // No row without a notice.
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
        await RemoteRows(db, p, path);
    }

    private static async Task RemoteRows(Db db, string other, string path)
    {
        var first = new RemoteFacts(false, "item-A", "rev", "hash", 1, 1);
        var second = first with { Id = "item-a" };
        const string p = "lookup";
        await Remote(db, other, "elsewhere", first);
        await db.Pairs.AddAsync(db.Pairs.Find(other)! with { Id = p, Rules = new([], []) }, default);
        await Remote(db, p, "arrival", first);
        await Remote(db, p, "another", second);
        var key = PathNames.Key("arrival");
        Task<IReadOnlyList<ItemRow>> Read(string[] ids, params string[] keys) => db.Observed.RemoteRowsAsync(p, ids, keys, default);
        Check.Require((await Read([first.Id])).Single().Path == "arrival", "Present ID crossed pairs or ignored case");
        Check.Require((await Read([second.Id])).Single().Path == "another", "Case-distinct IDs merged");
        Check.Require((await Read(["unknown-id"])).Count == 0, "Unknown ID found a row");
        Check.Require((await Read([first.Id, first.Id], key, key)).Single().Remote == first, "Duplicate ID and key matches");
        Check.Require((await Read([second.Id], key)).Count == 2, "A requested key was lost beside a different ID");
        await Local(db, p, "arrival", new(false, 1, 1, 1));
        var row = db.Pairs.Find(p, key)!;
        await db.Base.RecordAsync(p, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        await db.Pairs.SaveRulesAsync<int>(p, null, (pair, _, _) => (pair.Rules with { Exclusions = [new("arrival")] }, [new(key, BaseClear.All, false)], 0), default);
        Check.Require((await Read([], key)).Single() is { Base: null, Remote: { } saved } && saved == first && (await Read([first.Id])).Count == 0, "A clean unbased row must answer by key alone");
        await db.Pairs.SaveRulesAsync<int>(p, null, (pair, _, _) => (pair.Rules with { Exclusions = [] }, [new(key, BaseClear.None, true)], 0), default);
        Check.Require((await Read([first.Id])).Single().Key == key, "Making a range due did not expose its ID");
        await db.Base.RecordAsync(p, [new(db.Pairs.Find(p, key)!, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        Check.Require((await Read([first.Id])).Single().Base?.RemoteId == first.Id, "Clean baseline not found");
        var replacement = first with { Id = "replacement" };
        await Remote(db, p, "arrival", replacement);
        foreach (var id in new[] { first.Id, replacement.Id })
            Check.Require((await Read([id])).Single() == db.Pairs.Find(p, key), "Replacement not found with both identities: " + id);
        Check.Require((await Read([first.Id, replacement.Id], key)).Single().Remote == replacement, "Base, replacement and key yielded duplicate rows");
        await Remote(db, p, "arrival", null);
        Check.Require((await Read([first.Id])).Single().Remote == null, "Last synced ID lost after departure");
        await RemotePlans(path, p, first.Id, second.Id);
    }

    private static async Task RemotePlans(string path, string p, string first, string second)
    {
        await using var db = await Db.OpenAsync(path, default);
        using var c = db.Connect();
        var statements = new List<string>();
        await Harness.SqlTrace.TraceOpened(statements.Add, async () =>
        {
            await db.Observed.RemoteRowsAsync(p, [], [], default); // Open the retained connection before counting.
            foreach (var ids in new[] { new[] { first }, new[] { first, second } })
            {
                statements.Clear();
                var rows = await db.Observed.RemoteRowsAsync(p, ids, [], default);
                Check.Require(rows.Count == ids.Length && statements.Count == 1, $"{ids.Length} IDs: {rows.Count} rows, {statements.Count} statements");
                using var command = c.Connection.CreateCommand();
                command.CommandText = statements.Single();
                var plan = Harness.SqlTrace.Plan(command);
                Console.WriteLine($"Remote lookup {ids.Length} IDs: {string.Join(" | ", plan)}");
                foreach (var seek in new[] { "item_remote_id (pair_id=? AND remote_id=?)", "item_remote_replaced (pair_id=? AND remote_id=?)", "item_base_remote_id (pair_id=? AND base_remote_id=?)", "sqlite_autoindex_item_1 (pair_id=? AND key=?)" })
                    Check.Require(plan.Any(step => step.Contains(seek, StringComparison.Ordinal)), "Missing seek: " + seek);
            }
        });
    }
}
