using SyncShark.Cases.Tests.Convergence;
using System.Collections.Concurrent;
using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Dropbox;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A listed name with a control character concerns that item only; the pair goes on. Every page here passes the real Dropbox decoder.</summary>
internal static class ListedNamesCheck
{
    private static readonly string[] Unusable = ["a\tb", "a\nb", "a\u0001b"], Usable = ["a\u007fb", "a\u0085b"];

    public static async Task Run()
    {
        await MalformedPage();
        await RootWithSeparator();
    }

    // The account's own pages in Dropbox's words; a listing always takes a second page.
    internal static ReplyWire Wire(FakeDropbox cloud, Action<bool>? listed = null, Func<RemotePage, RemotePage[]>? arrange = null)
    {
        RemotePage? rest = null;
        return new(async (request, ct) =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            if (Routes.NameOf(request.RequestUri) == DropboxProtocol.ListFolder)
            {
                var deleted = body.RootElement.GetProperty(DropboxProtocol.IncludeDeleted).GetBoolean();
                var (entries, cursor) = cloud.Snapshot(body.RootElement.GetProperty("path").GetString()!, deleted);
                listed?.Invoke(deleted);
                rest = new(entries[1..], cursor, false);
                return await Reply(new(entries[..1], "rest", true));
            }
            var at = body.RootElement.GetProperty(DropboxProtocol.Cursor).GetString()!;
            if (at == "rest") return await Reply(rest!);
            var page = await cloud.ContinueAsync(at, ct);
            if (arrange == null) return await Reply(page);
            var all = page.Entries.ToList();
            while (page.HasMore) { page = await cloud.ContinueAsync(page.Cursor, ct); all.AddRange(page.Entries); }
            var arranged = arrange(page with { Entries = all });
            rest = arranged[^1];
            return await Reply(arranged[0]);
        });
    }
    private static Task<HttpResponseMessage> Reply(RemotePage page) => Json(JsonSerializer.Serialize(new Dictionary<string, object> {
        [DropboxProtocol.Entries] = page.Entries.Select(e => new Dictionary<string, object?> {
            [".tag"] = e.Facts == null ? DropboxProtocol.TagDeleted : e.Facts.IsFolder ? DropboxProtocol.TagFolder : DropboxProtocol.TagFile,
            [DropboxProtocol.PathDisplay] = e.Path, [DropboxProtocol.Id] = e.Facts?.Id, [DropboxProtocol.Rev] = e.Facts?.Rev,
            [DropboxProtocol.ContentHash] = e.Facts?.Hash, [DropboxProtocol.Size] = e.Facts?.Size,
            [DropboxProtocol.ClientModified] = DateTimeOffset.FromUnixTimeSeconds(e.Facts?.Modified ?? 0) }),
        [DropboxProtocol.Cursor] = page.Cursor, [DropboxProtocol.HasMore] = page.HasMore }));
    internal static PairLoopChecks.Reader Decoded(FakeDropbox cloud, HttpClient http)
    {
        var provider = Provider(http);
        return new(cloud, (at, ct) => provider.ContinueAsync(at, ct)) { Listing = provider.ListAsync };
    }

    // The names came and went in Dropbox; their deletions wait behind the saved cursor, among ordinary changes on both sides.
    public static async Task StuckPair()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc); var database = pc.At("fixture.db"); string saved;
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        string[] names = [.. Unusable, .. Usable];
        foreach (var name in names) cloud.User.Create("/Parent/" + name, [1]);
        var log = new RepairChecks.Log(line => Check.Require(!line.StartsWith($"Stage\t{nameof(TextKey.StageRepair)}\t", StringComparison.Ordinal), "The waiting page needed a Repair"));
        await using (var db = await Db.OpenAsync(database, ct))
        {
            await db.Pairs.AddAsync(pair, ct);
            await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
            saved = await RemoteFeedChecks.SeedSyncedFile(pair, cloud, db, volume, ct);
        }
        foreach (var name in names) cloud.User.Delete("/Parent/" + name);
        cloud.User.Create("/Parent/ordinary", [2]);
        File.WriteAllBytes(pc.At("pair/waiting"), [3]);
        await using (var db = await Db.OpenAsync(database, ct))
        {
            await Running(pair, db, cloud, log, stop, (_, until) => until(() => File.Exists(pc.At("pair/ordinary")) && Cloud(cloud, "waiting") != null));
        }
        await using var reopened = await Db.OpenAsync(database, default);
        var cursor = await reopened.Observed.RemoteCursorAsync(pair.Id, default);
        Check.Require(cursor != saved && !(await cloud.ContinueAsync(cursor!, default)).Entries.Any(e => e.Facts == null), "The saved cursor still stands before the page with the names");
        Check.Require(names.All(n => reopened.Pairs.Find(pair.Id, PathNames.Key(n)) == null) && Notices(reopened, pair).Count == 0, "A name that came and went left a row or a notice");
        Check.Require(File.ReadAllBytes(pc.At("pair/ordinary")) is [2] && File.ReadAllBytes(pc.At("pair/old")) is [42], "An ordinary file was lost");
    }

    public static async Task FirstSyncThenRepair()
    {
        foreach (var deleted in new[] { true, false }) await FirstSyncThenRepair(deleted);
    }

    // Both listings, with Dropbox's deleted names and without. The refused names do not keep a Respect deletes first sync open: it ends, so only
    // that first listing asks for deleted names and the Repair after it does not.
    private static async Task FirstSyncThenRepair(bool deleted)
    {
        const string folder = "f\tg", gone = "gone\tx", typed = "typed\u0085here";
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        if (deleted) pair = pair with { Rules = pair.Rules with { FirstSyncs = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)] } };
        using var stop = new CancellationTokenSource(2 * Check.HangLimit); var ct = stop.Token;
        foreach (var name in Unusable.Concat(Usable).Append("ordinary").Append(gone)) cloud.User.Create("/Parent/" + name, [1]);
        cloud.User.CreateFolder("/Parent/" + folder); cloud.User.Create($"/Parent/{folder}/child", [1]);
        cloud.User.Delete("/Parent/" + gone);
        File.WriteAllBytes(pc.At("pair/waiting"), [3]);
        var effects = new ConcurrentQueue<string>(); var listings = new ConcurrentQueue<bool>();
        var log = new RepairChecks.Log(line => { if (line.StartsWith("Effect\t", StringComparison.Ordinal)) effects.Enqueue(line.Split('\t')[1]); });
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        string[] refused = [.. Unusable, folder, folder + "/child"];
        Notice[] Forbidden() => [.. Notices(db, pair).Where(n => n.Error == nameof(TextKey.FailNameForbidden))];
        // Each notice names the thing to rename: an item inside a refused folder names the folder. A usable name has the ordinary file's notices.
        void Refused()
        {
            TreeCompare.Multiset(refused.Select(p => (p, p == folder + "/child" ? folder : null)), Forbidden().Select(n => (n.Path!, n.Argument)), "Notices of names this PC cannot use");
            Check.Require(db.Pairs.VisibleNotice(pair.Id, Usable[1])?.LastError == db.Pairs.VisibleNotice(pair.Id, "ordinary")?.LastError &&
                new[] { Usable[0], typed }.All(n => db.Pairs.VisibleNotice(pair.Id, n) == null), "A name this PC can use was noticed unlike an ordinary file");
        }
        await Running(pair, db, cloud, log, stop, async (loop, until) =>
        {
            await until(() => File.Exists(pc.At("pair/ordinary")) && Cloud(cloud, "waiting") != null && Forbidden().Length == refused.Length);
            Refused();
            foreach (var name in Usable) Check.Require(File.ReadAllBytes(pc.At("pair/" + name)) is [1], "A name this PC can use was not downloaded");
            // A local edit and a new local name of that kind go up.
            foreach (var name in new[] { Usable[1], "ordinary" }) File.WriteAllBytes(pc.At("pair/" + name), [4, 5]); File.WriteAllBytes(pc.At("pair/" + typed), [6]);
            await until(() => Cloud(cloud, Usable[1])?.Size == 2 && Cloud(cloud, "ordinary")?.Size == 2 && Cloud(cloud, typed) != null);
            Refused();
            // Deleting a refused new item in Dropbox ends its notice.
            cloud.User.Delete("/Parent/" + refused[0]);
            refused = refused[1..];
            await until(() => Forbidden().Length == refused.Length);
            Refused();
            Check.Require(db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0, "A name this PC cannot use kept the first sync open");
            var before = loop.Status.LastRepairEnd; loop.RequestRepair();
            await until(() => loop.Status.LastRepairEnd != before);
            Refused();
            Check.Require(listings.SequenceEqual([deleted, false]), "The first sync and the Repair listed deleted names: " + string.Join(", ", listings));
            TreeCompare.Multiset([.. Enumerable.Repeat(nameof(Op.Download), 3), .. Enumerable.Repeat(nameof(Op.Upload), 4)], effects, "Effects beside the refused names");
        }, listings.Enqueue);
    }

    // The whole name of a top-level folder is one invisible blank: its tree arrives, and the volume is still read afterwards.
    public static async Task BlankFolder()
    {
        const string blank = "\u0085";
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        cloud.User.CreateFolder("/Parent/" + blank); cloud.User.CreateFolder($"/Parent/{blank}/sub"); cloud.User.Create($"/Parent/{blank}/sub/file", [1]);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), ct); await db.Pairs.AddAsync(pair, ct);
        await Running(pair, db, cloud, new RepairChecks.Log(), stop, async (loop, until) =>
        {
            await until(() => File.Exists(pc.At($"pair/{blank}/sub/file")));
            Check.Require(File.ReadAllBytes(pc.At($"pair/{blank}/sub/file")) is [1], "The blank folder's file arrived with other bytes");
            File.WriteAllBytes(pc.At("pair/later"), [2]);
            await until(() => Cloud(cloud, "later") != null);
            var before = loop.Status.LastRepairEnd; loop.RequestRepair();
            await until(() => loop.Status.LastRepairEnd != before);
            Check.Require(Notices(db, pair).Count == 0 && File.Exists(pc.At($"pair/{blank}/sub/file")) && Cloud(cloud, blank + "/sub/file") != null, "The blank folder kept a notice, or the Repair changed its tree");
        });
    }

    // The pair's own folder reported deleted with a separator after it is an unknown item, not the folder: the page is taken and nothing goes.
    private static async Task RootWithSeparator()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, new RepairChecks.Log());
        var saved = await RemoteFeedChecks.SeedSyncedFile(pair, cloud, db, volume, default);
        using var stop = new CancellationTokenSource(Check.HangLimit); // A feed that never catches up fails below on its cursor.
        using var http = new HttpClient(new ReplyWire((_, _) => Reply(new([new("/Parent/", null), new("/Parent/ordinary", new(false, "id:o", "r", "h", 1, 0))], "after", false))));
        var reader = new PairLoopChecks.Reader(cloud, (at, ct) => Provider(http).ContinueAsync(at, ct, retry: false));
        var feed = new RemoteFeed.RemoteFeed(pair, () => new(pair, DriveType.Fixed), reader, db.Observed);
        try { await feed.RunAsync(saved, stop.Cancel, stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(await db.Observed.RemoteCursorAsync(pair.Id, default) == "after" && new[] { "old", "ordinary" }.All(n => db.Pairs.Find(pair.Id, PathNames.Key(n))?.Remote != null) &&
            File.Exists(pc.At("pair/old")), "The pair's folder with a separator after it stopped the page or cleared the pair");
    }

    // An entry without a path names nothing and still stops its page: nothing is stored and nothing counts as deleted.
    private static async Task MalformedPage()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default); await db.Pairs.AddAsync(pair, default);
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, new RepairChecks.Log());
        var saved = await RemoteFeedChecks.SeedSyncedFile(pair, cloud, db, volume, default);
        var replies = 0;
        using var http = new HttpClient(new ReplyWire((_, _) => { replies++; return Reply(new([new("/Parent/old", null), new(null!, null)], "after", false)); }));
        var reader = new PairLoopChecks.Reader(cloud, (at, ct) => Provider(http).ContinueAsync(at, ct, retry: false));
        var feed = new RemoteFeed.RemoteFeed(pair, () => new(pair, DriveType.Fixed), reader, db.Observed);
        try { await feed.RunAsync(saved, () => { }, default); throw new InvalidOperationException("Accepted an entry without a path"); }
        catch (InvalidDataException) { }
        Check.Require(replies == 1 && await db.Observed.RemoteCursorAsync(pair.Id, default) == saved && db.Pairs.Find(pair.Id, PathNames.Key("old"))?.Remote != null &&
            File.Exists(pc.At("pair/old")), "A malformed page changed the pair");
    }

    private static RemoteFacts? Cloud(FakeDropbox cloud, string path) => cloud.Snapshot("/Parent").Entries.SingleOrDefault(e => e.Path == "/Parent/" + path)?.Facts;
    private static List<Notice> Notices(Db db, PairDef pair) => db.Pairs.NoticesAsync(pair.Id, default).ToBlockingEnumerable().ToList();
    // Runs the pair on decoded pages for the case and then stops it; its waits also need a settled pair.
    internal static async Task Running(PairDef pair, Db db, FakeDropbox cloud, ILog log, CancellationTokenSource stop,
        Func<PairLoop, Func<Func<bool>, Task>, Task> scenario, Action<bool>? listed = null, Func<RemotePage, RemotePage[]>? arrange = null, PairLoopChecks.Reader? reader = null)
    {
        using var http = new HttpClient(Wire(cloud, listed, arrange));
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var (loop, work, until) = RepairChecks.Start(pair, db, volume, cloud, log, TimeProvider.System, stop.Token, reader ?? Decoded(cloud, http));
        try { await scenario(loop, done => until(() => done() && RepairChecks.Quiet(loop, db, pair, stop.Token))); }
        finally
        {
            stop.Cancel();
            try { await work; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
}
