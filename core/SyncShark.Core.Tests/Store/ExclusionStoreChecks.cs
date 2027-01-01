using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SQLitePCL;

namespace SyncShark.Core.Tests.Store;

/// <summary>Store side of the exclusion redesign: range-owned deleted names and settle,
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
            await Ranges(Path.Combine(temp.FullName, "ranges.db"), temp.FullName);
            await FrozenAndMoves(Path.Combine(temp.FullName, "frozen.db"), temp.FullName);
            await NewDropboxFolder(Path.Combine(temp.FullName, "endpoint.db"), temp.FullName);
            await KeptRecords(Path.Combine(temp.FullName, "kept.db"), temp.FullName);
            await StaleRootNotice(Path.Combine(temp.FullName, "stale.db"), temp.FullName);
            await EndOfRemoval(Path.Combine(temp.FullName, "ended.db"), temp.FullName);
            await NoticeOrder(Path.Combine(temp.FullName, "order.db"), temp.FullName);
            await StillToSync(Path.Combine(temp.FullName, "waits.db"), temp.FullName);
            foreach (var emptied in new[] { Side.Local, Side.Remote }) await KeptAlone(Path.Combine(temp.FullName, $"alone{emptied}.db"), temp.FullName, emptied);
            await Check.All([.. new[] { Side.Local, Side.Remote }.SelectMany(emptied => new[] { "started", "absent", "not synced" }.Select(how =>
                new Check($"{emptied}, {how}", () => LeftAside(Path.Combine(temp.FullName, $"aside{emptied}{how}.db"), temp.FullName, emptied, how, oneSide: how != "not synced"))))]);
            foreach (var top in new[] { "", "P" }) await PlainRanges(Path.Combine(temp.FullName, $"plain{top}.db"), temp.FullName, top);
            await ManyFoldersChecks.Run(Path.Combine(temp.FullName, "many.db"), temp.FullName);
            await PageCost(Path.Combine(temp.FullName, "page.db"), temp.FullName);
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
        // A first sync asks this for every file found only on the PC.
        var asked = await StoreTrace.Of(async () => { foreach (var name in new[] { "a/y", "a/b/x", "a/b/z" }) await db.Observed.IsDeletedNameAsync("p", PathNames.Key(name), default); });
        Check.Require(asked.Connections == 0, $"Asking for deleted names opened {asked.Connections} connections");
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
        await foreach (var n in db.Notices.NoticesAsync("p", default)) notices.Add(n);
        Check.Require(notices.Any(n => n is { Path: "D", Error: nameof(TextKey.InfoAppearedOnPc) }), "D* shows the derived special-case notice");
        await db.Pairs.FinishRemovalAsync("p", new("D", Side.Local, "5"), nameof(TextKey.FailRemovalLeftItems), default);
        await db.Pairs.SetRulesAsync("p", r => r with { Removals = [new("D", Side.Local, "5")] }, default);
        await db.Pairs.FinishRemovalAsync("p", new("D", Side.Local, "5"), nameof(TextKey.FailRemovalLeftItems), default);
        notices.Clear(); await foreach (var n in db.Notices.NoticesAsync("p", default)) notices.Add(n);
        Check.Require(db.Pairs.Find("p")!.Rules.Removals.Count == 0 && notices.Any(n => n is { Path: "D", Error: nameof(TextKey.FailRemovalLeftItems) }), "A refused removal shows its notice on the rule's root");
        Check.Require(await db.Pairs.IgnoreAsync("p", "d", default, mute:true), "Could not mute the rule root");
        notices.Clear(); await foreach (var n in db.Notices.NoticesAsync("p", default)) notices.Add(n);
        var open = await db.Notices.NoticeCountsAsync("p", false, default);
        var hidden = await db.Notices.NoticeCountsAsync("p", true, default);
        Check.Require(notices.All(n=>n.Path!="D") && !open!.ContainsKey(nameof(TextKey.InfoAppearedOnPc)) && !open.ContainsKey(nameof(TextKey.FailRemovalLeftItems)) &&
            hidden![nameof(TextKey.MutedItem)] == 1, "A stored and a derived issue must yield just one marker");
        Check.Require(await db.Pairs.IgnoreAsync("p", "D", default, false, nameof(TextKey.MutedItem)) &&
            (await db.Notices.NoticesAsync("p", default).ToListAsync()).Count(n=>n.Path=="D" && n.IsFolder)==2, "Restore did not show both current folder issues");
        // Rename: a rule root renamed on one side keeps its rule at the old path too; a destination record is kept.
        await db.Write(c => { PairStore.MoveExclusions(c, "p", "N", "M", tree: true, copy: true); return 0; }, default);
        Check.Require(db.Pairs.Find("p")!.Rules.Exclusions.Select(e => e.Path).Order().SequenceEqual(["D", "M", "N"]), "A one-side rename copies the rule");
        // The rule at N gets another kept side than its copy, so the rule left at M shows whose it is.
        await db.Pairs.SetRulesAsync("p", r => r with { Exclusions = [.. r.Exclusions.Select(e => e.Path == "N" ? e with { Kept = Kept.Local, Since = null } : e)] }, default);
        var destination = db.Pairs.Find("p")!.Rules.Exclusions.Single(e => e.Path == "M");
        await db.Write(c => { PairStore.MoveExclusions(c, "p", "N", "M", tree: true); return 0; }, default);
        Check.Require(db.Pairs.Find("p")!.Rules.Exclusions.Select(e => e.Path).Order().SequenceEqual(["D", "M"]), "A move onto a recorded path keeps one record");
        Check.Require(db.Pairs.Find("p")!.Rules.Exclusions.Single(e => e.Path == "M") == destination, "The rule that moved onto a recorded path replaced the one there");
        var one = PathNames.Key("a/new.txt");
        Check.Require(db.Pairs.Counts("p", PathNames.Key("a"), Side.Local) == (1, 3) && db.Pairs.Counts("p", one, Side.Local) == (1, 3) && db.Pairs.Counts("p", one, Side.Remote) == (0, 0),
            "Save box counts come from one range aggregate of records: a file counts itself on the side that has it, a folder does not");
        // On the PC a file takes the place of a left-out folder, whose file stays recorded: the count is of the new file alone. Dropbox still has the folder.
        await db.Observed.ApplyLocalAsync("p", [new("S", Folder with { FileId = 20 }), new("S/x.txt", File with { FileId = 21 })], null, default);
        await db.Observed.ApplyRemoteAsync("p", [new("S", CloudFolder), new("S/x.txt", CloudFile)], null, default);
        await db.Pairs.SetRulesAsync("p", r => r with { Exclusions = [.. r.Exclusions, new("S")] }, default);
        await db.Observed.ApplyLocalAsync("p", [new("S", File with { FileId = 22, Size = 5 })], null, default);
        var place = PathNames.Key("S");
        Check.Require(db.Pairs.Find("p", PathNames.Key("S/x.txt"))?.Local != null, "Setup: the file of the replaced folder is no longer recorded");
        Check.Require(db.Pairs.Counts("p", place, Side.Local) == (1, 5) && db.Pairs.Counts("p", place, Side.Remote) == (1, 3), "A file in the place of a left-out folder counted what the folder had, or the folder in Dropbox did not count its file");
        foreach (var (old, from) in new[] { ("Cafe\u0301", "Café"), ("Café", "Cafe\u0301") })
        {
            await db.Pairs.SetRulesAsync("p", _ => new([new(old + "/hold"), new("Cafés/next")], [],
                FirstSyncs: [parent with { Path = old + "/child" }], Removals: [new(old + "/hold", Side.Remote, "id")]), default);
            var before = db.Pairs.Find("p")!.Rules;
            await db.Write(c => { PairStore.MoveExclusions(c, "p", from, "de\u0301part", tree: false); return 0; }, default);
            var kept = db.Pairs.Find("p")!.Rules;
            Check.Require(kept.Exclusions.SequenceEqual(before.Exclusions) && kept.FirstSyncs.SequenceEqual(before.FirstSyncs) && kept.Removals.SequenceEqual(before.Removals),
                "The move of a file changed a rule, a first sync or a removal below its name");
            await db.Write(c => { PairStore.MoveExclusions(c, "p", from, "de\u0301part", tree: true); return 0; }, default);
            var moved = db.Pairs.Find("p")!.Rules;
            Check.Require(moved.Exclusions.Select(e => e.Path).SequenceEqual(["départ/hold", "Cafés/next"]) &&
                moved.FirstSyncs.Single().Path == "départ/child" && moved.FirstSyncs.Single().Since > since && moved.Removals.Single() == new PendingRemoval("départ/hold", Side.Remote, "id"), "A move sliced a different spelling or consumed its neighbor");
        }
    }

    // A removal ends before a feed tells of it, and the folder is ticked again with choices that delete the kept copy. Whether its copy went or
    // stayed, or another folder was made at the name meanwhile, it syncs by the ordinary rules; the choices never count.
    private static async Task EndOfRemoval(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        var key = PathNames.Key("D");
        foreach (var side in new[] { Side.Local, Side.Remote }) foreach (var (what, stayed, another) in new[] { ("gone", false, false), ("stayed", true, false), ("another", false, true) })
        {
            var id = side + what; var pc = side == Side.Local;
            await db.Pairs.AddAsync(new(id, id, root, "", "dropbox", "account", new([], []), null, null), default);
            await Synced(db, id, "D", true);
            await db.Pairs.SetRulesAsync(id, r => r.KeepOneSide("D", pc ? Kept.Remote : Kept.Local, db.Pairs.Find(id, key)).Rules, default);
            if (another && pc) await db.Observed.ApplyLocalAsync(id, [new("D", Folder with { FileId = 9 })], null, default);
            if (another && !pc) await db.Observed.ApplyRemoteAsync(id, [new("D", CloudFolder with { Id = "other" })], null, default);
            await db.Pairs.FinishRemovalAsync(id, db.Pairs.Find(id)!.Rules.Removals.Single(), stayed ? nameof(TextKey.FailRemovalLeftItems) : null, default);
            var row = db.Pairs.Find(id, key)!;
            var (emptied, kept) = pc ? (row.Local != null, row.Remote != null) : (row.Remote != null, row.Local != null);
            Check.Require(kept && emptied == (stayed || another), $"{id}: after the removal the emptied side has a copy: {emptied}, the kept side: {kept}");
            var again = FolderStatePlan.Evaluate([new("D", FolderStateChange.Synced, pc ? OptionKeys.PcValue : OptionKeys.DropboxValue, FolderStateChange.Match)],
                SettingsParser.Load(), db.Pairs.Find(id)!, [row], DateTimeOffset.UnixEpoch, false, _ => []);
            Check.Require(again.Rules.FirstSyncs.Single() is { Differs: FirstRunPolicy.NewestWins, OneSide: OneSidePolicy.KeepEverything } && again.Rows.Single().Appeared == (stayed || another),
                $"{id}: ticked again: {again.Rules.FirstSyncs.Single()}, appeared {again.Rows.Single().Appeared}");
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
        var all = new List<string?>(); await foreach (var n in db.Notices.NoticesAsync("o", default)) all.Add(n.Path);
        var next = new List<string?>(); await foreach (var n in db.Notices.NoticesAsync("o", default, after: PathNames.Key(Private))) next.Add(n.Path);
        Check.Require(all.FirstOrDefault() == Private && all.Contains(Supplementary), $"Notices left the stored key order: {string.Join(" ", all)}");
        Check.Require(next.Contains(Supplementary) && !next.Contains(Private), "The page after the stored notice dropped the derived one");
    }

    // A page that touches no rule runs the same statements with 10 left-out folders as with 100.
    private static async Task PageCost(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        async Task<(int Pc, int Dropbox)> Page(int rules)
        {
            var p = "rules" + rules;
            var names = Enumerable.Range(1, rules).Select(i => "Parent/Out" + i).Prepend("Parent").ToArray();
            await db.Pairs.AddAsync(new(p, "Pair A", root, "", "dropbox", "account", new([.. names.Skip(1).Select(n => new Exclusion(n))], []), null, null), default);
            await db.Observed.ApplyLocalAsync(p, [.. names.Select((n, i) => new LocalSeen(n, Folder with { FileId = 100 + i }))], null, default);
            await db.Observed.ApplyRemoteAsync(p, [.. names.Select((n, i) => new RemoteSeen(n, CloudFolder with { Id = "id" + i }))], null, default);
            Check.Require(db.Pairs.Find(p, PathNames.Key(names[^1])) is { Local: not null, Remote: not null }, "The left-out folders of the page cost fixture were not recorded");
            var pc = await StoreTrace.Of(() => db.Observed.ApplyLocalAsync(p, [new("plain.txt", File)], null, default));
            var dropbox = await StoreTrace.Of(() => db.Observed.ApplyRemoteAsync(p, [new("plain.txt", CloudFile)], null, default));
            return (pc.Statements.Length, dropbox.Statements.Length);
        }
        var (few, many) = (await Page(10), await Page(100));
        Console.WriteLine($"Statements of a page with one file: 10 rules={few} 100 rules={many}");
        Check.Require(few.Pc > 0 && few.Dropbox > 0 && few == many, $"A page's statements grew with the left-out folders: {few} -> {many}");
    }

    // What an untick waits for: an item that is due, or is tried again without a notice that it did not sync. The pair's clean rows cost nothing.
    private static async Task StillToSync(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("w", "Pair A", root, "", "dropbox", "account", new([new("Out")], []), null, null), default);
        long id = 100;
        foreach (var folder in new[] { "A", "AB", "Out" }) await db.Observed.ApplyLocalAsync("w", [new(folder, Folder with { FileId = id++ }), new(folder + "/file", File with { FileId = id++ })], null, default);
        string[] Waits(params string[] folders) => [.. db.Pairs.StillToSync("w", [.. folders.Select(PathNames.Key)]).Order(StringComparer.Ordinal)];
        Check.Require(Waits("A", "AB", "Out", "None").SequenceEqual([PathNames.Key("A"), PathNames.Key("AB")]), "A new file does not wait, or something in a left-out or empty place does");
        async Task Note(string? note, long next)
        {
            foreach (var name in new[] { "A", "A/file" })
            {
                var row = db.Pairs.Find("w", PathNames.Key(name))!;
                await db.Base.RecordAsync("w", [new(row, note == null ? RecordKind.Waiting : RecordKind.Failed, row.Local, null, null, note, next)], default);
            }
        }
        long later = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
        foreach (var (note, next, waits) in new (string?, long, bool)[] { (null, later, true), (nameof(TextKey.InfoNewestPcWon), later, true), (nameof(TextKey.FailLocalInUse), later, true),
            (nameof(TextKey.FailLocalInUse), 0, true), (nameof(TextKey.FailNameForbidden), long.MaxValue, false) })
        {
            await Note(note, next);
            Check.Require(Waits("A").Length == (waits ? 1 : 0), $"An item with {note ?? "no notice"}, tried at {next}, {(waits ? "does not wait" : "waits")}");
        }
        foreach (var range in new[] { "", "A", "A/file" })
        {
            await db.Pairs.SetRulesAsync("w", r => r with { FirstSyncs = [new(range, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
            Check.Require(Waits("A").Length == 1, $"A first sync of '{range}' that has not looked yet is not waited for");
        }
        await db.Pairs.SetRulesAsync("w", r => r with { FirstSyncs = [] }, default);
        var asked = await StoreTrace.Of(() => { Waits("A", "AB", "None"); return Task.CompletedTask; });
        Check.Require(asked.Connections == 1, $"Asking for three folders opened {asked.Connections} connections");
    }

    // In a folder that waits to leave one side, only a read item without a record that this side lacks is not due, not counted and not waited for.
    private static async Task KeptAlone(string path, string root, Side emptied)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("p", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        var numbers = new List<string>();
        // Stores a file, or without a size a folder, on the side that keeps the folder, on the emptied one, or on both.
        async Task Seen(string item, bool kept, bool other, long? size = 1)
        {
            if (!numbers.Contains(item)) numbers.Add(item);
            var id = numbers.IndexOf(item) + 1;
            if (emptied == Side.Local ? other : kept) await db.Observed.ApplyLocalAsync("p", [new(item, new(size == null, id, size ?? 0, 1))], null, default);
            if (emptied == Side.Local ? kept : other)
                await db.Observed.ApplyRemoteAsync("p", [new(item, size == null ? CloudFolder with { Id = "id" + id } : CloudFile with { Id = "id" + id, Size = (long)size })], null, default);
        }
        Task Leave(params string[] folders) => db.Pairs.SetRulesAsync("p", r => r with { Removals = [.. folders.Select(f => new PendingRemoval(f, emptied))] }, default);
        async Task Due(string when, params string[] expected)
        {
            var due = DueBatch.Read(db, "p", db.NowMs, int.MaxValue, default).Batch.Rows.Select(r => r.Path).Order(StringComparer.Ordinal).ToArray();
            var counted = await DueBatch.CountWaiting(db, db.Pairs.Find("p")!, db.NowMs, default);
            Check.Require(due.SequenceEqual(expected) && counted == expected.Length, $"{emptied}, {when}: due are {string.Join(", ", due)}, counted {counted}");
        }
        int Waits(string folder, bool starting) => db.Pairs.StillToSync("p", [PathNames.Key(folder)], starting).Count;
        await Seen("P", true, false, null);
        await Seen("P/F", true, false, null);
        await Seen("P/F/alone", true, false);
        await Seen("P/Beside", true, false);
        await Seen("P/F/emptied", false, true);
        await Seen("P/F/both", true, true);
        await Seen("P/F/synced", true, true);
        var row = db.Pairs.Find("p", PathNames.Key("P/F/synced"))!;
        await db.Base.RecordAsync("p", [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        if (emptied == Side.Local) await db.Observed.ApplyLocalAsync("p", [new("P/F/synced", null)], null, default);
        else await db.Observed.ApplyRemoteAsync("p", [new("P/F/synced", null)], null, default);
        string[] all = ["P", "P/Beside", "P/F", "P/F/alone", "P/F/both", "P/F/emptied", "P/F/synced"];
        await Due("before the untick", all);
        await Leave("P/F");
        await Due("while the folder waits", "P", "P/Beside", "P/F/both", "P/F/emptied", "P/F/synced");
        Check.Require(Waits("P/F", true) == 1, $"{emptied}: the removal starts before the folder has synced");
        await Leave();
        await Due("ticked again", all);

        // With nothing but such items the folder waits for nothing, until one of them cannot be read.
        await db.Pairs.AddAsync(new("other", "Pair B", root, "", "dropbox", "account", new([], []), null, null), default);
        await Seen("G", true, false, null);
        await Seen("G/alone", true, false);
        FirstSyncRange whole = new("", FirstRunPolicy.NewestWins, OneSidePolicy.MatchExactly, Scanned: true), part = new("G", FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, Scanned: true);
        await db.Pairs.SetRulesAsync("p", r => r with { FirstSyncs = [whole, part] }, default);
        await Leave("G", "P");
        Check.Require((Waits("G", true), Waits("G", false)) == (0, 1), $"{emptied}: the start waits for what stays away, or a Save takes it for synced");
        Check.Require(!await db.Pairs.SettleAsync("p", whole, default) && await db.Pairs.SettleAsync("p", part, default), $"{emptied}: what stays away holds the first sync of its folder");
        foreach (var name in new[] { "P/F/both", "P/F/emptied", "P/F/synced" })
        {
            var due = db.Pairs.Find("p", PathNames.Key(name))!;
            await db.Base.RecordAsync("p", [new(due, RecordKind.Synced, due.Local, due.Remote, null, null, 0)], default);
        }
        await Due("with nothing but what stays away");
        Check.Require(await db.Observed.NextDueAsync("p", default) == null, $"{emptied}: a next try is planned for what stays away");
        Check.Require(await db.Pairs.SettleAsync("p", whole, default), $"{emptied}: what stays away holds the first sync of the pair");
        await Seen("G/unread", true, false, -1);
        Check.Require(Waits("G", true) == 1, $"{emptied}: the removal starts although an item could not be read");
    }

    /// <summary>The items that are marked as due, whether a rule leaves them out or not.</summary>
    internal static string[] Marked(Db db, string p)
    {
        using var c = db.Connect();
        using var cmd = c.Connection.CreateCommand();
        cmd.CommandText = "SELECT path FROM item WHERE pair_id=$p AND dirty=1 ORDER BY path";
        cmd.Parameters.AddWithValue("$p", p);
        using var rows = cmd.ExecuteReader();
        var found = new List<string>();
        while (rows.Read()) found.Add(rows.GetString(0));
        return [.. found];
    }

    // From the Save that leaves a folder out, what one side alone has in it without a record is not marked as due, so no read of due items passes it. What
    // could not be read, what both sides have and what has a record keep their mark. Ticked again, whole or in part, or renamed first, it is due again.
    private static async Task LeftAside(string path, string root, Side emptied, string how, bool oneSide)
    {
        await using var db = await Db.OpenAsync(path, default);
        var steps = new List<(long Due, long Next)>();
        foreach (var size in new[] { 20, 200 })
        {
            var p = "p" + size;
            var at = $"{emptied}, {how}, {size}";
            await db.Pairs.AddAsync(new(p, p, root, "", "dropbox", "account", new([], []), null, null), default);
            long id = 0;
            LocalSeen Local(string item, bool folder, long length = 1) => new(item, new(folder, ++id, folder ? 0 : length, 1));
            RemoteSeen Remote(string item, bool folder, long length = 1) => new(item, folder ? CloudFolder with { Id = p + ++id } : CloudFile with { Id = p + ++id, Size = length });
            Task Kept(params (string Item, bool Folder, long Length)[] seen) => emptied == Side.Local ? db.Observed.ApplyRemoteAsync(p, [.. seen.Select(s => Remote(s.Item, s.Folder, s.Length))], null, default)
                : db.Observed.ApplyLocalAsync(p, [.. seen.Select(s => Local(s.Item, s.Folder, s.Length))], null, default);
            Task Other(params (string Item, bool Folder)[] seen) => emptied == Side.Local ? db.Observed.ApplyLocalAsync(p, [.. seen.Select(s => Local(s.Item, s.Folder))], null, default)
                : db.Observed.ApplyRemoteAsync(p, [.. seen.Select(s => Remote(s.Item, s.Folder))], null, default);
            string[] alone = [.. Enumerable.Range(0, size).Select(i => "F/alone" + i)];
            await Kept([("F", true, 0), ("F/In", true, 0), ("F/In/alone", false, 1), .. alone.Select(a => (a, false, 1L)), ("F/both", false, 1), ("F/recorded", false, 1), ("F/unread", false, -1), ("T", false, 1)]);
            await Other(("F/both", false), ("F/recorded", false));
            if (how != "absent") await Other(("F", true));
            if (how == "started")
            {
                var row = db.Pairs.Find(p, PathNames.Key("F/recorded"))!;
                await db.Base.RecordAsync(p, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0, Again: true)], default);
            }
            string[] stay = [.. how != "absent" ? new[] { "F" } : [], "F/both", "F/recorded", "F/unread", "T"];
            var kept = emptied == Side.Local ? SyncShark.Core.Contracts.Kept.Remote : SyncShark.Core.Contracts.Kept.Local;
            var key = PathNames.Key("F");
            await db.Pairs.SaveRulesAsync<int>(p, null, (pair, find, _) =>
            {
                if (!oneSide) return (pair.Rules with { Exclusions = [new("F")] }, [new(key, BaseClear.All, false)], 0);
                var (rules, effect) = pair.Rules.KeepOneSide("F", kept, find(key));
                Check.Require(rules.Removals.Any(r => r.Started) == (how == "started"), at + ": the setup has another removal");
                return (rules, effect == null ? [] : [effect], 0);
            }, default);
            void Marks(string when, params string[] expected)
            {
                var marked = Marked(db, p);
                Check.Require(marked.ToHashSet().SetEquals(expected), $"{at}, {when}: marked as due are {marked.Length}: {string.Join(", ", marked.Take(12))}");
            }
            Marks("left out", stay);
            using (var c = db.Connect())
            {
                ObservedStore.Scope(c, p);
                long Count(SqlKey sql, params (string, object?)[] args)
                {
                    using var cmd = c.Cmd(sql, args);
                    long counted = 0;
                    raw.sqlite3_progress_handler(c.Connection.Handle!, 1, _ => { counted++; return 0; }, null);
                    using (var rows = cmd.ExecuteReader()) while (rows.Read()) { }
                    raw.sqlite3_progress_handler(c.Connection.Handle!, 0, null, null);
                    return counted;
                }
                steps.Add((Count(SqlKey.Due, ("p", p), ("now", db.NowMs), ("limit", 100)), Count(SqlKey.NextDue, ("p", p), ("after", long.MinValue))));
            }
            if (!oneSide) continue;
            foreach (var removal in db.Pairs.Find(p)!.Rules.Removals) await db.Pairs.FinishRemovalAsync(p, removal, null, default);
            Marks("after the removal", stay);

            // One file is ticked: each other item gets a rule of its own, and nothing under those rules is marked. Then the next one, then a folder.
            async Task Tick(string item, IReadOnlyList<string> children) => await db.Pairs.SaveRulesAsync<int>(p, null, (pair, find, _) =>
            {
                var (rules, effects, _) = FolderStatePlan.Evaluate([new(item, FolderStateChange.Synced)], SettingsParser.Load(), pair, [], DateTimeOffset.UnixEpoch, false, _ => children);
                return (rules, effects, 0);
            }, default);
            await Tick(alone[0], [.. alone.Select(PathNames.Name), "In", "both", "recorded", "unread"]);
            Marks("one file is ticked", [.. stay, "F", alone[0]]);
            await Tick(alone[1], []);
            Marks("another one is ticked", [.. stay, "F", alone[0], alone[1]]);
            // The user renames the folder that is still left out on the side that has it. Its new name and what is in it come before the rule.
            var (folder, inner) = (db.Pairs.Find(p, PathNames.Key("F/In"))!, db.Pairs.Find(p, PathNames.Key("F/In/alone"))!);
            if (emptied == Side.Local) await db.Observed.ApplyRemoteAsync(p, [new("F/In", null), new("F/Out", folder.Remote), new("F/Out/alone", inner.Remote)], null, default);
            else await db.Observed.ApplyLocalAsync(p, [new("F/In", null), new("F/Out", folder.Local), new("F/Out/alone", inner.Local)], null, default);
            Check.Require(db.Pairs.Find(p)!.Rules.Exclusions.Any(e => e.Path == "F/Out"), at + ": the rule did not follow its folder");
            Check.Require(!Marked(db, p).Any(m => m.StartsWith("F/Out", StringComparison.Ordinal)), $"{at}: the renamed folder is marked as due: {string.Join(", ", Marked(db, p).Take(12))}");
            await Tick("F/Out", []);
            Check.Require(Marked(db, p).Contains("F/Out/alone"), at + ": a file of the renamed folder did not become due with the tick");
        }
        Check.Require(steps[0] == steps[1], $"{emptied}, {how}: the reads of due items grow with what is left aside: {steps[0]} and {steps[1]} steps");
    }

    // A first sync that decides as none does ends after the one above it, and holds that one only by its work.
    private static async Task PlainRanges(string path, string root, string top)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("p", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        const string Item = "P/F/a";
        FirstSyncRange above = new(top, FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, Scanned: true);
        FirstSyncRange plain = new("P/F", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, DateTimeOffset.UnixEpoch, true);
        var own = plain with { OneSide = OneSidePolicy.RespectDeletes };
        Task Set(params FirstSyncRange[] ranges) => db.Pairs.SetRulesAsync("p", r => r with { FirstSyncs = ranges }, default);
        Task Record(RecordKind kind, string? note = null, long next = 0)
        {
            var row = db.Pairs.Find("p", PathNames.Key(Item))!;
            return db.Base.RecordAsync("p", [new(row, kind, row.Local, row.Remote, null, note, next)], default);
        }
        // Asks each first sync in turn whether it ends, and then which are left.
        async Task Ends(string when, string left, params (FirstSyncRange Range, bool Ends)[] asked)
        {
            foreach (var (range, ends) in asked)
                Check.Require(await db.Pairs.SettleAsync("p", range, default) == ends, $"'{top}', {when}: the first sync of '{range.Path}' {(ends ? "does not end" : "ends")}");
            var open = string.Join(" ", db.Pairs.Find("p")!.Rules.FirstSyncs.Select(r => $"'{r.Path}'"));
            Check.Require(open == left, $"'{top}', {when}: open are {open}");
        }
        var both = $"'P/F' '{top}'";
        await db.Observed.ApplyLocalAsync("p", [new(Item, File)], null, default);
        await db.Observed.ApplyRemoteAsync("p", [new(Item, CloudFile)], null, default);
        await Set(plain, above);
        await Ends("an item is due", both, (plain, false), (above, false));
        await Record(RecordKind.Failed, nameof(TextKey.FailLocalInUse), db.NowMs + 1);
        await Ends("an item is tried again", both, (plain, false), (above, false));
        await Record(RecordKind.Synced);
        await Set(plain with { Scanned = false }, above);
        await Ends("the folder was not scanned", both, (above, false));
        await Set(plain, above);
        await Ends("everything has synced", "", (plain, false), (above, true), (plain, true));
        await db.Observed.ApplyLocalAsync("p", [new(Item, File with { MtimeTicks = File.MtimeTicks + 1 })], null, default);
        await Record(RecordKind.Failed, nameof(TextKey.FailNameForbidden), long.MaxValue);
        await Set(plain, above);
        await Ends("an item is not tried again", "", (plain, false), (above, true), (plain, true));
        // One with choices of its own holds those above it until it ends, and waits for none of them.
        await Set(own, above);
        await Ends("it has choices of its own", "", (above, false), (own, true), (above, true));
        if (top.Length != 0) return;
        var between = plain with { Path = "P" };
        await Set(above, between, own);
        await Ends("three are in each other", "", (above, false), (between, false), (own, true), (between, false), (above, true), (between, true));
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
        await db.Pairs.AcceptRootsAsync(moved with { RemoteRoot = "/Next", Rules = moved.Rules with { Removals = [new("Y", Side.Remote), new("Z", Side.Remote, "old")] } }, ids, fresh, default);
        Check.Require(db.Pairs.Find("e")!.Rules.Removals.SequenceEqual([new("Y", Side.Remote)]), "A move dropped the removal chosen for the new folder, or kept one that names a copy in the old one");
        await db.Pairs.AcceptRootsAsync(moved, ids, fresh, default);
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
    // A move never lands in, or leaves, a folder whose scan for a first sync has not ended: that first sync decides its rows. After the scan it is a move.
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
        foreach (var scanned in new[] { false, true })
            foreach (var folder in new[] { "In", "Out" })
                Check.Require(await Moves(new FirstSyncRange(folder, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Scanned: scanned)) == (scanned ? 1 : 0), $"A move with {folder} in a first sync, scanned {scanned}, was taken wrongly");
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

    // A folder that syncs again under Keep everything loses its records; what stays left out in it keeps its own for its own Sync again.
    private static async Task KeptRecords(string path, string root)
    {
        await using var db = await Db.OpenAsync(path, default);
        await db.Pairs.AddAsync(new("k", "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        foreach (var (name, folder) in new[] { ("A", true), ("A/x.txt", false), ("A/out", true), ("A/out/y.txt", false), ("B.txt", false) }) await Synced(db, "k", name, folder);
        await db.Pairs.SaveRulesAsync<int>("k", null, (pair, _, _) => (pair.Rules with { Exclusions = [new("A/out", Kept.Both)] }, [new(PathNames.Key("A"), BaseClear.All, true)], 0), default);
        bool Recorded(string name) => db.Pairs.Find("k", PathNames.Key(name))!.Base != null;
        Check.Require(!Recorded("A") && !Recorded("A/x.txt") && Recorded("A/out") && Recorded("A/out/y.txt") && Recorded("B.txt"), "Sync again cleared the records of what stays left out or outside, or kept its own");
        await db.Pairs.SaveRulesAsync<int>("k", null, (pair, _, _) => (pair.Rules, [new(PathNames.Key("A/out"), BaseClear.All, false)], 0), default);
        Check.Require(!Recorded("A/out") && !Recorded("A/out/y.txt"), "A folder that is left out kept the records its own Save clears");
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
        await foreach (var n in db.Notices.NoticesAsync("s", default)) notices.Add(n);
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
