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
    internal static async Task<string[]> Looped(SyncedPair f, Action<SyncedPair> change, bool named, IVolumeJournal? journal = null)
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
        var (loop, work, until) = RepairChecks.Start(f.pair, f.db, volume, f.cloud, log, TimeProvider.System, stop.Token);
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
