using System.Collections.Concurrent;
using SyncShark.Core.LocalFeed;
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
        .. from fill in new[] { NewFiles, OneFile, PutBack } select new Check($"{nameof(GoneInDropbox)} {fill.Method.Name}", () => GoneInDropbox(fill)),
        .. from c in MadeInDropbox from whole in new[] { false, true } select new Check($"{nameof(GoneOnDevice)} {c.Name}{(whole ? " in one page" : "")}", () => GoneOnDevice(c.Change, c.Made, whole)), new(nameof(StillOnDevice), StillOnDevice), new(nameof(OnePage), OnePage),
        .. from local in new[] { true, false } from check in new[] { ClearingCost, Scanned } select new Check($"{check.Method.Name} {(local ? "device" : "Dropbox")}", () => check(local)),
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

    // The app was closed during the change, so one read holds all of it. The pair's own loop then runs from the saved positions until nothing is due; it scans nothing.
    internal static async Task<string[]> Looped(SyncedPair f, Action<SyncedPair> change, bool named, IVolumeJournal? journal = null, IRemoteReader? reader = null)
    {
        var lines = new ConcurrentQueue<string>();
        var log = new RepairChecks.Log(lines.Enqueue);
        journal ??= new UsnJournal();
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log, named ? new NamedJournal(f.pair, journal) : journal);
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], volume.Head(), default);
        change(f);
        var head = volume.Head();
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var (loop, work, until) = RepairChecks.Start(f.pair, f.db, volume, f.cloud, log, TimeProvider.System, stop.Token, reader);
        try { await until(() => volume.CaughtUp(f.pair.Id, head) && RepairChecks.Quiet(loop, f.db, f.pair, stop.Token)); }
        finally { await RepairChecks.Stopped(work, stop); }
        Check.Require(!lines.Any(l => l.Contains("RequestRepair", StringComparison.Ordinal)), "A scan ran: " + string.Join(" | ", lines));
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
        var before = InDropbox(f);
        var sent = await Looped(f, x => { Move(x, "A", "C"); if (known) Move(x, "B", "A"); else Fill(x, "A"); }, named: false);
        var after = InDropbox(f);
        Console.WriteLine($"{nameof(StillInDropbox)} {(known ? "known" : "new")}: sent [{string.Join(", ", sent)}]");
        Check.Require(Rules(f).SequenceEqual(["A", "C"]), "Left out are " + string.Join(", ", Rules(f)));
        Check.Require(In("A").All(p => after.GetValueOrDefault(p) == before[p]) && !after.Keys.Any(p => p.StartsWith("C/", StringComparison.Ordinal)), "Dropbox has " + string.Join(", ", after.Keys));
        foreach (var path in In("A").Concat(In("C"))) Check.Require(File.Exists(f.At(path)), "The PC lost " + path);
        foreach (var path in In("A")) Check.Require(f.Row(path) is { Remote: not null, Base: not null }, "The store lost what Dropbox still has at " + path);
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
        var reader = !whole ? null : new PairLoopChecks.Reader(f.cloud, async (cursor, token) =>
        {
            var page = await f.cloud.ContinueAsync(cursor, token);
            while (page.HasMore) { var next = await f.cloud.ContinueAsync(page.Cursor, token); page = next with { Entries = [.. page.Entries, .. next.Entries] }; }
            return page;
        });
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
        var costs = new List<int>();
        foreach (var files in new[] { 3, 30 })
        {
            int statements = 0, clearing = 0;
            await Harness.SqlTrace.TraceOpened(sql =>
            {
                Interlocked.Increment(ref statements);
                if (sql.StartsWith($"UPDATE item SET {(local ? "remote" : "local")}_name=NULL", StringComparison.Ordinal) || sql.StartsWith("UPDATE item SET base_exists=0", StringComparison.Ordinal)) Interlocked.Increment(ref clearing);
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
