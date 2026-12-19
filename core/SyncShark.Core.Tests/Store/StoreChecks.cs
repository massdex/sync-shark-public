using System.Security.Cryptography;
using SQLitePCL;
using SyncShark.Core.Store;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Store;
internal static class StoreChecks
{
    public static async Task Run()
    {
        using var schema = typeof(Db).Assembly.GetManifestResourceStream(Db.SchemaResource)!;
        Check.Require(Convert.ToHexString(SHA256.HashData(schema)).Equals(SchemaPin.Sha256, StringComparison.OrdinalIgnoreCase), "Embedded schema differs");
        var temp = Directory.CreateTempSubdirectory();
        var path = Path.Combine(temp.FullName, "store.db");
        try
        {
            await using (var db = await Db.OpenAsync(path, default))
            {
                var pair = new PairDef("pair", "Pair", temp.FullName, "", "dropbox", "account", new([new("excluded")], []), null, null);
                await db.Pairs.AddAsync(pair, default);
                var other = pair with { Id = "second" };
                await db.Pairs.AddAsync(other, default);
                using (var c = db.Connect()) {
                    using var cmd = c.Connection.CreateCommand();
                    cmd.CommandText = "CREATE TRIGGER reject_pause BEFORE UPDATE OF state_json ON pair WHEN OLD.id='second' BEGIN SELECT RAISE(ABORT,'save failed'); END";
                    cmd.ExecuteNonQuery();
                    try { await db.Pairs.SetPausedAsync([pair.Id,other.Id],true,default); throw new InvalidOperationException("Expected save failure"); }
                    catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
                    Check.Require((await db.Pairs.ListAsync(default)).All(p => !p.Rules.Paused),"Pause all left a partial update");
                    cmd.CommandText = "DROP TRIGGER reject_pause"; cmd.ExecuteNonQuery();
                }
                await db.Pairs.SetPausedAsync([pair.Id,other.Id],true,default);
                Check.Require((await db.Pairs.ListAsync(default)).All(p => p.Rules.Paused),"Pause all missed a pair");
                await db.Pairs.SetPausedAsync([pair.Id,other.Id],false,default);
                Check.Require((await db.Pairs.ListAsync(default)).All(p => !p.Rules.Paused),"Resume all missed a pair");
                await db.Pairs.RemoveAsync(other.Id,default);
                await RetryAmongFresh(db, pair);
                await Observations(db, pair);
                await RemotePageWithReservedName(db, pair.Id);
                await Repair(db, pair.Id);
                await RangeEvidence(db, pair);
                await PreparedIgnores(db, pair);
                await Recording(db, pair.Id);
                await EarlyEcho(db, pair.Id);
                await PreviewSnapshot(db, pair.Id);
                LookupPlans(db, pair.Id);
                await MoveRules(db, pair.Id);
                await FolderReplacement(db, pair.Id);
                await TombstoneChecks.Run(db, pair);
                var remoteFolder=new RemoteFacts(true,"folder",null,null,0,0); var file=new RemoteFacts(false,"leaf","r1","h",2,3);var local=new LocalFacts(false,83,2,3);
                await Remote(db,pair.Id,"swap",remoteFolder);await Local(db,pair.Id,"swap/child",local);await Remote(db,pair.Id,"swap/child",file);await Remote(db,pair.Id,"swap-extra",file);
                var child=(await Row(db,pair.Id,"swap/child"))!;await db.Base.RecordAsync(pair.Id,[new(child,RecordKind.Synced,local,file,null,null,0)],default);var prior=(await Row(db,pair.Id,"swap/child"))!;
                await Remote(db,pair.Id,"swap",file);
                var after=(await Row(db,pair.Id,"swap/child"))!;Check.Require(after.Remote==null && after.Local==prior.Local && after.Base==prior.Base && (await Row(db,pair.Id,"swap"))?.Remote==file && (await Row(db,pair.Id,"swap-extra"))?.Remote==file,"Single file entry must clear only old remote descendants");
                long[] ids = [12345];
                Check.Require(!(await db.Observed.PathsByLocalIdAsync(pair.Id, ids, default)).Any(), "Expected an unknown file ID");
                Check.Require(File.Exists(path + "-wal"), "File-ID lookup closed the last WAL connection");
                await Local(db, pair.Id, "later", new(false, ids[0], 1, 1));
                Check.Require((await db.Observed.PathsByLocalIdAsync(pair.Id, ids, default))[ids[0]].Single() == "later", "File-ID lookup missed a later commit");
            }
            await CloudStore(temp.FullName);
            await FolderMoveStatements(temp.FullName);
            Check.Require(!File.Exists(path + "-wal") && !File.Exists(path + "-shm"), "Store disposal left WAL sidecars open");
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static async Task CloudStore(string root)
    {
        var path = Path.Combine(root, "cloud.db");
        var pair = new PairDef("cloud", "Cloud", root, "", "dropbox", "account", new([], [], FirstSyncs: [new FirstSyncRange("",FirstRunPolicy.NewestWins,OneSidePolicy.RespectDeletes,Scanned:true)]), null, null);
        var p = pair.Id;
        var resident = new LocalFacts(false, 11, 20, 30);
        var pointer = resident with { Cloud = FileAttributes.ReparsePoint | FileAttributes.Offline };
        var remote = new RemoteFacts(false, "file", "rev", "hash", 20, 1);
        await using (var fresh = await Db.OpenAsync(path, default))
        {
            await fresh.Pairs.AddAsync(pair, default);
            await Local(fresh, p, "file", pointer);
            Check.Require((await Row(fresh, p, "file"))?.Local == pointer, "Fresh store lost cloud attributes");
            using var c = fresh.Connect();
            using var cmd = c.Connection.CreateCommand();
            cmd.CommandText = "DROP INDEX item_online_only";
            cmd.ExecuteNonQuery();
        }
        await using (var existing = await Db.OpenAsync(path, default))
        {
            using var c = existing.Connect();
            using var cmd = c.Cmd(SqlKey.OnlineOnlyList, ("p", p),("after",""));
            cmd.CommandText = "EXPLAIN QUERY PLAN " + cmd.CommandText;
            using (var plan = cmd.ExecuteReader())
                Check.Require(plan.Read() && plan.GetString(3).Contains("SEARCH item USING INDEX item_online_only (pair_id=? AND key>?)", StringComparison.Ordinal) && !plan.Read(),
                    "Online-only list must seek the candidate index in key order on an upgraded store");
            cmd.Parameters.Clear();
            cmd.CommandText = SettingsFileChecks.Version4("Cloud", root, "") + "DROP INDEX item_online_only; ALTER TABLE item DROP COLUMN local_cloud; DROP INDEX item_due; DROP INDEX item_remote_id; ALTER TABLE pair ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)); ALTER TABLE pair ADD COLUMN first_sync_policy TEXT NOT NULL DEFAULT 'NewestWins'; ALTER TABLE pair ADD COLUMN first_sync_done INTEGER NOT NULL DEFAULT 1 CHECK (first_sync_done IN (0, 1)); PRAGMA user_version=1";
            cmd.ExecuteNonQuery();
        }
        await using var db = await Db.OpenAsync(path, default);
        LookupPlans(db, p);
        var original = (await Row(db, p, "file"))!;
        Check.Require(original.Local == resident, "Upgrade changed existing PC facts");
        var o = db.Observed;
        await o.ApplyLocalAsync(p, [new("file", pointer)], new(1, 2), default);
        await o.ApplyRemoteAsync(p, [], "remote-page", default);
        await o.ForgetLocalCursorAsync(p, default);
        Check.Require(await o.LocalCursorAsync(p, default) == null && await o.RemoteCursorAsync(p, default) == "remote-page", "Forgot the wrong cursor");
        await db.Base.RecordAsync(p, [new(original, RecordKind.Synced, resident, remote, null, null, 0)], default);
        var current = (await Row(db, p, "file"))!;
        Check.Require(current.Local == pointer && await o.NextDueAsync(p, default) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "Stale receipt overwrote a cloud-only change");
        var pushed = resident with { Cloud = LocalFacts.Unpinned };
        await db.Base.RecordAsync(p, [new(current, RecordKind.Synced, pushed, remote, null, null, 0, Again: true)], default);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().Local == pushed, "Representation work did not stay due");
        await using (var repair = await o.OpenRepairAsync(p, false, current.Key, default))
        {
            await repair.AddLocalAsync([new("file", pointer)], default);
            await repair.MergeAsync(true, false, default);
        }
        var folder = pushed with { IsFolder = true };
        await Local(db, p, "dir", folder);
        await Local(db, p, "dir/kept", folder with { Cloud = LocalFacts.Pinned });
        await Local(db, p, "unbased", pushed);
        await Local(db, p, "plain", resident);
        Check.Require(await o.PinnedAncestorAsync(p, PathNames.Key("dir/kept/file"), default) == false &&
            await o.PinnedAncestorAsync(p, PathNames.Key("dir/kept"), default) == true &&
            await o.PinnedAncestorAsync(p, PathNames.Key("dir2/file"), default) == null, "Nearest folder pin did not respect path boundaries");
        var exclusions = new Exclusion[] { new("file"), new("unobserved") };
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = exclusions }, default);
        var listed = new List<string>();
        await foreach (var row in o.OnlineOnlyListAsync(p, default)) listed.Add(row.Path);
        Check.Require(listed.SequenceEqual(["dir", "file", "unbased"]), "List omitted a since-excluded row or returned unrelated rows");
        var restore = new List<ItemRow>();
        await foreach (var row in db.Base.RestoreRowsAsync(p, default)) restore.Add(row);
        Check.Require(restore.Count == 1 && restore[0].Path == "file" && restore[0].Local == pointer && restore[0].Base?.RemoteRev == remote.Rev,
            "Restore lost staged cloud facts or selected an unbased file or folder");
        using (var c = db.Connect())
        {
            // Restoration reads only the online-only candidates, never every row of the pair.
            using var plan = c.Connection.CreateCommand();
            plan.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(SqlKey.RestoreRows);
            plan.Parameters.AddWithValue("$p", p);
            using var steps = plan.ExecuteReader();
            var detail = new List<string>();
            while (steps.Read()) detail.Add(steps.GetString(steps.GetOrdinal("detail")));
            Check.Require(detail.Contains("SEARCH item USING INDEX item_online_only (pair_id=?)"), $"Restore does not seek the pair in the online-only index: {string.Join(" | ", detail)}");
        }
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [] }, default);
        await Local(db, p, "file", null);
        restore.Clear();
        await foreach (var row in db.Base.RestoreRowsAsync(p, default)) restore.Add(row);
        Check.Require(restore.Count == 0, "Restore included an observed absence");
        const string bmp = "dir/\uE000", supplementary = "dir/\U0001F4C4";
        await Local(db,p,bmp,pushed); await Local(db,p,supplementary,pushed);
        foreach (var rows in new[] { o.SubtreeAsync(p,PathNames.Key("dir"),default,PathNames.Key(bmp)), o.OnlineOnlyListAsync(p,default,PathNames.Key(bmp)) }) {
            await using var page = rows.GetAsyncEnumerator();
            Check.Require(await page.MoveNextAsync() && page.Current.Path == supplementary,"Resume must follow SQLite key order across the BMP boundary");
        }
        await Local(db,p,"muted",resident);
        Check.Require(await db.Pairs.IgnoreAsync(p,"MUTED",default,mute:true),"Mute on a healthy item");
        var muted = (await Row(db,p,"muted"))!;
        await db.Base.RecordAsync(p,[new(muted,RecordKind.Synced,resident,null,"Muted",null,0)],default);
        Check.Require((await db.Pairs.NoticesAsync(p,default,true,search:"MUTED").SingleAsync()).Path=="Muted", "Case-only rename lost mute");
        await Local(db,p,"Muted",null);
        await db.Base.RecordAsync(p,[new((await Row(db,p,"Muted"))!,RecordKind.Synced,null,null,null,null,0)],default);
        Check.Require(await Row(db,p,"Muted")==null,"Mute prevented pruning");
        await Local(db,p,"Muted",resident);
        Check.Require(!await db.Pairs.NoticesAsync(p,default,true,search:"MUTED").AnyAsync(),"A recreated item inherited mute");
        await CloudMove(db, p, pointer, remote, false);
        await CloudMove(db, p, resident with { Cloud = LocalFacts.Pinned }, remote, true);
    }

    private static async Task CloudMove(Db db, string p, LocalFacts file, RemoteFacts remote, bool pcMoved)
    {
        string from = pcMoved ? "local-old" : "remote-old", to = pcMoved ? "local-new" : "remote-new";
        var folder = new LocalFacts(true, 40, 0, 1);
        var remoteFolder = new RemoteFacts(true, from, null, null, 0, 1);
        foreach (var (path, l, r) in new[] { (from, folder, remoteFolder), (from + "/child", file, remote) })
        {
            await Local(db, p, path, l);
            await Remote(db, p, path, r);
            await db.Base.RecordAsync(p, [new((await Row(db, p, path))!, RecordKind.Synced, l, r, null, null, 0)], default);
        }
        if (pcMoved)
        {
            await Local(db, p, from, null);
            await Local(db, p, to, folder);
            await Local(db, p, to + "/child", file);
        }
        else
        {
            await Remote(db, p, from, null);
            await Remote(db, p, to, remoteFolder);
        }
        var source = (await Row(db, p, from))!;
        var target = (await Row(db, p, to))!;
        Check.Require(await db.Pairs.IgnoreAsync(p, pcMoved ? to : from, default, mute:true) &&
            await db.Pairs.IgnoreAsync(p, from + "/child", default, mute:true), "Move mute setup");
        await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, folder, remoteFolder, to, null, 0, target)], default);
        var child = await Row(db, p, to + "/child");
        var marked = new List<string?>();
        await foreach (var entry in db.Pairs.NoticesAsync(p, default, true, search:to)) marked.Add(entry.Path);
        Check.Require(marked.SequenceEqual([to, to + "/child"]) && !await db.Pairs.IgnoreAsync(p, from, default, false, nameof(TextKey.MutedItem)),
            "A move lost a mute or left it at the source");
        Check.Require(await Row(db, p, from + "/child") == null && child?.Local == file && child.Base?.RemoteRev == remote.Rev,
            "Folder rekey lost the child's observed representation or base");
    }

    // The recorder opens its own connection for each write: trace the public path, as FolderMoveBoundaryCheck traces the loop's reads.
    private static readonly System.Collections.Concurrent.ConcurrentQueue<string> Traced = new();
    private static readonly Statement Capture = (_, sql) => Traced.Enqueue(sql);
    private static readonly OpenHook TraceOpen = (db, _, _) => { sqlite3_trace(db, Capture, 0); return 0; };
    private static readonly int MoveStatements = Sql.Get(SqlKey.SeedMove).Split(';').Length + Sql.Get(SqlKey.MoveDescendant).Split(';').Length;

    // A folder move records all its descendants in a fixed number of statements on either side: two descendants or five cost the same.
    private static async Task FolderMoveStatements(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "move.db"), default);
        LocalFacts L(int i) => new(i < 2, 60 + i, i < 2 ? 0 : 1, 1);
        RemoteFacts R(int i) => new(i < 2, "id" + i, i < 2 ? null : "rev", i < 2 ? null : "hash", i < 2 ? 0 : 1, 1);
        var counts = new List<int>();
        foreach (var (pcMoved, files) in new[] { (false, 1), (false, 4), (true, 1), (true, 4) })
        {
            var p = (pcMoved ? "pc" : "cloud") + files;
            await db.Pairs.AddAsync(new(p, p, root, "", "dropbox", "account", new([], []), null, null), default);
            var tree = Enumerable.Range(0, files).Select(i => "m/sub/f" + i).Prepend("m/sub").Prepend("m").ToArray();
            for (var i = 0; i < tree.Length; i++)
            {
                await Local(db, p, tree[i], L(i));
                await Remote(db, p, tree[i], R(i));
                await db.Base.RecordAsync(p, [new((await Row(db, p, tree[i]))!, RecordKind.Synced, L(i), R(i), null, null, 0)], default);
            }
            if (pcMoved) { await Local(db, p, "m", null); await Local(db, p, "n", L(0)); }
            else { await Remote(db, p, "m", null); await Remote(db, p, "n", R(0)); }
            var source = (await Row(db, p, "m"))!;
            var target = (await Row(db, p, "n"))!;
            if (!pcMoved)
            {
                var pair = db.Pairs.Find(p)!;
                bool Covered() => DueBatch.Covered(db, pair, new(source, target, Side.Remote), default);
                Check.Require(!Covered(), "A parent arrival after a covering tombstone carried unobserved children");
                for (int i = 1; i < tree.Length; i++) await Remote(db, p, "n" + tree[i][1..], R(i));
                const string child = "n/sub/f0";
                var changed = R(2) with { Rev = "edited", Hash = "different" };
                await Remote(db, p, child, changed);
                Check.Require(Covered(), "A changed revision with the same identity prevented a complete move");
                foreach (var gap in new RemoteFacts?[] { null, changed with { Id = "other" }, changed with { Id = "" },
                    changed with { Size = -1 }, changed with { IsFolder = true } })
                {
                    await Remote(db, p, child, gap);
                    Check.Require(!Covered(), "A missing, unreadable or different descendant was carried");
                }
                await Remote(db, p, child, changed);
                await Local(db, p, child, L(2));
                Check.Require(!Covered(), "Occupied destination was carried");
                await Local(db, p, child, null);
                Check.Require(Covered(), "A cleared destination did not become eligible again");
                using var connection = db.Connect();
                using var rename = connection.Connection.CreateCommand();
                rename.CommandText = "ALTER TABLE item RENAME TO unavailable_item"; rename.ExecuteNonQuery();
                try { Check.Require(!Covered(), "A failed coverage read allowed a whole move"); }
                finally { rename.CommandText = "ALTER TABLE unavailable_item RENAME TO item"; rename.ExecuteNonQuery(); }
            }
            Traced.Clear();
            Check.Require(sqlite3_auto_extension(TraceOpen) == 0, "Could not trace the recorder");
            try { await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, L(0), R(0), "n", null, 0, target)], default); }
            finally { sqlite3_cancel_auto_extension(TraceOpen); }
            // Only the descendant statements ask rule_covers: each must run exactly once, so an inactive trace or a per-descendant loop fails.
            Check.Require(Traced.Count(sql => sql.Contains("rule_covers(", StringComparison.Ordinal)) == MoveStatements, "Folder move statements were not traced once each: " + Traced.Count);
            counts.Add(Traced.Count);
            foreach (var path in tree.Skip(1))
                Check.Require(db.Pairs.Find(p, PathNames.Key("n" + path[1..]))?.Base != null && db.Pairs.Find(p, PathNames.Key(path))?.Base == null, "A folder move left a descendant behind: " + path);
        }
        Check.Require(counts[0] == counts[1] && counts[2] == counts[3], "Folder move statements grew with its descendants: " + string.Join(", ", counts));
    }

    private static Task<ItemRow?> Row(Db db, string p, string name) => Task.FromResult(db.Pairs.Find(p,PathNames.Key(name)));

    private static Task Local(Db db, string p, string name, LocalFacts? f) => db.Observed.ApplyLocalAsync(p, [new(name, f)], null, default);
    private static Task Remote(Db db, string p, string name, RemoteFacts? f) => db.Observed.ApplyRemoteAsync(p, [new(name, f)], null, default);
    private static async Task RetryAmongFresh(Db db, PairDef pair)
    {
        var id = pair.Id + "-queue";
        await db.Pairs.AddAsync(pair with { Id = id }, default);
        var file = new LocalFacts(false, 1, 1, 1);
        await Local(db, id, "retry", file);
        var retry = (await Row(db, id, "retry"))!;
        var overdue = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1;
        await db.Base.RecordAsync(id, [new(retry, RecordKind.Failed, file, null, null, nameof(TextKey.FailLocalUnreadable), overdue)], default);
        foreach (var name in new[] { "a", "b", "c" })
        {
            await Local(db, id, name, file);
            var batch = DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch;
            Check.Require(batch.Rows.Single().Key == retry.Key, "Fresh work overtook the overdue retry");
        }
        await db.Pairs.RemoveAsync(id, default);
    }
    private static async Task Observations(Db db, PairDef pair)
    {
        var p = pair.Id;
        var o = db.Observed;
        var l = new LocalFacts(false, 1, 10, 100);
        var r = new RemoteFacts(false, "a", "one", null, 10, 1);
        var pos = new JournalPosition(ulong.MaxValue, 20);
        await o.ApplyLocalAsync(p, [new("file", l)], pos, default);
        var initial = (await Row(db, p, "file"))!;
        await db.Base.RecordAsync(p, [new(initial, RecordKind.Synced, l, null, null, null, 0)], default);
        await Local(db, p, "file", l);
        Check.Require(await o.NextDueAsync(p, default) == null && await o.LocalCursorAsync(p, default) == pos, "An identical fact dirtied a synced row or lost its cursor");
        await Local(db, p, "File", l);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().LocalName == "File", "Case-only observation lost");
        var stage = Path.GetFileName(StageNames.For(pair));
        await Local(db, p, stage, l);
        await Local(db, p, "excluded/child", l);
        Check.Require(await Row(db, p, stage) == null && await Row(db, p, "excluded/child") == null, "Reserved or excluded name persisted");
        await Remote(db, p, "file", r);
        var hop = "file" + SettingsParser.Load().CaseRenameSuffix;
        await Remote(db, p, hop, r);
        Check.Require((await Row(db, p, "file"))?.RemoteName == hop && await Row(db, p, hop) == null, "Case hop created another row");
        await Remote(db, p, hop, null);
        Check.Require((await Row(db, p, "file"))?.Remote == r, "Hop tombstone cleared the original");
        await Remote(db, p, "folder/k", r);
        await Remote(db, p, "folder", null);
        Check.Require((await Row(db, p, "folder/k"))?.Remote == null, "Folder tombstone retained child facts");
    }

    private static async Task RemotePageWithReservedName(Db db, string p)
    {
        RemoteSeen[] page = [
            new("before.txt", new(false, "first", "1", null, 1, 1)),
            new("CON", new(false, "reserved", "2", null, 2, 2)),
            new("after.txt", new(false, "last", "3", null, 3, 3))
        ];
        await db.Observed.ApplyRemoteAsync(p, page, "next-page", default);
        foreach (var entry in page)
        {
            var row = await Row(db, p, entry.Path.ToLowerInvariant());
            Check.Require(row?.Path == entry.Path && row.RemoteName == entry.Path && row.Remote == entry.Facts,
                "Remote page lost a provider spelling or its facts");
        }
        Check.Require(await db.Observed.RemoteCursorAsync(p, default) == "next-page", "Remote page did not advance its cursor");
    }

    private static async Task Repair(Db db, string p)
    {
        var l = new LocalFacts(false, 2, 20, 200);
        await Local(db, p, "range/missing", l);
        await Local(db, p, "range/unread/child", l);
        await Local(db, p, "elsewhere", l);
        using var c = db.Connect();
        await using var repair = ((ObservedStore)db.Observed).OpenRepair(c, p, false, PathNames.Key("range"));
        await repair.AddUnreadAsync("range/unread", true, default);
        var prepares = 0; // SQLite authorizes an INSERT when compiling it, not on each execution.
        strdelegate_authorizer count = (_, action, table, _, database, _) =>
        {
            if (action == raw.SQLITE_INSERT && database == "temp" && table == "seen_local")
                prepares++;
            return raw.SQLITE_OK;
        };
        Check.Require(raw.sqlite3_set_authorizer(c.Connection.Handle!, count, null) == raw.SQLITE_OK, "Cannot count staging prepares");
        var next = new LocalFacts(false, 3, 30, 300);
        await repair.AddLocalAsync([new("range/skipped", LocalFacts.Unread(false, TextKey.SkipLink)), new("range/clean", l)], default);
        Check.Require(prepares == 1, "Local staging recompiled the insert within a batch");
        await repair.AddLocalAsync([new("range/next", next), new("range/last", l)], default);
        Check.Require(prepares == 2, "Local staging did not prepare once per batch");
        await repair.MergeAsync(false, false, default);
        Check.Require((await Row(db, p, "range/missing"))?.Local == l, "Incomplete side inferred absence");
        await repair.MergeAsync(true, false, default);
        Check.Require(await Row(db, p, "range/clean") is { Local: { } clean, LastError: null } && clean == l &&
            (await Row(db, p, "range/next"))?.Local == next && (await Row(db, p, "range/last"))?.Local == l, "Staging reused another row's facts or notice");
        Check.Require((await NoticeFor(db,p,"range/skipped")) is { Error: nameof(TextKey.FailSkipped), Argument: {} why } && why == Text.Get(TextKey.SkipLink,(TextArg.Path,"range/skipped")) && (await Row(db,p,"range/unread"))?.LastError == nameof(TextKey.FailLocalUnreadable), "Repair lost the unread reason");
        Check.Require((await Row(db, p, "range/missing"))?.Local == null && (await Row(db, p, "range/unread/child"))?.Local == l && (await Row(db, p, "elsewhere"))?.Local == l, "Range or unread boundary crossed");
        var stale = (await Row(db,p,"range/skipped"))!;
        await Remote(db,p,stale.Path,new RemoteFacts(false,"id",null,null,-1,0));
        Check.Require((await Row(db,p,stale.Path))?.LastError == stale.LastError,"A remote observation hid the local skip reason");
        stale = (await Row(db,p,stale.Path))!;
        await Local(db,p,stale.Path,l);
        await db.Base.RecordAsync(p,[new(stale,RecordKind.Failed,stale.Local,null,null,stale.LastError,long.MaxValue)],default);
        Check.Require((await Row(db,p,stale.Path)) is { LastError: null, Local: {} good } && good == l, "A stale skip re-parked a good observation");
        var current = (await Row(db,p,stale.Path))!;
        await db.Base.RecordAsync(p,[new(current,RecordKind.Failed,l,current.Remote,null,nameof(TextKey.FailSkipped),long.MaxValue)],default);
        await Local(db,p,stale.Path,l);
        Check.Require((await Row(db,p,stale.Path))?.LastError == null,"An identical good observation retained a legacy skip");
    }

    private static async Task RangeEvidence(Db db, PairDef pair)
    {
        var p = pair.Id;
        var local = new LocalFacts(false, 17, 2, 3);
        var remote = new RemoteFacts(false, "id", "rev", "hash", 2, 3);
        foreach (var path in new[] { "Café/file", "café/second" })
        {
            var decomposed = path.Normalize(System.Text.NormalizationForm.FormD);
            if (path.EndsWith("file")) await Remote(db, p, path, remote);
            await Local(db, p, decomposed, local);
            await Remote(db, p, path, remote);
            Check.Require(await Row(db, p, path) is { } row && row.Local == local && row.Remote == remote && row.Path == path, "Feed order split a composed key");
            await Local(db, p, decomposed, null);
            Check.Require((await Row(db, p, path))?.Local == null, "Decomposed deletion missed the row");
        }
        foreach (var folder in new[] { false, true })
        {
            var prefix = folder ? "unknown/folder" : "unknown/file";
            var child = prefix + "/child";
            await Local(db, p, child, local); await Remote(db, p, child, remote);
            await using var pass = await db.Observed.OpenRepairAsync(p, false, PathNames.Key(prefix), default);
            await pass.AddLocalAsync([new(prefix, LocalFacts.Unread(folder))], default);
            await pass.AddRemoteAsync([new(prefix, remote with { IsFolder = folder, Size = -1 })], default);
            await pass.MergeAsync(true, true, default);
            Check.Require(await Row(db, p, child) is { } kept && kept.Local == local && kept.Remote == remote &&
                await Row(db, p, prefix) is { Local.Size: -1, Remote.Size: -1 }, "An unread ancestor retired known children");
        }
        await Remote(db, p, "export/child", remote);
        await using var export = await db.Observed.OpenRepairAsync(p, false, PathNames.Key("export"), default);
        await export.AddRemoteAsync([new("export", remote with { Size = RemoteFacts.NonDownloadable })], default);
        await export.MergeAsync(false, true, default);
        Check.Require((await Row(db, p, "export/child"))?.Remote == null, "Export-only was treated as unread");
    }

    private static async Task PreparedIgnores(Db db, PairDef pair)
    {
        // Already prepared values are compared as-is. One rule need not match both case variants.
        IgnoreRule[] rules = [new(IgnoreRule.KindName.FileName, "j\u030c"), new(IgnoreRule.KindName.FolderName, "t\u0308"),
            new(IgnoreRule.KindName.FileNamePrefix, "w\u030a"), new(IgnoreRule.KindName.FileExtension, ".y\u030a")];
        var p = pair.Id;
        await db.Pairs.SetRulesAsync(p, r => r with { Ignores = rules }, default);
        string[] ignored = ["prepared/J\u030c", "prepared/T\u0308/file", "prepared/W\u030a-copy", "prepared/file.Y\u030a"];
        foreach (var staged in new[] { false, true })
        {
            var paths = ignored.Append("prepared/visible");
            var left = paths.Select((path, i) => new LocalSeen(path, new(false, i + 1, 1, 1))).ToArray();
            var right = paths.Select(path => new RemoteSeen(path, new(false, path, "rev", "hash", 1, 1))).ToArray();
            if (staged)
            {
                await using var pass = await db.Observed.OpenRepairAsync(p, false, PathNames.Key("prepared"), default);
                await pass.AddLocalAsync(left, default); await pass.AddRemoteAsync(right, default);
                await pass.MergeAsync(true, true, default);
            }
            else
            {
                await db.Observed.ApplyLocalAsync(p, left, null, default);
                await db.Observed.ApplyRemoteAsync(p, right, null, default);
            }
            Check.Require(ignored.All(path => db.Pairs.Find(p, PathNames.Key(path)) == null) &&
                await Row(db, p, "prepared/visible") is { Local: not null, Remote: not null }, "Prepared ignores leaked upload candidates or blocked normal progress");
            if (!staged) { await Local(db, p, "prepared/visible", null); await Remote(db, p, "prepared/visible", null); }
        }
        await db.Pairs.SetRulesAsync(p, _ => pair.Rules, default);
    }

    private static async Task Recording(Db db, string p)
    {
        var o = db.Observed;
        var b = db.Base;
        var l = new LocalFacts(false, 27, 20, 100);
        var r = new RemoteFacts(false, "move", "one", "hash", 20, 1);
        await Local(db, p, "old", l);
        await Remote(db, p, "old", r);
        var old = (await Row(db, p, "old"))!;
        var newer = l with
        {
            Size = 30
        };
        await Local(db, p, "old", newer);
        Task Record(ItemRow row, RecordKind kind, string? note = null, long next = 0) => b.RecordAsync(p, [new(row, kind, l, r, null, note, next)], default);
        await Record(old, RecordKind.Synced);
        old = (await Row(db, p, "old"))!;
        Check.Require(old.Local == newer && old.Base?.LocalSize == l.Size, "A receipt overwrote a newer observation");
        foreach (var held in new[] { nameof(TextKey.FailLocalInUse), nameof(TextKey.FailLocalInUseOrAccessDenied) })
        {
            await Record(old, RecordKind.Failed, held, 100);
            Check.Require((await NoticeFor(db, p, old.Path))?.NextTryMs == 100, "In-use or ambiguous error lost its retry deadline");
        }
        await Record(old, RecordKind.Failed, nameof(TextKey.FailLocalInUse), long.MaxValue);
        await Local(db, p, "old", newer);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(x => x.Key == old.Key), "Close did not wake an in-use row");
        var failure = nameof(TextKey.FailLocalUnreadable);
        await Record(old, RecordKind.Failed, failure, 200);
        var notice = await NoticeFor(db, p, old.Path);
        Check.Require(notice?.Error == failure && notice.NextTryMs == 200, "Permanent failure lost its notice or retry deadline");
        await Record(old, RecordKind.Waiting, null, 300);
        Check.Require(await NoticeFor(db, p, old.Path) == null, "Transient retry retained a failure notice");
        Check.Require(!DueBatch.Read(db, p, 299, int.MaxValue, default).Batch.Rows.Any(x => x.Key == old.Key), "Transient retried before its due time");
        await Local(db, p, "old", null);
        await Local(db, p, "new", l);
        await Local(db, p, "alias", l);
        Check.Require(!DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Any(x => x.From.Key == old.Key), "Ambiguous file identity matched a move");
        await Local(db, p, "alias", null);
        var move = DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Single(x => x.From.Key == old.Key);
        await Local(db, p, "new", newer);
        await b.RecordAsync(p, [new(move.From, RecordKind.Synced, l, r, "new", null, 0, move.To)], default);
        var dest = await Row(db, p, "new");
        Check.Require(await Row(db, p, "old") == null && dest?.Base?.LocalFileId == l.FileId && dest.Local == newer, "Move duplicated a base or overwrote an edit");
    }
    // A preview reads one committed state: a row committed after its first Load is not seen through a later key.
    private static async Task PreviewSnapshot(Db db, string p)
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

    // Arrival probes must seek by identity, not scan all due rows for every departure.
    private static void LookupPlans(Db db, string p)
    {
        using var c = db.Connect();
        ObservedStore.Scope(c, p);
        c.Exec(SqlKey.CreateTemp);
        foreach (var (key, lookup) in new[] { (SqlKey.MissingLocal, "SEARCH u USING INDEX local_key (key=?)"), (SqlKey.MissingRemote, "SEARCH u USING INDEX remote_key (key=?)"),
            (SqlKey.DueLocalArrival, "SEARCH item USING INDEX item_local_id (pair_id=? AND local_file_id=?)"),
            (SqlKey.DueRemoteArrival, "SEARCH item USING INDEX item_remote_id (pair_id=? AND remote_id=?)"),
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

    private static async Task EarlyEcho(Db db, string p)
    {
        const string path = "echo";
        var local = new LocalFacts(false, 29, 1, 100);
        var remote = new RemoteFacts(false, "id", "old", "other", 1, 1);
        await Local(db, p, path, local);
        await Remote(db, p, path, remote);
        var read = (await Row(db, p, path))!;
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, remote, null, null, 0)], default);
        read = (await Row(db, p, path))!;
        var output = remote with { Rev = "winning", Hash = "winner" };
        var tie = nameof(TextKey.InfoTiePcWon);
        await Remote(db, p, path, output);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, output, null, tie, 0)], default);
        bool Due() => DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(x => x.Key == read.Key);
        Check.Require(!Due() && (await NoticeFor(db, p, path))?.Error == tie, "Early winning revision queued another turn or lost the tie notice");
        read = (await Row(db, p, path))!;
        var edit = output with { Rev = "later" };
        await Remote(db, p, path, edit);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, output, null, tie, 0)], default);
        Check.Require(Due() && (await Row(db, p, path))?.Remote == edit, "A later revision was settled as an echo");
        read = (await Row(db, p, path))!;
        var changed = local with { FileId = local.FileId + 1 };
        await Local(db, p, path, changed);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, null, null, null, 0)], default);
        var after = await Row(db, p, path);
        Check.Require(Due() && after?.Local == changed && after.Remote == null, "A concurrent PC observation hid the completed remote delete");
    }

    private static async Task<Notice?> NoticeFor(Db db, string p, string path)
    {
        await foreach (var notice in db.Pairs.NoticesAsync(p, default))
            if (notice.Path == path) return notice;
        return null;
    }

    private static async Task MoveRules(Db db, string p)
    {
        var folder = new LocalFacts(true, 81, 0, 10);
        var remote = new RemoteFacts(true, "folder-id", null, null, 0, 1);
        var rules = new PairRules([new("A/private"), new("A/other"), new("AB/stays")], []);
        async Task Verify(string parent)
        {
            var actual = (await db.Pairs.ListAsync(default)).Single().Rules.Exclusions;
            Check.Require(actual.SequenceEqual([new Exclusion(parent + "/private"), new Exclusion(parent + "/other"), rules.Exclusions[2]]), "Move changed the wrong exclusion paths");
        }
        await db.Pairs.SetRulesAsync(p, _ => rules, default);
        await Local(db, p, "A", folder);
        await Remote(db, p, "A", remote);
        var source = (await Row(db, p, "A"))!;
        await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, folder, remote, null, null, 0)], default);
        await Remote(db, p, "B/private", new(false, "private-id", "rev", null, 1, 1));
        await Local(db, p, "B", folder);
        await Verify("A"); // A second name alone is not a move.
        await Local(db, p, "A", null);
        await db.Pairs.SetDropboxIconAsync(p, true, default);
        await Verify("B");
        await db.Pairs.SetDropboxIconAsync(p, false, default);
        await Verify("B");
        await Local(db, p, "B/private", new(false, 82, 1, 1));
        var child = (await Row(db, p, "B/private"))!;
        // A moved rule's root row is observed on both sides but never decided.
        Check.Require(child.Local != null && !DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(r => r.Key == child.Key), "Moved exclusion must keep its root row out of decisions");
        var selected = DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch;
        var match = selected.Moves.Single(m => m.From.Key == source.Key);
        Check.Require(!selected.Scope.HasRuleAtOrUnder(Side.Local, source.Key) && selected.Scope.Excludes("B/private", null, false), "Selected rename used its departed folder rules");
        await db.Pairs.SetRulesAsync(p, _ => rules, default); // Independent coverage of the recorded write.
        await db.Base.RecordAsync(p, [new(match.From, RecordKind.Synced, folder, remote, "B", null, 0, match.To)], default);
        await Verify("B");
        await using var repair = await db.Observed.OpenRepairAsync(p, false, null, default);
        await repair.AddRemoteAsync([new("C", remote)], default);
        await repair.MergeAsync(false, false, default);
        await Verify("B");
        await repair.MergeAsync(false, true, default);
        await Verify("C");
        await Remote(db, p, "alias-folder", remote);
        var from = PathNames.Key("B");
        Check.Require(!DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Any(m => m.From.Key == from), "Ambiguous Dropbox move matched");
    }

    private static async Task FolderReplacement(Db db, string p)
    {
        const string root = "tree", changed = "tree/edited", removed = "tree/removed", added = "tree/new";
        var folder = new LocalFacts(true, 91, 0, 1);
        var file = new LocalFacts(false, 92, 2, 3);
        var remote = new RemoteFacts(false, "leaf", "rev", "hash", file.Size, 1);
        var stale = new List<string>();
        foreach (var parent in new[] { "child-first", "file-first" })
        {
            var leaf = parent + "/nested/leaf";
            await Local(db, p, parent, folder);
            await Local(db, p, leaf, file);
            await Remote(db, p, leaf, remote);
            await db.Base.RecordAsync(p, [new((await Row(db, p, leaf))!, RecordKind.Synced, file, remote, null, null, 0)], default);
            var baseline = (await Row(db, p, leaf))!.Base;
            if (parent == "file-first") await Local(db, p, parent, file);
            await Local(db, p, leaf, LocalFacts.Unread(false));
            if (parent == "child-first")
            {
                Check.Require((await Row(db, p, leaf))?.Local?.Size == -1, "Directory must retain an unread descendant");
                await Local(db, p, parent, file);
            }
            var after = (await Row(db, p, leaf))!;
            Check.Require(after.Remote == remote && after.Base == baseline && (await Row(db, p, parent))?.Local == file, "Replacement lost file, remote or base facts");
            if (after.Local != null) stale.Add(parent);
            if (after.LastError != null) stale.Add(parent + " notice " + after.LastError); // Its absence is the next change: no unread notice stays.
        }
        Check.Require(stale.Count == 0, "Unread descendant survived: " + string.Join(", ", stale));
        await Local(db, p, "remote-gone", file);
        await Remote(db, p, "remote-gone", remote with { Size = -1 });
        Check.Require((await Row(db, p, "remote-gone"))?.LastError == nameof(TextKey.FailRemoteUnreadable), "Dropbox unread was not recorded");
        await Remote(db, p, "remote-gone", null);
        Check.Require((await Row(db, p, "remote-gone")) is { Remote: null, LastError: null }, "A Dropbox absence kept its unread notice");
        var edit = file with { Size = 4 };
        await Local(db, p, root, folder);
        var rootRead = (await Row(db, p, root))!;
        await Local(db, p, root, null);

        await Local(db, p, changed, file);
        await Local(db, p, removed, file);
        var before = new[] { (await Row(db, p, changed))!, (await Row(db, p, removed))! };
        await Local(db, p, changed, edit);
        await Local(db, p, added, file);
        await db.Base.RecordAsync(p, before.Select(r => new Recorded(r, RecordKind.Synced, null, null, null, null, 0)).ToArray(), default);
        Check.Require((await Row(db, p, changed))?.Local == edit && (await Row(db, p, added))?.Local == file && await Row(db, p, removed) == null, "Subtree cleanup lost a newer observation or kept an unchanged deleted child");

        var emptyRoot = (await Row(db, p, root))!;
        await db.Base.RecordAsync(p, [new(emptyRoot, RecordKind.Synced, null, null, null, null, 0)], default);
        Check.Require(await Row(db, p, root) == null, "Missing-root precondition not met");
        await db.Base.RecordAsync(p, [new(rootRead, RecordKind.Synced, file, null, null, null, 0)], default);
        var replacement = await Row(db, p, root);
        Check.Require(replacement?.Local == file && replacement.Base is { IsFolder: false } && replacement.Base.LocalFileId == file.FileId, "Missing root was not recorded as its replacement");
    }

}
