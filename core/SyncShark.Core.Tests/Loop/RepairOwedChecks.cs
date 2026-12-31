using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Store;
using SyncRoot = SyncShark.Host.SyncRoot;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

// Restart checks with and without an owed scan.
internal sealed class RepairOwedChecks : IAsyncDisposable
{
    private readonly Db db;
    private readonly FakeTimeProvider time;
    private readonly PairDef pair;
    private readonly PairLoop loop;
    private readonly PairLoopChecks.JournalFree volume;
    private readonly PairLoopChecks.Reader reader;
    private readonly List<PendingRepair> starts = [];
    private readonly CancellationTokenSource stop = new(Check.HangLimit);
    private Action<string[]>? onLine;
    private Action? onCompleted, onAttached, onFault;
    private const string FileName = "unchanged.txt";
    private static readonly IgnoreRule Hidden = new(IgnoreRule.KindName.FileName, FileName);
    private static PendingRepair Expected(string reason = LogLine.Requested, bool requested = true) =>
        new(requested, Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, reason), (TextArg.Value, "")));

    private RepairOwedChecks(Db store, PairDef initial, FakeDropbox cloud, FakeTimeProvider clock, bool walk, bool owned)
    {
        db = store; time = clock; pair = initial; reader = new(cloud);
        var log = new RepairChecks.Log(line => {
            var fields = line.Split(LogLine.FieldSeparator);
            if (fields is ["Stage", nameof(PairLoop.RequestRepair), "", var cause, var kind]) starts.Add(new(kind == LogLine.Requested, cause));
            onLine?.Invoke(fields);
        });
        volume = new(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }, () => onFault?.Invoke()) { Walks = 1, WalksEveryStart = walk };
        loop = new(pair, db, volume, PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock,
            () => (owned, owned ? true : (bool?)null), (_, _) => Task.CompletedTask, Completed);
    }
    private void Completed()
    {
        if (loop.Status.ObservationAttached) Interlocked.Exchange(ref onAttached, null)?.Invoke();
        if (loop.Status is { LastRepairEnd: not null, Phase: PairPhase.Observing }) Interlocked.Exchange(ref onCompleted, null)?.Invoke();
    }
    private static async Task<RepairOwedChecks> Open(PcUser pc, FakeDropbox cloud, PairDef? seed = null, bool walk = false, bool owned = false)
    {
        var clock = new FakeTimeProvider(); var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        if (seed != null) {
            await db.Pairs.AddAsync(seed with { Rules = seed.Rules with { FirstSynced = true } }, default);
            clock.AdvanceSave();
            await db.Observed.ApplyLocalAsync(seed.Id, [], new JournalPosition(0, 0), default);
            await db.Observed.ApplyRemoteAsync(seed.Id, [], cloud.Snapshot(seed.RemoteRoot).Cursor, default);
        }
        return new(db, (await db.Pairs.ListAsync(default)).Single(), cloud, clock, walk, owned);
    }
    public async ValueTask DisposeAsync() { stop.Dispose(); await volume.DisposeAsync(); await db.DisposeAsync(); }
    private PendingRepair? Owed => db.Pairs.RepairOwed(pair.Id);
    private async Task Drive(Func<bool>? done = null)
    {
        var running = loop.RunAsync(stop.Token);
        try {
            while (!running.IsCompleted && !stop.IsCancellationRequested && !(done?.Invoke() ?? loop.Status.Phase == PairPhase.Idle)) await Task.Yield();
        } finally {
            stop.Cancel();
            try { await running; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
    private async Task Complete(PendingRepair? expected)
    {
        await Drive();
        Check.Require(loop.Status.Phase == PairPhase.Idle && Owed == null &&
            (expected == null ? starts.Count == 0 : starts.Count == 1 && starts[0] == expected) &&
            reader.Calls[nameof(reader.ListAsync)] == starts.Count && volume.WholeWalks == starts.Count,
            $"Expected {expected} once, got {string.Join(",", starts)}; still owed {Owed}");
    }
    public static async Task Run()
    {
        var legacy = System.Text.Json.JsonSerializer.Deserialize<PendingRepair>("""{"requested":true,"cause":"first"}""",System.Text.Json.JsonSerializerOptions.Web)!;
        var user = PairLoop.Fold(null,true,"first",true);
        Check.Require(legacy == user with { UserOnly = false } && user.UserOnly && PairLoop.Fold(user,true,null,true) == user &&
            PairLoop.Fold(user,false,"automatic") == legacy && PairLoop.Fold(legacy,true,"later",true) == legacy &&
            PairLoop.Fold(user,true,null) == legacy, "Only exclusively user requests may be cancelled");
        foreach (var pressed in new[] { false, true }) await RefusedPosition(pressed);
        await UnsavedPositionReset();
        await CancelScan();
        foreach (var press in new[] { false, true }) await CancelInFirstSync(press);
        foreach (var walk in new[] { false, true }) await LostPosition(walk);
        foreach (var point in new[] { "running", "failed walk", "pressed", "pressed after" }) await LostHistory(point);
        foreach (var owned in new[] { false, true }) await ExpiredDuringFirstSync(owned);
        await LostHistoryOfOnlinePair();
        foreach (var point in new[] { "missing", "ordinary", "before", "after", "restart" }) await InterruptedRepair(point);
        foreach (var online in new[] { false, true }) await AfterReplacement(online);
        foreach (var before in new[] { false, true }) {
            await EditSample(before, restart: false); await EditSample(before, restart: true);
            await Successor(before);
        }
        await OpeningEdit(false);
        await OpeningEdit(true);
        await TakeRace();
        await FailedWrites();
        await BlockedJournal();
        string reserved = IgnoreRule.Reserved.Value;
        foreach (var place in new[] { "PC folder", "PC file", "Dropbox folder" })
        {
            await IgnoredRangeStaysPending("folder", [new(IgnoreRule.KindName.FolderName, "folder")], place);
            await IgnoredRangeStaysPending(reserved, [], place);
        }
        foreach (var onPc in new[] { false, true }) await PairInReservedFolder(onPc);
        foreach (var restart in new[] { false, true }) await FailedRangeWaitsForRetryOrStart(restart);
        await FirstSyncWalk();
        await FirstSyncFeedDeletes();
        foreach (var point in new[] { "accepted", "listing", "merge", "backoff", "clear", "reset", "walk" }) await Restart(point);
    }

    private static async Task<(FakeDropbox Cloud, PairDef Pair)> FirstSyncPair(PcUser pc)
    {
        var cloud = new FakeDropbox(new FakeTimeProvider()) { ServerOffset = TimeSpan.Zero };
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud);
        return (cloud, pair with { Rules = pair.Rules with { FirstSyncs = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)] } });
    }

    // The reserved name waits as a folder rule of the user does.
    private static async Task IgnoredRangeStaysPending(string name, IReadOnlyList<IgnoreRule> ignores, string place)
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var range = new FirstSyncRange(name, FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly);
        var local = Path.Combine(pair.LocalRoot, range.Path); var remote = pair.RemoteRoot + "/" + range.Path;
        if (place == "PC file") File.WriteAllBytes(local, [1]);
        else if (place == "PC folder") File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(local).FullName, FileName), [1]);
        else { cloud.User.CreateFolder(remote); cloud.User.Create(remote + "/" + FileName, [1]); }
        string[] OnPc() => [.. Directory.GetFileSystemEntries(pair.LocalRoot, "*", SearchOption.AllDirectories).Order()];
        (string, RemoteFacts?)[] InDropbox() => [.. cloud.Snapshot(pair.RemoteRoot).Entries.Select(e => (e.Path, e.Facts))];
        var pcBefore = OnPc(); var dropboxBefore = InDropbox();
        var rules = pair.Rules with { FirstSyncs = [range], Ignores = ignores };
        await using var f = await Open(pc, cloud, pair with { Rules = rules });
        await f.Drive(() => f.loop.Status.Phase == PairPhase.Idle || f.loop.Activity?.Kind == PairActivityKind.WaitForRetry);
        Check.Require(f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.SequenceEqual([range]),
            "An ignored folder must not block the pair or count as scanned");
        Check.Require(f.volume.Walks == 1 && f.reader.Calls[nameof(f.reader.ListAsync)] == 0 && f.starts.Count == 0 &&
            OnPc().SequenceEqual(pcBefore) && InDropbox().SequenceEqual(dropboxBefore), $"{name}, {place}: the waiting folder was scanned, or an item was copied or deleted");
        await f.loop.UpdateRulesAsync(r => r with { Ignores = [] }, default);
        var saved = f.db.Pairs.Find(pair.Id)!.Rules;
        Check.Require(saved.Ignores.Count == 0 && saved.FirstSyncs.SequenceEqual([range]),
            "Removing the ignore must preserve the pending folder and both first-sync choices");
    }

    // A new pair whose own folder is the reserved one, or lies in it: its first sync ends without a file, though the empty side wins with Match exactly.
    private static async Task PairInReservedFolder(bool onPc)
    {
        string name = IgnoreRule.Reserved.Value;
        using var pc = new PcUser();
        var cloud = new FakeDropbox(new FakeTimeProvider()) { ServerOffset = TimeSpan.Zero };
        var pair = await RepairChecks.Bound(Directory.CreateDirectory(pc.At(onPc ? name + "/pair" : "pair")).FullName, cloud);
        if (!onPc)
        {
            pair = pair with { RemoteRoot = pair.RemoteRoot + "/" + name };
            cloud.User.CreateFolder(pair.RemoteRoot);
            pair = pair with { Roots = (await SyncShark.Host.Host.ReadRootsAsync(PcUser.Device(), pair.LocalRoot, pair.RemoteRoot, cloud, default)).Item1 };
        }
        var local = Path.Combine(pair.LocalRoot, FileName); var remote = pair.RemoteRoot + "/" + FileName;
        if (onPc) File.WriteAllBytes(local, [1, 2]); else cloud.User.Create(remote, [1, 2]);
        var rules = pair.Rules with { FirstSyncs = [new("", onPc ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly)] };
        await using var f = await Open(pc, cloud, pair with { Rules = rules });
        await f.Drive(() => f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0);
        Check.Require(f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0 && f.db.Pairs.Find(pair.Id, PathNames.Key(FileName)) == null, "The first sync did not end, or stored an item");
        var facts = (await cloud.ReadOneAsync(remote, default)).Facts;
        Check.Require(onPc ? File.ReadAllBytes(local) is [1, 2] && facts == null : !File.Exists(local) && Bytes(cloud, facts) is [1, 2], "An item of the reserved folder was copied or deleted");
    }

    internal static byte[]? Bytes(FakeDropbox cloud, RemoteFacts? facts)
    {
        if (facts?.Rev is not { } rev) return null;
        using var stream = cloud.OpenRevision(rev); using var copy = new MemoryStream(); stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static async Task FailedRangeWaitsForRetryOrStart(bool restart)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        const string folder = "folder"; var settled = false;
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        cloud.User.CreateFolder(pair.RemoteRoot + "/" + folder);
        var rules = pair.Rules with { FirstSyncs = [new(folder, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] };
        await using (var f = await Open(pc, cloud, pair with { Rules = rules }))
        {
            f.volume.Walks = 0; // Fail the first scoped walk.
            var waited = false;
            await f.Drive(() => {
                if (f.loop.Status.Phase != PairPhase.Idle || f.loop.Activity?.Kind is not (PairActivityKind.Idle or PairActivityKind.WaitForRetry)) return false;
                if (waited) return Settled(f);
                Check.Require(f.loop.Status.ObservationAttached && f.volume.Walks == 1 && f.reader.Calls[nameof(f.reader.ListAsync)] == 1 &&
                    f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs is [{ Scanned: false }] &&
                    f.db.Pairs.VisibleNotice(pair.Id, folder)?.LastError == nameof(TextKey.FailLocalUnreadable),
                    "A failed range must keep the session, its unfinished state and a notice");
                Check.Require(!f.time.AdvanceToNextTimer(), "A failed range has a next try by time");
                waited = true;
                if (restart) return true;
                f.db.Pairs.RetryAsync(pair.Id, folder, default).GetAwaiter().GetResult(); f.loop.Signal();
                return false;
            });
            Check.Require(waited, "The failed range never waited");
            if (!restart) { Require(f, walks: 2, lists: 2); return; }
        }
        await using var next = await Open(pc, cloud);
        await next.Drive(() => Settled(next));
        Require(next, walks: 2, lists: 1); // Its count of walks begins at one.

        // The phase is asked only while the loop runs: it can begin one more turn before it is stopped.
        bool Settled(RepairOwedChecks f) => settled = f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0;
        void Require(RepairOwedChecks f, int walks, int lists) => Check.Require(settled && f.volume.Walks == walks && f.reader.Calls[nameof(f.reader.ListAsync)] == lists &&
            f.starts.Count == 0 && f.db.Pairs.VisibleNotice(pair.Id, folder) == null && !f.time.AdvanceToNextTimer(),
            $"{(restart ? "A new start" : "A Retry")} must scan the folder once and settle the range without a whole Repair or a deadline: {f.volume.Walks} walks, {f.reader.Calls[nameof(f.reader.ListAsync)]} listings");
    }

    private static async Task RefusedPosition(bool pressed)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        var expected = Expected(nameof(ListingCursorResetException), pressed);
        await using (var f = await Open(pc, cloud, pair))
        {
            await f.db.Observed.ApplyRemoteAsync(pair.Id, [], "refused", default);
            f.onLine = fields => {
                if (pressed && fields is ["Wait", nameof(PairLoop), ..]) f.loop.RequestRepair(userOnly: true);
            };
            await f.Drive(() => f.loop.Activity?.Kind == PairActivityKind.WaitForRetry);
            Check.Require(f.reader.Calls[nameof(f.reader.ContinueAsync)] == 1 && f.starts.Count == 0 && f.Owed == expected &&
                await f.db.Observed.RemoteCursorAsync(pair.Id, default) == "refused", "The refusal lost the pending listing or changed the position");
        }
        await using var next = await Open(pc, cloud);
        await next.Drive(() => next.loop.Activity?.Kind == PairActivityKind.WaitForRetry || next.loop.Status.Phase == PairPhase.Idle);
        Check.Require(next.loop.Status.Phase == PairPhase.Idle && next.starts.Single() == expected && next.Owed == null &&
            next.reader.Calls[nameof(next.reader.ListAsync)] == 1 && next.reader.Calls[nameof(next.reader.ContinueAsync)] == 1 &&
            await next.db.Observed.RemoteCursorAsync(pair.Id, default) == cloud.HeadCursor(pair.RemoteRoot),
            "Restart sent the refused position again or did not complete exactly one listing");
    }

    private const string RejectState = "CREATE TRIGGER reject BEFORE UPDATE OF state_json ON pair BEGIN SELECT RAISE(ABORT,'blocked'); END";
    private static async Task UnsavedPositionReset()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var f = await Open(pc, cloud, pair);
        await f.db.Observed.ApplyRemoteAsync(pair.Id, [], "refused", default);
        SettingsFileChecks.Raw(f.db, RejectState);
        var blocked = false; var waited = false;
        f.onLine = fields => blocked |= fields is ["Wait", nameof(PairLoop), _, var detail, ..] && detail.Contains("blocked");
        await f.Drive(() => {
            if (f.loop.Activity?.Kind == PairActivityKind.WaitForRetry) {
                if (!waited) {
                    Check.Require(blocked && f.Owed == null && f.starts.Count == 0, "The refused save did not wait before listing");
                    SettingsFileChecks.Raw(f.db, "DROP TRIGGER reject");
                    waited = true;
                }
                f.time.AdvanceToNextTimer();
            }
            return f.loop.Status.Phase == PairPhase.Idle;
        });
        Check.Require(waited && f.loop.Status.Phase == PairPhase.Idle && f.starts.Single() == Expected(nameof(ListingCursorResetException), false) &&
            f.reader.Calls[nameof(f.reader.ListAsync)] == 1 && f.Owed == null, "The same loop did not recover the unsaved listing exactly once");
    }

    private static async Task CancelScan()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        cloud.User.Create(pair.RemoteRoot + "/remote",[1]);
        await using (var f = await Open(pc,cloud,pair)) {
            var cursor = await f.db.Observed.RemoteCursorAsync(pair.Id,default);
            f.loop.RequestRepair(userOnly:true); await f.loop.SaveRepairAsync(default);
            Task<bool>? claimed = null; var stopped = false; var duplicate = false;
            f.onLine = fields => {
                if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..] && f.loop.Status.CanCancelRepair) {
                    claimed = f.loop.CancelRepair();
                    duplicate = f.loop.CancelRepair() != null || f.loop.Status.CanCancelRepair;
                }
                if (fields is ["Stage", nameof(TextKey.StageRepair), "", LogLine.Stopped, LogLine.EndedOutcome]) stopped = true;
            };
            await f.Drive();
            Check.Require(claimed != null && await claimed && stopped && !duplicate && f.Owed == null && f.loop.Status.LastRepairEnd == null &&
                f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id,PathNames.Key("remote")) == null && !File.Exists(pc.At("pair/remote")) &&
                await f.db.Observed.RemoteCursorAsync(pair.Id,default) == cursor, "Cancel merged a staged page, kept the request or stopped the member");
        }
        await using var next = await Open(pc,cloud); await next.Complete(null);
    }

    /// <summary>A first sync ends with the same result whether or not a Repair was asked for and cancelled while it was open. Its own scan has no
    /// Cancel, also when the user asked for a Repair meanwhile.</summary>
    private static async Task CancelInFirstSync(bool press)
    {
        const string kept = "kept.txt";
        using var pc = new PcUser(); var (cloud, pair) = await FirstSyncPair(pc);
        string[] deleted = [FileName, "second.txt"];
        foreach (var name in deleted.Append(kept))
        {
            var path = Path.Combine(pair.LocalRoot, name); var remote = pair.RemoteRoot + "/" + name;
            File.WriteAllText(path, name);
            if (name == kept) continue; // Dropbox never had it.
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);
            cloud.User.Create(remote, File.ReadAllBytes(path)); cloud.User.Delete(remote);
        }
        await using (var f = await Open(pc, cloud, pair)) {
            if (press) f.loop.RequestRepair(userOnly:true);
            bool? offered = null;
            f.onLine = fields => { if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..]) offered = f.loop.Status.CanCancelRepair; };
            f.onCompleted = f.stop.Cancel; // Stop after the listing, before the first batch applies.
            await f.Drive();
            Check.Require(offered == false && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs is [{ Scanned: true }], $"The first sync's own scan offered Cancel ({offered}) or did not finish");
        }
        await using var next = await Open(pc, cloud);
        Task<bool>? claimed = null;
        if (press) {
            next.loop.RequestRepair(userOnly:true);
            next.onLine = fields => { if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..]) claimed ??= next.loop.CancelRepair(); };
        }
        await next.Drive();
        Check.Require(press == (claimed != null) && (claimed == null || await claimed) && next.Owed == null && next.loop.Status.LastRepairEnd == null &&
            next.reader.Calls[nameof(next.reader.ListAsync)] == (press ? 1 : 0), $"Repair pressed {press}: no Cancel during the first sync, a request left or another scan");
        Check.Require(next.loop.Status.Phase == PairPhase.Idle && next.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0, $"Repair cancelled {press}: the first sync did not end");
        foreach (var name in deleted)
            Check.Require(!File.Exists(Path.Combine(pair.LocalRoot, name)) && (await cloud.ReadOneAsync(pair.RemoteRoot + "/" + name, default)).Facts == null,
                $"Repair cancelled {press}: the first sync did not respect the deletion of {name}");
        Check.Require(File.Exists(Path.Combine(pair.LocalRoot, kept)) && (await cloud.ReadOneAsync(pair.RemoteRoot + "/" + kept, default)).Facts?.Size == kept.Length,
            $"Repair cancelled {press}: a file that only the PC had was not uploaded");
    }

    /// <summary>A Repair that the user asked for has no Cancel while the pair needs the scan itself, because its saved PC position is gone. A device
    /// that walks at every start keeps the Cancel.</summary>
    private static async Task LostPosition(bool walk)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        cloud.User.Create(pair.RemoteRoot + "/remote", [1]);
        await using var f = await Open(pc, cloud, pair, walk);
        await f.db.Observed.ForgetLocalCursorAsync(pair.Id, default);
        f.loop.RequestRepair(userOnly:true);
        bool? offered = null;
        f.onLine = fields => { if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..]) offered = f.loop.Status.CanCancelRepair; };
        await f.Drive();
        Check.Require(offered == walk && f.Owed == null, $"Without a saved PC position, walking at every start {walk}: Cancel offered {offered}");
    }

    private static readonly PendingRepair HistoryLoss = new(false, Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, nameof(NtfsUsnPageStatus.HistoryLost)), (TextArg.Value, "1181")));
    private void LoseHistory() => volume.LoseObservation!(nameof(NtfsUsnPageStatus.HistoryLost), 1181);

    // A user request on either side of the loss still lists Dropbox once, without Cancel.
    private static async Task LostHistory(string point)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var f = await Open(pc, cloud, pair);
        var retry = point == "failed walk";
        if (retry) f.volume.Walks = 0;
        f.onAttached = () => {
            File.WriteAllBytes(pc.At("pair/local"), [2]); cloud.User.Create(pair.RemoteRoot + "/remote", [1]);
            if (point == "pressed") f.loop.RequestRepair(userOnly:true);
            f.LoseHistory();
            if (point == "pressed after") f.loop.RequestRepair(userOnly:true);
        };
        var cancel = false;
        f.onLine = fields => { if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..]) cancel |= f.loop.Status.CanCancelRepair; };
        await f.Drive(() => {
            if (f.loop.Activity?.Kind == PairActivityKind.WaitForRetry) f.time.AdvanceToNextTimer();
            return f.loop.Status.Phase == PairPhase.Idle;
        });
        var pressed = point is "pressed" or "pressed after";
        var starts = Enumerable.Repeat(HistoryLoss with { Requested = pressed }, retry ? 2 : 1);
        Check.Require(f.starts.SequenceEqual(starts) && f.Owed == null && !cancel && f.loop.Status.Phase == PairPhase.Idle &&
            f.volume.WholeWalks == 1 && f.reader.Calls[nameof(f.reader.ListAsync)] == (pressed ? 1 : 0) &&
            f.reader.Calls[nameof(f.reader.RootIdAsync)] == (pressed || retry ? 3 : 2),
            $"Lost history, {point}: wrong scan, a request left or a Cancel offered: {string.Join(",", f.starts)}");
        Check.Require(Bytes(cloud, (await cloud.ReadOneAsync(pair.RemoteRoot + "/local", default)).Facts) is [2] &&
            File.ReadAllBytes(pc.At("pair/remote")) is [1] && await f.db.Observed.LocalCursorAsync(pair.Id, default) != null,
            $"Lost history, {point}: a change made meanwhile was missed");
    }

    // Only the tail remains. Each completed walk can lose its start before the real volume reader attaches.
    private sealed class ShortHistory : IVolumeJournal
    {
        internal JournalPosition Tail = new(1, 0);
        public (ulong First, JournalPosition Tail) Retained(string root) => (Tail.NextUsn, Tail);
        public async Task<NtfsUsnPage> ReadAsync(string root, JournalPosition from, JournalPosition? end, int bytes, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    // No initial cursors. The first two walks lose their start before Dropbox answers even once. Stop the second recovery and reopen the store.
    // A file of the size and time that Dropbox listed counts as equal, whatever it holds: an edit in Dropbox then replaces it, and its bytes go to the bin.
    private static async Task ExpiredDuringFirstSync(bool owned)
    {
        using var pc = new PcUser(); var (cloud, seed) = await FirstSyncPair(pc);
        if (owned && !LocalFeed.PlaceholdersChecks.RegistrationAvailable(pc.Root, nameof(ExpiredDuringFirstSync))) return;
        var pair = seed with { Id = ResourceNames.NewId(), Rules = seed.Rules with { FirstSyncs = [new("", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes)] } };
        var journal = new ShortHistory(); var scans = 0;
        var removed = cloud.User.Create("/Parent/removed", [1]);
        var stale = cloud.User.Create("/Parent/edited", [2]);
        cloud.User.Create("/Parent/remote", [3]);
        var listed = cloud.User.Create("/Parent/alike", [6]);
        var saved = cloud.HeadCursor(pair.RemoteRoot);
        var reader = new PairLoopChecks.Reader(cloud, async (cursor, ct) => {
            if (scans < 4) await Task.Delay(Timeout.Infinite, ct);
            return await cloud.ContinueAsync(cursor, ct);
        });
        var path = pc.At("pair/removed"); var edited = pc.At("pair/edited");
        var alike = pc.At("pair/alike");
        RemoteFacts? displaced = null;
        if (owned) CloudFiles.Register(pair);
        try
        {
            var stamp = DateTimeOffset.FromUnixTimeSeconds(removed.Modified);
            if (owned) CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "removed", (removed.Rev!, removed.Hash!, removed.Size), stamp);
            else { File.WriteAllBytes(path, [1]); File.SetLastWriteTimeUtc(path, stamp.UtcDateTime); }
            Check.Require(LocalFacts.IsPointer(LocalStat.Read(path)) == owned, "Wrong starting residency");
            await RunUntilStop(false);
            await RunUntilStop(true);
            TreeEntry[] expected = [new("alike", [10, 11]), new("edited", [4]), new("remote", [5, 6])];
            TreeCompare.Equal(expected, PcUser.Local(pair.LocalRoot), "PC after journal loss");
            TreeCompare.Equal(expected, TreeCompare.Remote(cloud, pair.RemoteRoot).Tree, "Dropbox after journal loss");
            Check.Require(Bytes(cloud, removed) is [1] && Bytes(cloud, stale) is [2] && Bytes(cloud, displaced) is [7, 8], "Lost the original versions");
            Check.Require(Bytes(cloud, listed) is [6] && pc.RecoveredVersions().Contains(VersionLedger.Id([9])), "The PC's file that counted as equal is not in the bin");
        }
        finally { if (owned) CloudFiles.Unregister(pair.Id); }

        async Task RunUntilStop(bool restart)
        {
            using var stop = new CancellationTokenSource(Check.HangLimit);
            await using var db = restart ? await Db.OpenAsync(pc.At("fixture.db"), default) : await RepairChecks.Stored(pc, pair);
            var log = new RepairChecks.Log(line => {
                var fields = line.Split(LogLine.FieldSeparator);
                if (fields is ["Stage", nameof(PairLoop.RequestRepair), "", ..] && ++scans == 3 && !restart) stop.Cancel();
                if (fields is not ["Stage", nameof(TextKey.StageRepair), "", _, LogLine.EndedOutcome] || restart || stop.IsCancellationRequested) return;
                journal.Tail = journal.Tail with { NextUsn = journal.Tail.NextUsn + 1 };
                if (scans != 1) return;
                File.Delete(path);
                File.WriteAllBytes(edited, [4]);
                File.SetLastWriteTimeUtc(edited, DateTimeOffset.FromUnixTimeSeconds(stale.Modified).UtcDateTime.AddHours(1));
                File.WriteAllBytes(alike, [9]);
                File.SetLastWriteTimeUtc(alike, DateTimeOffset.FromUnixTimeSeconds(listed.Modified).UtcDateTime);
                displaced = cloud.User.Edit("/Parent/edited", [7, 8]); cloud.User.Edit("/Parent/remote", [5, 6]);
                cloud.User.Edit("/Parent/alike", [10, 11]);
            });
            await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log, journal);
            var root = owned ? new SyncRoot(pair, log) : null;
            var loop = new PairLoop(pair, db, volume, pc.Files, _ => new((reader, cloud)), SettingsParser.Load(), log, TimeProvider.System,
                root == null ? null : () => root.State(true), root == null ? null : root.SetBound);
            if (root != null) root.Entry = loop;
            var pump = volume.RunAsync(stop.Token); var run = loop.RunAsync(stop.Token);
            try
            {
                if (restart) await RepairChecks.Until("the expired position was recovered", pump, run, stop.Token,
                    () => loop.Status.Phase == PairPhase.Idle && db.Pairs.Find(pair.Id)!.FirstSyncDone);
                else try { await run; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            }
            finally
            {
                try { await RepairChecks.Stopped(Task.WhenAll(run, pump), stop); }
                finally { root?.Disconnect(); }
            }
            var position = await db.Observed.LocalCursorAsync(pair.Id, default);
            Check.Require(scans == (restart ? 4 : 3) && reader.Calls[nameof(reader.ListAsync)] == 1 && db.Pairs.RepairOwed(pair.Id) == null &&
                (restart ? position == journal.Tail : position == (journal.Tail with { NextUsn = journal.Tail.NextUsn - 1 })),
                $"Owned {owned}, restart {restart}: {scans} scans, position {position}, lists {reader.Calls[nameof(reader.ListAsync)]}");
            if (!restart) Check.Require(await db.Observed.RemoteCursorAsync(pair.Id, default) == saved &&
                db.Pairs.Find(pair.Id, PathNames.Key("removed")) is { Base: not null, Local: null } &&
                db.Pairs.Find(pair.Id)!.Rules.FirstSyncs is [{ Scanned: true }] && db.Pairs.Find(pair.Id, PathNames.Key("edited")) is { Local: not null, Base: null } &&
                db.Pairs.Find(pair.Id, PathNames.Key("alike")) is { Local: not null, Base: not null },
                "A lost observation discarded the completed listing, recorded agreement on a file that differs from it, or recorded none on a file of its size and time");
        }
    }

    // Every pair keeps its PC position and reuses the Dropbox list. Losing that position could also restore deleted online-only files.
    private static async Task LostHistoryOfOnlinePair()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var f = await Open(pc, cloud, pair, owned: true);
        f.onAttached = f.LoseHistory;
        await f.Drive(() => f.loop.Activity?.Kind == PairActivityKind.WaitForRetry); // The folder is not registered with Windows, so its scan does not count.
        Check.Require(f.starts.SequenceEqual([HistoryLoss]) && f.Owed == null && f.reader.Calls[nameof(f.reader.ListAsync)] == 0 && f.volume.WholeWalks == 1 &&
            f.loop.Activity?.Kind == PairActivityKind.WaitForRetry && f.loop.Status.LastRepairEnd == null &&
            await f.db.Observed.LocalCursorAsync(pair.Id, default) != null, $"Lost history of a pair with online-only files: {string.Join(",", f.starts)}, owed {f.Owed}");
    }

    private static async Task FirstSyncWalk()
    {
        using var pc = new PcUser();
        var (cloud, pair) = await FirstSyncPair(pc);
        var local = Path.Combine(pair.LocalRoot, FileName); var remote = pair.RemoteRoot + "/" + FileName;
        File.WriteAllText(local, FileName); File.SetLastWriteTimeUtc(local, DateTime.UnixEpoch);
        cloud.User.Create(remote, File.ReadAllBytes(local)); cloud.User.Delete(remote);
        await using (var f = await Open(pc, cloud, pair)) {
            f.onCompleted = f.stop.Cancel; // Stop after the listing, before the first batch applies.
            await f.Drive();
            var key = PathNames.Key(FileName);
            Check.Require(f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs is [{ Scanned: true }] &&
                f.db.Pairs.Find(pair.Id, key) is { Local: not null, Remote: null, Base: null } &&
                await f.db.Observed.IsDeletedNameAsync(pair.Id, key, default), "First scan missed the deletion");
        }
        await using (var pending = await Open(pc,cloud)) {
            pending.loop.RequestRepair(userOnly:true);
            var offered = false;
            pending.onLine = fields => {
                if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..])
                    offered = pending.loop.Status.CanCancelRepair;
            };
            pending.onAttached = pending.stop.Cancel;
            await pending.Drive();
            Check.Require(offered && await pending.db.Observed.IsDeletedNameAsync(pair.Id,PathNames.Key(FileName),default),
                "A Repair during a scanned but unsettled first sync hid Cancel, or lost deletion history when it was not cancelled");
        }
        await using var next = await Open(pc, cloud, walk: true);
        await next.Drive();
        Check.Require(next.loop.Status.Phase == PairPhase.Idle && next.volume.WholeWalks == 1 && next.reader.Calls[nameof(next.reader.ListAsync)] == 0,
            "Restart must walk only the local side");
        Check.Require(!File.Exists(local) && (await cloud.ReadOneAsync(remote, default)).Facts == null,
            "The local walk must respect the Dropbox deletion instead of uploading the file again");
    }

    private static async Task FirstSyncFeedDeletes()
    {
        using var pc = new PcUser();
        var (cloud, pair) = await FirstSyncPair(pc);
        const string folder = "folder";
        string[] files = [FileName, folder + "/child.txt"];
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        foreach (var name in files)
        {
            var path = Path.Combine(pair.LocalRoot, name);
            File.WriteAllText(path, name);
            File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch);
            cloud.User.Create(pair.RemoteRoot + "/" + name, File.ReadAllBytes(path));
        }
        await using var f = await Open(pc, cloud, pair);
        f.onCompleted = () => {
            Check.Require(files.All(name => f.db.Pairs.Find(pair.Id, PathNames.Key(name)) is { Local: not null, Remote: not null, Base: null }),
                "Both copies must be scanned but not yet recorded");
            cloud.User.Delete(pair.RemoteRoot + "/" + FileName);
            cloud.User.Delete(pair.RemoteRoot + "/" + folder);
        };
        await f.Drive();
        Check.Require(f.loop.Status.Phase == PairPhase.Idle && f.reader.Calls[nameof(f.reader.ListAsync)] == 1 &&
            f.reader.Calls[nameof(f.reader.LastDeletionAsync)] >= files.Length && cloud.History.Count == files.Length,
            "First sync must check deletion history without relisting or uploading either file");
        foreach (var name in files)
            Check.Require(!File.Exists(Path.Combine(pair.LocalRoot, name)) && (await cloud.ReadOneAsync(pair.RemoteRoot + "/" + name, default)).Facts == null,
                "First sync did not respect the feed deletion of " + name);
    }

    private static async Task InterruptedRepair(string point)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        var expected = Expected(nameof(VolumeFeed));
        await using (var f = await Open(pc, cloud, pair))
        {
            f.loop.RequestRepair(true, nameof(VolumeFeed)); await f.loop.SaveRepairAsync(default);
            f.volume.Walks = 0;
            f.onFault = () => {
                if (point == "before") f.loop.RequestRepair();
                if (point != "ordinary") throw new ChangedUnderneathException(pair.LocalRoot,
                    new ItemFailedException(pair.LocalRoot, TextKey.LocalRootMissing, null));
            };
            var interrupted = false;
            await f.Drive(() => {
                if (f.loop.Activity?.Kind == PairActivityKind.WaitForRetry)
                {
                    if (!interrupted)
                    {
                        Check.Require(f.Owed == expected && f.loop.Status.LastRepairEnd == null && f.starts.Single() == expected,
                            "Interrupted scan changed the accepted request");
                        if (point == "restart") return true;
                        if (point == "after") f.loop.RequestRepair();
                        File.WriteAllText(pc.At("pair/" + FileName), FileName);
                        interrupted = true;
                    }
                    f.time.AdvanceToNextTimer();
                }
                return f.loop.Status.Phase == PairPhase.Idle;
            });
            if (point != "restart") Check.Require(interrupted && f.starts.SequenceEqual([expected, expected]) && f.volume.WholeWalks == 1 &&
                f.Owed == null && (await cloud.ReadOneAsync(pair.RemoteRoot + "/" + FileName, default)).Facts != null,
                $"Lost or changed taken request at {point}: {string.Join(",", f.starts)}");
        }
        await using var next = await Open(pc, cloud); await next.Complete(point == "restart" ? expected : null);
    }

    // The publication callback is the first code after replacement, still under the writer. Simulate a stop on entry.
    private static async Task AfterReplacement(bool online)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        File.WriteAllText(pc.At("pair/" + FileName), "unchanged");
        var old = pair.Rules with { NewFilesOnlineOnly = online, Ignores = online ? [] : [Hidden] };
        await using (var f = await Open(pc, cloud, pair with { Rules = old })) {
            var saved = Expected(); var replaced = false;
            try {
                await f.db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = [], NewFilesOnlineOnly = false }, default, _ => saved, result => {
                    var rules = SettingsFile.Read(SettingsFile.PathFor(pc.At("fixture.db")))!.Pairs[pair.Id];
                    replaced = ReferenceEquals(result, saved) && rules.Ignores.Count == 0 && !rules.NewFilesOnlineOnly && f.Owed == saved;
                    throw new OperationCanceledException();
                });
            } catch (OperationCanceledException) when (replaced) { }
            Check.Require(replaced, "The edit was visible on disk before the request");
        }
        await using var next = await Open(pc, cloud); await next.Complete(Expected());
        Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/" + FileName, default)).Facts?.Size == "unchanged".Length,
            "Restart missed the previously unobserved file");
    }

    // Enumerated while settings.json.new is written. The exclusions of the settings are also enumerated each time the pair is read from them.
    private sealed class RulesAtRead<T>(params T[] rules) : IReadOnlyList<T>
    {
        internal Action? Read;
        public int Count => rules.Length;
        public T this[int index] => rules[index];
        public IEnumerator<T> GetEnumerator() { Read?.Invoke(); foreach (var rule in rules) yield return rule; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private static async Task EditSample(bool before, bool restart)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        var expected = Expected(before ? nameof(VolumeFeed) : LogLine.Requested);
        await using (var f = await Open(pc, cloud, pair)) {
            var rules = new RulesAtRead<IgnoreRule>(Hidden); var signaled = false;
            void Automatic() { signaled = true; f.loop.RequestRepair(false, nameof(VolumeFeed)); }
            if (before) Automatic();
            else rules.Read = () => {
                var path = SettingsFile.PathFor(pc.At("fixture.db"));
                if (!File.Exists(path + ".new")) return;
                rules.Read = null;
                Check.Require(SettingsFile.Read(path)!.Pairs[pair.Id].Ignores.Count == 0 && f.Owed == null,
                    "The staged request became visible before replacement");
                Automatic();
            };
            await f.loop.UpdateRulesAsync(r => r with { Ignores = rules }, default);
            Check.Require(signaled && f.Owed == expected, "Wrong first cause at the rule writer sample");
            if (!restart) { await f.Complete(expected); return; }
        }
        await using var next = await Open(pc, cloud); await next.Complete(expected);
    }
    // The edit comes while the opening pair is read, after its old rules were taken. It stays in force before the first turn reads the rules again:
    // the file it lets in takes a Keep while the scan starts, and that scan finds it.
    private static async Task OpeningEdit(bool global)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc); pair = pair with { Id = Guid.NewGuid().ToString("N") };
        var rules = new RulesAtRead<Exclusion>();
        var name = global ? "desktop.ini" : FileName;
        var path = pc.At("pair/" + name);
        File.WriteAllText(path, "hidden");
        CloudFiles.Register(pair);
        try {
            await using var f = await Open(pc, cloud, global ? pair : pair with { Rules = pair.Rules with { Ignores = [Hidden] } });
            f.time.AdvanceSave();
            await f.db.Write(c => { c.Settings = c.Settings.With(pair.Id, c.Settings.Pairs[pair.Id] with { Exclusions = rules }); return 0; }, default);
            f.time.AdvanceSave();
            rules.Read = () => {
                rules.Read = null;
                var edit = global
                    ? f.db.SetAppSettingsAsync(false, null, null, null, default, ignores: [],
                        setIgnores: (next, before, _) => f.loop.PrepareRules(next, before))
                    : f.loop.UpdateRulesAsync(r => r with { Ignores = [] }, default);
                edit.GetAwaiter().GetResult();
            };
            f.onLine = fields => {
                if (fields is ["Stage", nameof(PairLoop.RequestRepair), ..]) f.loop.Pin(name, true);
            };
            await f.Complete(Expected());
            Check.Require(File.GetAttributes(path).HasFlag(LocalFacts.Pinned), "Opening Find overwrote the published scope");
            Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/" + name, default)).Facts != null, "The scan went by the rules the pair opened with");
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
    private static async Task Successor(bool editFirst)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using (var f = await Open(pc, cloud, pair)) {
            f.loop.RequestRepair(); await f.loop.SaveRepairAsync(default);
            Task Edit() => f.loop.UpdateRulesAsync(r => r with { Ignores = [Hidden] }, default);
            if (editFirst) {
                f.onCompleted = () => Edit().GetAwaiter().GetResult();
                f.onAttached = f.stop.Cancel; // A cleared, but B has not yet saved itself at take.
                await f.Drive();
                Check.Require(f.starts.Count == 1 && f.onCompleted == null && f.onAttached == null, "Did not stop after the first clear");
            } else { await f.Complete(Expected()); await Edit(); }
            Check.Require(f.Owed == Expected(), "A successful scan removed a later equal request");
        }
        await using var next = await Open(pc, cloud); await next.Complete(Expected());
    }

    // Inject a press in the real take UPDATE, after sampling but before commit and removal.
    private static async Task TakeRace()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using (var f = await Open(pc, cloud, pair)) {
            f.loop.RequestRepair(false, nameof(VolumeFeed));
            Task? saved = null;
            f.onLine = fields => { if (fields is ["Stage", nameof(PairLoop.RequestRepair), ..]) f.stop.Cancel(); };
            await TraceOpened(sql => {
                if (saved != null || !sql.StartsWith("UPDATE pair SET state_json=CASE WHEN ", StringComparison.Ordinal)) return;
                f.loop.RequestRepair(); saved = f.loop.SaveRepairAsync(default);
            }, async () => { await f.Drive(); if (saved != null) await saved; });
            Check.Require(saved != null && f.starts.Single() == Expected(nameof(VolumeFeed), false) && f.Owed == Expected(nameof(VolumeFeed)),
                "Take detached a later explicit request");
        }
        await using var next = await Open(pc, cloud); await next.Complete(Expected(nameof(VolumeFeed)));
    }
    private static async Task FailedWrites()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var f = await Open(pc, cloud, pair);
        SettingsFileChecks.Raw(f.db, RejectState);
        try { await f.loop.UpdateRulesAsync(r => r with { Ignores = [Hidden] }, default); throw new InvalidDataException("Rule edit succeeded"); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
        Check.Require(f.Owed == null && f.db.Pairs.Find(pair.Id)!.Rules.Ignores.Count == 0 && await f.loop.SaveRepairAsync(default) == null,
            "A failed transaction published rules or queued work");
        SettingsFileChecks.Raw(f.db, "DROP TRIGGER reject");
        f.loop.RequestRepair(false, nameof(VolumeFeed)); await f.loop.SaveRepairAsync(default);
        SettingsFileChecks.Raw(f.db, RejectState);
        var retried = false;
        await f.Drive(() => {
            if (f.loop.Activity?.Kind == PairActivityKind.WaitForRetry && !retried) {
                Check.Require(f.starts.Count == 0 && f.Owed == Expected(nameof(VolumeFeed), false), "Failed take lost the request or started work");
                SettingsFileChecks.Raw(f.db, "DROP TRIGGER reject");
                f.loop.RequestRepair(); f.loop.SaveRepairAsync(default).GetAwaiter().GetResult();
                Check.Require(f.Owed == Expected(nameof(VolumeFeed)), "Failed take poisoned the next press or lost the first cause");
                retried = true;
            }
            if (retried && f.loop.Activity?.Kind == PairActivityKind.WaitForRetry) f.time.AdvanceToNextTimer();
            return f.loop.Status.Phase == PairPhase.Idle;
        });
        Check.Require(retried && f.starts.Single() == Expected(nameof(VolumeFeed)) && f.Owed == null, "Failed take did not recover in the same runner");
    }
    private static async Task BlockedJournal()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        await using var f = await Open(pc, cloud, pair);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ct = f.stop.Token; var running = f.loop.RunAsync(ct);
        try {
            while (f.loop.Status.Phase != PairPhase.Idle) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            var writer = f.db.Write<int>(async _ => { await release.Task.WaitAsync(ct); return 0; }, ct);
            try {
                await Task.Run(() => f.volume.LoseObservation!(nameof(VolumeFeed), null), ct).WaitAsync(ct);
                Check.Require(!writer.IsCompleted && f.Owed == null, "Journal callback waited for the writer or wrote a marker before take");
            } finally { release.TrySetResult(); await writer; }
            while (f.loop.Status.LastRepairEnd == null || f.loop.Status.Phase != PairPhase.Idle) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            Check.Require(f.starts.Single() == Expected(nameof(VolumeFeed), false) && f.Owed == null, "Automatic recovery changed or left a request");
        } finally {
            f.stop.Cancel();
            try { await running; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
    private static async Task Restart(string point)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        File.WriteAllText(pc.At("pair/local"), "local"); cloud.User.Create("/Parent/remote", [1]); cloud.User.Create("/Parent/last", [2]);
        await using (var f = await Open(pc, cloud, pair)) {
            f.loop.RequestRepair(); await f.loop.SaveRepairAsync(default);
            if (point == "reset") await f.db.Pairs.AcceptRootsAsync(pair, pair.Roots!, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), default);
            if (point == "listing") {
                var pages = 0;
                f.onLine = fields => { if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..]) { pages++; f.stop.Cancel(); } };
                await f.Drive();
                Check.Require(pages == 1, "Listing did not stop on its first page");
            }
            if (point == "backoff") cloud.Faults.Add(new(nameof(cloud.ListAsync), 0, 1, FaultKind.ListingFailed));
            if (point == "merge") SettingsFileChecks.Raw(f.db, "CREATE TRIGGER reject BEFORE INSERT ON item WHEN NEW.remote_exists=1 BEGIN SELECT RAISE(ABORT,'remote'); END");
            if (point == "clear") SettingsFileChecks.Raw(f.db, "CREATE TRIGGER reject BEFORE UPDATE OF state_json ON pair WHEN json_type(NEW.state_json,'$.repairOwed') IS NULL BEGIN SELECT RAISE(ABORT,'clear'); END");
            if (point is "merge" or "backoff" or "clear") {
                await f.Drive(() => f.loop.Activity?.Kind == PairActivityKind.WaitForRetry);
                Check.Require(f.loop.Activity?.Kind == PairActivityKind.WaitForRetry, $"Did not reach {point} backoff");
                if (point != "backoff") SettingsFileChecks.Raw(f.db, "DROP TRIGGER reject");
                if (point == "merge") Check.Require(f.db.Pairs.Find(pair.Id, PathNames.Key("local"))?.Local != null && f.db.Pairs.Find(pair.Id, PathNames.Key("remote")) == null, "Did not stop between side commits");
                if (point == "clear") Check.Require(await f.loop.SaveRepairAsync(default) == null && f.loop.Status.LastRepairEnd != null, "A failed clear queued a new scan");
            }
            Check.Require(f.Owed == Expected() && f.starts.Count == (point is "accepted" or "reset" or "walk" ? 0 : 1), $"Lost request at {point}");
        }
        await using (var next = await Open(pc, cloud, walk: point == "walk")) {
            await next.Complete(point == "reset" ? Expected(nameof(IObservedStore.LocalCursorAsync)) : Expected());
            Check.Require(File.ReadAllBytes(pc.At("pair/remote")).SequenceEqual(new byte[] { 1 }) && File.ReadAllBytes(pc.At("pair/last")).SequenceEqual(new byte[] { 2 }) &&
                (await cloud.ReadOneAsync("/Parent/local", default)).Facts?.Size == "local".Length, $"Replay at {point} missed files");
            Check.Require(await next.loop.SaveRepairAsync(default) == null && next.Owed == null, "A late save restored a completed scan");
        }
        if (point == "accepted") foreach (var _ in new[] { 1, 2 }) { await using var clean = await Open(pc, cloud); await clean.Complete(null); }
    }
}
