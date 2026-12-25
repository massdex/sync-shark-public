using SyncShark.Core.Store;
using SQLitePCL;

namespace SyncShark.Core.Tests.Store;

/// <summary>Feed deletion membership, atomicity and work on the production store catalog.</summary>
internal static class TombstoneChecks
{
    internal static async Task Run(Db db, PairDef template)
    {
        var o = db.Observed;
        foreach (var side in new[] { Side.Local, Side.Remote })
        {
            var pair = template with { Id = side.ToString() };
            await db.Pairs.AddAsync(pair, default);
            string p = pair.Id;
            var local = new LocalFacts(false, 1, 1, 1);
            var remote = new RemoteFacts(false, "file", "rev", null, 1, 1);
            string[] names = ["A", "A/n/file", "A/keep", "A/keep/inner", "A0", "A-", "AB", "leaf"];
            foreach (var name in names)
            {
                await o.ApplyLocalAsync(p, [new(name, local with { IsFolder = name is "A" or "A/keep" })], null, default);
                await o.ApplyRemoteAsync(p, [new(name, remote with { IsFolder = name is "A" or "A/keep" })], null, default);
            }
            using (var c = db.Connect())
                await db.Base.RecordAsync(p, names.Select(name => c.Find(p, PathNames.Key(name))!)
                    .Select(row => new Recorded(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)).ToArray(), default);
            await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [new("A/keep")] }, default);
            await o.ApplyLocalAsync(template.Id, [new("A/n/file", local)], null, default);
            await o.ApplyRemoteAsync(template.Id, [new("A/n/file", remote)], null, default);
            var pos = new JournalPosition(1, 2);
            Task Page(params string[] paths) => side == Side.Local
                ? o.ApplyLocalAsync(p, paths.Select(x => new LocalSeen(x, null)).ToArray(), pos, default)
                : o.ApplyRemoteAsync(p, paths.Select(x => new RemoteSeen(x, null)).ToArray(), "next", default);
            async Task<bool> CursorAdvanced() => side == Side.Local ? await o.LocalCursorAsync(p, default) == pos : await o.RemoteCursorAsync(p, default) == "next";
            bool Present(string pairId, string name)
            {
                using var c = db.Connect();
                var row = c.Find(pairId, PathNames.Key(name)) ?? throw new InvalidOperationException("Observation row pruned: " + name);
                Check.Require(side == Side.Local ? row.Remote != null : row.Local != null, "Tombstone cleared the other side");
                return side == Side.Local ? row.Local != null : row.Remote != null;
            }
            var cancelled = new CancellationToken(true);
            try
            {
                if (side == Side.Local) await o.ApplyLocalAsync(p, [new("A", null)], pos, cancelled);
                else await o.ApplyRemoteAsync(p, [new("A", null)], "next", cancelled);
                throw new InvalidOperationException("Cancelled page committed");
            }
            catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
            try { await Page("a", "../invalid"); throw new InvalidOperationException("Invalid page committed"); }
            catch (ArgumentException) { }
            Check.Require(Present(p, "A/n/file") && !await CursorAdvanced(), "Rejected page committed observations or cursor");
            for (int replay = 0; replay < 2; replay++)
            {
                await Page("a", "missing", "leaf");
                foreach (var name in names)
                    Check.Require(Present(p, name) == (name is "A/keep/inner" or "A0" or "A-" or "AB"), "Wrong deletion membership: " + name);
                Check.Require(Present(template.Id, "A/n/file") && await CursorAdvanced(), "Tombstone crossed pairs or lost cursor");
            }
            using (var c = db.Connect())
            {
                using var dirty = c.Connection.CreateCommand();
                dirty.CommandText = "SELECT key FROM item WHERE pair_id=$p AND dirty=1 ORDER BY key";
                dirty.Parameters.AddWithValue("$p", p);
                using var reader = dirty.ExecuteReader();
                var keys = new List<string>();
                while (reader.Read()) keys.Add(reader.GetString(0));
                Check.Require(keys.SequenceEqual(new[] { "A", "A/KEEP", "A/N/FILE", "LEAF" }), "Tombstone dirtied rows outside the target"); // The rule root is observed.
            }
            if (side == Side.Local)
            {
                await o.ApplyLocalAsync(p, [new("A", local with { IsFolder = true }), new("A/new", local)], null, default);
                await o.ApplyLocalAsync(p, [new("A", local with { IsFolder = true, FileId = 2 }), new("A/newer", local)], null, default);
                using var c = db.Connect();
                Check.Require(c.Find(p, "A/NEW")?.Local == null && c.Find(p, "A/NEWER")?.Local == local && DueBatch.Read(db, p, long.MaxValue, names.Length + 2, default).Batch.Rows.Any(r => r.Key == "A/NEWER"), "Folder replacement lost the independent later edit");
                await Page("A");
                Check.Require(c.Find(p, "A/NEWER")?.Local == null && Present(p, "A0"), "Folder deletion after replacement crossed its range");
            }
            await Page("");
            Check.Require(!Present(p, "A0") && Present(p, "A/keep/inner") && Present(template.Id, "A/n/file"), "Root deletion crossed scope or pair");
        }
        using var connection = db.Connect();
        ObservedStore.Scope(connection, template.Id);
        foreach (var key in new[] { SqlKey.AbsentLocal, SqlKey.AbsentRemote })
            CheckSeeks(connection, template.Id, key);
    }

    private static void CheckSeeks(StoreConnection c, string pair, SqlKey key)
    {
        using var tx = c.Connection.BeginTransaction();
        c.Transaction = tx;
        using var setup = c.Connection.CreateCommand();
        setup.Transaction = tx;
        setup.Parameters.AddWithValue("$p", pair);
        setup.CommandText = "INSERT INTO item(pair_id,key,path,local_exists,remote_exists) VALUES($p,'TARGET','target',1,1),($p,'TARGET/FILE','target/file',1,1)";
        setup.ExecuteNonQuery();
        using var cmd = c.Cmd(key, ("p", pair), ("k", "TARGET"), ("due", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        ObservedStore.BindUnreadKeys(cmd, key == SqlKey.AbsentLocal ? Side.Local : Side.Remote);
        cmd.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(key);
        using (var plan = cmd.ExecuteReader())
        {
            var steps = new List<string>();
            while (plan.Read()) steps.Add(plan.GetString(3));
            Check.Require(steps.Any(s => s.Contains("pair_id=? AND key=?")) && steps.Any(s => s.Contains("pair_id=? AND key>? AND key<?")), "Missing tombstone point/range seeks: " + string.Join("; ", steps));
        }
        cmd.CommandText = Sql.Get(key);
        cmd.Prepare();
        int Count(int expected)
        {
            var steps = 0;
            raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { steps++; return 0; }, null);
            try { Check.Require(cmd.ExecuteNonQuery() == expected, "Wrong tombstone update count"); }
            finally { raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null); }
            return steps;
        }
        var before = (changed: Count(2), replay: Count(0));
        setup.CommandText = "WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<1000) INSERT INTO item(pair_id,key,path) SELECT $p,'UNRELATED'||i,'unrelated'||i FROM n";
        setup.ExecuteNonQuery();
        setup.CommandText = "UPDATE item SET local_exists=1,remote_exists=1 WHERE pair_id=$p AND key IN ('TARGET','TARGET/FILE')";
        setup.ExecuteNonQuery();
        var after = (changed: Count(2), replay: Count(0));
        Check.Require(before == after, $"{key} VM work grew with unrelated rows: {before} -> {after}");
        Console.WriteLine($"{key}: point and range seeks; VM steps (changed, replay) {before} -> {after} after adding 1000 unrelated rows");
        tx.Rollback();
        c.Transaction = null;
    }
}
