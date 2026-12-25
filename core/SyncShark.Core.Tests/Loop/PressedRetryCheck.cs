using System.Collections.Concurrent;
using System.Reflection;
using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A pressed Retry scans the unread item it was pressed for, once and on both sides, and stores both sides or neither. The presses here do what the host does:
/// they make the row due and give the loop what the store answers.</summary>
internal static class PressedRetryCheck
{
    public static Task Run() => Check.All([
        new(nameof(FolderCanBeOpenedAgain), FolderCanBeOpenedAgain), new(nameof(FolderStillRefused), FolderStillRefused),
        new(nameof(DetailsFromDropbox), DetailsFromDropbox), new(nameof(NoticeReplacedBeforeTheScan), NoticeReplacedBeforeTheScan), new(nameof(OnlyUnreadRowsAreScanned), OnlyUnreadRowsAreScanned),
        new(nameof(ParentReadsItsChild), ParentReadsItsChild), new(nameof(ParentReadChildRefused), ParentReadChildRefused), new(nameof(ChildWaitsForItsParent), ChildWaitsForItsParent),
        new(nameof(OneFailureHoldsUpNoOther), OneFailureHoldsUpNoOther), new(nameof(AlwaysFailing), AlwaysFailing),
        new(nameof(PressedAgainDuringItsScan), PressedAgainDuringItsScan), new(nameof(HiddenBeforeItsTurn), HiddenBeforeItsTurn),
        new(nameof(OpenedForTheSecondPress), OpenedForTheSecondPress), new(nameof(MovedOutBeforeTheWalk), MovedOutBeforeTheWalk),
        ..from fault in Enum.GetValues<Fault>() from again in new[] { false, true } from closes in new[] { false, true } where fault == Fault.Attachment || !closes
          select new Check($"{nameof(ChangedDuringTheScan)}, fails: {fault}, syncs again: {again}, app closes: {closes}", () => ChangedDuringTheScan(fault, again, closes)),
        new(nameof(PlaceGoesBackWithTheFacts), PlaceGoesBackWithTheFacts), new(nameof(RespelledItemsListNothing), RespelledItemsListNothing)]);

    // No feed tells of the folder: only the press scans it, once, and its new file is uploaded.
    private static async Task FolderCanBeOpenedAgain()
    {
        await using var f = await Pressed.Open(p => { p.Folder("closed"); File.WriteAllBytes(p.At("closed/new"), [1]); });
        await f.Unopened("closed");
        await f.Comes("the folder was tried", () => f.Row("closed")?.Tries > 0);
        PassMonth(f.clock);
        f.RequireScans([], "time");
        await f.Press("closed");
        await f.Comes("the new file was uploaded", () => f.InDropbox("closed/new") != null && f.Row("closed/new")?.Base != null);
        f.RequireScans(["closed"], "one press");
        Check.Require(f.passedOn == 1, $"The drive reader was told {f.passedOn} times to try again, after one press");
        Check.Require(f.db.Pairs.VisibleNotice(f.pair.Id, "closed") == null, "The folder kept its notice after it was read");
    }

    private static async Task FolderStillRefused()
    {
        await using var f = await Pressed.Open(p => { p.Folder("closed"); p.Refuse("closed", (uint)FileSystemRights.ListDirectory); });
        await f.Unopened("closed");
        for (var press = 1; press <= 2; press++)
        {
            await f.Press("closed");
            await f.Comes($"scan {press} ended", () => f.ended.Count >= press && f.Row("closed")?.Tries > 0);
            PassMonth(f.clock); f.Later("later" + press);
            await f.Comes("later changes synced", () => f.LaterSynced("later" + press));
            f.RequireScans(Enumerable.Repeat("closed", press), $"{press} presses and a month");
            Check.Require(f.db.Pairs.VisibleNotice(f.pair.Id, "closed") != null, "A refused folder lost its notice");
        }
    }

    // Dropbox gave no details of a folder and a file, and no hash of another file. Each press asks once, and all three sync.
    private static async Task DetailsFromDropbox()
    {
        await using var f = await Pressed.Open(p => { p.cloud.User.CreateFolder("/Parent/a"); foreach (var file in new[] { "a/in", "b", "c" }) p.cloud.User.Create("/Parent/" + file, [1]); });
        await f.FromDropbox("a", facts => facts with { Size = -1 }); await f.FromDropbox("b", facts => facts with { Size = -1 }); await f.FromDropbox("c", facts => facts with { Hash = null });
        string[] pressed = ["a", "b", "c"];
        await f.Comes("all three failed", () => pressed.All(name => f.Row(name)?.Tries > 0));
        f.RequireScans([], "a failed try");
        await f.Press(pressed);
        await f.Comes("all three were downloaded", () => new[] { "a/in", "b", "c" }.All(name => File.Exists(f.At(name)) && f.Row(name)?.Base != null));
        f.RequireScans(pressed, "one press each");
    }

    // The file is unread on both sides. The batch before its scan replaces the notice from Dropbox by the one of the device, and Dropbox is asked all the same.
    private static async Task NoticeReplacedBeforeTheScan()
    {
        await using var f = await Pressed.Open(p => { File.WriteAllBytes(p.At("both"), [1]); p.cloud.User.Create("/Parent/both", [2, 2]); p.Refuse("both", AclFixture.MetadataAccess); });
        await f.FromDropbox("both", facts => facts with { Hash = null });
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [new("both", LocalFacts.Unread(false))], null, default);
        var row = f.Row("both")!;
        await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, nameof(TextKey.FailRemoteUnreadable), long.MaxValue)], default);
        string? shown = null;
        f.Started = _ => shown ??= f.Row("both")?.LastError;
        await f.Press("both");
        await f.Comes("Dropbox gave the hash", () => f.Row("both")?.Remote?.Hash != null);
        Check.Require(shown == nameof(TextKey.FailLocalUnreadable), "The fixture's notice was not replaced before the scan: " + shown);
        f.RequireScans(["both"], "one press");
    }

    private static async Task OnlyUnreadRowsAreScanned()
    {
        await using var f = await Pressed.Open(_ => { });
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [new("file", LocalFacts.Unread(false)), new("folder", LocalFacts.Unread(true))], null, default);
        async Task<(bool, bool)> Retry(string path, string? notice = null) { var (found, unread) = await f.db.Pairs.RetryAsync(f.pair.Id, path, default, notice); return (found, unread != null); }
        Check.Require(await Retry("gone") == (false, false) && await Retry("folder", nameof(TextKey.FailLocalInUse)) == (false, false), "A missing row or another notice was retried");
        Check.Require(await Retry("folder", nameof(TextKey.FailLocalUnreadable)) == (true, true) && await Retry("file") == (true, false), "The wrong kind of unread item is scanned");
        // Unread on both sides, the item has the notice of the device, which does not tell that Dropbox gave no details.
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [new("file", new(false, "file", null, null, -1, 0))], null, default);
        Check.Require(await Retry("file", nameof(TextKey.FailLocalUnreadable)) == (true, true), "An item without details from Dropbox is not scanned while its notice is the device's");
    }

    // Only the pair's whole listing shows an item that Dropbox lists under no usable path. A press tries such an item again and lists nothing.
    private static async Task RespelledItemsListNothing()
    {
        string[] pressed = ["?:b%92c", "at/?:/x"];
        await using var f = await Pressed.Open(p => { foreach (var path in new[] { @"b\c", "at", "at//x" }) p.cloud.User.CreateFolder("/Parent/" + path); });
        await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [.. pressed.Select((path, i) => new RemoteSeen(path, new(i == 0, "respelled" + i, null, null, -1, 0)))], null, default);
        await f.Comes("the items were tried", () => pressed.All(path => f.Row(path)?.Tries > 0));
        long Listings() => f.reader.Calls[nameof(f.reader.ListAsync)];
        var before = Listings();
        List<ItemRow> unread = [];
        foreach (var path in pressed)
        {
            var (found, row) = await f.db.Pairs.RetryAsync(f.pair.Id, path, default);
            Check.Require(found, "The press did not find this item: " + path);
            if (row != null) unread.Add(row);
        }
        f.Loop.Retry(unread);
        await f.Comes("the items were tried again", () => pressed.All(path => f.Row(path)?.Tries > 0));
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
        Check.Require(Listings() == before, $"The presses listed the pair {Listings() - before} times");
        f.RequireScans([], "a press on each respelled item");
    }

    private static async Task ParentReadsItsChild()
    {
        foreach (var later in new[] { false, true })
        {
            await using var f = await Pressed.Open(p => { p.Folder("P"); p.Folder("P/c"); File.WriteAllBytes(p.At("P/c/new"), [1]); });
            await f.Unopened("P"); await f.Unopened("P/c");
            // The second page of Retry All comes when the scan of the parent has begun.
            if (later) f.Started = _ => { f.Started = null; f.Press("P/c").GetAwaiter().GetResult(); };
            await f.Press(later ? ["P"] : ["P", "P/c"]);
            await f.Comes("the child's file was uploaded", () => f.InDropbox("P/c/new") != null && f.Row("P/c/new")?.Base != null);
            f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
            f.RequireScans(["P"], "a press on both, the child's later: " + later);
        }
    }

    private static async Task PressedOnBoth(Pressed f)
    {
        await f.Press("P", "P/c");
        await f.Comes("both were scanned", () => f.ended.Count >= 2);
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
        f.RequireScans(["P", "P/c"], "a press on both");
    }

    private static async Task ParentReadChildRefused()
    {
        await using var f = await Pressed.Open(p => { p.Folder("P"); p.Folder("P/c"); p.Refuse("P/c", (uint)FileSystemRights.ListDirectory); });
        await f.Unopened("P"); await f.Unopened("P/c");
        await PressedOnBoth(f);
    }

    // Dropbox still gives no details of the parent. What the child's own scan reads is stored, and syncs once the parent can be read.
    private static async Task ChildWaitsForItsParent()
    {
        await using var f = await Pressed.Open(p => { p.cloud.User.CreateFolder("/Parent/P"); p.cloud.User.CreateFolder("/Parent/P/c"); p.cloud.User.Create("/Parent/P/c/new", [1]); });
        await f.FromDropbox("P", facts => facts with { Size = -1 }); await f.FromDropbox("P/c", facts => facts with { Size = -1 });
        f.reader.Unread = "/Parent/P";
        await PressedOnBoth(f);
        Check.Require(f.Row("P/c/new") is { Remote.Size: 1, Base: null } && !File.Exists(f.At("P/c/new")), "The child was not stored, or synced under an unread parent");
        f.reader.Unread = null;
        await f.Press("P");
        await f.Comes("the child synced with its parent", () => File.Exists(f.At("P/c/new")));
    }

    private static async Task OneFailureHoldsUpNoOther()
    {
        await using var f = await ThreeFolders();
        var fails = 1;
        f.reader.Fails = path => path == "/Parent/B" && fails-- > 0;
        bool? synced = null;
        f.Started = path => { if (path == "B") synced ??= Directory.Exists(f.At("A")); };
        await f.Press("A", "B", "C");
        await f.Comes("all three synced", () => new[] { "A", "B", "C" }.All(name => Directory.Exists(f.At(name))));
        f.RequireScans(["A", "B", "C", "B"], "one failure at B");
        Check.Require(synced == true, "The scan of B began before what the scan of A found had synced");
    }

    private static async Task AlwaysFailing()
    {
        await using var f = await ThreeFolders();
        f.reader.Fails = path => path == "/Parent/B";
        await f.Press("A", "B", "C");
        await f.Comes("the others synced", () => Directory.Exists(f.At("A")) && Directory.Exists(f.At("C")));
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
        Check.Require(f.scans.Count(path => path == "A") == 1 && f.scans.Count(path => path == "C") == 1, "A folder that was read was scanned again: " + string.Join(", ", f.scans));
        Check.Require(f.Row("B") is { Remote.Size: -1 } && f.db.Pairs.VisibleNotice(f.pair.Id, "B") != null, "A scan that failed changed its folder or took its notice");
    }

    private static async Task<Pressed> ThreeFolders()
    {
        var f = await Pressed.Open(p => { foreach (var name in new[] { "A", "B", "C" }) p.cloud.User.CreateFolder("/Parent/" + name); });
        foreach (var name in new[] { "A", "B", "C" }) await f.FromDropbox(name, facts => facts with { Size = -1 });
        return f;
    }

    // A folder that syncs again and is refused: a press before its scan is answered by it, one made while it runs asks for one more, and both keep its choices.
    private static async Task PressedAgainDuringItsScan()
    {
        await using var f = await Pressed.Open(p => { p.Folder("up"); p.Folder("up/again"); p.Refuse("up", (uint)FileSystemRights.ListDirectory); }, "up/again");
        await f.Comes("the folder was skipped", () => f.ended.Count >= 1 && f.Row("up/again")?.Tries > 0);
        f.Started = _ => { f.Started = null; f.Press("up/again").GetAwaiter().GetResult(); };
        await f.Press("up/again");
        await f.Comes("the folder was scanned for both presses", () => f.ended.Count >= 3 && f.Row("up/again")?.Tries > 0);
        PassMonth(f.clock); f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
        f.RequireScans(Enumerable.Repeat("up/again", 3), "the start and two presses");
        await f.Press("up/again");
        await f.Comes("the folder was scanned for the next press", () => f.ended.Count >= 4 && f.Row("up/again")?.Tries > 0);
        f.Later("last"); await f.Comes("the last changes synced", () => f.LaterSynced("last"));
        f.RequireScans(Enumerable.Repeat("up/again", 4), "the start and three presses");
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: false, Path: "up/again", Differs: FirstRunPolicy.NewestWins, OneSide: OneSidePolicy.KeepEverything }], "A press changed the folder's choices");
    }

    // A folder that syncs again is pressed once more while its scan is still refused, and opens then. The scan for that press is the range's own, so none follows it.
    private static async Task OpenedForTheSecondPress()
    {
        await using var f = await Pressed.Open(p => { p.Folder("up"); p.Folder("up/again"); p.Refuse("up", (uint)FileSystemRights.ListDirectory); }, "up/again", reads: false);
        await f.Comes("the folder was skipped", () => f.ended.Count >= 1 && f.Row("up/again")?.Tries > 0);
        f.Started = _ => { f.Started = null; f.Press("up/again").GetAwaiter().GetResult(); };
        f.Ended = _ => { f.Ended = null; f.Allow("up"); };
        await f.Press("up/again");
        await f.Comes("the folder's sync was over", () => f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0);
        f.RequireScans(Enumerable.Repeat("up/again", 3), "the start and two presses, the last on a folder that opens");
    }

    // A synced file moves out of the pressed folder before the walk, so the scan finds it gone. Nothing is deleted in Dropbox until the observer has told
    // of everything up to the scan, and then the file is moved there.
    private static async Task MovedOutBeforeTheWalk()
    {
        await using var f = await Pressed.Open(p => { p.Folder("F"); File.WriteAllBytes(p.At("F/x"), [1]); p.cloud.User.Create("/Parent/F/x", [1]); }, reads: false);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [f.Seen("F"), f.Seen("F/x")], null, default);
        await f.FromDropbox("F", facts => facts); await f.FromDropbox("F/x", facts => facts);
        await f.Comes("the file synced", () => f.Row("F/x")?.Base != null);
        var id = f.InDropbox("F/x")!.Id;
        await f.Unopened("F");
        f.Started = _ => { f.Started = null; f.ToldUntil = f.volume.Head(); f.NothingUntold = false; File.Move(f.At("F/x"), f.At("moved")); };
        await f.Press("F");
        await f.Comes("the batch after the scan was over", () => f.ended.Count >= 1 && (f.InDropbox("F/x") == null || f.Loop.Activity?.Kind == PairActivityKind.WaitForObservations));
        f.Read();
        await f.Comes("the move reached Dropbox", () => f.InDropbox("moved") != null && f.InDropbox("F/x") == null);
        Check.Require(f.InDropbox("moved")!.Id == id, "The moved file was deleted in Dropbox and uploaded again");
        f.RequireScans(["F"], "one press");
    }

    /// <summary>A month passes, with every wait in it.</summary>
    internal static void PassMonth(FakeTimeProvider clock)
    {
        var passed = false;
        using var end = clock.CreateTimer(_ => passed = true, null, TimeSpan.FromDays(30), Timeout.InfiniteTimeSpan);
        while (!passed && clock.AdvanceToNextTimer()) { }
    }

    private static async Task HiddenBeforeItsTurn()
    {
        await using var f = await Pressed.Open(p => p.Folder("again"), "again");
        await f.Unopened("again");
        await f.Press("again");
        PassMonth(f.clock); // Each save of the settings has its own time, and the clock stands.
        await f.Loop.UpdateRulesAsync(rules => rules with { Ignores = [new(IgnoreRule.KindName.FolderName, "again")] }, default);
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later"));
        f.RequireScans([""], "a press on a hidden folder"); // The changed ignore rules scan the pair; the press scans nothing.
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: false }], "A hidden folder counts as scanned");
    }

    private enum Fault { None, DropboxRead, DropboxWrite, Attachment }

    // A file changes and another is made again after the walk has read them, and the observer stores that before the scan is stored. Whatever fails then, both
    // changes are read again without another event, and a scan that was not stored leaves the observer's facts and the notice.
    private static async Task ChangedDuringTheScan(Fault fault, bool again, bool closes)
    {
        await using var f = await Pressed.Open(p =>
        {
            p.Folder("F"); File.WriteAllBytes(p.At("F/x"), [1]); File.WriteAllBytes(p.At("F/y"), [1]); p.cloud.User.Create("/Parent/F/new", [1]);
        }, again ? "F" : null, reads: false);
        await f.Unopened("F");
        JournalPosition? walked = null; ItemRow? folder = null, file = null;
        f.Walked = async () =>
        {
            if (walked != null) return;
            walked = f.volume.Head();
            File.WriteAllBytes(f.At("F/x"), [7, 7]); File.Delete(f.At("F/y")); File.WriteAllBytes(f.At("F/y"), [8, 8, 8]);
            await f.db.Observed.ApplyLocalAsync(f.pair.Id, [f.Seen("F/x"), f.Seen("F/y")], f.volume.Head(), default);
        };
        if (fault == Fault.DropboxRead) { var fails = 1; f.reader.Fails = path => path == "/Parent/F" && fails-- > 0; }
        if (fault == Fault.DropboxWrite) f.Execute("CREATE TRIGGER refuse BEFORE INSERT ON item WHEN NEW.path='F/new' BEGIN SELECT RAISE(ABORT,'refused'); END");
        var attached = 0;
        f.Ended = _ =>
        {
            f.Ended = null; attached = f.attached.Count; file = f.Row("F/x"); var stored = f.Row("F");
            if (fault == Fault.DropboxWrite) f.Execute("DROP TRIGGER refuse");
            // The reader that is still attached stores one more page, of something else, before the new attachment takes the saved place.
            if (fault == Fault.None) f.db.Observed.ApplyLocalAsync(f.pair.Id, [], f.volume.Head(), default).GetAwaiter().GetResult();
            f.AttachmentFails = fault == Fault.Attachment;
            folder = stored; // Ends the wait below.
        };
        if (!again) await f.Press("F");
        await f.Comes("the scan was over", () => folder != null && (closes ? !f.AttachmentFails : f.attached.Count > attached));
        if (fault is Fault.DropboxRead or Fault.DropboxWrite)
            Check.Require(folder is { Local.Size: -1, LastError: nameof(TextKey.FailLocalUnreadable) } && file is { Local.Size: 2 }, $"A scan that failed in Dropbox stored its PC side: {folder}, {file}");
        else
        {
            Check.Require(folder is { Local.Size: >= 0 }, "The scan was not stored: " + folder);
            if (closes) { await f.Restart(); attached = f.attached.Count; await f.Comes("the app watched again", () => f.attached.Count > attached); }
            var place = f.attached.ElementAt(attached);
            Check.Require(place.NextUsn <= walked!.NextUsn, $"The observer goes on at {place.NextUsn}, behind the changes made after {walked.NextUsn}");
        }
        f.Read();
        await f.Comes("both changes synced", () => f.InDropbox("F/x")?.Size == 2 && f.InDropbox("F/y")?.Size == 3 && File.Exists(f.At("F/new")));
        Check.Require(f.InDropbox("F/new") != null && File.Exists(f.At("F/x")) && File.Exists(f.At("F/y")), "Something was deleted");
    }

    // The write of one item's PC side takes a later place, or one of another journal, back to the scan's start. An earlier place stays, and none is made.
    private static async Task PlaceGoesBackWithTheFacts()
    {
        await using var f = await Pressed.Open(_ => { });
        JournalPosition start = new(5, 50);
        foreach (var (saved, left) in new (JournalPosition?, JournalPosition?)[] { (new(5, 60), start), (new(5, 40), new(5, 40)), (new(4, 10), start), (null, null) })
            foreach (var (local, at) in new[] { (true, left), (false, saved) })
            {
                await f.db.Observed.ForgetLocalCursorAsync(f.pair.Id, default);
                if (saved != null) await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], saved, default);
                await using (var one = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, PathNames.Key("item"), default)) await one.MergeAsync(local, true, default, start);
                var now = await f.db.Observed.LocalCursorAsync(f.pair.Id, default);
                Check.Require(now == at, $"A scan from {start} left the saved place {saved} at {now}, PC side stored: {local}");
            }
    }

    /// <summary>A synced pair whose loop runs on a real folder, a fake account and a clock that stands. What is unread stands only in the store, so no feed tells of it.</summary>
    internal sealed class Pressed : RunningPair
    {
        private readonly List<(string Path, byte[] Rights)> refused = [];
        private bool reads;
        internal Asked reader = null!;
        /// <summary>The scans that began and that ended, by their item, empty for the whole pair, and the place each attachment was given.</summary>
        internal readonly ConcurrentQueue<string> scans = new(), ended = new();
        internal readonly ConcurrentQueue<JournalPosition> attached = new();
        internal Action<string>? Started, Ended;
        internal Func<Task>? Walked;
        internal volatile bool AttachmentFails;
        /// <summary>How often the reader of the change journal was told to end its wait.</summary>
        internal int passedOn;
        /// <summary>Nobody reads the change journal and the case has changed nothing yet, so there is nothing that the observer has not told.</summary>
        internal volatile bool NothingUntold;
        /// <summary>Where the change journal stood just before the case's own change: up to here there is nothing that the observer has not told.</summary>
        internal volatile JournalPosition? ToldUntil;

        internal static async Task<Pressed> Open(Action<Pressed> files, string? syncsAgain = null, bool reads = true)
        {
            var f = new Pressed { reads = reads, NothingUntold = !reads };
            (f.pair, f.cloud) = await RepairChecks.Bound(f.pc, f.clock);
            files(f);
            f.pair = f.pair with { Rules = f.pair.Rules with { FirstSynced = true, FirstSyncs = syncsAgain == null ? [] : [new(syncsAgain, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] } };
            f.db = await RepairChecks.Stored(f.pc, f.pair, f.clock);
            f.log = new(line =>
            {
                if (line.Split(LogLine.FieldSeparator) is not ["Stage", nameof(TextKey.StageRepair), var path, _, var outcome]) return;
                if (outcome == LogLine.InProgressOutcome) { f.scans.Enqueue(path); f.Started?.Invoke(path); }
                else { f.Ended?.Invoke(path); f.ended.Enqueue(path); }
            });
            f.reader = new(f.cloud);
            f.Build();
            await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], f.volume.Head(), default);
            await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
            return f;
        }

        protected override PairLoop NewLoop()
        {
            var observer = DispatchProxy.Create<ILocalObserver, Observer>(); ((Observer)(object)observer).Fixture = this;
            return new(pair, db, observer, Convergence.PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock);
        }

        /// <summary>The change journal is read from now on.</summary>
        internal void Read() { reads = true; NothingUntold = false; pump = volume.RunAsync(stop.Token); }

        internal string At(string path) => pc.At("pair/" + path);
        internal ItemRow? Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path));
        internal LocalSeen Seen(string path) => new(path, LocalStat.Read(At(path)));
        internal RemoteFacts? InDropbox(string path) => cloud.ReadOneAsync("/Parent/" + path, default).GetAwaiter().GetResult().Facts;
        internal void Folder(string path) { Directory.CreateDirectory(At(path)); cloud.User.CreateFolder("/Parent/" + path); }
        internal void Refuse(string path, uint access) => refused.Add((At(path), AclFixture.Deny(At(path), access)));
        internal void Allow(string path) { var (at, rights) = refused.Single(r => r.Path == At(path)); AclFixture.Restore(at, rights); }
        internal void Later(string name) { File.WriteAllBytes(At(name + "-pc"), [3]); cloud.User.Create($"/Parent/{name}-dropbox", [4]); }
        internal bool LaterSynced(string name) => InDropbox(name + "-pc") != null && File.Exists(At(name + "-dropbox"));
        internal Task Unopened(string folder) => db.Observed.ApplyLocalAsync(pair.Id, [new(folder, LocalFacts.Unread(true, listedId: LocalStat.Read(At(folder))?.FileId ?? 0))], null, default);
        internal Task FromDropbox(string path, Func<RemoteFacts, RemoteFacts> told) => db.Observed.ApplyRemoteAsync(pair.Id, [new(path, told(InDropbox(path)!))], null, default);
        internal void Execute(string sql) { using var c = db.Connect(); using var command = c.Connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery(); }

        internal async Task Press(params string[] paths)
        {
            var unread = new List<ItemRow>();
            foreach (var path in paths) unread.Add((await db.Pairs.RetryAsync(pair.Id, path, default)).Unread ?? throw new InvalidDataException("A press on Retry asked for no scan of " + path));
            Loop.Retry(unread);
        }

        internal void RequireScans(IEnumerable<string> expected, string after) =>
            Check.Require(scans.SequenceEqual(expected), $"After {after} these were scanned: [{string.Join(", ", scans)}], not [{string.Join(", ", expected)}]");

        /// <summary>Waits until the loop comes to a state, ending each of its retry waits at once. The first wait starts the loop.</summary>
        internal Task Comes(string awaited, Func<bool> done)
        {
            if (running == Task.CompletedTask) { if (reads) Read(); running = Task.Run(() => Loop.RunAsync(stop.Token)); }
            return PairLoopChecks.Comes(Loop, clock, stop, running, awaited, done);
        }

        protected override void Restore() { foreach (var (path, rights) in refused) AclFixture.Restore(path, rights); }
    }

    /// <summary>The fake account, which can fail the question about one item or give no details of it.</summary>
    internal sealed class Asked(FakeDropbox account) : PairLoopChecks.Reader(account)
    {
        internal Func<string, bool>? Fails;
        internal volatile string? Unread;
        public override async Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct)
        {
            if (Fails?.Invoke(path) == true) throw new IOException("Dropbox did not answer");
            var seen = await base.ReadOneAsync(path, ct);
            return path == Unread ? seen with { Facts = seen.Facts! with { Size = -1 } } : seen;
        }
    }

    /// <summary>The PC's observer. It tells when the walk of an item has read everything, keeps the place of each attachment, and can refuse one.</summary>
    public class Observer : DispatchProxy
    {
        internal Pressed Fixture = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(ILocalObserver.AttachAsync))
            {
                if (Fixture.AttachmentFails) { Fixture.AttachmentFails = false; return Task.FromException<Func<bool>>(new IOException("the place was not saved")); }
                Fixture.attached.Enqueue((JournalPosition)args![2]!);
            }
            if (method.Name == nameof(ILocalObserver.TryNow)) Interlocked.Increment(ref Fixture.passedOn);
            if (method.Name == nameof(ILocalObserver.CaughtUp) && (Fixture.NothingUntold || ((JournalPosition)args![1]!).NextUsn <= Fixture.ToldUntil?.NextUsn)) return true;
            var result = method.Invoke(Fixture.volume, BindingFlags.DoNotWrapExceptions, null, args, null);
            return result is IAsyncEnumerable<WalkBatch> walk ? ScannedRangeCheck.Followed(walk, Walked) : result;
        }
        private async Task Walked()
        {
            if (Fixture.Walked is { } walked) { Fixture.NothingUntold = false; await walked(); }
        }
    }
}
