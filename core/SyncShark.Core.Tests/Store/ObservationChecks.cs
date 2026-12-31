using SyncShark.Core.Decide;
using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>What one page of observations stores, on the shared store of <see cref="StoreChecks"/>.</summary>
internal static class ObservationChecks
{
    // A round and a write in flight: the round waits for that write's commit, and sees its rows and settings of one moment.
    internal static async Task RoundWithSettingsWrite(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "round.db"), default);
        const string p = "round";
        await db.Pairs.AddAsync(new(p, "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writing = Task.Run(() => db.Write(c =>
        {
            var pair = PairStore.One(c, p);
            PairStore.Save(c, pair with { Rules = pair.Rules with { Exclusions = [new Exclusion("B")] } });
            entered.Set(); release.Wait();
            return 0;
        }, default));
        Check.Require(entered.Wait(Check.HangLimit), "The write did not start");
        (DueBatch Batch, long? NextDueMs)? round = null;
        var reader = new Thread(() => round = DueBatch.Read(db, p, 1, 10, default)) { IsBackground = true };
        reader.Start();
        var ranDuringWrite = reader.Join(100);
        release.Set();
        Check.Require(writing.Wait(Check.HangLimit) && reader.Join(Check.HangLimit), "The round and the write did not end");
        Check.Require(!ranDuringWrite, "A round ran while a write held the store, so its rows and settings could differ");
        Check.Require(round is { Batch.Pair.Rules.Exclusions: [var rule] } && rule.Path == "B", "The round did not see the committed settings and rows together");
    }

    // A file in Dropbox and a folder on this device share one name; the folder has a pending first sync and removal.
    // A choice goes with its folder: a renamed file leaves it with the folder, and a renamed folder takes it along on either side.
    internal static Task ChoiceStaysWithFolder(string root) => Check.All(
        new("file renamed in Dropbox", () => FileRenameKeepsFolderChoices(root)),
        new("folder renamed on the PC", () => FolderRenamedOnPcTakesChoices(root)),
        new("folder renamed in Dropbox", () => FolderRenamedInDropboxTakesChoices(root)));

    private static async Task<Db> ClashStore(string root, string file)
    {
        var db = await Db.OpenAsync(Path.Combine(root, file), default);
        const string p = "choice";
        await db.Pairs.AddAsync(new(p, "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        var range = new FirstSyncRange("A", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [new("A/other")], FirstSyncs = [range], Removals = [new PendingRemoval("A", Side.Local)] }, default);
        return db;
    }

    private static async Task FileRenameKeepsFolderChoices(string root)
    {
        await using var db = await ClashStore(root, "choice-file.db");
        const string p = "choice";
        var folder = new LocalFacts(true, 701, 0, 1);
        var file = new RemoteFacts(false, "fileA", "r1", "h1", 2, 3);
        await Local(db, p, "A", folder);
        await Remote(db, p, "A", file);
        await db.Observed.ApplyRemoteAsync(p, [new("A", null), new("B", file)], null, default);
        ChoicesAt("A", db.Pairs.Find(p)!.Rules, "The renamed file took the folder's choices");
    }

    private static async Task FolderRenamedOnPcTakesChoices(string root)
    {
        await using var db = await ClashStore(root, "choice-pc.db");
        const string p = "choice";
        var folder = new LocalFacts(true, 701, 0, 1);
        await Local(db, p, "A", folder);
        await Remote(db, p, "A", new RemoteFacts(false, "fileA", "r1", "h1", 2, 3));
        await db.Observed.ApplyLocalAsync(p, [new("A", null), new("B", folder)], null, default);
        ChoicesAt("B", db.Pairs.Find(p)!.Rules, "The renamed PC folder did not take its choices along");
    }

    private static async Task FolderRenamedInDropboxTakesChoices(string root)
    {
        await using var db = await ClashStore(root, "choice-dropbox.db");
        const string p = "choice";
        var folder = new RemoteFacts(true, "folderA", null, null, 0, 0);
        await Local(db, p, "A", new LocalFacts(false, 702, 2, 3));
        await Remote(db, p, "A", folder);
        await db.Observed.ApplyRemoteAsync(p, [new("A", null), new("B", folder)], null, default);
        ChoicesAt("B", db.Pairs.Find(p)!.Rules, "The renamed Dropbox folder did not take its choices along");
    }

    // All three choices of ClashStore, and no other, are at this folder.
    private static void ChoicesAt(string folder, PairRules rules, string otherwise) =>
        Check.Require(rules.Exclusions.Select(e => e.Path).SequenceEqual([folder + "/other"]) &&
            rules.FirstSyncs.SequenceEqual([new FirstSyncRange(folder, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)]) &&
            rules.Removals.SequenceEqual([new PendingRemoval(folder, Side.Local)]),
            otherwise + ": " + string.Join(", ", rules.Exclusions.Select(e => e.Path)) + "; " + string.Join(", ", rules.FirstSyncs) + "; " + string.Join(", ", rules.Removals));

    // A look at an unread file without a number is not taken when it sees a left-out file that moved onto its place.
    // An unrelated file, or a left-out folder with that number, does not hold the look.
    internal static async Task LookAtMovedLeftOutFile(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "looks.db"), default);
        const string p = "looks";
        await db.Pairs.AddAsync(new(p, "Pair A", root, "", "dropbox", "account", new([], []), null, null), default);
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [new("left")] }, default);
        await Local(db, p, "left", new LocalFacts(false, 7, 10, 1));
        await Local(db, p, "place", LocalFacts.Unread(false));
        await Local(db, p, "own", LocalFacts.Unread(false));
        var place = (await Row(db, p, "place"))!;
        var own = (await Row(db, p, "own"))!;
        var other = new LocalFacts(false, 8, 20, 2);
        var taken = await db.Observed.ApplyLocalAsync(p, [
            (place, new LocalSeen("place", new LocalFacts(false, 7, 20, 2))),
            (own, new LocalSeen("own", other))], default);
        Check.Require(!taken.Contains(place.Key) && taken.Contains(own.Key), "The look at the moved left-out file was taken, or an unrelated unread file was held");
        Check.Require((await Row(db, p, "place")) is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) } kept &&
            kept.Local.FileId == 0 && (await Row(db, p, "own"))?.Local == other, "The dropped look lost the unread notice, or the unrelated look was not stored");
        await db.Observed.ApplyLocalAsync(p, [new LocalSeen("left", null), new LocalSeen("place", new LocalFacts(false, 7, 20, 2))], null, default);
        Check.Require(db.Pairs.Find(p)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual(["place"]) &&
            (await Row(db, p, "place")) is { Local.Size: 20, LastError: null }, "The observer's move did not leave the item out at its new name");
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [new("folder")] }, default);
        await Local(db, p, "left", null);
        await Local(db, p, "folder", new LocalFacts(true, 7, 0, 1));
        await Local(db, p, "same-number", LocalFacts.Unread(false));
        var folderLook = (await Row(db, p, "same-number"))!;
        var folderTaken = await db.Observed.ApplyLocalAsync(p, [(folderLook, new LocalSeen("same-number", new LocalFacts(false, 7, 20, 2)))], default);
        Check.Require(folderTaken.Contains(folderLook.Key) && (await Row(db, p, "same-number"))?.Local == new LocalFacts(false, 7, 20, 2),
            "A left-out folder's number held the look at a file");
    }

    internal static async Task Observations(Db db, PairDef pair)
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
        await FolderSpelling(pair.LocalRoot);
        await ArrivedWithTheEnding(pair.LocalRoot);
        await RenamedHereToTheEnding(pair.LocalRoot);
        await CapitalsChangedElsewhere(pair.LocalRoot);
    }

    private static async Task FolderSpelling(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "spelling.db"), default);
        const string p = "spelling";
        var facts = await OneSpelling(db, p, root, folder: true);
        await Local(db, p, OtherCapitals, facts[0].Pc);
        await Remote(db, p, Named, null);
        await Remote(db, p, WithEnding, facts[0].Dropbox);
        var child = new RemoteSeen(ChildWithEnding, facts[1].Dropbox);
        foreach (var staged in new[] { false, true })
        {
            if (staged)
            {
                await using var pass = await db.Observed.OpenRepairAsync(p, false, null, default);
                await pass.AddRemoteAsync([new(WithEnding, facts[0].Dropbox)], default);
                await pass.AddRemoteAsync([child], default);
                await pass.MergeAsync(false, true, default);
            }
            else await Remote(db, p, child.Path, child.Facts);
            Check.Require((await Row(db, p, NamedChild))?.Remote == child.Facts && await Empty(db, p, ChildWithEnding), "Child left its folder during a case rename");
            await Remote(db, p, ChildWithEnding, null);
            Check.Require((await Row(db, p, NamedChild))?.Remote == null, "Deleted child survived in the mapped folder");
        }
    }

    private const string Named = "same", NamedChild = Named + "/child", OtherCapitals = "SAME", ItemId = "id:item", ChildId = "id:child";
    private static readonly string Suffix = SettingsParser.Load().CaseRenameSuffix, WithEnding = Named + Suffix, ChildWithEnding = WithEnding + "/child";

    // A pair with one item that is synced under one spelling on both sides: a file, or a folder with one file in it.
    private static async Task<(LocalFacts Pc, RemoteFacts Dropbox)[]> OneSpelling(Db db, string p, string root, bool folder)
    {
        await db.Pairs.AddAsync(new(p, p, root, "", "dropbox", "account", new([], []), null, null), default);
        (LocalFacts Pc, RemoteFacts Dropbox)[] facts = [
            (new(folder, 11, folder ? 0 : 2, 3), new(folder, ItemId, folder ? null : "rev", folder ? null : "hash", folder ? 0 : 2, 1)),
            (new(false, 12, 2, 3), new(false, ChildId, "rev", "hash", 2, 1))];
        foreach (var (path, i) in new[] { (Named, 0), (NamedChild, 1) }.Take(folder ? 2 : 1))
        {
            await Local(db, p, path, facts[i].Pc);
            await Remote(db, p, path, facts[i].Dropbox);
            await db.Base.RecordAsync(p, [new((await Row(db, p, path))!, RecordKind.Synced, facts[i].Pc, facts[i].Dropbox, null, null, 0)], default);
        }
        return facts;
    }

    private static async Task<Step> Next(Db db, string p, string path) =>
        Decider.For(new((await Row(db, p, path))!, null, DateTimeOffset.UtcNow, null, false, null, null, Suffix));

    private static async Task<bool> Empty(Db db, string p, string path) => await Row(db, p, path) is null or { Local: null, Remote: null, Base: null };

    // An item that got the ending in Dropbox has one spelling on both sides here, so it arrives under its full name, also when the deletion of
    // the old name came in an earlier page and the app was closed in between. Only the app's own rename, with another spelling here, goes on.
    private static async Task ArrivedWithTheEnding(string root)
    {
        const string unsynced = "unsynced", own = "own";
        var path = Path.Combine(root, "ending.db");
        var arrived = new Dictionary<bool, (LocalFacts Pc, RemoteFacts Dropbox)[]>();
        await using (var db = await Db.OpenAsync(path, default))
        {
            await db.Pairs.AddAsync(new(unsynced, unsynced, root, "", "dropbox", "account", new([], []), null, null), default);
            var first = new RemoteFacts(false, ItemId, "rev", "hash", 2, 1);
            await Local(db, unsynced, Named, new(false, 11, 2, 3));
            await Remote(db, unsynced, Named, first);
            await Remote(db, unsynced, WithEnding, first);
            Check.Require((await Row(db, unsynced, WithEnding))?.RemoteName == WithEnding && (await Row(db, unsynced, Named))?.RemoteName == Named,
                "An item with one spelling and the ending in Dropbox was taken for the app's own rename");
            foreach (var folder in new[] { false, true })
            {
                arrived[folder] = await OneSpelling(db, "arrived" + folder, root, folder);
                await Remote(db, "arrived" + folder, Named, null);
            }
            await Local(db, own, OtherCapitals, (await OneSpelling(db, own, root, folder: false))[0].Pc);
            await Remote(db, own, Named, null);
        }
        await using var reopened = await Db.OpenAsync(path, default);
        foreach (var (folder, facts) in arrived)
        {
            var p = "arrived" + folder;
            await reopened.Observed.ApplyRemoteAsync(p, [new(WithEnding, facts[0].Dropbox), .. facts.Skip(1).Take(folder ? 1 : 0).Select(f => new RemoteSeen(ChildWithEnding, f.Dropbox))], null, default);
            Check.Require((await Row(reopened, p, WithEnding))?.RemoteName == WithEnding && await Row(reopened, p, Named) is { RemoteName: null, Remote: null, Base: not null },
                $"The new name in Dropbox did not arrive after a restart, folder {folder}");
            Check.Require(DueBatch.Read(reopened, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves
                .Any(m => m.From.Path == Named && m.To.Path == WithEnding && m.MovedOn == Side.Remote), $"The new name in Dropbox is no move of the item, folder {folder}");
            Check.Require(!folder || (await Row(reopened, p, ChildWithEnding))?.Remote?.Id == ChildId && (await Row(reopened, p, NamedChild))?.Remote == null,
                "The file in the renamed folder did not arrive once, under the new name");
        }
        await Remote(reopened, own, WithEnding, new(false, ItemId, "rev", "hash", 2, 1));
        Check.Require((await Row(reopened, own, Named))?.RemoteName == WithEnding && await Row(reopened, own, WithEnding) == null &&
            await Next(reopened, own, Named) is { Op: Op.RenameCaseRemote, Target: OtherCapitals }, "The app's own rename that stopped half way in Dropbox does not go on");
    }

    // The user gives a synced item the ending on this device. Dropbox can report it before or after the reply to the rename is recorded.
    private static async Task RenamedHereToTheEnding(string root)
    {
        await using var db = await Db.OpenAsync(Path.Combine(root, "renamed-here.db"), default);
        foreach (var folder in new[] { false, true })
            foreach (var replyFirst in new[] { false, true })
            {
                var p = $"here{folder}{replyFirst}";
                var facts = await OneSpelling(db, p, root, folder);
                var children = facts.Skip(1).Take(folder ? 1 : 0).ToArray();
                await db.Observed.ApplyLocalAsync(p, [new(Named, null), new(WithEnding, facts[0].Pc), .. children.Select(f => new LocalSeen(ChildWithEnding, f.Pc))], null, default);
                var from = (await Row(db, p, Named))!;
                var to = (await Row(db, p, WithEnding))!;
                var renamed = facts[0].Dropbox with { Rev = folder ? null : "renamed" };
                Task Reply() => db.Base.RecordAsync(p, [new(from, RecordKind.Synced, facts[0].Pc, renamed, WithEnding, null, 0, to)], default);
                if (replyFirst) await Reply();
                await Remote(db, p, Named, null);
                await db.Observed.ApplyRemoteAsync(p, [new(WithEnding, renamed), .. children.Select(f => new RemoteSeen(ChildWithEnding, f.Dropbox))], null, default);
                if (!replyFirst) await Reply();
                var order = $"folder {folder}, reply first {replyFirst}";
                Check.Require(await Row(db, p, WithEnding) is { Local: not null, Remote.Id: ItemId, Base: not null } && await Empty(db, p, Named) &&
                    (await Next(db, p, WithEnding)).Op == Op.Record, "A rename to the ending did not settle as one item, " + order);
                Check.Require(!folder || await Row(db, p, ChildWithEnding) is { Local: not null, Remote.Id: ChildId, Base: not null } && await Empty(db, p, NamedChild),
                    "The file in the renamed folder did not settle as one item, " + order);
                var edited = folder ? ChildWithEnding : WithEnding;
                await Local(db, p, edited, facts[folder ? 1 : 0].Pc with { Size = 5 });
                Check.Require((await Next(db, p, edited)).Op == Op.Upload, "A later edit does not go to Dropbox, " + order);
            }
    }

    // Another device changes only the capitals in Dropbox, and both of its renames are stored before a turn: the item keeps its one row and its
    // Dropbox number. That the turns follow, and rename nothing in Dropbox, is for the convergence cases.
    private static async Task CapitalsChangedElsewhere(string root)
    {
        const string p = "elsewhere";
        await using var db = await Db.OpenAsync(Path.Combine(root, "elsewhere.db"), default);
        var dropbox = (await OneSpelling(db, p, root, folder: false))[0].Dropbox;
        await db.Observed.ApplyRemoteAsync(p, [new(Named, null), new(WithEnding, dropbox)], null, default);
        await db.Observed.ApplyRemoteAsync(p, [new(WithEnding, null), new(OtherCapitals, dropbox)], null, default);
        Check.Require(await Row(db, p, Named) is { LocalName: Named, RemoteName: OtherCapitals, Remote.Id: ItemId, Base.RemoteId: ItemId } && await Empty(db, p, WithEnding),
            "New capitals from another device left more than one item, or another Dropbox number");
    }

    internal static async Task RemotePageWithReservedName(Db db, string p)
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

    internal static async Task PreparedIgnores(Db db, PairDef pair)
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

    internal static async Task FolderReplacement(Db db, string p)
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

    // The notice about a file and a folder of one name stays, with its Ignore, while both are only read again. It ends when either is gone.
    internal static async Task ClashOfKinds(Db db, string p)
    {
        const string name = "clash", reason = nameof(TextKey.FailKindDiffers);
        var key = PathNames.Key(name);
        var folder = new LocalFacts(true, 301, 0, 1);
        var file = new RemoteFacts(false, "clash", "r1", "h1", 2, 3);
        async Task See(bool scan, LocalFacts? l, RemoteFacts? r)
        {
            if (!scan) { await Local(db, p, name, l); await Remote(db, p, name, r); return; }
            await using var pass = await db.Observed.OpenRepairAsync(p, false, key, default);
            if (l != null) await pass.AddLocalAsync([new(name, l)], default);
            if (r != null) await pass.AddRemoteAsync([new(name, r)], default);
            await pass.MergeAsync(true, true, default);
        }
        foreach (var scan in new[] { false, true })
            foreach (var gone in new[] { Side.Local, Side.Remote })
            {
                var when = $"{(scan ? "scan" : "page")}, {gone}";
                await See(false, folder, file);
                var read = (await Row(db, p, name))!;
                await db.Base.RecordAsync(p, [new(read, RecordKind.Failed, read.Local, read.Remote, null, reason, 0)], default);
                Check.Require(await db.Pairs.IgnoreAsync(p, name, default), "The notice could not be ignored: " + when);
                var (touched, edited) = (folder with { MtimeTicks = 2 }, file with { Rev = "r2", Hash = "h2" });
                await See(scan, touched, edited);
                Check.Require(await Row(db, p, name) is { LastError: reason } again && again.Local == touched && again.Remote == edited &&
                    await db.Observed.DirtyKeysAsync(p, default).AnyAsync(d => d.Key == key && d.Ignored), "Read again, the notice or its Ignore was lost: " + when);
                await See(scan, gone == Side.Local ? null : touched, gone == Side.Remote ? null : edited);
                var left = (await Row(db, p, name))!;
                Check.Require((left.Local == null) == (gone == Side.Local) && (left.Remote == null) == (gone == Side.Remote), "The wrong side is gone: " + when);
                Check.Require(left.LastError == null, "One name is gone and the notice stayed: " + when);
            }
    }

    // A Dropbox folder that became a file clears the remote facts of its old descendants only.
    internal static async Task FolderBecameFile(Db db, string p)
    {
        var remoteFolder = new RemoteFacts(true, "folder", null, null, 0, 0);
        var file = new RemoteFacts(false, "leaf", "r1", "h", 2, 3);
        var local = new LocalFacts(false, 83, 2, 3);
        await Remote(db, p, "swap", remoteFolder);
        await Local(db, p, "swap/child", local);
        await Remote(db, p, "swap/child", file);
        await Remote(db, p, "swap-extra", file);
        await db.Base.RecordAsync(p, [new((await Row(db, p, "swap/child"))!, RecordKind.Synced, local, file, null, null, 0)], default);
        var prior = (await Row(db, p, "swap/child"))!;
        await Remote(db, p, "swap", file);
        var after = (await Row(db, p, "swap/child"))!;
        Check.Require(after.Remote == null && after.Local == prior.Local && after.Base == prior.Base &&
            (await Row(db, p, "swap"))?.Remote == file && (await Row(db, p, "swap-extra"))?.Remote == file,
            "Single file entry must clear only old remote descendants");
    }
}
