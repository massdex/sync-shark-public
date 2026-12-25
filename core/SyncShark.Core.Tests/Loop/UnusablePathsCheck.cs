using SyncShark.Cases.Tests.Convergence;
using System.Collections.Concurrent;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using static SyncShark.Core.Tests.Loop.ListedNamesCheck;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A listed path that is no place goes the way of an invalid file name. Every page here passes the real Dropbox decoder.</summary>
internal sealed class UnusablePathsCheck(PcUser pc, PairDef pair, FakeDropbox cloud, bool goneFirst, bool split, CancellationToken ct)
{
    // What Dropbox may list although it is no place, up to the item's own name, and what it is kept as. The last is an ordinary
    // invalid file name: the others take its way.
    private static readonly (string Listed, string Stored)[] Paths = [
        ("at//", "at/?:/"), ("at/./", "at/?:./"), ("at/../", "at/?:../"), ("at\\", "?:at%92"), ("at\0", "?:at%00"), ("at:", "at:")];
    private static readonly int[] All = [.. Enumerable.Range(0, Paths.Length)];

    // Per path two synced files and a synced folder: "file" and "folder" are corrected later, "gone" is deleted; "new" and "brief" were never synced.
    private static readonly string[] Files = ["file", "gone"], Synced = [.. Files, "folder"], Unsynced = ["new", "brief"], Corrected = ["file", "folder", "new"];
    private readonly ConcurrentQueue<string> effects = new();

    // The renames arrive in both orders, on one page and on two; every step starts from the saved database.
    public static async Task Run()
    {
        foreach (var goneFirst in new[] { true, false })
            foreach (var split in new[] { true, false })
            {
                using var pc = new PcUser();
                var (pair, cloud) = await RepairChecks.Bound(pc);
                using var stop = new CancellationTokenSource();
                var check = new UnusablePathsCheck(pc, pair, cloud, goneFirst, split, stop.Token);
                // Each step has the hang limit to itself.
                foreach (var step in new Func<Task>[] { check.FirstSync, check.Renamed, check.CorrectedOrDeleted }) { stop.CancelAfter(Check.HangLimit); await step(); }
            }
    }

    private async Task FirstSync()
    {
        cloud.User.CreateFolder("/Parent/at");
        foreach (var i in All)
        {
            foreach (var kind in Files) Create(kind + i);
            cloud.User.CreateFolder("/Parent/folder" + i);
            Create($"folder{i}/child");
        }
        await Session((_, _, until) => until(() => All.All(i => Synced.All(kind => File.Exists(Pc(kind, i))))));
        effects.Clear();
    }

    private async Task Renamed()
    {
        foreach (var i in All)
        {
            foreach (var kind in Synced) cloud.User.Move($"/Parent/{kind}{i}", $"/Parent/{Paths[i].Listed}{kind}{i}");
            foreach (var kind in Unsynced) Create(Paths[i].Listed + kind + i);
        }
        Create("ordinary");
        await Session(async (loop, db, until) =>
        {
            await until(() => File.Exists(pc.At("pair/ordinary")) && All.All(i => Unsynced.All(kind => Noticed(db, kind, i)) && Synced.All(kind => db.Pairs.VisibleNotice(pair.Id, kind + i)?.LastError != null)));
            Kept(db, Synced, "Renamed");
            var before = loop.Status.LastRepairEnd; loop.RequestRepair();
            await until(() => loop.Status.LastRepairEnd != before);
            Kept(db, Synced, "Repair");
            Check.Require(All.All(i => Unsynced.All(kind => Noticed(db, kind, i))), "Repair: a new item at an unusable path lost its notice");
            TreeCompare.Multiset([nameof(Op.Download)], effects, "Effects of renames to unusable paths");
        });
        effects.Clear();
    }

    private async Task CorrectedOrDeleted()
    {
        foreach (var i in All)
        {
            foreach (var kind in Corrected) cloud.User.Move($"/Parent/{Paths[i].Listed}{kind}{i}", $"/Parent/good{kind}{i}");
            foreach (var kind in new[] { "gone", "brief" }) cloud.User.Delete($"/Parent/{Paths[i].Listed}{kind}{i}");
        }
        await Session(async (loop, db, until) =>
        {
            // A renamed folder is unread, and says so, until it has been listed at its new place.
            await until(() => All.All(i => Corrected.All(kind => File.Exists(pc.At($"pair/good{kind}{i}" + (kind == "folder" ? "/child" : "")))) && db.Pairs.VisibleNotice(pair.Id, "goodfolder" + i)?.LastError == null &&
                !File.Exists(Pc("gone", i)) && db.Pairs.VisibleNotice(pair.Id, "gone" + i) == null));
            foreach (var i in All)
            {
                Check.Require(!File.Exists(Pc("file", i)) && !Directory.Exists(pc.At("pair/folder" + i)), "Corrected: the old PC name stayed");
                Check.Require(new[] { "file", "folder", "goodfile", "goodfolder" }.All(kind => db.Pairs.VisibleNotice(pair.Id, kind + i)?.LastError == null) &&
                    Unsynced.All(kind => !Noticed(db, kind, i)), $"Corrected: a notice of {Paths[i].Stored} stayed");
            }
            TreeCompare.Multiset([.. Enumerable.Repeat(nameof(Op.MoveLocal), 2 * All.Length), .. Enumerable.Repeat(nameof(Op.Download), All.Length), .. Enumerable.Repeat(nameof(Op.DeleteLocal), All.Length)], effects, "Effects of the corrected and deleted paths");
        });
    }

    private string Pc(string kind, int i) => pc.At("pair/" + kind + i + (kind == "folder" ? "/child" : ""));
    private void Create(string path) => cloud.User.Create("/Parent/" + path, [1]);
    private bool Noticed(Db db, string kind, int i) => db.Pairs.VisibleNotice(pair.Id, Paths[i].Stored + kind + i)?.LastError?.Split('\t')[0] == nameof(TextKey.FailNameForbidden);
    private void Kept(Db db, string[] kinds, string step)
    {
        foreach (var i in All) foreach (var kind in kinds)
        {
            Check.Require(File.Exists(Pc(kind, i)) && File.ReadAllBytes(Pc(kind, i)) is [1], $"{step}: the PC copy of {kind}{i} did not stay");
            Check.Require(db.Pairs.VisibleNotice(pair.Id, kind + i)?.LastError == $"{nameof(TextKey.FailNameForbidden)}\t{Paths[i].Stored}{kind}{i}",
                $"{step}: {kind}{i} was noticed as {db.Pairs.VisibleNotice(pair.Id, kind + i)?.LastError}");
        }
    }

    private RemotePage[] Arrange(RemotePage page)
    {
        var entries = page.Entries.OrderBy(e => e.Facts == null != goneFirst).ToArray();
        var first = entries.TakeWhile(e => e.Facts == null == goneFirst).Count();
        return split && first != 0 && first != entries.Length
            ? [new(entries[..first], "rest", true), new(entries[first..], page.Cursor, false)] : [new(entries, page.Cursor, false)];
    }

    private async Task Session(Func<PairLoop, Db, Func<Func<bool>, Task>, Task> body)
    {
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Effect\t", StringComparison.Ordinal)) effects.Enqueue(line.Split('\t')[1]); });
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct);
        if (await db.Observed.RemoteCursorAsync(pair.Id, ct) == null) await db.Pairs.AddAsync(pair, ct);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Running(pair, db, cloud, log, end, (loop, until) => body(loop, db, until), arrange: Arrange);
    }

    // Match exactly takes what only Dropbox has, by its own address: a name that starts like a respelled one goes, its excluded sibling stays,
    // and an item that has no address is noticed, never asked for, while the others go on.
    public static async Task MatchExactly()
    {
        const string marked = "?:A", sibling = "?:?:A", good = "good", ordinary = "ordinary";
        string[] unusable = ["at/?:", "at/?:/x", "at/?:.", "?:b%92c"];
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc); using var stop = new CancellationTokenSource(Check.HangLimit);
        Directory.CreateDirectory(pc.At("pair/at")); File.WriteAllBytes(pc.At("pair/" + ordinary), [1]);
        foreach (var path in new[] { "at", marked, sibling, good, "at//x", "at/.", @"b\c" }) cloud.User.CreateFolder("/Parent/" + path);
        bool Listed(string path) => cloud.Snapshot("/Parent").Entries.Any(e => e.Path == "/Parent/" + path);
        using var http = new HttpClient(Wire(cloud)); var reader = Decoded(cloud, http);
        pair = pair with { Rules = pair.Rules with { Exclusions = [new(sibling)], FirstSyncs = [new("", FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly)] } };
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), stop.Token); await db.Pairs.AddAsync(pair, stop.Token);
        string State() => $"marked {Listed(marked)}, sibling {Listed(sibling)}, good {Listed(good)}, ordinary {Listed(ordinary)}, looks {reader.Calls[nameof(reader.ChildrenAsync)]}, notices " +
            string.Join(' ', unusable.Select(p => db.Pairs.VisibleNotice(pair.Id, p)?.LastError ?? "none"));
        var expected = $"marked False, sibling True, good False, ordinary True, looks 2, notices {string.Join(' ', unusable.Select(_ => nameof(TextKey.FailNameForbidden)))}";
        await Running(pair, db, cloud, new RepairChecks.Log(), stop, (_, until) => until(() => State() == expected), reader: reader);
        Check.Require(State() == expected && new[] { "at//x", "at/.", @"b\c" }.All(Listed), "Match exactly ended with " + State());
    }

    // A scan of just such an item, as Sync again starts it: both sides complete, and it records the item and what is in it, and nothing beside it.
    public static async Task RangeScan()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc); var log = new RepairChecks.Log();
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        using var http = new HttpClient(Wire(cloud));
        cloud.User.CreateFolder("/Parent/at"); cloud.User.Create("/Parent/beside", [1]);
        RemoteFacts? Seen(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))?.Remote;
        foreach (var (listed, stored) in Paths[..^1])
        {
            var item = stored + "x";
            async Task Scan(string step)
            {
                using var stop = new CancellationTokenSource(Check.HangLimit);
                var result = await Repair.RunAsync(pair, volume, db.Observed, Decoded(cloud, http), false, item, log, stop.Token);
                Check.Require(result is { LocalComplete: true, RemoteComplete: true }, $"{step}: a side of the scan of {item} did not complete");
            }
            cloud.User.CreateFolder($"/Parent/{listed}x"); var child = cloud.User.Create($"/Parent/{listed}x/child", [1]);
            await Scan("Listed");
            Check.Require(Seen(item) is { IsFolder: true, Size: >= 0 } && Seen(item + "/child")?.Id == child.Id && Seen("beside") == null, $"The scan of {item} lost the item or left its range");
            cloud.User.Delete($"/Parent/{listed}x");
            await Scan("Deleted");
            Check.Require(Seen(item) == null && Seen(item + "/child") == null, $"The scan kept {item} after its deletion");
        }
    }
}
