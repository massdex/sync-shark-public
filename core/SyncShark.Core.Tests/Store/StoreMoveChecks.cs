using SyncShark.Core.Decide;
using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>A recorded move takes its rules and its descendants along.</summary>
internal static class StoreMoveChecks
{
    internal static async Task MoveRules(Db db, string p)
    {
        var folder = new LocalFacts(true, 81, 0, 10);
        var remote = new RemoteFacts(true, "folder-id", null, null, 0, 1);
        var rules = new PairRules([new("A/private"), new("A/other"), new("AB/stays")], []);
        async Task Verify(string parent, params string[] alsoLeftOut)
        {
            var actual = (await db.Pairs.ListAsync(default)).Single().Rules.Exclusions;
            Check.Require(actual.SequenceEqual([new Exclusion(parent + "/private"), .. alsoLeftOut.Select(path => new Exclusion(path)), new Exclusion(parent + "/other"), rules.Exclusions[2]]),
                $"Move changed the wrong exclusion paths, below {parent}: {string.Join(", ", actual.Select(e => e.Path))}");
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
        await Verify("C", "B/private"); // Until its folder is renamed on the PC too, the item there stays left out at its old name.
        await Remote(db, p, "alias-folder", remote);
        var from = PathNames.Key("B");
        Check.Require(!DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Any(m => m.From.Key == from), "Ambiguous Dropbox move matched");
        await Remote(db, p, "alias-folder", null);
        await db.Base.RecordAsync(p, [new((await Row(db, p, "B"))!, RecordKind.Synced, folder, remote, "C", null, 0, await Row(db, p, "C"))], default);
        await Verify("C"); // The PC has renamed it, so nothing is left out at the old name any more.
    }

    private static LocalFacts OnPc(int i, bool folder) => new(folder, 60 + i, folder ? 0 : 1, 1);
    private static RemoteFacts InDropbox(int i, bool folder) => new(folder, "id" + i, folder ? null : "rev", folder ? null : "hash" + i, folder ? 0 : 1, 1);

    // A synced folder "m" with these items in it; a name that ends with a slash is a folder.
    private static async Task<(LocalFacts Pc, RemoteFacts Dropbox)[]> SyncedFolder(Db db, string p, string root, params string[] items)
    {
        await db.Pairs.AddAsync(new(p, p, root, "", "dropbox", "account", new([], []), null, null), default);
        var facts = items.Select((item, i) => (OnPc(i, item.EndsWith('/')), InDropbox(i, item.EndsWith('/')))).ToArray();
        for (var i = 0; i < items.Length; i++)
        {
            var path = items[i].TrimEnd('/');
            await Local(db, p, path, facts[i].Item1);
            await Remote(db, p, path, facts[i].Item2);
            await db.Base.RecordAsync(p, [new((await Row(db, p, path))!, RecordKind.Synced, facts[i].Item1, facts[i].Item2, null, null, 0)], default);
        }
        return facts;
    }

    // Dropbox has confirmed our move of a folder, and the app stops right after the record. Each item has the facts of its last sync at the new
    // place, whatever its old place shows, and does not read as deleted. What was already reported at the new place stays; what is left out or
    // has no Dropbox number is not noted. The old place keeps only another item, and nothing of what is left out. Later reports count as always.
    internal static async Task ConfirmedMoveNotesDropbox(string root)
    {
        const string p = "confirmed";
        var store = Path.Combine(root, "confirmed.db");
        string[] items = ["m/", "m/sub/", "m/sub/f", "m/edited", "m/gone", "m/early", "m/left", "m/replaced", "m/unnumbered"];
        LocalFacts pcRoot; RemoteFacts dropboxRoot, file, edited, gone, early, replaced, other;
        await using (var db = await Db.OpenAsync(store, default))
        {
            var facts = await SyncedFolder(db, p, root, items);
            (pcRoot, dropboxRoot) = facts[0]; file = facts[2].Dropbox; edited = facts[3].Dropbox; gone = facts[4].Dropbox; replaced = facts[7].Dropbox;
            early = facts[5].Dropbox with { Rev = "early", Hash = "early" }; other = replaced with { Id = "other", Rev = "other" };
            var unnumbered = (await Row(db, p, "m/unnumbered"))!;
            await db.Base.RecordAsync(p, [new(unnumbered, RecordKind.Split, unnumbered.Local, unnumbered.Remote, null, null, 0)], default);
            await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [new("m/left")] }, default);
            await db.Observed.ApplyLocalAsync(p, [new("m", null), .. items.Select((item, i) => new LocalSeen("n" + item.TrimEnd('/')[1..], facts[i].Pc))], null, default);
            await db.Observed.ApplyRemoteAsync(p, [new("m/edited", edited with { Rev = "edited", Hash = "edited" }), new("m/gone", null), new("n/early", early), new("m/replaced", other)], null, default);
            await db.Base.RecordAsync(p, [new((await Row(db, p, "m"))!, RecordKind.Synced, pcRoot, dropboxRoot, "n", null, 0, await Row(db, p, "n"))], default);
        }
        await using var reopened = await Db.OpenAsync(store, default);
        // The PC still holds what was synced last.
        async Task<Op> Next(string path) => await Row(reopened, p, path) is { } row ? Decider.For(new(row, null, DateTimeOffset.UtcNow, row.Base?.RemoteHash, false, null, null, SettingsParser.Load().CaseRenameSuffix)).Op : throw new InvalidDataException(path);
        var sub = (await Row(reopened, p, "n/sub"))!; var moved = (await Row(reopened, p, "n/sub/f"))!;
        Check.Require(sub.Remote is { IsFolder: true, Id: "id1" } && moved.Remote == file && moved.RemoteName == "f" && moved.Base != null, "An unchanged item is not noted at its new place in Dropbox: " + moved);
        Check.Require(await Next("n/sub") == Op.Record && await Next("n/sub/f") == Op.Record, "An item that Dropbox has not reported yet is not taken for synced");
        Check.Require((await Row(reopened, p, "n/early"))!.Remote == early, "What Dropbox had already reported at the new place was replaced");
        foreach (var (name, last) in new[] { ("edited", edited), ("gone", gone), ("replaced", replaced) })
            Check.Require((await Row(reopened, p, "n/" + name))!.Remote == last && await Next("n/" + name) == Op.Record, "An item does not have the facts of its last sync at the new place: " + name);
        Check.Require(await Row(reopened, p, "m/edited") == null && (await Row(reopened, p, "m/replaced"))?.Remote == other, "The old place kept the moved item, or lost another one");
        Check.Require((await Row(reopened, p, "n/unnumbered"))!.Remote == null, "An item without a Dropbox number was noted at the new place");
        Check.Require(await Row(reopened, p, "m/left") == null && await Row(reopened, p, "n/left") is { Local: not null, Remote: null }, "A left-out item kept its row at the old place, or was noted at the new one");
        await Remote(reopened, p, "n/sub/f", file with { Rev = "later", Hash = "later" });
        Check.Require(await Next("n/sub/f") == Op.Download, "An edit reported at the new place does not arrive");
        await Remote(reopened, p, "n/sub/f", null);
        Check.Require(await Next("n/sub/f") == Op.DeleteLocal, "A deletion reported at the new place does not count");
    }

    // The other direction, a folder moved in Dropbox and then on the PC: only Dropbox says what it holds at the new place.
    internal static async Task MoveOnPcNotesNoDropbox(string root)
    {
        const string p = "reported";
        await using var db = await Db.OpenAsync(Path.Combine(root, "reported.db"), default);
        var facts = await SyncedFolder(db, p, root, "m/", "m/f");
        await db.Observed.ApplyRemoteAsync(p, [new("m", null), new("n", facts[0].Dropbox), new("m/f", facts[1].Dropbox)], null, default);
        await db.Base.RecordAsync(p, [new((await Row(db, p, "m"))!, RecordKind.Synced, facts[0].Pc, facts[0].Dropbox, "n", null, 0, await Row(db, p, "n"))], default);
        Check.Require((await Row(db, p, "n/f"))! is { Local: not null, Remote: null } && (await Row(db, p, "m/f"))?.Remote == facts[1].Dropbox, "A move on the PC noted an item in Dropbox");
    }

    // Only the answer for the very folder that was planned retires what Dropbox had added and brings the notice; a folder that took the old name keeps its items.
    internal static async Task AnswerForAnotherFolder(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "answer.db"), default);
        foreach (var pcMoved in new[] { false, true }) await ReplacedAfterMove(db, root, pcMoved);
        var note = SavedNotice.Of(nameof(TextKey.InfoFolderMovedEdited), "m");
        foreach (var (answered, stands) in new[] { (true, true), (false, true), (true, false) })
        {
            var p = $"answer{answered}{stands}";
            var facts = await SyncedFolder(db, p, root, "m/", "m/f");
            await Local(db, p, "m", null); await Local(db, p, "n", facts[0].Pc);
            await Remote(db, p, "m/new", facts[1].Dropbox with { Id = "added" });
            var source = (await Row(db, p, "m"))!; var target = (await Row(db, p, "n"))!;
            if (!stands) await Remote(db, p, "m", facts[0].Dropbox with { Id = "another" });
            await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, facts[0].Pc, answered ? facts[0].Dropbox : facts[0].Dropbox with { Id = "another" }, "n", note, 0, target)], default);
            Check.Require(await Row(db, p, "m/new") == null == (answered && stands), $"What Dropbox had added, answered {answered}, stands {stands}");
            Check.Require((await Row(db, p, "n"))!.LastError == (answered ? note : null) && (await Row(db, p, "m"))?.LastError == null, $"The notice, answered {answered}, stands {stands}");
        }
    }

    // The old name is taken again before the answer: pruning an empty row cannot clear this notice.
    private static async Task ReplacedAfterMove(Db db, string root, bool pcMoved)
    {
        var p = "replaced" + pcMoved;
        var (local, remote) = (await SyncedFolder(db, p, root, "m/"))[0];
        var note = SavedNotice.Of(nameof(TextKey.InfoFolderMovedEdited), "before");
        await db.Base.RecordAsync(p, [new((await Row(db, p, "m"))!, RecordKind.Synced, local, remote, null, note, 0)], default);
        if (pcMoved) { await Local(db, p, "m", null); await Local(db, p, "n", local); }
        else { await Remote(db, p, "m", null); await Remote(db, p, "n", remote); }
        var source = (await Row(db, p, "m"))!;
        var replacement = OnPc(1, true); var other = InDropbox(1, true);
        if (pcMoved) await Remote(db, p, "m", other);
        else await Local(db, p, "m", replacement);
        Check.Require((await Row(db, p, "m"))?.LastError == note, "The original notice did not reach the move");
        await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, local, remote, "n", null, 0, await Row(db, p, "n"))], default);
        Check.Require(await Row(db, p, "m") is { Base: null, LastError: null } stayed && (pcMoved ? stayed.Remote == other : stayed.Local == replacement) &&
            await Row(db, p, "n") is { Base: not null, LastError: null }, $"PC moved {pcMoved}: a replacement disappeared or inherited the notice");
    }

    // The last question before a deletion in Dropbox names an item that the PC has again in the same kind, whatever is in it now. It does not name one that is still gone, one
    // whose name an item of the other kind has, or a folder of which only a file is back.
    internal static async Task PutBackIsAnswered()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var db = await Db.OpenAsync(Path.Combine(temp.FullName, "put-back.db"), default);
            const string p = "put-back";
            var facts = await SyncedFolder(db, p, temp.FullName, "m/", "m/f"); var (folder, file) = (facts[0].Pc, facts[1].Pc);
            foreach (var (what, path, now, named) in new (string, string, LocalFacts?, string[])[]
            {
                ("the folder is gone", "m", null, []), ("only its file is back", "m/f", file, ["m/f"]), ("another file is there", "m/f", file with { FileId = 90, Size = 5 }, ["m/f"]),
                ("a file is there and cannot be read", "m/f", LocalFacts.Unread(false), ["m/f"]), ("a folder has the name of the file", "m/f", folder with { FileId = 91 }, []),
                ("the folder is back", "m", folder, ["m"]), ("a file has the name of the folder", "m", file with { FileId = 92 }, []),
            })
            {
                await Local(db, p, path, now);
                var moved = await db.Observed.MovedOutAsync(p, [PathNames.Key("m"), PathNames.Key("m/f")], default);
                Check.Require(moved.SetEquals(named.Select(PathNames.Key)), $"{what}: the answer names [{string.Join(", ", moved)}]");
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); temp.Delete(true); }
    }

    private static readonly int MoveStatements = Sql.Get(SqlKey.SeedMove).Split(';').Length + Sql.Get(SqlKey.MoveDescendant).Split(';').Length;

    // A folder move records all its descendants in a fixed number of statements on either side: two descendants or five cost the same.
    internal static async Task FolderMoveStatements(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "move.db"), default);
        var counts = new List<int>();
        foreach (var (pcMoved, files) in new[] { (false, 1), (false, 4), (true, 1), (true, 4) })
        {
            var p = (pcMoved ? "pc" : "cloud") + files;
            string[] items = ["m/", "m/sub/", .. Enumerable.Range(0, files).Select(i => "m/sub/f" + i)];
            var facts = await SyncedFolder(db, p, root, items);
            var tree = items.Select(item => item.TrimEnd('/')).ToArray();
            if (pcMoved) { await Local(db, p, "m", null); await Local(db, p, "n", facts[0].Pc); }
            else { await Remote(db, p, "m", null); await Remote(db, p, "n", facts[0].Dropbox); }
            var source = (await Row(db, p, "m"))!;
            var target = (await Row(db, p, "n"))!;
            if (!pcMoved)
            {
                var pair = db.Pairs.Find(p)!;
                bool Covered() => DueBatch.Covered(db, pair, new(source, target, Side.Remote), default);
                Check.Require(!Covered(), "A parent arrival after a covering tombstone carried unobserved children");
                for (int i = 1; i < tree.Length; i++) await Remote(db, p, "n" + tree[i][1..], facts[i].Dropbox);
                const string child = "n/sub/f0";
                var changed = facts[2].Dropbox with { Rev = "edited", Hash = "different" };
                await Remote(db, p, child, changed);
                Check.Require(Covered(), "A changed revision with the same identity prevented a complete move");
                foreach (var gap in new RemoteFacts?[] { null, changed with { Id = "other" }, changed with { Id = "" },
                    changed with { Size = -1 }, changed with { IsFolder = true } })
                {
                    await Remote(db, p, child, gap);
                    Check.Require(!Covered(), "A missing, unreadable or different descendant was carried");
                }
                await Remote(db, p, child, changed);
                await Local(db, p, child, facts[2].Pc);
                Check.Require(!Covered(), "Occupied destination was carried");
                await Local(db, p, child, null);
                Check.Require(Covered(), "A cleared destination did not become eligible again");
                using var connection = db.Connect();
                using var rename = connection.Connection.CreateCommand();
                rename.CommandText = "ALTER TABLE item RENAME TO unavailable_item"; rename.ExecuteNonQuery();
                try { Check.Require(!Covered(), "A failed coverage read allowed a whole move"); }
                finally { rename.CommandText = "ALTER TABLE unavailable_item RENAME TO item"; rename.ExecuteNonQuery(); }
            }
            var traced = (await StoreTrace.Of(() => db.Base.RecordAsync(p, [new(source, RecordKind.Synced, facts[0].Pc, facts[0].Dropbox, "n", null, 0, target)], default))).Statements;
            // Only the descendant statements ask rule_covers, and on a rename here the one for what Dropbox had added: each must run exactly once, so an inactive trace or a per-descendant loop fails.
            Check.Require(traced.Count(sql => sql.Contains("rule_covers(", StringComparison.Ordinal)) == MoveStatements + (pcMoved ? 1 : 0), "Folder move statements were not traced once each: " + traced.Length);
            counts.Add(traced.Length);
            foreach (var path in tree.Skip(1))
                Check.Require(db.Pairs.Find(p, PathNames.Key("n" + path[1..]))?.Base != null && db.Pairs.Find(p, PathNames.Key(path))?.Base == null, "A folder move left a descendant behind: " + path);
        }
        Check.Require(counts[0] == counts[1] && counts[2] == counts[3], "Folder move statements grew with its descendants: " + string.Join(", ", counts));
    }
}
