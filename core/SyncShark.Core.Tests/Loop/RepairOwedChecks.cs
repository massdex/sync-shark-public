using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Store;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

// Restart checks without journal traffic, with and without an owed scan.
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

    private RepairOwedChecks(Db store, PairDef initial, FakeDropbox cloud, FakeTimeProvider clock, bool walk)
    {
        db = store; time = clock; pair = initial; reader = new(cloud);
        var log = new RepairChecks.Log(line => {
            var fields = line.Split(LogLine.FieldSeparator);
            if (fields is ["Stage", nameof(PairLoop.RequestRepair), "", var cause, var kind]) starts.Add(new(kind == LogLine.Requested, cause));
            onLine?.Invoke(fields);
        });
        volume = new(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, _ => { }, () => onFault?.Invoke()) { Walks = 1, WalksEveryStart = walk };
        loop = new(pair, db, volume, PcUser.Device(), _ => new((reader, cloud)), SettingsParser.Load(), log, clock, statusChanged: Completed);
    }
    private void Completed()
    {
        if (loop.Status.ObservationAttached) Interlocked.Exchange(ref onAttached, null)?.Invoke();
        if (loop.Status is { LastRepairEnd: not null, Phase: PairPhase.Observing }) Interlocked.Exchange(ref onCompleted, null)?.Invoke();
    }
    private static async Task<RepairOwedChecks> Open(PcUser pc, FakeDropbox cloud, PairDef? seed = null, bool walk = false)
    {
        var clock = new FakeTimeProvider(); var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock);
        if (seed != null) {
            await db.Pairs.AddAsync(seed with { Rules = seed.Rules with { FirstSynced = true } }, default);
            clock.AdvanceSave();
            await db.Observed.ApplyLocalAsync(seed.Id, [], new JournalPosition(0, 0), default);
            await db.Observed.ApplyRemoteAsync(seed.Id, [], cloud.Snapshot(seed.RemoteRoot).Cursor, default);
        }
        return new(db, (await db.Pairs.ListAsync(default)).Single(), cloud, clock, walk);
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
        await CancelScan();
        foreach (var walk in new[] { false, true }) await LostPosition(walk);
        foreach (var point in new[] { "missing", "ordinary", "before", "after", "restart" }) await InterruptedRepair(point);
        foreach (var online in new[] { false, true }) await AfterReplacement(online);
        foreach (var before in new[] { false, true }) {
            await EditSample(before, restart: false); await EditSample(before, restart: true);
            await Successor(before);
        }
        await OpeningEdit(); await TakeRace(); await FailedWrites(); await BlockedJournal();
        await IgnoredRangeStaysPending();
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

    private static async Task IgnoredRangeStaysPending()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        var range = new FirstSyncRange("folder", FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly);
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, range.Path));
        var rules = pair.Rules with { FirstSyncs = [range], Ignores = [new(IgnoreRule.KindName.FolderName, range.Path)] };
        await using var f = await Open(pc, cloud, pair with { Rules = rules });
        await f.Drive(() => f.loop.Status.Phase == PairPhase.Idle || f.loop.Activity?.Kind == PairActivityKind.WaitForRetry);
        Check.Require(f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.SequenceEqual([range]),
            "An ignored folder must not block the pair or count as scanned");
        await f.loop.UpdateRulesAsync(r => r with { Ignores = [] }, default);
        var saved = f.db.Pairs.Find(pair.Id)!.Rules;
        Check.Require(saved.Ignores.Count == 0 && saved.FirstSyncs.SequenceEqual([range]),
            "Removing the ignore must preserve the pending folder and both first-sync choices");
    }

    private static async Task FailedRangeWaitsForRetryOrStart(bool restart)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        const string folder = "folder";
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

        bool Settled(RepairOwedChecks f) => f.loop.Status.Phase == PairPhase.Idle && f.db.Pairs.Find(pair.Id)!.Rules.FirstSyncs.Count == 0;
        void Require(RepairOwedChecks f, int walks, int lists) => Check.Require(Settled(f) && f.volume.Walks == walks && f.reader.Calls[nameof(f.reader.ListAsync)] == lists &&
            f.starts.Count == 0 && f.db.Pairs.VisibleNotice(pair.Id, folder) == null && !f.time.AdvanceToNextTimer(),
            $"{(restart ? "A new start" : "A Retry")} must scan the folder once and settle the range without a whole Repair or a deadline: {f.volume.Walks} walks, {f.reader.Calls[nameof(f.reader.ListAsync)]} listings");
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
            var protectedScan = false;
            pending.onLine = fields => {
                if (fields is ["Stage", nameof(TextKey.StageDropboxPages), ..])
                    protectedScan = !pending.loop.Status.CanCancelRepair && pending.loop.CancelRepair() == null;
            };
            pending.onAttached = pending.stop.Cancel;
            await pending.Drive();
            Check.Require(protectedScan && await pending.db.Observed.IsDeletedNameAsync(pair.Id,PathNames.Key(FileName),default),
                "A scanned but unsettled first sync exposed Cancel or lost deletion history");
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

    // Count is read when PathScope is built. Enumeration also occurs while settings.json.new is open.
    private sealed class RulesAtRead : IReadOnlyList<IgnoreRule>
    {
        internal Action? Read;
        public int Count { get { Read?.Invoke(); return 1; } }
        public IgnoreRule this[int index] => Hidden;
        public IEnumerator<IgnoreRule> GetEnumerator() { Read?.Invoke(); yield return Hidden; }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
    private static async Task EditSample(bool before, bool restart)
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        var expected = Expected(before ? nameof(VolumeFeed) : LogLine.Requested);
        await using (var f = await Open(pc, cloud, pair)) {
            var rules = new RulesAtRead(); var signaled = false;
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
    private static async Task OpeningEdit()
    {
        using var pc = new PcUser(); var (pair, cloud) = await RepairChecks.Bound(pc);
        var rules = new RulesAtRead(); File.WriteAllText(pc.At("pair/" + FileName), "hidden");
        await using var f = await Open(pc, cloud, pair with { Rules = pair.Rules with { Ignores = rules } });
        rules.Read = () => {
            rules.Read = null;
            f.loop.UpdateRulesAsync(r => r with { Ignores = [] }, default).GetAwaiter().GetResult();
        };
        await f.Complete(Expected());
        Check.Require((await cloud.ReadOneAsync(pair.RemoteRoot + "/" + FileName, default)).Facts != null, "Opening Find overwrote the published scope");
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
        const string reject = "CREATE TRIGGER reject BEFORE UPDATE OF state_json ON pair BEGIN SELECT RAISE(ABORT,'blocked'); END";
        SettingsFileChecks.Raw(f.db, reject);
        try { await f.loop.UpdateRulesAsync(r => r with { Ignores = [Hidden] }, default); throw new InvalidDataException("Rule edit succeeded"); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
        Check.Require(f.Owed == null && f.db.Pairs.Find(pair.Id)!.Rules.Ignores.Count == 0 && await f.loop.SaveRepairAsync(default) == null,
            "A failed transaction published rules or queued work");
        SettingsFileChecks.Raw(f.db, "DROP TRIGGER reject");
        f.loop.RequestRepair(false, nameof(VolumeFeed)); await f.loop.SaveRepairAsync(default);
        SettingsFileChecks.Raw(f.db, reject);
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
