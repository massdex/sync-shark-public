using SQLitePCL;

namespace SyncShark.Core.Tests.Store;

/// <summary>A left-out item, or a folder above it, gets a new name in Dropbox: it stays left out there, whatever the row of the new name held
/// before and whichever page or scan brings it, and the work to find that row does not grow with the pair.</summary>
internal static class LeftOutRenameChecks
{
    private const string A = "A", B = "B", Aside = "Aside";

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "renames.db"), default);
            int pairs = 0;
            async Task Follows(string what, string[] synced, string[] unsynced, string[] leftOut, string[] expected, Func<string, Task> rename, params RemoteSeen[] held)
            {
                var p = "p" + pairs++;
                await db.Pairs.AddAsync(new(p, "Pair A", temp.FullName, "", "dropbox", "account", new([], []), null, null), default);
                await Pages(db, p, [.. synced.Concat(unsynced).Select(name => At(name, name))]);
                foreach (var name in synced) await Settle(db, p, name);
                await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [.. leftOut.Select(name => new Exclusion(name))] }, default);
                await rename(p);
                var rules = db.Pairs.Find(p)!.Rules.Exclusions.Select(e => e.Path).ToArray();
                Check.Require(rules.Order().SequenceEqual(expected.Order()), $"{what}: just {string.Join(", ", expected)} must be left out, but it is {string.Join(", ", rules)}");
                // Where the same names stay left out, only what they hold now tells that the change was seen.
                foreach (var seen in held)
                    Check.Require(db.Pairs.Find(p, PathNames.Key(seen.Path))?.Remote?.Id == seen.Facts!.Id, $"{what}: {seen.Path} is not recorded with what Dropbox has there now");
            }

            foreach (var both in new[] { true, false })
            {
                string[] synced = both ? [A, B] : [B], unsynced = both ? [] : [A];
                var kind = both ? "synced before" : "never synced";
                Task Case(string what, Func<string, Task> rename) => Follows($"{what}, {kind}", synced, unsynced, [A], [B], rename);
                await Case("One page, a synced item had the name", p => Pages(db, p, [Gone(A), Gone(B), At(B, A)]));
                await Case("The new name comes before the old one is taken", p => Pages(db, p, [At(B, A)], [At(A, B)]));
                await Case("The new name comes before the old one goes", p => Pages(db, p, [At(B, A)], [Gone(A)]));
                await Case("Three names go round", p => Pages(db, p, [At(B, A)], [At(Aside, B)], [At(A, "C")]));
                await Case("A scan", p => Scan(db, p, null, At(B, A), At(A, B)));
            }
            await Follows("The new name comes a page later", [A, B], [], [A], [B], p => Pages(db, p, [Gone(A), Gone(B)], [At(B, A)]));
            await Follows("Only a scan finds the new name after the departure", [A], [], [A], [B], async p =>
            {
                await Pages(db, p, [Gone(A)]);
                await Scan(db, p, null, At(B, A));
            });
            await Follows("A name nothing had", [A], [], [A], [B], p => Pages(db, p, [At(B, A)], [Gone(A)]));
            await Follows("Both names are left out", [A, B], [], [A, B], [A, B], p => Pages(db, p, [At(B, A), At(A, B)]), At(B, A), At(A, B));
            await Follows("A folder above it", ["Top", "Other"], ["Top/Out"], ["Top/Out"], ["Other/Out"], p => Pages(db, p, [At("Other", "Top")], [At("Top", "Other")]));
            foreach (var synced in new[] { true, false })
            {
                string[] before = synced ? ["Top", "Top/Out"] : ["Top"], unsynced = synced ? [] : ["Top/Out"];
                RemoteSeen[] now = [At("Other", "Top"), At("Top", "New"), At("Top/Out", "Top/Out")];
                Task Back(string what, Func<string, Task> rename) => Follows($"{what}, {(synced ? "synced before" : "never synced")}", before, unsynced, ["Top/Out"], ["Top/Out"], rename, now);
                await Back("It was moved back into a new folder", p => Pages(db, p, [Gone("Top"), .. now]));
                await Back("A scan finds that it was moved back", p => Scan(db, p, null, now));
            }
            // A scan does not look into what is left out, so what is left out in there goes along with the outer folder, or stays with it.
            await Follows("A scan, one left-out item in another", [A], [A + "/Own"], [A, A + "/Own"], [B, B + "/Own", A + "/Own"], p => Scan(db, p, null, At(B, A)));
            await Follows("A scan, one left-out item in another that was moved back", ["Top"], ["Top/Out", "Top/Out/Own"], ["Top/Out", "Top/Out/Own"], ["Top/Out", "Top/Out/Own"],
                p => Scan(db, p, null, At("Other", "Top"), At("Top", "New"), At("Top/Out", "Top/Out")), At("Other", "Top"), At("Top", "New"), At("Top/Out", "Top/Out"));
            // A scan of the folder it went to finds it there and it settles, before the feed says that the old name is gone.
            await Follows("The new name has settled", ["Other"], [A], [A], ["Other/A"], async p =>
            {
                await Scan(db, p, "Other", At("Other", "Other"), At("Other/A", A));
                await Settle(db, p, "Other/A");
                await Pages(db, p, [Gone(A), At("Other/A", A)]);
            });
            await Cost(Path.Combine(temp.FullName, "cost.db"), temp.FullName);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }

    private static RemoteSeen At(string path, string item) => new(path, new(true, "id " + item, null, null, 0, 0));
    private static RemoteSeen Gone(string path) => new(path, null);

    private static async Task Pages(Db db, string p, params RemoteSeen[][] pages)
    {
        foreach (var page in pages) await db.Observed.ApplyRemoteAsync(p, page, null, default);
    }

    private static async Task Scan(Db db, string p, string? range, params RemoteSeen[] found)
    {
        await using var session = await db.Observed.OpenRepairAsync(p, false, range == null ? null : PathNames.Key(range), default);
        await session.AddRemoteAsync(found, default);
        await session.MergeAsync(false, true, default);
    }

    private static async Task Settle(Db db, string p, string path)
    {
        var row = db.Pairs.Find(p, PathNames.Key(path))!;
        await db.Base.RecordAsync(p, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
    }

    // SQLite steps of the search beside the two that changed their names: 1,000 and 2,000 each of settled rows, changed rows that wait, new names, and
    // names that hold another item now.
    private static async Task Cost(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("c", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        await Pages(db, "c", [At(A, A), At(B, B)]);
        foreach (var name in new[] { A, B }) await Settle(db, "c", name);
        await Pages(db, "c", [At(B, A), At(A, B)]);
        using var c = db.Connect();
        ObservedStore.Scope(c, "c");
        int Steps(int from)
        {
            using (var rows = c.Connection.CreateCommand())
            {
                rows.CommandText = "WITH RECURSIVE n(i) AS (VALUES($from) UNION ALL SELECT i+1 FROM n WHERE i<$from+999) INSERT INTO item(pair_id,key,path,remote_name,remote_exists,remote_id,base_exists,base_remote_id,dirty) SELECT 'c',upper(kind)||i,kind||i,kind||i,1,kind||' now '||i,based,iif(based,kind||iif(moved,' before ',' now ')||i,NULL),due FROM n,(SELECT 'row' AS kind,1 AS based,0 AS moved,0 AS due UNION ALL SELECT 'waits',1,0,1 UNION ALL SELECT 'new',0,0,1 UNION ALL SELECT 'other',1,1,1)";
                rows.Parameters.AddWithValue("$from", from); rows.ExecuteNonQuery();
            }
            using var search = c.Cmd(SqlKey.RemoteRenameDestination, ("p", "c"), ("id", "id " + A), ("folder", true), ("k", PathNames.Key(A)));
            var steps = 0;
            raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { steps++; return 0; }, null);
            try { using var found = search.ExecuteReader(); Check.Require(found.Read() && found.GetString(0) == B && !found.Read(), "The search did not find just the new name"); }
            finally { raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null); }
            return steps;
        }
        var (small, large) = (Steps(1), Steps(1001));
        Console.WriteLine($"Search for the new name in Dropbox: SQLite steps 1,000 rows of each kind={small} 2,000 rows={large}");
        Check.Require(small > 0 && small == large, $"The search for a new name grew with the pair: {small} -> {large}");
    }
}
