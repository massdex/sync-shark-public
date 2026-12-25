using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Store;

/// <summary>Store side of the exclusion redesign: the version 3 upgrade, range-owned deleted names and settle,
/// rule moves, derived and root notices (1.4) and the end of a removal pass.</summary>
internal static class ExclusionStoreChecks
{
    private static readonly LocalFacts Folder = new(true, 5, 0, 0), File = new(false, 6, 3, 10);
    private static readonly RemoteFacts CloudFolder = new(true, "f", null, null, 0, 0), CloudFile = new(false, "g", "r", "h", 3, 1);

    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await Upgrade(Path.Combine(temp.FullName, "old.db"), temp.FullName);
            var v3 = Path.Combine(temp.FullName, "v3.db");
            await using (var db = await Db.OpenAsync(v3, default))
                Raw(db, SettingsFileChecks.Version4("Pair A", temp.FullName, "") + "ALTER TABLE pair ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1; PRAGMA user_version=3;");
            await using (var db = await Db.OpenAsync(v3, default))
            using (var c = db.Connect()) Check.Require((long)c.Scalar(SqlKey.Version)! == 7, "Version 3 did not upgrade");
            await Ranges(Path.Combine(temp.FullName, "ranges.db"), temp.FullName);
            await FrozenAndMoves(Path.Combine(temp.FullName, "frozen.db"), temp.FullName);
            await NewDropboxFolder(Path.Combine(temp.FullName, "endpoint.db"), temp.FullName);
            await StaleRootNotice(Path.Combine(temp.FullName, "stale.db"), temp.FullName);
            await NoticeOrder(Path.Combine(temp.FullName, "order.db"), temp.FullName);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }

    private static async Task Synced(Db db, string p, string path, bool folder)
    {
        await db.Observed.ApplyLocalAsync(p, [new(path, folder ? Folder : File)], null, default);
        await db.Observed.ApplyRemoteAsync(p, [new(path, folder ? CloudFolder : CloudFile)], null, default);
        var row = db.Pairs.Find(p, PathNames.Key(path))!;
        await db.Base.RecordAsync(p, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
    }

    private static void Raw(Db db, string sql) { using var c = db.Connect(); using var cmd = c.Connection.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }

    // A version 2 store: duplicate {side, path} rules, a pending first sync, baselines under and outside a rule. Nothing on disk changes.
    private static async Task Upgrade(string path, string root)
    {
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(new("old", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
            await db.Pairs.AddAsync(new("done", "Pair B", root, "", "dropbox", "account", new([], []), null, null), default);
            await db.Pairs.AddAsync(new("fresh", "Pair C", root, "", "dropbox", "account", new([], []), null, null), default);
            await Synced(db, "old", "Docs", true); await Synced(db, "old", "Docs/a.txt", false); await Synced(db, "old", "keep.txt", false);
            Raw(db, SettingsFileChecks.Version4("Pair A", root, "") + "ALTER TABLE pair ADD COLUMN enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)); ALTER TABLE pair ADD COLUMN first_sync_policy TEXT NOT NULL DEFAULT 'NewestWins'; ALTER TABLE pair ADD COLUMN first_sync_done INTEGER NOT NULL DEFAULT 0 CHECK (first_sync_done IN (0, 1));" +
                "UPDATE pair SET first_sync_policy='LocalWins', first_sync_done=0, rules_json='{\"exclusions\":[{\"side\":0,\"path\":\"Docs\"},{\"side\":1,\"path\":\"docs\"},{\"side\":1,\"path\":\"Other\"}],\"ignores\":[]}' WHERE id='old';" +
                "UPDATE pair SET first_sync_done=1, enabled=0, rules_json='{\"exclusions\":[],\"ignores\":[],\"resumeAt\":\"2030-01-01T00:00:00+00:00\"}' WHERE id='done'; PRAGMA user_version=2;");
        }
        // Settings are authoritative even while the historical state columns are upgraded.
        var file = Path.Combine(root, ResourceNames.SettingsFile);
        var snapshot = SettingsFile.Read(file)!;
        snapshot = snapshot.With("old", snapshot.Pairs["old"] with { Exclusions = [new("Docs"), new("Other")] });
        snapshot = snapshot.With("done", snapshot.Pairs["done"] with { Paused = true });
        System.IO.File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(snapshot, PairStore.Json));
        await using (var db = await Db.OpenAsync(path, default))
        {
            using var c = db.Connect();
            Check.Require((long)c.Scalar(SqlKey.Version)! == 7, "Upgrade did not reach version 7");
            using (var cmd = c.Connection.CreateCommand()) { cmd.CommandText = "SELECT count(*) FROM pragma_table_info('pair') WHERE name='enabled'"; Check.Require((long)cmd.ExecuteScalar()! == 0, "The switched-off column was not dropped"); }
            using (var cmd = c.Connection.CreateCommand()) { cmd.CommandText = "SELECT count(*) FROM pragma_table_info('pair') WHERE name LIKE 'first_sync%'"; Check.Require((long)cmd.ExecuteScalar()! == 0, "First-sync columns were not dropped"); }
            var old = db.Pairs.Find("old")!; var done = db.Pairs.Find("done")!;
            Check.Require(old.Rules.Exclusions.Select(e => (e.Path, e.Kept)).SequenceEqual([("Docs", Kept.Both), ("Other", Kept.Both)]) && old.Rules.Exclusions.All(e => e.Since != null),
                "Duplicates must become one Not synced record per key with Since");
            Check.Require(old.Rules.FirstSyncs.SequenceEqual([new FirstSyncRange("", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes)]) && !old.FirstSyncDone && done.FirstSyncDone && done.Rules.FirstSyncs.Count == 0,
                "A pending first sync continues as the whole-pair range with Respect deletes");
            Check.Require(db.Pairs.Find("old", PathNames.Key("docs"))!.Base == null && db.Pairs.Find("old", PathNames.Key("docs/a.txt"))!.Base == null && db.Pairs.Find("old", PathNames.Key("keep.txt"))!.Base != null,
                "The upgrade clears baselines only under migrated exclusions");
            Check.Require(!old.Rules.Paused && done.Rules is { Paused: true, ResumeAt: null }, "A switched-off pair must become paused with no resume time");
            // "old" is pending again but has synced rows (a Start over before the upgrade); only a pair that never synced stays unlocked.
            Check.Require(done.Rules.FirstSynced && old.Rules.FirstSynced && !db.Pairs.Find("fresh")!.Rules.FirstSynced, "Only a pair that never synced may still change account");
        }
    }

    private static async Task Ranges(string path, string root)
    {
        var since = DateTimeOffset.UnixEpoch.AddDays(10);
        FirstSyncRange parent = new("A", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, since), child = new("A/B", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, since);
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("p", "Pair A", root, "", "dropbox", "account", new([new("D", Kept.Remote), new("N", Kept.Both, since)], [], FirstSyncs: [parent, child]), null, null), default);
        async Task Stage(string range, params string[] names)
        {
            await db.Pairs.BeginFirstSyncAsync("p", range, default);
            await using var session = await db.Observed.OpenRepairAsync("p", true, range, default);
            await session.AddDeletedNamesAsync(names, default);
            await session.MergeAsync(true, true, default);
        }
        await Stage(PathNames.Key("a/b"), PathNames.Key("a/b/x"));
        await Stage(PathNames.Key("a"), PathNames.Key("a/y"), PathNames.Key("a/b/z"));
        Check.Require(await db.Observed.IsDeletedNameAsync("p", PathNames.Key("a/b/x"), default), "A child's deleted names must survive the parent's Repair");
        Check.Require(await db.Observed.IsDeletedNameAsync("p", PathNames.Key("a/y"), default) && !await db.Observed.IsDeletedNameAsync("p", PathNames.Key("a/b/z"), default), "Each range stages only the names it owns");
        Check.Require(!await db.Pairs.SettleAsync("p", parent, default), "A range with a pending range inside it does not settle");
        Check.Require(await db.Pairs.SettleAsync("p", child, default) && !await db.Observed.IsDeletedNameAsync("p", PathNames.Key("a/b/x"), default) && await db.Observed.IsDeletedNameAsync("p", PathNames.Key("a/y"), default), "Settling clears only the names the range owns");
        await db.Observed.ApplyLocalAsync("p", [new("A", Folder), new("A/new.txt", File)], null, default);
        Check.Require(!await db.Pairs.SettleAsync("p", parent, default), "A dirty row it owns keeps the range pending");
        var row = db.Pairs.Find("p", PathNames.Key("a/new.txt"))!;
        await db.Base.RecordAsync("p", [new(row, RecordKind.Synced, row.Local, null, null, null, 0), new(db.Pairs.Find("p", PathNames.Key("a"))!, RecordKind.Synced, Folder, null, null, null, 0)], default);
        Check.Require(await db.Pairs.SettleAsync("p", parent, default) && db.Pairs.Find("p")!.Rules.FirstSyncs.Count == 0, "A settled range leaves the rules");
        // One changed file, first with a retry time, then waiting for a new observation.
        await db.Observed.ApplyLocalAsync("p", [new("A/new.txt", File with { MtimeTicks = File.MtimeTicks + 1 })], null, default);
        async Task Fail(string note, long next)
        {
            var failed = db.Pairs.Find("p", PathNames.Key("a/new.txt"))!;
            await db.Base.RecordAsync("p", [new(failed, RecordKind.Failed, failed.Local, null, null, note, next)], default);
        }
        foreach (var range in new[] { parent, parent with { Path = "" } })
        {
            await db.Pairs.SetRulesAsync("p", r => r with { FirstSyncs = [range] }, default);
            await Fail(nameof(TextKey.FailBothCopiesKept), db.NowMs + 1);
            Check.Require(!await db.Pairs.SettleAsync("p", range, default), $"A row with a retry time keeps the range '{range.Path}' pending");
            await Fail(nameof(TextKey.FailNameForbidden), long.MaxValue);
            Check.Require(await db.Pairs.SettleAsync("p", range, default), $"A row that waits for a new observation kept the range '{range.Path}' pending");
        }
        // Root rows are observed; rows under a rule are not. The derived notice and a root failure show; a notice below the rule stays hidden.
        await db.Observed.ApplyLocalAsync("p", [new("D", Folder), new("D/inner.txt", File), new("N", Folder)], null, default);
        Check.Require(db.Pairs.Find("p", PathNames.Key("d")) != null && db.Pairs.Find("p", PathNames.Key("d/inner.txt")) == null, "A rule root is observed, its contents are not");
        var notices = new List<Notice>();
        await foreach (var n in db.Pairs.NoticesAsync("p", default)) notices.Add(n);
        Check.Require(notices.Any(n => n is { Path: "D", Error: nameof(TextKey.InfoAppearedOnPc) }), "D* shows the derived special-case notice");
        await db.Pairs.FinishRemovalAsync("p", new("D", Side.Local, "5"), nameof(TextKey.FailRemovalLeftItems), default);
        await db.Pairs.SetRulesAsync("p", r => r with { Removals = [new("D", Side.Local, "5")] }, default);
        await db.Pairs.FinishRemovalAsync("p", new("D", Side.Local, "5"), nameof(TextKey.FailRemovalLeftItems), default);
        notices.Clear(); await foreach (var n in db.Pairs.NoticesAsync("p", default)) notices.Add(n);
        Check.Require(db.Pairs.Find("p")!.Rules.Removals.Count == 0 && notices.Any(n => n is { Path: "D", Error: nameof(TextKey.FailRemovalLeftItems) }), "A refused removal shows its notice on the rule's root");
        Check.Require(await db.Pairs.IgnoreAsync("p", "d", default, mute:true), "Could not mute the rule root");
        notices.Clear(); await foreach (var n in db.Pairs.NoticesAsync("p", default)) notices.Add(n);
        var open = await db.Pairs.NoticeCountsAsync("p", false, default);
        var hidden = await db.Pairs.NoticeCountsAsync("p", true, default);
        Check.Require(notices.All(n=>n.Path!="D") && !open!.ContainsKey(nameof(TextKey.InfoAppearedOnPc)) && !open.ContainsKey(nameof(TextKey.FailRemovalLeftItems)) &&
            hidden![nameof(TextKey.MutedItem)] == 1, "A stored and a derived issue must yield just one marker");
        Check.Require(await db.Pairs.IgnoreAsync("p", "D", default, false, nameof(TextKey.MutedItem)) &&
            (await db.Pairs.NoticesAsync("p", default).ToListAsync()).Count(n=>n.Path=="D" && n.IsFolder)==2, "Restore did not show both current folder issues");
        // Rename: a rule root renamed on one side keeps its rule at the old path too; a destination record is kept.
        await db.Write(c => { PairStore.MoveExclusions(c, "p", "N", "M", copy: true); return 0; }, default);
        Check.Require(db.Pairs.Find("p")!.Rules.Exclusions.Select(e => e.Path).Order().SequenceEqual(["D", "M", "N"]), "A one-side rename copies the rule");
        await db.Write(c => { PairStore.MoveExclusions(c, "p", "N", "M"); return 0; }, default);
        Check.Require(db.Pairs.Find("p")!.Rules.Exclusions.Select(e => e.Path).Order().SequenceEqual(["D", "M"]), "A move onto a recorded path keeps one record");
        Check.Require(db.Pairs.Counts("p", PathNames.Key("a"), Side.Local) == (1, 3), "Save box counts come from one range aggregate of records");
        foreach (var (old, from) in new[] { ("Cafe\u0301", "Café"), ("Café", "Cafe\u0301") })
        {
            await db.Pairs.SetRulesAsync("p", _ => new([new(old + "/hold"), new("Cafés/next")], [],
                FirstSyncs: [parent with { Path = old + "/child" }], Removals: [new(old + "/hold", Side.Remote, "id")]), default);
            await db.Write(c => { PairStore.MoveExclusions(c, "p", from, "de\u0301part"); return 0; }, default);
            var moved = db.Pairs.Find("p")!.Rules;
            Check.Require(moved.Exclusions.Select(e => e.Path).SequenceEqual(["départ/hold", "Cafés/next"]) &&
                moved.FirstSyncs.Single().Path == "départ/child" && moved.Removals.Single().Path == "départ/hold", "A move sliced a different spelling or consumed its neighbor");
        }
    }

    // A derived notice pages in the stored key order: a supplementary character sorts after U+E000 there, though not in UTF-16 order.
    private static async Task NoticeOrder(string path, string root)
    {
        const string Supplementary = "\U0001F4C4", Private = "";
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("o", "Pair A", root, "", "dropbox", "account", new([new(Supplementary, Kept.Remote)], []), null, null), default);
        await db.Observed.ApplyLocalAsync("o", [new(Supplementary, Folder), new(Private, File)], null, default);
        var stored = db.Pairs.Find("o", PathNames.Key(Private))!;
        await db.Base.RecordAsync("o", [new(stored, RecordKind.Failed, stored.Local, null, null, nameof(TextKey.FailLocalUnreadable), long.MaxValue)], default);
        var all = new List<string?>(); await foreach (var n in db.Pairs.NoticesAsync("o", default)) all.Add(n.Path);
        var next = new List<string?>(); await foreach (var n in db.Pairs.NoticesAsync("o", default, after: PathNames.Key(Private))) next.Add(n.Path);
        Check.Require(all.FirstOrDefault() == Private && all.Contains(Supplementary), $"Notices left the stored key order: {string.Join(" ", all)}");
        Check.Require(next.Contains(Supplementary) && !next.Contains(Private), "The page after the stored notice dropped the derived one");
    }

    // Another Dropbox folder starts the pair afresh, as pair add does: no record of the old folder survives, its own rules stay.
    // Every endpoint change, including a local-only move, needs a new whole-pair first sync.
    private static async Task NewDropboxFolder(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        FirstSyncRange whole = new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Scanned: true), nested = new("A", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes, Scanned: true);
        IgnoreRule kept = new(IgnoreRule.KindName.FileName, "local.txt");
        var pair = new PairDef("e", "Pair A", root, "/Old", "dropbox", "account", new([new("X")], [kept], FirstSyncs: [whole, nested], Removals: [new("X", Side.Local, "5")]), new(1, "1", "old", "ns"), null);
        await db.Pairs.AddAsync(pair, default);
        await db.Pairs.BeginFirstSyncAsync("e", PathNames.Key("a"), default);
        await using (var session = await db.Observed.OpenRepairAsync("e", true, PathNames.Key("a"), default)) { await session.AddDeletedNamesAsync([PathNames.Key("a/gone")], default); await session.MergeAsync(true, true, default); }
        await Synced(db, "e", "A", true); await db.Observed.ApplyRemoteAsync("e", [], "cursor", default);
        RootIds ids = new(2, "2", "new", "ns2"); FirstSyncRange fresh = new("", FirstRunPolicy.DropboxWins, OneSidePolicy.KeepEverything);
        await db.Pairs.AcceptRootsAsync(pair with { ConnectionId = "other", RemoteRoot = "/New" }, ids, fresh, default);
        var moved = db.Pairs.Find("e")!;
        Check.Require(moved is { ConnectionId: "other", RemoteRoot: "/New", Name: "Pair A", LastError: null } && moved.Roots == ids && moved.Rules.FirstSyncs.SequenceEqual([fresh])
            && moved.Rules.Removals.Count == 0 && moved.Rules.Exclusions.Single().Path == "X" && moved.Rules.Ignores.SequenceEqual([kept]), "The moved pair must keep its own rules and start only the chosen first sync");
        Check.Require(db.Pairs.Find("e", PathNames.Key("a")) == null && !await db.Observed.IsDeletedNameAsync("e", PathNames.Key("a/gone"), default) && await db.Observed.RemoteCursorAsync("e", default) == null,
            "Records of the old Dropbox folder survived the move");
        Check.Require(await db.Pairs.SettleAsync("e", fresh, default) && db.Pairs.Find("e")!.Rules.FirstSynced, "A settled whole-pair first sync is recorded on the pair");
        await db.Pairs.AcceptRootsAsync(db.Pairs.Find("e")!, ids, fresh, default); // Start over
        var restarted = db.Pairs.Find("e")!;
        Check.Require(!restarted.FirstSyncDone && restarted.Rules.FirstSynced, "Starting over undid the completed first sync");
        foreach (var target in new[] { restarted with { ConnectionId = "account" }, restarted with { LocalRoot = Path.Combine(root,"Other") }, restarted with { RemoteRoot = "/Other" } }) {
            try { await db.Pairs.AcceptRootsAsync(target, ids, null, default); throw new InvalidOperationException("An endpoint changed without first sync"); }
            catch (InvalidDataException) { Check.Require(db.Pairs.Find("e")!.SameEndpoints(restarted), "A refused move changed the mapping"); }
        }
        // In the reverse order, progress and removal completion must preserve the edit too.
        var removal = new PendingRemoval("X", Side.Local, "5");
        foreach (var editFirst in new[] { false, true }) {
            await db.Pairs.SetRulesAsync("e", _ => restarted.Rules with { FirstSynced = false, Removals = [removal] }, default);
            if (!editFirst) await db.Pairs.FinishRemovalAsync("e", removal, null, default);
            await db.Pairs.SetRulesAsync("e", r => r with { NewFilesOnlineOnly = true }, default);
            if (editFirst) await db.Pairs.FinishRemovalAsync("e", removal, null, default);
            await db.Pairs.MarkScannedAsync("e", fresh, default);
            Check.Require(db.Pairs.Find("e")!.Rules is { NewFilesOnlineOnly: true, Removals.Count: 0, FirstSyncs: [{ Scanned: true }] } &&
                await db.Pairs.SettleAsync("e", fresh, default) && db.Pairs.Find("e")!.Rules is { NewFilesOnlineOnly: true, Removals.Count: 0, FirstSyncs.Count: 0, FirstSynced: true },
                "A completed removal returned or progress undid a later edit");
        }

    }

    // Rows under a rule keep the state they had at the Save: an effect that finishes later records nothing there.
    // A move never lands in, or leaves, a pending range: that range decides its rows itself.
    private static async Task FrozenAndMoves(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("f", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        await db.Observed.ApplyLocalAsync("f", [new("R", Folder), new("R/x.txt", File)], null, default);
        await db.Observed.ApplyRemoteAsync("f", [new("R", CloudFolder), new("R/x.txt", CloudFile)], null, default);
        var inFlight = db.Pairs.Find("f", PathNames.Key("R/x.txt"))!;
        // A failure before the Save leaves retry state that a late result would advance (failure, refusal) or reset (export-only).
        await db.Base.RecordAsync("f", [new(inFlight, RecordKind.Failed, inFlight.Local, inFlight.Remote, null, nameof(TextKey.FailLocalUnreadable), long.MaxValue)], default);
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [new("R", Kept.Local)] }, default);
        var frozen = db.Pairs.Find("f", PathNames.Key("R/x.txt"))!;
        Check.Require(frozen is { Tries: > 0, LastError: not null }, "The frozen row has no retry state for a late result to change");
        foreach (var (kind, note, next) in new[] { (RecordKind.Synced, (string?)null, 0L), (RecordKind.Failed, nameof(TextKey.FailLocalUnreadable), long.MaxValue), (RecordKind.Refused, null, 0L), (RecordKind.ExportOnly, null, 0L) })
        {
            await db.Base.RecordAsync("f", [new(inFlight, kind, inFlight.Local, inFlight.Remote, null, note, next)], default);
            Check.Require(db.Pairs.Find("f", PathNames.Key("R/x.txt")) == frozen, $"A late {kind} result changed a row under the rule");
        }
        var absent = inFlight with { Key = PathNames.Key("R/y.txt"), Path = "R/y.txt" };
        await db.Base.RecordAsync("f", [new(absent, RecordKind.Synced, absent.Local, absent.Remote, null, null, 0)], default);
        Check.Require(db.Pairs.Find("f", absent.Key) == null, "A late success inserted a row under the rule");
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [] }, default);
        await db.Observed.ApplyLocalAsync("f", [new("R", null)], null, default); // Frees the file identity the move below uses.
        await Synced(db, "f", "Out", true); await Synced(db, "f", "Out/m.txt", false);
        await db.Observed.ApplyLocalAsync("f", [new("Out/m.txt", null), new("In", Folder with { FileId = 7 }), new("In/m.txt", File)], null, default);
        async Task<int> Moves(params FirstSyncRange[] ranges)
        {
            await db.Pairs.SetRulesAsync("f", r => r with { FirstSyncs = ranges }, default);
            return DueBatch.Read(db, "f", long.MaxValue, 100, default).Batch.Moves.Count(m => m.From.Key == PathNames.Key("Out/m.txt"));
        }
        Check.Require(await Moves() == 1, "The move fixture does not match a move outside ranges");
        Check.Require(await Moves(new FirstSyncRange("In", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Scanned: true)) == 0, "A move landed inside a pending range");
        Check.Require(await Moves(new FirstSyncRange("Out", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Scanned: true)) == 0, "A move left a pending range");
        // A move that was in flight when a Save froze its destination records nothing there.
        await db.Pairs.SetRulesAsync("f", r => r with { FirstSyncs = [] }, default);
        var move = DueBatch.Read(db, "f", long.MaxValue, 100, default).Batch.Moves.Single(m => m.From.Key == PathNames.Key("Out/m.txt"));
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [new("In", Kept.Both)] }, default);
        await db.Base.RecordAsync("f", [new(move.From, RecordKind.Synced, move.To.Local, move.From.Remote, "In/m.txt", null, 0, move.To)], default);
        Check.Require(db.Pairs.Find("f", PathNames.Key("In/m.txt"))!.Base == null && db.Pairs.Find("f", PathNames.Key("Out/m.txt"))!.Base != null, "An in-flight move recorded into a frozen folder");
        // A scan staged before a Save merges nothing below the newly hidden folder.
        await using (var scan = await db.Observed.OpenRepairAsync("f", false, null, default))
        {
            await scan.AddLocalAsync([new("Q", Folder with { FileId = 31 }), new("Q/late.txt", File with { FileId = 32 })], default);
            await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [new("In", Kept.Both), new("Q", Kept.Both)] }, default);
            await scan.MergeAsync(true, false, default);
        }
        Check.Require(db.Pairs.Find("f", PathNames.Key("Q")) != null && db.Pairs.Find("f", PathNames.Key("Q/late.txt")) == null, "A scan staged before the Save merged a row below the hidden folder");
        // A folder move whose destination became a rule root records nothing: no descendant is seeded or given a baseline there.
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [] }, default);
        foreach (var (name, local, remote) in new[] { ("A", Folder with { FileId = 41 }, CloudFolder with { Id = "a41" }), ("A/k.txt", File with { FileId = 42 }, CloudFile with { Id = "k42" }),
            ("A/Sub", Folder with { FileId = 43 }, CloudFolder with { Id = "s43" }), ("A/Sub/x.txt", File with { FileId = 44 }, CloudFile with { Id = "x44" }) })
        {
            await db.Observed.ApplyLocalAsync("f", [new(name, local)], null, default);
            await db.Observed.ApplyRemoteAsync("f", [new(name, remote)], null, default);
            var row = db.Pairs.Find("f", PathNames.Key(name))!;
            await db.Base.RecordAsync("f", [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        }
        await db.Observed.ApplyLocalAsync("f", [new("A", null), new("B", Folder with { FileId = 41 })], null, default);
        var folderMove = DueBatch.Read(db, "f", long.MaxValue, 100, default).Batch.Moves.Single(m => m.From.Key == PathNames.Key("A"));
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [new("B", Kept.Both)] }, default);
        await db.Base.RecordAsync("f", [new(folderMove.From, RecordKind.Synced, folderMove.To.Local, folderMove.From.Remote, "B", null, 0, folderMove.To)], default);
        Check.Require(db.Pairs.Find("f", PathNames.Key("B/k.txt")) == null && db.Pairs.Find("f", PathNames.Key("A/k.txt"))!.Base != null, "A folder move recorded descendants into a frozen rule root");
        // The same move with a rule only at the nested destination B/Sub: the rest moves, the frozen descendants record nothing there.
        await db.Pairs.SetRulesAsync("f", r => r with { Exclusions = [new("B/Sub", Kept.Both)] }, default);
        await db.Base.RecordAsync("f", [new(folderMove.From, RecordKind.Synced, folderMove.To.Local, folderMove.From.Remote, "B", null, 0, folderMove.To)], default);
        Check.Require(db.Pairs.Find("f", PathNames.Key("B/k.txt"))?.Base != null, "The nested-rule move fixture does not move the parent's other children");
        Check.Require(db.Pairs.Find("f", PathNames.Key("B/Sub/x.txt"))?.Base == null && db.Pairs.Find("f", PathNames.Key("B/Sub"))?.Base == null,
            "A parent folder move recorded descendants into a nested frozen rule");
    }

    // A Save clears the note on a new rule's own root, and a result recorded there after the Save writes none; a removal's notice stays.
    private static async Task StaleRootNotice(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("s", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        await Synced(db, "s", "X.txt", false);
        var key = PathNames.Key("X.txt");
        await db.Base.RecordAsync("s", [new(db.Pairs.Find("s", key)!, RecordKind.Failed, null, null, null, nameof(TextKey.FailLocalInUse), long.MaxValue)], default);
        var inFlight = db.Pairs.Find("s", key)!;
        Check.Require(inFlight.LastError == nameof(TextKey.FailLocalInUse), "The stale-notice fixture stored no note");
        Task Save(Func<PairRules, PairRules> change) => db.Pairs.SaveRulesAsync("s", null, (def, _, _) => (change(def.Rules), Array.Empty<RangeEffect>(), 0), default);
        await Save(r => r with { Exclusions = [new("X.txt", Kept.Both)] });
        var notices = new List<Notice>();
        await foreach (var n in db.Pairs.NoticesAsync("s", default)) notices.Add(n);
        Check.Require(db.Pairs.Find("s", key)!.LastError == null && !notices.Any(n => n.Path == "X.txt"), "A Save kept the old notice on the rule's root");
        await db.Base.RecordAsync("s", [new(inFlight, RecordKind.Failed, null, null, null, nameof(TextKey.FailLocalInUse), long.MaxValue)], default);
        Check.Require(db.Pairs.Find("s", key)!.LastError == null, "A failure recorded after the Save wrote a note on the rule's root");
        await db.Base.RecordAsync("s", [new(inFlight, RecordKind.Synced, inFlight.Local, inFlight.Remote, null, nameof(TextKey.InfoNewestPcWon), 0)], default);
        Check.Require(db.Pairs.Find("s", key)!.LastError == null, "A result recorded after the Save wrote a note on the rule's root");
        await Save(r => r with { Removals = [new("X.txt", Side.Local, "6")] });
        await db.Pairs.FinishRemovalAsync("s", new("X.txt", Side.Local, "6"), nameof(TextKey.FailRemovalLeftItems), default);
        await Save(r => r);
        Check.Require(db.Pairs.Find("s", key)!.LastError == nameof(TextKey.FailRemovalLeftItems), "A Save that kept the rule cleared the removal's notice");
    }
}
