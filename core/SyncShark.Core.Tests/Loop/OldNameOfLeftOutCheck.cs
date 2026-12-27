using System.Collections.Concurrent;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using static SyncShark.Core.Tests.Loop.MovedIntoNewFolderCheck;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A left-out item is moved, and in the same read of the change journal another folder takes its name. The pair's own loop runs: the exclusion goes
/// with the item, and what has the old name now is synced whole.</summary>
internal static class OldNameOfLeftOutCheck
{
    private static readonly string[] Content = ["/f", "/sub/g"];

    // What is synced before the change, the left-out item, the change, where the left-out item is then, and the synced files with their names after the change.
    private sealed record Case(string Name, string[] Synced, string LeftOut, bool Folder, Action<SyncedPair> Change, string Target, (string From, string To)[] Moved, string[] Added);

    private static readonly (string, string)[] BToA = [.. Content.Select(x => ("B" + x, "A" + x))];
    internal static string[] In(string folder) => [.. Content.Select(x => folder + x)];

    private static readonly Case[] Cases =
    [
        new("NewFolder", ["beside"], "A", true, f => { Move(f, "A", "C"); Fill(f, "A"); }, "C", [], In("A")),
        new("KnownFolder", In("B"), "A", true, f => { Move(f, "A", "C"); Move(f, "B", "A"); }, "C", BToA, []),
        .. from folder in new[] { true, false }
           select new Case("KnownFolderNewParent " + (folder ? "folder" : "file"), In("B"), "A", folder, f => { Make(f, "N"); Move(f, "A", "N/A"); Move(f, "B", "A"); }, "N/A", BToA, []),
        .. from movedFirst in new[] { true, false } from sourceFirst in new[] { true, false }
           select new Case($"TwoRenamed {(movedFirst ? "item first" : "folders first")} {(sourceFirst ? "P Q" : "Q P")}", ["P/p", "Q/q"], "P/A", true, f =>
           {
               if (movedFirst) Move(f, "P/A", "Q/A");
               foreach (var name in sourceFirst ? new[] { "P", "Q" } : ["Q", "P"]) Move(f, name, name + "2");
               if (!movedFirst) Move(f, "P2/A", "Q2/A");
           }, "Q2/A", [("P/p", "P2/p"), ("Q/q", "Q2/q")], []),
    ];

    public static Task Run() => Check.All([
        .. from c in Cases from named in new[] { true, false } select new Check($"{c.Name}{(named ? " named" : "")}", () => Synced(c, named)),
        .. from known in new[] { false, true } select new Check($"{nameof(StillInDropbox)} {(known ? "known" : "new")}", () => StillInDropbox(known)),
        .. from folder in new[] { true, false } from taken in Enum.GetValues<OldName>() from oneRead in new[] { true, false }
           select new Check($"{nameof(FolderRenamed)} {(folder ? "folder" : "file")} {taken}{(oneRead ? " one read" : "")}", () => FolderRenamed(folder, taken, oneRead)),
        new(nameof(FolderRenamedInDropbox), FolderRenamedInDropbox),
        .. from clear in new[] { false, true } from scan in new[] { false, true }
           select new Check($"{nameof(RenamedAgain)} clear={clear} scan={scan}", () => RenamedAgain(clear, scan)),
        new(nameof(RenamedAgain) + " folder", () => RenamedAgain(false, false, folder: true)),
        .. from local in new[] { false, true } from check in new[] { TickWithOldName, EditedAfterTick }
           select new Check($"{check.Method.Name} local={local}", () => check(local)),
        .. from local in new[] { false, true } from folder in new[] { false, true } where !folder || !local
           select new Check($"{nameof(MovedOutThenRenamed)} local={local} folder={folder}", () => MovedOutThenRenamed(local, folder)),
        new(nameof(SyncedLink), SyncedLink),
        .. from folder in new[] { false, true } select new Check($"{nameof(TickedAfterRename)} {(folder ? "folder" : "file")}", () => TickedAfterRename(folder)),
        .. from item in Enum.GetValues<LeftOutItem>() from onPc in new[] { true, false } select new Check($"{nameof(MovedWhole)} {item}{(onPc ? "" : ", renamed in Dropbox")}", () => MovedWhole(item, onPc)),
        .. from item in Enum.GetValues<UnreadItem>() from onPc in new[] { true, false } select new Check($"{nameof(IgnoredUnread)} {item}{(onPc ? "" : ", renamed in Dropbox")}", () => IgnoredUnread(item, onPc)),
        .. from item in Enum.GetValues<UnreadItem>() from onPc in new[] { true, false } select new Check($"{nameof(IgnoredUnreadDeleted)} {item}{(onPc ? "" : ", deleted in Dropbox")}", () => IgnoredUnreadDeleted(item, onPc)),
        .. from then in Enum.GetValues<Then>() select new Check($"{nameof(IgnoredUnreadRenamed)} {then}", () => IgnoredUnreadRenamed(then)),
        .. from sub in Enum.GetValues<SubFolder>() select new Check($"{nameof(IgnoredUnreadFolder)} {sub}", () => IgnoredUnreadFolder(sub)),
        .. from item in Enum.GetValues<UnreadItem>() select new Check($"{nameof(IgnoredUnreadNotice)} {item}", () => IgnoredUnreadNotice(item)),
        .. from unread in new[] { Side.Local, Side.Remote } from folder in new[] { true, false }
           select new Check($"{nameof(OtherKindNotice)} {(folder ? "folder" : "file")} unread on {unread}", () => OtherKindNotice(unread, folder)),
        .. from item in Enum.GetValues<UnreadItem>() from gone in new Side?[] { null, Side.Local, Side.Remote } where gone == null || item != UnreadItem.NewOnPc
           select new Check($"{nameof(RuleRemoved)} {item}{(gone == null ? "" : $", deleted on {gone}")}", () => RuleRemoved(item, gone)),
        new(nameof(IgnoredExportOnlyDeleted), IgnoredExportOnlyDeleted),
        new(nameof(UnreadWithoutRule), UnreadWithoutRule), new(nameof(UnreadWithoutRuleDeleted), UnreadWithoutRuleDeleted),
        .. from fill in new[] { NewFiles, OneFile, PutBack } select new Check($"{nameof(GoneInDropbox)} {fill.Method.Name}", () => GoneInDropbox(fill)),
        .. from c in MadeInDropbox from whole in new[] { false, true } select new Check($"{nameof(GoneOnDevice)} {c.Name}{(whole ? " in one page" : "")}", () => GoneOnDevice(c.Change, c.Made, whole)), new(nameof(StillOnDevice), StillOnDevice), new(nameof(OnePage), OnePage),
        .. from local in new[] { true, false } from check in new[] { ClearingCost, Scanned } select new Check($"{check.Method.Name} {(local ? "device" : "Dropbox")}", () => check(local)),
        .. from held in new[] { true, false } from item in new[] { Item.File, Item.Folder, Item.FolderMadeAgain } select new Check($"{nameof(TickedAgain)} {item}{(held ? " name in Dropbox" : "")}", () => TickedAgain(item, held)),
        .. from renamed in new[] { false, true } select new Check($"{nameof(DeletedByUser)}{(renamed ? " renamed" : "")}", () => DeletedByUser(renamed)),
        new(nameof(LaterPages), LaterPages), new(nameof(DuringLongTurn), DuringLongTurn), .. from folder in new[] { true, false } select new Check($"{nameof(Marks)} {(folder ? "folder" : "file")}", () => Marks(folder))]);

    internal static void Fill(SyncedPair f, string folder)
    {
        Make(f, folder + "/sub");
        foreach (var path in In(folder)) File.WriteAllBytes(f.At(path), [7]);
    }

    internal static string[] Rules(SyncedPair f) => [.. f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Select(e => e.Path).Order(StringComparer.Ordinal)];

    // The files in Dropbox by path, with their numbers.
    internal static Dictionary<string, string> InDropbox(SyncedPair f) => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Where(e => e.Facts is { IsFolder: false })
        .ToDictionary(e => PathNames.RelativeUnderDropboxRoot(f.pair.RemoteRoot, e.Path)!, e => e.Facts!.Id);

    internal static async Task LeaveOut(SyncedPair f, string path, bool folder)
    {
        if (folder) Fill(f, path); else File.WriteAllBytes(f.At(path), [7]);
        await f.Exclude(path); await f.Observe(f.Seen(path));
    }

    // The app was closed during the change, so one read holds all of it. The pair's own loop then runs from the saved positions until nothing is due; it scans only what was ticked again.
    internal static async Task<string[]> Looped(SyncedPair f, Action<SyncedPair> change, bool named, IVolumeJournal? journal = null, IRemoteReader? reader = null)
    {
        var lines = new ConcurrentQueue<string>();
        var log = new RepairChecks.Log(lines.Enqueue);
        journal ??= new UsnJournal();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log, named ? new NamedJournal(f.pair, journal) : journal);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
        change(f);
        string[] ticked = [.. f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Where(r => !r.Scanned).Select(r => PathNames.Key(r.Path))];
        var head = volume.Head();
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var (loop, work, until) = RepairChecks.Start(f.pair, f.db, volume, f.cloud, log, TimeProvider.System, stop.Token, reader);
        try { await until(() => volume.CaughtUp(f.pair.Id, head) && RepairChecks.Quiet(loop, f.db, f.pair, stop.Token) && (ticked.Length == 0 || f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0)); }
        finally { await RepairChecks.Stopped(work, stop); }
        Check.Require(!lines.Any(l => l.Contains("RequestRepair", StringComparison.Ordinal) && !(l.Split(LogLine.FieldSeparator) is [_, _, var key, ..] && ticked.Contains(key))), "A scan ran: " + string.Join(" | ", lines));
        return [.. lines.Select(l => l.Split(LogLine.FieldSeparator)).Where(p => p is ["Effect", _, _, ..]).Select(p => p[1] + " " + p[2])];
    }

    private static async Task Synced(Case c, bool named)
    {
        await using var f = await SyncedPair.Synced(c.Synced);
        await LeaveOut(f, c.LeftOut, c.Folder);
        var before = InDropbox(f);
        var sent = await Looped(f, c.Change, named);
        var after = InDropbox(f);
        var story = $"Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", after.Keys)}]; left out [{string.Join(", ", Rules(f))}]; stored [{await Stored(f)}]";
        Check.Require(Rules(f).SequenceEqual([c.Target]), "The exclusion did not go with the item. " + story);
        string[] expected = [.. c.Synced.Except(c.Moved.Select(m => m.From)), .. c.Moved.Select(m => m.To), .. c.Added];
        Check.Require(after.Keys.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)), "Dropbox does not hold what is synced. " + story);
        foreach (var (from, to) in c.Moved) Check.Require(after[to] == before[from], to + " lost its history. " + story);
        Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Something was deleted. " + story);
        foreach (var path in expected) Check.Require(File.Exists(f.At(path)) && f.Row(path) is { Local: not null, Base: not null }, path + " is not settled. " + story);
        foreach (var path in c.Folder ? In(c.Target) : [c.Target]) Check.Require(File.ReadAllBytes(f.At(path)) is [7], "The left-out item changed on the PC. " + story);
        if (c.Folder) foreach (var path in In(c.Target)) Check.Require(f.Row(path)?.Local == null, "What is left out was stored. " + story);
    }

    internal static async Task<string> Stored(SyncedPair f) =>
        string.Join(", ", await f.db.Observed.SubtreeAsync(f.pair.Id, "", default).Where(r => r.Local != null).Select(r => r.Path).ToArrayAsync());

    // Dropbox still holds the left-out folder at its old name, so that name stays left out as well, whatever stands there on the PC.
    private static async Task StillInDropbox(bool known)
    {
        await using var f = await SyncedPair.Synced([.. In("A"), .. known ? In("B") : []]);
        await f.Exclude("A");
        var before = InDropbox(f); var number = f.Row("B")?.Local!.FileId;
        var sent = await Looped(f, x => { Move(x, "A", "C"); if (known) Move(x, "B", "A"); else Fill(x, "A"); }, named: false);
        var after = InDropbox(f);
        Console.WriteLine($"{nameof(StillInDropbox)} {(known ? "known" : "new")}: sent [{string.Join(", ", sent)}]");
        Check.Require(Rules(f).SequenceEqual(["A", "C"]), "Left out are " + string.Join(", ", Rules(f)));
        Check.Require(In("A").All(p => after.GetValueOrDefault(p) == before[p]) && !after.Keys.Any(p => p.StartsWith("C/", StringComparison.Ordinal)), "Dropbox has " + string.Join(", ", after.Keys));
        foreach (var path in In("A").Concat(In("C"))) Check.Require(File.Exists(f.At(path)), "The PC lost " + path);
        foreach (var path in In("A")) Check.Require(f.Row(path) is { Remote: not null, Base: not null }, "The store lost what Dropbox still has at " + path);
        Check.Require(f.Row("A") is { Remote: not null }, "The store lost the folder that Dropbox still has at the left-out name");
        // A synced folder that takes such a name is left out with it: Dropbox loses it, the PC has all of it.
        if (known) Check.Require(await f.InDropbox("B") == null && !Directory.Exists(f.At("B")) && f.Seen("A").Facts!.FileId == number && In("A").All(p => File.ReadAllBytes(f.At(p)) is [1]),
            $"The synced folder is not whole under the left-out name alone. Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", after.Keys)}]");
    }

    // What stands at the old name of the renamed folder: nothing, an empty folder, or a folder that holds an item with the left-out name.
    private enum OldName { Free, Empty, WithItem }

    // Only R/x is left out in R, and Dropbox has it too. R gets the name T on the PC. The rule goes along and stays at R/x as well, unless Dropbox moves R
    // as a whole, which it does when the old name is free.
    private static async Task FolderRenamed(bool folder, OldName taken, bool oneRead)
    {
        const string item = "R/x", along = "T/x";
        string[] Files(string name) => folder ? In(name) : [name];
        await using var f = await SyncedPair.Synced(["R/f", .. Files(item)]);
        await f.Exclude(item);
        var before = InDropbox(f);
        void Take(SyncedPair x)
        {
            if (taken != OldName.Free) Make(x, "R");
            if (taken == OldName.WithItem) { if (folder) Fill(x, item); else File.WriteAllBytes(x.At(item), [7]); }
        }
        string[] sent;
        if (oneRead) sent = await Looped(f, x => { Move(x, "R", "T"); Take(x); }, named: false);
        else
        {
            // The rename is stored before anything new is at the old name, and the pair decides only after both.
            Move(f, "R", "T"); await f.Observe(new("R", null), f.Seen("T"), f.Seen("T/f"), f.Seen(along));
            Take(f);
            if (taken != OldName.Free) await f.Observe(f.Seen("R"));
            if (taken == OldName.WithItem) await f.Observe(f.Seen(item));
            await f.Turns(); sent = [.. f.sent];
        }
        var after = InDropbox(f); var whole = taken == OldName.Free; var place = whole ? along : item;
        var story = $"Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", after.Keys)}]; left out [{string.Join(", ", Rules(f))}]; stored [{await Stored(f)}]";
        Check.Require(Rules(f).SequenceEqual(whole ? [along] : [item, along]), "The wrong names are left out. " + story);
        Check.Require(!whole || sent is ["MoveRemote T"] && await f.InDropbox("R") == null && !Directory.Exists(f.At("R")), "The folder was not moved in one step. " + story);
        Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal) && s.Contains("/x", StringComparison.Ordinal)), "What is left out was deleted. " + story);
        Check.Require(after.Keys.Order(StringComparer.Ordinal).SequenceEqual(Files(place).Append("T/f").Order(StringComparer.Ordinal)), "Dropbox does not hold what it should. " + story);
        Check.Require(after["T/f"] == before["R/f"] && Files(place).Zip(Files(item)).All(p => after[p.First] == before[p.Second]), "A file lost its history in Dropbox. " + story);
        Check.Require(Files(along).All(p => File.ReadAllBytes(f.At(p)) is [1]), "The left-out item changed on the PC. " + story);
        Check.Require(taken == OldName.WithItem ? Files(item).All(p => File.ReadAllBytes(f.At(p)) is [7]) : !File.Exists(f.At(item)) && !Directory.Exists(f.At(item)), "The PC does not hold what the user has at the old name. " + story);
    }

    // The mirror: R is renamed in Dropbox, a new R is made there, and the PC still has the left-out R/x.
    private static async Task FolderRenamedInDropbox()
    {
        await using var f = await SyncedPair.Synced("R/f", "R/x");
        await f.Exclude("R/x");
        var sent = await Looped(f, x => { x.cloud.User.Move("/Parent/R", "/Parent/T"); x.cloud.User.CreateFolder("/Parent/R"); }, named: false,
            reader: new PairLoopChecks.Reader(f.cloud, PairLoopChecks.WholeChange(f.cloud)));
        var story = $"Sent [{string.Join(", ", sent)}]; left out [{string.Join(", ", Rules(f))}]";
        Check.Require(Rules(f).SequenceEqual(["R/x", "T/x"]) && File.Exists(f.At("R/x")) && !File.Exists(f.At("T/x")), "The left-out item did not stay on the PC. " + story);
        Check.Require(File.Exists(f.At("T/f")) && !File.Exists(f.At("R/f")) && InDropbox(f).Keys.Order(StringComparer.Ordinal).SequenceEqual(["T/f", "T/x"]), "The two sides do not hold the same. " + story);
    }

    // What there is of the left-out R/x: a folder that is the same on both sides, that only one of them ever had, or that is gone in Dropbox, or a file with
    // a new version there.
    private enum LeftOutItem { Same, OnlyOnPc, OnlyInDropbox, GoneInDropbox, ChangedInDropbox }

    // Dropbox reports a change only when nothing of the pair is due, as its answer can come after the next turns.
    private sealed class LateReport(SyncedPair f) : PairLoopChecks.Reader(f.cloud, PairLoopChecks.WholeChange(f.cloud))
    {
        public override async Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct)
        {
            var changed = await base.WaitForChangeAsync(cursor, ct);
            while (DueBatch.Read(f.db, f.pair.Id, f.db.NowMs, int.MaxValue, ct).Batch.Rows.Count != 0) await Task.Yield();
            return changed;
        }
    }

    // What both sides have in a folder, by the path in it: the files of Dropbox with their numbers, those of the PC with their content.
    private static string[] Holds(SyncedPair f, string folder) => [.. InDropbox(f).Where(e => e.Key.StartsWith(folder + "/", StringComparison.Ordinal)).Select(e => e.Key[folder.Length..] + " " + e.Value)
        .Concat(Directory.EnumerateFiles(f.At(folder), "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(f.At(folder), p) + " " + File.ReadAllBytes(p)[0])).Order(StringComparer.Ordinal)];

    // R gets the name T on one side. The other side moves it in one step with x in it, and no turn after that takes x at the old name for new or deleted.
    private static async Task MovedWhole(LeftOutItem item, bool onPc)
    {
        string[] synced = item switch { LeftOutItem.Same or LeftOutItem.GoneInDropbox => In("R/x"), LeftOutItem.ChangedInDropbox => ["R/x"], _ => [] };
        await using var f = await SyncedPair.Synced(["R/f", .. synced]);
        if (item == LeftOutItem.OnlyOnPc) await LeaveOut(f, "R/x", folder: true); else await f.Exclude("R/x");
        if (item == LeftOutItem.OnlyInDropbox) foreach (var path in In("R/x")) f.cloud.User.Create("/Parent/" + path, [7]);
        if (item == LeftOutItem.GoneInDropbox) f.cloud.User.Delete("/Parent/R/x");
        if (item == LeftOutItem.ChangedInDropbox) f.cloud.User.Edit("/Parent/R/x", [7]);
        await f.ObserveDropbox();
        await RequireMovedWhole(f, onPc, "T/x");
    }

    private static async Task RequireMovedWhole(SyncedPair f, bool onPc, params string[] rules)
    {
        var before = Holds(f, "R");
        var sent = await Looped(f, x => { if (onPc) Move(x, "R", "T"); else x.cloud.User.Move("/Parent/R", "/Parent/T"); }, named: false, reader: new LateReport(f));
        var rows = await f.db.Observed.SubtreeAsync(f.pair.Id, "", default).ToArrayAsync();
        var story = $"Sent [{string.Join(", ", sent)}]; left out [{string.Join(", ", Rules(f))}]; stored [{string.Join(", ", rows.Select(r => r.Path + " " + r.LastError))}]";
        Check.Require(sent.SequenceEqual([onPc ? "MoveRemote T" : "MoveLocal T"]) && Rules(f).SequenceEqual(rules), "The folder and its exclusion were not moved in one step. " + story);
        Check.Require(await f.InDropbox("R") == null && !Directory.Exists(f.At("R")) && Holds(f, "T").SequenceEqual(before), "The two sides do not hold what they had. " + story);
        Check.Require(!rows.Any(r => r.LastError != null || PathNames.Key(r.Path).Split('/')[0] == PathNames.Key("R")), "The old name is still stored, or there is a notice. " + story);
    }

    // Where the ignored R/x could not be read: on the PC as a new or a synced file, in Dropbox, or on the PC as a synced folder with R/x/g in it.
    private enum UnreadItem { NewOnPc, SyncedOnPc, InDropbox, Folder }
    private static string FileOf(UnreadItem item) => item == UnreadItem.Folder ? "R/x/g" : "R/x";
    private static Task ObserveUnread(SyncedPair f, UnreadItem item) => item == UnreadItem.InDropbox ? f.ObserveDropbox()
        : f.Observe(new LocalSeen("R/x", LocalFacts.Unread(item == UnreadItem.Folder, listedId: f.Seen("R/x").Facts!.FileId)));

    // A pair with R/f and R/x. x gets its notice first and is ignored after that.
    private static async Task<SyncedPair> UnreadThenIgnored(UnreadItem item, byte[] content)
    {
        var f = await SyncedPair.Synced(_ => content, item == UnreadItem.NewOnPc ? ["R/f"] : ["R/f", FileOf(item)]);
        if (item == UnreadItem.NewOnPc) File.WriteAllBytes(f.At("R/x"), [7]);
        if (item == UnreadItem.InDropbox) f.cloud.SeedUnreadable("/Parent/R/x");
        await ObserveUnread(f, item);
        Check.Require(f.Row("R/x")!.LastError != null, "The fixture has no notice for the unread item");
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(item == UnreadItem.Folder ? IgnoreRule.KindName.FolderName : IgnoreRule.KindName.FileName, "x")] }, default);
        return f;
    }

    // The scan that a changed ignore rule starts.
    private static async Task Scan(SyncedPair f)
    {
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log);
        Check.Require(await Repair.RunAsync(f.pair, volume, f.db.Observed, f.cloud, false, null, log, default) is { LocalComplete: true, RemoteComplete: true }, "The scan did not end");
    }

    // The scan takes the notice away. It stays away while the rule is there, also when the item is found unread again, and comes back without the rule.
    private static async Task IgnoredUnreadNotice(UnreadItem item)
    {
        await using var f = await UnreadThenIgnored(item, [1]);
        await Scan(f); await NoNotice("the first scan");
        await ObserveUnread(f, item); await f.Turns(); await NoNotice("the item was found unread again");
        await Scan(f); await NoNotice("the second scan");
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [] }, default);
        await ObserveUnread(f, item);
        Check.Require(f.Row("R/x")!.LastError != null, "Without the rule the unread item has no notice");

        async Task NoNotice(string after)
        {
            var notices = await Notices(f);
            Check.Require(notices.Length == 0 && f.Row("R/x") is { LastError: null } and ({ Local.Size: -1 } or { Remote.Size: -1 }), $"After {after} the notices are [{string.Join(", ", notices)}]; stored is {f.Row("R/x")}");
        }
    }

    private static async Task<string[]> Notices(SyncedPair f) => await f.db.Notices.NoticesAsync(f.pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();

    // R/x is a folder on one side and a file on the other. The side that could not be read is not ignored, only the other one is: the notice stays.
    private static async Task OtherKindNotice(Side unread, bool folder)
    {
        await using var f = await SyncedPair.Synced("R/f");
        if (folder == (unread == Side.Local)) Make(f, "R/x"); else File.WriteAllBytes(f.At("R/x"), [7]);
        if (folder == (unread == Side.Remote)) f.cloud.User.CreateFolder("/Parent/R/x"); else f.cloud.User.Create("/Parent/R/x", [7]);
        if (unread == Side.Remote) f.cloud.SeedUnreadable("/Parent/R/x");
        var seen = f.Seen("R/x");
        await f.Observe(unread == Side.Local ? new("R/x", LocalFacts.Unread(folder, listedId: seen.Facts!.FileId)) : seen);
        await f.ObserveDropbox();
        var before = await Notices(f);
        Check.Require(before.Length == 1, "The fixture has no notice for the unread item");
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(folder ? IgnoreRule.KindName.FileName : IgnoreRule.KindName.FolderName, "x")] }, default);
        await (unread == Side.Local ? f.Denied("R/x", TestDoubles.AclFixture.MetadataAccess, Stays) : Stays());

        async Task Stays()
        {
            await Scan(f); await Same("the scan");
            await f.Turns(); await Same("the turns");
        }
        async Task Same(string after)
        {
            var notices = await Notices(f);
            Check.Require(notices.SequenceEqual(before), $"After {after} the notices are [{string.Join(", ", notices)}] in place of [{before[0]}]; stored is {f.Row("R/x")}");
        }
    }

    // The user deletes the folder on one side. It goes on the other side too and does not come back, and nothing of it stays stored, a notice included.
    private static async Task RequireDeleted(SyncedPair f, bool onPc, string folder)
    {
        var sent = await Looped(f, x => { if (onPc) Directory.Delete(x.At(folder), recursive: true); else x.cloud.User.Delete("/Parent/" + folder); }, named: false);
        var rows = await f.db.Observed.SubtreeAsync(f.pair.Id, PathNames.Key(folder), default).ToArrayAsync();
        var story = $"Sent [{string.Join(", ", sent)}]; stored [{string.Join(", ", rows.Select(r => r.Path + " " + r.LastError))}]";
        Check.Require(await f.InDropbox(folder) == null && !Directory.Exists(f.At(folder)), "The deletion of the folder did not reach the other side. " + story);
        Check.Require(rows.Length == 0 && sent.Length != 0 && sent.All(s => s.StartsWith(onPc ? "DeleteRemote " : "DeleteLocal ", StringComparison.Ordinal)), "The folder came back, or something of it is still stored. " + story);
    }

    // R is moved with x in it in one step, and when the user deletes T later, T goes on the other side too.
    private static async Task IgnoredUnread(UnreadItem item, bool onPc)
    {
        await using var f = await UnreadThenIgnored(item, [1]);
        await RequireMovedWhole(f, onPc);
        await RequireDeleted(f, onPc, "T");
    }

    // R is deleted with x in it. What the other side had in it is in the bin or in Dropbox's history.
    private static async Task IgnoredUnreadDeleted(UnreadItem item, bool onPc)
    {
        var content = Guid.NewGuid().ToByteArray();
        await using var f = await UnreadThenIgnored(item, content);
        if (!onPc) File.WriteAllBytes(f.At(FileOf(item)), [.. content, 7]);
        await RequireDeleted(f, onPc, "R");
        if (!onPc) { Check.Require(InBin(content) && InBin([.. content, 7]), "The bin does not hold what the PC had in the folder"); return; }
        foreach (var path in item == UnreadItem.NewOnPc ? new[] { "R/f" } : ["R/f", FileOf(item)])
            Check.Require(await f.cloud.LastDeletionAsync("/Parent/" + path, default) is { IsDeleted: true, LastHash: not null }, "Dropbox's history does not hold " + path);
    }

    // What the user does with the renamed file: deletes its folder or the file alone, or a program saves it by replacing it, which gives it a new number.
    private enum Then { FolderDeleted, Deleted, Replaced }

    // x gets a name on the PC that no rule covers and is synced under it. What is stored at R/x still has its number and holds back nothing of what happens to
    // the file then.
    private static async Task IgnoredUnreadRenamed(Then then)
    {
        await using var f = await UnreadThenIgnored(UnreadItem.SyncedOnPc, [1]);
        await Looped(f, x => Move(x, "R/x", "R/y"), named: false);
        Check.Require(f.Row("R/y") is { Base: { } saved } && f.Row("R/x")?.Local is { Size: -1 } old && old.FileId == saved.LocalFileId, "The fixture has no unread row with the number of the renamed file");
        Check.Require(await f.InDropbox("R/y") != null, "The renamed file did not reach Dropbox");
        if (then == Then.FolderDeleted) { await RequireDeleted(f, onPc: true, "R"); return; }
        var sent = await Looped(f, x => { File.Delete(x.At("R/y")); if (then == Then.Replaced) File.WriteAllBytes(x.At("R/y"), [7, 7]); }, named: false);
        Check.Require((await f.InDropbox("R/y"))?.Size == (then == Then.Replaced ? 2L : (long?)null), $"What happened to the renamed file did not reach Dropbox. Sent [{string.Join(", ", sent)}]");
    }

    // The rule goes again, and x can be read. What both sides still have syncs on, and nothing is deleted. What one side lost meanwhile goes on the other side
    // too, as x was synced before: into the bin or Dropbox's history.
    private static async Task RuleRemoved(UnreadItem item, Side? gone)
    {
        var content = Guid.NewGuid().ToByteArray();
        await using var f = await UnreadThenIgnored(item, content);
        await Scan(f);
        var path = FileOf(item); var bytes = File.ReadAllBytes(f.At(path));
        if (item == UnreadItem.InDropbox) f.cloud.User.Edit("/Parent/R/x", content);
        if (gone == Side.Remote) f.cloud.User.Delete("/Parent/R/x");
        if (gone == Side.Local) { if (item == UnreadItem.Folder) Directory.Delete(f.At("R/x"), recursive: true); else File.Delete(f.At("R/x")); }
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [] }, default);
        await Scan(f); await f.Turns();
        var story = $"Sent [{string.Join(", ", f.sent)}]; stored is {f.Row(path)}";
        if (gone == null)
        {
            Check.Require(!f.sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Something was deleted. " + story);
            Check.Require(File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(bytes) && (await f.InDropbox(path))?.Size == bytes.Length
                && f.Row(path) is { Local: not null, Remote: not null, Base: not null, LastError: null }, "The item does not sync again. " + story);
            return;
        }
        Check.Require(!Path.Exists(f.At("R/x")) && await f.InDropbox("R/x") == null && f.Row("R/x") == null && f.Row("R/f") is { Base: not null }, "The deletion did not reach the other side. " + story);
        Check.Require(gone == Side.Remote ? InBin(content) : await f.cloud.LastDeletionAsync("/Parent/" + path, default) is { IsDeleted: true, LastHash: not null }, "The deleted content is not kept. " + story);
    }

    // Dropbox can only export the ignored R/x. That is known, not unread, and it does not keep R when the user deletes it on the PC.
    private static async Task IgnoredExportOnlyDeleted()
    {
        await using var f = await SyncedPair.Synced("R/f");
        f.cloud.User.Create("/Parent/R/x", [1]);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("R/x", (await f.InDropbox("R/x"))! with { Hash = null, Size = RemoteFacts.NonDownloadable })], null, default);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(IgnoreRule.KindName.FileName, "x")] }, default);
        Check.Require(f.Row("R/x") is { Remote.Size: RemoteFacts.NonDownloadable }, "The fixture has no row for the item");
        Directory.Delete(f.At("R"), recursive: true); await f.Observe(new LocalSeen("R", null));
        await f.Turns();
        Check.Require(await f.InDropbox("R") == null && !Directory.Exists(f.At("R")) && f.Row("R") == null, "The deletion of the folder did not reach Dropbox: " + string.Join(", ", f.sent));
    }

    // What the user did with R/x/sub on the device while x was ignored. Its row stays as it was.
    private enum SubFolder { Untouched, Gone, Renamed }

    // R/x is an ignored folder that could not be read, and the bin takes folders apart, as on a phone. R is deleted in Dropbox and goes with x in it.
    private static async Task IgnoredUnreadFolder(SubFolder sub)
    {
        var content = Guid.NewGuid().ToByteArray(); byte[] inSub = [.. content, 7];
        await using var f = await SyncedPair.Synced(path => path switch { "R/f" => [1], "R/x/g" => content, _ => inSub }, ["R/f", "R/x/g", "R/x/sub/h"]);
        f.Files = new TestDoubles.BinInOtherStorage(f.Files);
        await f.Observe(new LocalSeen("R/x", LocalFacts.Unread(true, listedId: f.Seen("R/x").Facts!.FileId)));
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(IgnoreRule.KindName.FolderName, "x")] }, default);
        if (sub == SubFolder.Gone) Directory.Delete(f.At("R/x/sub"), recursive: true);
        if (sub == SubFolder.Renamed) Move(f, "R/x/sub", "R/x/other");
        await f.Observe(f.Seen("R/x/sub"));
        Check.Require(f.Row("R/x/sub") is { Local: { IsFolder: true, Size: >= 0 } }, "The fixture has no row for the folder in the ignored one");
        f.cloud.User.Delete("/Parent/R"); await f.ObserveDropbox();
        await f.Turns();
        var rows = await f.db.Observed.SubtreeAsync(f.pair.Id, PathNames.Key("R"), default).Select(r => r.Path + " " + r.LastError).ToArrayAsync();
        Check.Require(!Directory.Exists(f.At("R")) && await f.InDropbox("R") == null && rows.Length == 0 && InBin(content) && InBin(inSub) == (sub != SubFolder.Gone), $"The folder did not go whole. Sent [{string.Join(", ", f.sent)}]; stored [{string.Join(", ", rows)}]");
    }

    // The same item without a rule: what Dropbox has at R/x is not known, so R is not moved in one step.
    private static async Task UnreadWithoutRule()
    {
        await using var f = await SyncedPair.Synced("R/f", "R/x");
        f.cloud.SeedUnreadable("/Parent/R/x"); await f.ObserveDropbox();
        Move(f, "R", "T"); await f.Observe(new("R", null), f.Seen("T"), f.Seen("T/f"), f.Seen("T/x"));
        await f.Turns();
        Check.Require(!f.sent.Contains("MoveRemote T"), "The folder was moved in one step with an unread item in it: " + string.Join(", ", f.sent));
    }

    // R is deleted on the PC: the unread item stays in Dropbox, so R is not deleted there as one.
    private static async Task UnreadWithoutRuleDeleted()
    {
        await using var f = await SyncedPair.Synced("R/f", "R/x");
        f.cloud.SeedUnreadable("/Parent/R/x"); await f.ObserveDropbox();
        Directory.Delete(f.At("R"), recursive: true); await f.Observe(new LocalSeen("R", null));
        await f.Turns();
        Check.Require(await f.InDropbox("R/x") != null && await f.InDropbox("R/f") == null, "Dropbox does not hold just the unread item: " + string.Join(", ", f.sent));
    }

    private enum Item { File, Folder, FolderMadeAgain }

    private static readonly DateTimeOffset LongAgo = DateTimeOffset.UtcNow.AddHours(-1);
    private static Task LeftOutLongAgo(SyncedPair f, string path) => f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Exclusions = [new(path, Kept.Both, LongAgo)] }, default);

    // The hidden child still has its old number. Its last sync survives only a caught-up Save.
    private static async Task RenamedAgain(bool clear, bool scan, bool folder = false)
    {
        await using var f = await SyncedPair.Synced("A/f");
        var original = await f.InDropbox("A/f");
        await f.db.Pairs.SaveRulesAsync<int>(f.pair.Id, null, (pair, _, _) =>
            (pair.Rules with { Exclusions = [new("A")] }, [new("A", clear ? BaseClear.All : BaseClear.Unclean, false)], 0), default);
        Move(f, "A", "C");
        if (!clear) Make(f, "A");
        await f.Observe(new("A", clear ? null : f.Seen("A").Facts), f.Seen("C"));
        Check.Require(Rules(f) is ["A", "C"], "The rule did not follow the folder");
        await Tick(f, "C", OneSidePolicy.KeepEverything);
        var synced = await f.InDropbox("C/f");
        var old = f.Row("A/f"); var number = f.Seen("C/f").Facts!.FileId;
        Check.Require(Rules(f) is ["A"] && synced != null && f.Row("C/f")?.Base?.LocalFileId == number &&
            old?.Local?.FileId == number && old?.Remote == original && (clear ? old?.Base == null : old?.Base?.LocalFileId == number),
            "The renamed folder did not sync beside the frozen copy");
        var from = folder ? "C" : "C/f"; var to = folder ? "D" : "C/notes";
        await f.Exclude("A", from);
        File.WriteAllBytes(f.At("C/f"), [7, 8]);
        if (folder) Move(f, from, to); else File.Move(f.At(from), f.At(to));
        File.WriteAllBytes(f.At("beside"), [2]);
        if (scan) await Scan(f); else await f.Observe(new(from, null), f.Seen(to), f.Seen("beside"));
        await f.Turns();
        await f.RequireSent(["Upload beside"], "beside");
        Check.Require(Rules(f).SequenceEqual(["A", from, to]) && await f.InDropbox(to) == null && await f.InDropbox("A/f") == original &&
            await f.InDropbox("C/f") == synced && File.ReadAllBytes(f.At(folder ? "D/f" : to)) is [7, 8], "The second rename exposed a left-out item");
    }

    private static async Task MovedOutThenRenamed(bool local, bool folder)
    {
        await using var f = await SyncedPair.Synced(folder ? "A/f/" : "A/f");
        await f.Exclude("A");
        async Task Rename(string from, string to)
        {
            if (local) { File.Move(f.At(from), f.At(to)); await f.Observe(new(from, null), f.Seen(to)); }
            else { f.cloud.User.Move("/Parent/" + from, "/Parent/" + to); await f.ObserveDropbox(); }
            await f.Turns();
        }
        await Rename("A/f", "file");
        Check.Require(Rules(f) is ["A"] && f.Row("A/f")?.Base is { } old && f.Row("file")?.Base is { } current &&
            old.IsFolder == folder && current.IsFolder == folder && (local ? old.LocalFileId == current.LocalFileId : old.RemoteId != null && old.RemoteId == current.RemoteId),
            "The moved item and its excluded old name do not share a last sync number");
        await f.Exclude("A", "file"); f.sent.Clear();
        await Rename("file", "notes");
        await f.RequireSent([]);
        var there = await f.InDropbox("notes");
        Check.Require(Rules(f) is ["A", "file", "notes"] && (local ? File.Exists(f.At("notes")) && there == null : !Path.Exists(f.At("notes")) && there?.IsFolder == folder),
            "A name below a left-out folder prevented the rule from following the item");
    }

    private static async Task TickWithOldName(bool local)
    {
        await using var f = await SyncedPair.Synced("A/f");
        await f.Exclude("A");
        if (local) { Move(f, "A", "C"); await f.Observe(new("A", null), f.Seen("C")); }
        else { f.cloud.User.Move("/Parent/A", "/Parent/C"); await f.ObserveDropbox(); }
        Check.Require(Rules(f) is ["A", "C"] && f.Row("A")?.Base != null, "The old name has no rule or last sync");
        await Tick(f, "C", OneSidePolicy.KeepEverything);
        Check.Require(Rules(f) is ["A"] && f.Row("C/f")?.Base != null && File.Exists(f.At("C/f")) && await f.InDropbox("C/f") != null,
            "The scan undid the tick of the renamed folder");
    }

    private static async Task EditedAfterTick(bool local)
    {
        await using var f = await SyncedPair.Synced("report");
        await f.Exclude("report");
        if (local) { File.Move(f.At("report"), f.At("notes")); await f.Observe(new("report", null), f.Seen("notes")); }
        else { f.cloud.User.Move("/Parent/report", "/Parent/notes"); await f.ObserveDropbox(); }
        Check.Require(Rules(f) is ["notes", "report"], "The exclusion did not follow the rename");
        await SaveTick(f, "notes", OneSidePolicy.KeepEverything);
        var old = f.Row("report")!; var moved = f.Row("notes")!;
        Check.Require(Rules(f) is ["report"] && old.Base != null && (local
            ? old.Local == null && moved.Local != null && old.Base.LocalFileId == moved.Local.FileId
            : old.Remote == null && moved.Remote != null && old.Base.RemoteId == moved.Remote.Id), "No absent name with a last sync to follow");
        if (local) { File.WriteAllBytes(f.At("notes"), [2, 3]); await f.Observe(f.Seen("notes")); }
        else { f.cloud.User.Edit("/Parent/notes", [2, 3]); await f.ObserveDropbox(); }
        var edited = f.Row("notes")!;
        Check.Require(Rules(f) is ["report"] && (local ? edited.Local is { Size: 2 } pc && pc.FileId == moved.Local!.FileId
            : edited.Remote is { Size: 2 } cloud && cloud.Id == moved.Remote!.Id), "An edit in place undid the tick");
        await Looped(f, _ => { }, named: false);
        Check.Require(Rules(f) is ["report"] && File.ReadAllBytes(f.At("notes")) is [2, 3] &&
            (await f.InDropbox("notes")) is { Size: 2, Hash: { } hash } && hash == f.Row("notes")?.Base?.RemoteHash, "The edit did not sync");
    }

    private static async Task SyncedLink()
    {
        await using var f = await SyncedPair.Synced("left");
        f.pc.Apply("pair", new("", Side.Local, StimulusKind.HardLink, "left", "other"));
        await f.Observe(f.Seen("other")); await f.Turns();
        await f.RequireSent(["Upload other"], "left", "other");
        await f.Exclude("left"); File.Delete(f.At("left"));
        File.WriteAllBytes(f.At("other"), [2, 3]);
        await f.Observe(new("left", null), f.Seen("other")); await f.Turns();
        Check.Require(Rules(f) is ["left"] && (await f.InDropbox("other"))?.Size == 2 && (await f.InDropbox("left"))?.Size == 1,
            "The surviving synced link took the deleted link's rule");
    }

    // The tick of a left-out item, as a Save writes it, and what the pair's loop then does.
    private static async Task<string[]> Tick(SyncedPair f, string path, OneSidePolicy policy = OneSidePolicy.RespectDeletes)
    {
        await SaveTick(f, path, policy);
        return await Looped(f, _ => { }, named: false);
    }

    private static Task SaveTick(SyncedPair f, string path, OneSidePolicy policy) =>
        f.db.Pairs.SaveRulesAsync<int>(f.pair.Id, null, (pair, _, _) =>
        {
            var rule = pair.Rules.Exclusions.Single(e => e.Path == path);
            var key = PathNames.Key(path);
            return (pair.Rules with { Exclusions = [.. pair.Rules.Exclusions.Where(e => !PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), key))],
                FirstSyncs = [new(path, FirstRunPolicy.NewestWins, policy, rule.Since)] },
                [new(key, policy == OneSidePolicy.RespectDeletes ? BaseClear.None : BaseClear.All, true)], 0);
        }, default);

    // Ticking the renamed folder must not let the old name follow the file's last sync back into it.
    private static async Task TickedAfterRename(bool folder)
    {
        var old = folder ? "A/f/diary" : "A/f";
        var file = folder ? "C/f/diary" : "C/f";
        await using var f = await SyncedPair.Synced(old);
        await f.Exclude("A/f", "A");
        f.cloud.User.Delete("/Parent/A"); await f.ObserveDropbox();
        Check.Require(f.Row(old)?.Base != null, "The left-out file has no last sync");
        Move(f, "A", "C"); await f.Observe(new("A", null), f.Seen("C"));
        var previous = f.Row(old);
        Check.Require(Rules(f) is ["A/f", "C", "C/f"] && previous?.Base == null, "The old name lost its rule or kept the file's number");
        await Tick(f, "C");
        Check.Require(Rules(f) is ["A/f"] && f.Row(file)?.Base != null && await f.InDropbox(file) != null && File.Exists(f.At(file)),
            "The file did not stay ticked and sync: " + string.Join(", ", Rules(f)));
        if (!folder) return;

        // A second stored copy of the file number would leave the rename with two destinations and the new name unprotected.
        const string renamed = "C/f/notes";
        await f.Exclude("A/f", file);
        File.Move(f.At(file), f.At(renamed));
        await f.Observe(new(file, null), f.Seen(renamed));
        await f.Turns();
        Check.Require(Rules(f).SequenceEqual(["A/f", file, renamed]) && File.Exists(f.At(renamed)) && await f.InDropbox(renamed) == null,
            "The renamed file did not stay left out: " + string.Join(", ", Rules(f)));
        Check.Require(previous?.Local == null && previous?.Remote == null, "The empty name kept an observation of the file");
    }

    private static bool InBin(byte[] content) => new RecycleBinReader().RecoveredVersions(PcUser.Bin).Contains(VersionLedger.Id(content));

    // A synced item gets a left-out name, so Sync Shark deletes it in Dropbox. It gets its own name back, is left out there and is ticked again: that deletion was
    // not the user's, so the item goes up again. Of a folder that is gone in Dropbox the scan names no files, of one that was made there again it does.
    private static async Task TickedAgain(Item item, bool held)
    {
        var content = Guid.NewGuid().ToByteArray();
        string[] Files(string name) => item == Item.File ? [name] : In(name);
        await using var f = await SyncedPair.Synced(_ => content, ["beside", .. Files("S"), .. held ? Files("A") : []]);
        await LeftOutLongAgo(f, "A");
        if (held)
        {
            if (item == Item.File) File.Delete(f.At("A")); else Directory.Delete(f.At("A"), recursive: true);
            await f.Observe(new LocalSeen("A", null));
        }
        await Looped(f, x => Move(x, "S", "A"), named: false);
        Check.Require(await f.InDropbox("S") == null && Rules(f) is ["A"], "The fixture did not delete the item in Dropbox; left out are " + string.Join(", ", Rules(f)));
        await Looped(f, x => Move(x, "A", "S"), named: false);
        Check.Require(Rules(f).SequenceEqual(held ? ["A", "S"] : ["S"]) && await f.InDropbox("S") == null, "The exclusion did not go with the item: " + string.Join(", ", Rules(f)));
        if (item == Item.FolderMadeAgain) await Looped(f, x => x.cloud.User.CreateFolder("/Parent/S"), named: false);
        var sent = await Tick(f, "S");
        var there = InDropbox(f);
        var story = $"Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", there.Keys)}]; left out [{string.Join(", ", Rules(f))}]";
        foreach (var path in Files("S"))
            Check.Require(File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(content) && there.ContainsKey(path) && f.Row(path) is { Local: not null, Remote: not null, Base: not null }, path + " does not sync again. " + story);
        Check.Require(!InBin(content) && !sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Something was deleted. " + story);
    }

    // The opposite: the user deletes the left-out file in Dropbox, at the name it has then. Ticked again, it goes to the bin, also when it was renamed while it was left out.
    private static async Task DeletedByUser(bool renamed)
    {
        var content = Guid.NewGuid().ToByteArray(); var name = renamed ? "T" : "S";
        await using var f = await SyncedPair.Synced(_ => content, ["beside", "S"]);
        await LeftOutLongAgo(f, "S");
        if (renamed)
        {
            await Looped(f, x => Move(x, "S", "T"), named: false);
            await Looped(f, x => x.cloud.User.Move("/Parent/S", "/Parent/T"), named: false);
        }
        Check.Require(Rules(f).SequenceEqual([name]) && await f.InDropbox(name) != null, "The fixture has no left-out file on both sides; left out are " + string.Join(", ", Rules(f)));
        await Looped(f, x => x.cloud.User.Delete("/Parent/" + name), named: false);
        Check.Require(File.Exists(f.At(name)), "The deletion of a left-out file came to the PC");
        var sent = await Tick(f, name);
        Check.Require(!File.Exists(f.At(name)) && await f.InDropbox(name) == null && InBin(content), $"The user's deletion did not count. Sent [{string.Join(", ", sent)}]");
    }

    // What the new folder at the old name holds: files with the old names, one of them with the old content; only one of them; or the old file itself.
    private static void NewFiles(SyncedPair f) { Fill(f, "A"); File.WriteAllBytes(f.At("A/f"), [1]); }
    private static void OneFile(SyncedPair f) { Make(f, "A"); File.WriteAllBytes(f.At("A/f"), [7]); }
    private static void PutBack(SyncedPair f) { Make(f, "A"); File.Move(f.At("C/f"), f.At("A/f")); }

    // The left-out folder was synced once and then deleted in Dropbox, which nobody followed below its name. What the new folder there holds is uploaded, and
    // nothing is asked for what is gone.
    private static async Task GoneInDropbox(Action<SyncedPair> fill)
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await f.Exclude("A");
        f.cloud.User.Delete("/Parent/A"); await f.ObserveDropbox();
        Check.Require(f.Row("A")!.Remote == null && f.Row("A/f") is { Remote: not null, Base: not null }, "The fixture has no old rows below the left-out name");
        var sent = await Looped(f, x => { Move(x, "A", "C"); fill(x); }, named: false);
        string[] made = [.. In("A").Where(path => File.Exists(f.At(path)))];
        var story = $"Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", InDropbox(f).Keys)}]; left out [{string.Join(", ", Rules(f))}]";
        Check.Require(Rules(f).SequenceEqual(["C"]) && made.Contains("A/f"), "The exclusion did not go with the folder, or the new file went. " + story);
        Check.Require(InDropbox(f).Keys.Order(StringComparer.Ordinal).SequenceEqual(made) && !sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)), "Dropbox does not hold what was made. " + story);
        foreach (var path in In("A")) Check.Require(made.Contains(path) ? f.Row(path) is { Local: not null, Base: not null } : f.Row(path) == null, path + " is not settled. " + story);
    }

    // The mirror: what Dropbox has at the old name after the rename there. Files with the old names, one of them with the old content; only one of them;
    // nothing; or the old file itself.
    private static readonly (string Name, Action<SyncedPair> Change, (string Path, byte Content)[] Made)[] MadeInDropbox =
    [
        ("new files", FillInDropbox, [("A/f", 1), ("A/sub/g", 7)]),
        ("one file", f => f.cloud.User.Create("/Parent/A/f", [1]), [("A/f", 1)]),
        ("nothing", _ => { }, []),
        ("put back", f => f.cloud.User.Move("/Parent/C/f", "/Parent/A/f"), [("A/f", 1)]),
    ];

    private static void FillInDropbox(SyncedPair f) { f.cloud.User.Create("/Parent/A/f", [1]); f.cloud.User.Create("/Parent/A/sub/g", [7]); }

    // A is left out and then deleted on one side only, which nobody follows below its name.
    private static async Task Delete(SyncedPair f, bool onDevice)
    {
        await f.Exclude("A");
        if (onDevice) { Directory.Delete(f.At("A"), recursive: true); await f.Observe(new LocalSeen("A", null)); }
        else { f.cloud.User.Delete("/Parent/A"); await f.ObserveDropbox(); }
    }

    // The left-out folder was synced once and then deleted on the device. What the new folder in Dropbox holds comes to the device, and nothing is asked
    // for what is gone.
    private static async Task GoneOnDevice(Action<SyncedPair> change, (string Path, byte Content)[] made, bool whole)
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await Delete(f, onDevice: true);
        Check.Require(f.Row("A")!.Local == null && f.Row("A/f") is { Local: not null, Base: not null }, "The fixture has no old rows below the left-out name");
        // Dropbox gives many changes in one page, the fake account one.
        var reader = !whole ? null : new PairLoopChecks.Reader(f.cloud, PairLoopChecks.WholeChange(f.cloud));
        var sent = await Looped(f, x => { x.cloud.User.Move("/Parent/A", "/Parent/C"); change(x); }, named: false, reader: reader);
        var there = InDropbox(f);
        var story = $"Sent [{string.Join(", ", sent)}]; Dropbox has [{string.Join(", ", there.Keys)}]; left out [{string.Join(", ", Rules(f))}]; stored [{await Stored(f)}]";
        Check.Require(Rules(f).SequenceEqual(["C"]) && !Directory.Exists(f.At("C")), "The exclusion did not go with the folder. " + story);
        Check.Require(!sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)) && made.All(m => there.ContainsKey(m.Path)), "Something was deleted. " + story);
        foreach (var (path, content) in made)
            Check.Require(File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual([content]) && f.Row(path) is { Local: not null, Remote: not null, Base: not null }, path + " did not come to the device. " + story);
        foreach (var path in In("A").Except(made.Select(m => m.Path))) Check.Require(f.Row(path) == null && !File.Exists(f.At(path)), path + " is not settled. " + story);
    }

    // The device still holds the left-out folder at its old name, so that name stays left out as well, whatever stands there in Dropbox.
    private static async Task StillOnDevice()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await f.Exclude("A");
        var sent = await Looped(f, x => { x.cloud.User.Move("/Parent/A", "/Parent/C"); x.cloud.User.Create("/Parent/A/f", [7]); }, named: false);
        Check.Require(Rules(f).SequenceEqual(["A", "C"]) && sent.Length == 0, $"Left out are {string.Join(", ", Rules(f))}; sent [{string.Join(", ", sent)}]");
        foreach (var path in In("A"))
            Check.Require(File.ReadAllBytes(f.At(path)) is [1] && f.Row(path) is { Local: not null, Base: not null }, "The device or the store lost " + path);
    }

    private static RemoteSeen InPair(SyncedPair f, RemoteSeen entry) => entry with { Path = PathNames.RelativeUnderDropboxRoot(f.pair.RemoteRoot, entry.Path)! };

    // One write is given the rename and what is new at the old name, below it too: that is there afterwards, and nothing of the old rows.
    private static async Task OnePage()
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await Delete(f, onDevice: true);
        var page = new RemotePage([], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, true);
        f.cloud.User.Move("/Parent/A", "/Parent/C"); FillInDropbox(f);
        var seen = new List<RemoteSeen>();
        while (page.HasMore) { page = await f.cloud.ContinueAsync(page.Cursor, default); seen.AddRange(page.Entries.Select(e => InPair(f, e))); }
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, seen, null, default);
        await RequireNew(f, local: false);
    }

    // The scan was opened before the folder was left out, so it read what is below the old name too. The write that moves the rule stores that.
    private static async Task Scanned(bool local)
    {
        await using var f = await SyncedPair.Synced(In("A"));
        await using var scan = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
        await Delete(f, onDevice: !local);
        if (local)
        {
            Move(f, "A", "C"); Fill(f, "A");
            await scan.AddLocalAsync([.. new[] { "A", "A/sub", "C", "C/sub" }.Concat(In("A")).Concat(In("C")).Select(f.Seen)], default);
        }
        else
        {
            f.cloud.User.Move("/Parent/A", "/Parent/C"); FillInDropbox(f);
            await scan.AddRemoteAsync([.. f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Select(e => InPair(f, e))], default);
        }
        await scan.MergeAsync(local, !local, default);
        await RequireNew(f, local);
    }

    // The rule went along, and the store has the new items of this side at the old name, without a last sync and without the other side's old rows.
    private static async Task RequireNew(SyncedPair f, bool local)
    {
        Check.Require(Rules(f).SequenceEqual(["C"]), "Left out are " + string.Join(", ", Rules(f)));
        foreach (var path in In("A").Prepend("A"))
        {
            var row = f.Row(path);
            Check.Require(row is { Base: null } && (local ? row.Remote == null && row.Local?.FileId == f.Seen(path).Facts!.FileId : row.Local == null && row.Remote?.Id == (await f.InDropbox(path))!.Id),
                $"{path} is not stored as new: device {row?.Local}, Dropbox {row?.Remote}, last sync {row?.Base}");
        }
    }

    // The old rows are cleared only in the write that moves the rule, with the same statements however many there are.
    private static async Task ClearingCost(bool local)
    {
        var clearBase = Sql.Get(SqlKey.ClearBase).Split('$')[0];
        var costs = new List<int>();
        foreach (var files in new[] { 3, 30 })
        {
            int statements = 0, clearing = 0;
            await Harness.SqlTrace.TraceOpened(sql =>
            {
                Interlocked.Increment(ref statements);
                if (sql.StartsWith($"UPDATE item SET {(local ? "remote" : "local")}_name=NULL", StringComparison.Ordinal) || sql.StartsWith(clearBase, StringComparison.Ordinal)) Interlocked.Increment(ref clearing);
            }, async () =>
            {
                await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, files).Select(i => "A/" + i), "beside"]);
                await Delete(f, onDevice: !local);
                var old = f.Row("A")!;
                var beside = await f.InDropbox("beside");
                Interlocked.Exchange(ref clearing, 0);
                if (local) await f.Observe(f.Seen("beside"), new("other", new(false, 1, 1, 1)));
                else await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("beside", beside), new("other", beside! with { Id = "id:other" })], null, default);
                Check.Require(Volatile.Read(ref clearing) == 0, "A write without a moved rule cleared something");
                Interlocked.Exchange(ref statements, 0);
                if (local) await f.Observe(new("A", null), new("C", old.Local));
                else await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("A", null), new("C", old.Remote)], null, default);
                Check.Require(Volatile.Read(ref clearing) == 2 && Rules(f) is ["C"], $"{clearing} statements cleared the old rows; left out are {string.Join(", ", Rules(f))}");
                costs.Add(statements);
            });
        }
        Console.WriteLine($"The write that moves the rule, {(local ? "device" : "Dropbox")}: {string.Join(" and ", costs)} statements for 3 and 30 old rows");
        Check.Require(costs[0] == costs[1], "The statements grew with the old rows: " + string.Join(", ", costs));
    }

    // The reader is given the rules from before the first page for every page. The pair's loop gives it the saved ones each time, and that is DuringLongTurn; here
    // the write that moves a rule, and the listing after it, must be right from old rules too.
    private static async Task LaterPages()
    {
        await using var f = await SyncedPair.Synced("beside");
        await LeaveOut(f, "A", folder: true);
        await Observed(f, async page =>
        {
            Move(f, "A", "C"); await page();
            Fill(f, "A"); await page();
            foreach (var path in In("A")) Check.Require(f.Row(path)?.Local != null, path + " was not stored; stored is " + await Stored(f));
            Make(f, "C/new"); await page();
            Check.Require(f.Row("C/new")?.Local == null, "What is left out was stored: " + await Stored(f));
        });
    }

    // The pair's own loop is in one long download while the left-out folder is moved and then, page by page, its old name is used again.
    private static async Task DuringLongTurn()
    {
        await using var f = await SyncedPair.Synced("beside");
        await LeaveOut(f, "A", folder: true);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
        using var release = new ManualResetEventSlim(); var downloading = false;
        var reader = new PairLoopChecks.Reader(f.cloud) { BeforeDownload = () => { Volatile.Write(ref downloading, true); release.Wait(Check.HangLimit); } };
        f.cloud.User.Create("/Parent/slow", [3]);
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var (loop, work, until) = RepairChecks.Start(f.pair, f.db, volume, f.cloud, log, TimeProvider.System, stop.Token, reader);
        async Task Page() { var head = volume.Head(); await until(() => volume.CaughtUp(f.pair.Id, head)); }
        try
        {
            await until(() => Volatile.Read(ref downloading));
            Move(f, "A", "C"); await Page();
            Make(f, "A/sub"); await Page();
            foreach (var path in In("A")) File.WriteAllBytes(f.At(path), [7]);
            Make(f, "C/new"); await Page();
            release.Set(); await Page();
            await until(() => RepairChecks.Quiet(loop, f.db, f.pair, stop.Token));
        }
        finally { release.Set(); await RepairChecks.Stopped(work, stop); }
        var there = InDropbox(f);
        Check.Require(Rules(f).SequenceEqual(["C"]) && await f.InDropbox("C") == null, "The exclusion did not go with the folder: " + string.Join(", ", there.Keys));
        Check.Require(In("A").All(there.ContainsKey), "What was made at the old name while the loop was busy is not in Dropbox, which has " + string.Join(", ", there.Keys));
    }

    // Explorer's marks are asked for by the rules that stand after the page. Windows takes the mark off a folder or file that is renamed.
    private static async Task Marks(bool folder)
    {
        await using var f = await SyncedPair.Synced("beside");
        await LeaveOut(f, "A", folder);
        var asked = new ConcurrentQueue<string>();
        await Observed(f, async page => { Move(f, "A", "C"); Fill(f, "A"); await page(); }, (path, _, excluded) => asked.Enqueue($"{path} {excluded}"));
        string[] expected = folder ? ["C True", "C/f True", "C/sub True"] : ["C True"];
        Check.Require(asked.Distinct().Order(StringComparer.Ordinal).SequenceEqual(expected), "Marks were asked for by other rules: " + string.Join(", ", asked));
    }

    // Reads the change journal with the rules as they are now, never renewed. The check's argument waits until the changes so far are stored as one page.
    private static async Task Observed(SyncedPair f, Func<Func<Task>, Task> check, Action<string, long, bool>? reconcile = null)
    {
        var trouble = new ConcurrentQueue<string>();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, new RepairChecks.Log(trouble.Enqueue));
        var held = new PathScope(f.db.Pairs.Find(f.pair.Id)!);
        var start = volume.Head();
        using var stop = new CancellationTokenSource();
        var pump = Task.CompletedTask;
        try
        {
            await check(async () =>
            {
                if (pump.IsCompleted)
                {
                    await volume.AttachAsync(f.pair, () => held, start, () => { }, (cause, _) => throw new InvalidDataException(cause), default, reconcile: reconcile);
                    pump = volume.RunAsync(stop.Token);
                }
                var head = volume.Head();
                await volume.ReachedAsync(f.pair.Id, head).WaitAsync(Check.HangLimit);
                Check.Require(volume.CaughtUp(f.pair.Id, head), "The page was not stored: " + string.Join(" | ", trouble));
            });
        }
        finally { await RepairChecks.Stopped(pump, stop); }
    }
}
