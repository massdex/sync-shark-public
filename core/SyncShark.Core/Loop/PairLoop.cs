using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

// One pair owns observation, wakeups and the ordered turn that records its results.
public sealed partial class PairLoop(PairDef pair, Db db, ILocalObserver volume, ILocalFiles files, Func<(IRemoteReader, IRemoteWriter)> provider,
    EngineSettings settings, ILog log, TimeProvider clock, Func<(bool Eligible, bool? Binding)>? rootState = null,
    Func<bool, CancellationToken, Task>? setBound = null, Action? statusChanged = null, Func<bool>? fixNamesApp = null)
{
    private volatile PairActivitySlot activity = new() { Phase = new(PairActivityKind.Starting) };
    public PairActivityInfo? Activity => PairActivitySnapshot.Read(activity);
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private PairDef current = pair;
    private volatile PathScope scope = new(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType);
    private volatile PairStatus status = new(pair.Id, PairPhase.Observing, 0, 0, null);
    private PairStatus Published { set { if (value != status) { status = value; statusChanged?.Invoke(); } } }
    private sealed record PendingRepair(string Range, bool Requested);
    private PendingRepair? repair;
    private volatile Func<bool>? journalDiskFull;
    private volatile CancellationTokenSource? observationSession;
    private void SetObservationSession(CancellationTokenSource? session)
    {
        if (observationSession == session) return;
        observationSession = session;
        Published = status with { ObservationAttached = session is { IsCancellationRequested: false } };
    }
    public PairStatus Status
    {
        get
        {
            var pending = Volatile.Read(ref repair) != null;
            var snapshot = status;
            var phase = journalDiskFull?.Invoke() == true ? PairPhase.DiskFull : pending && snapshot.Phase == PairPhase.Idle ? PairPhase.Observing : snapshot.Phase;
            var attached = snapshot.ObservationAttached && observationSession is { IsCancellationRequested: false };
            return attached != snapshot.ObservationAttached || phase != snapshot.Phase ? snapshot with { Phase = phase, ObservationAttached = attached } : snapshot;
        }
    }
    private Actor ActorFor((IRemoteReader Reader, IRemoteWriter Writer) account, Action relist) =>
        new(current, () => scope, db.Observed, db.Base, files, account.Reader, account.Writer, settings, log, clock, relist);
#if WINDOWS
    public Task RestoreAsync(CancellationToken ct) => ActorFor(provider(), Signal).RestoreAsync(ct);
    public Task MaterializeAsync(CancellationToken ct, string? under = null) => ActorFor(provider(), Signal).MaterializeAsync(ct, under);
    public Task FetchAsync((long Connection, long Transfer, long RequestKey) request, string path,
        (string Rev, string Hash, long Size)? version, long offset, long length, CancellationToken ct) =>
        ActorFor(provider(), Signal).FetchAsync(request, path, version, offset, length, ct);
    public void Pin(string path, bool pinned) => ActorFor(provider(), Signal).Pin(path, pinned);
#endif
    public Task ForgetLocalCursorAsync(CancellationToken ct) => db.Observed.ForgetLocalCursorAsync(current.Id, ct);
    private void Signal() => wake.Writer.TryWrite(true);
    public void RequestRepair(string? rangeKey = null, bool requested = true)
    {
        // Without a journal two item requests merge to their shared folder; "" stays a whole-pair request (only items with no shared folder reach it).
        PendingRepair? previous; static string Shared(string a, string b) { while (a.Length != 0 && !PathNames.IsSelfOrUnderKey(b, a)) a = PathNames.Parent(a); return a; }
        do { previous = Volatile.Read(ref repair); }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref repair, new(previous == null ? rangeKey ?? "" : volume.WalksEveryStart ? Shared(previous.Range, rangeKey ?? "") : "", requested || previous?.Requested == true), previous), previous));
        Signal();
    }
    /// <summary>A user creates a Dropbox folder before a pair exists; no pair runner is required.</summary>
    public static Task<WriteResult> CreateFolderAsync(IRemoteWriter writer,string path,CancellationToken ct) => Actor.CreateFolderAsync(writer,path,ct);
    // Host reports a containing foreign root as ineligible. setBound(true) ensures registration and connection;
    // setBound(false) disconnects, unregisters and confirms absence. Both can run after a restart.
    private async Task<bool> StartBindingAsync(bool eligible, bool? binding, CancellationToken ct)
    {
        if (binding == true)
        {
            await setBound!(true, ct);
            if (eligible) return true;
#if WINDOWS
            await MaterializeAsync(ct);
#endif
        }
        else if (!eligible) return false;
        await ForgetLocalCursorAsync(ct); // Persist before Windows can change the tree, including a crash before Repair.
        await setBound!(eligible, ct);
        return eligible;
    }
    // Repair selects the cursors for this feed session; attachment, cancellation and detachment must share its retry boundary.
    public async Task RunAsync(CancellationToken ct)
    {
        int failures = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            PairActivitySlot.Current.Value = activity = new(statusChanged) { Phase = new(PairActivityKind.Starting) };
            Task? feed = null; Exception? failure=null;
            try
            {
                if (await OpenSessionAsync(ct) is not var (reader, writer, owned, pc, cloud)) return;
                await AttachAsync(pc!, session, owned, ct);
                var remote = new RemoteFeed.RemoteFeed(current, () => scope, reader, db.Observed);
                feed = remote.RunAsync(cloud!, Signal, session.Token);
                await RunTurnsAsync(reader, writer, remote, feed, () => failures = 0, session, owned, ct);
            }
            catch (OperationCanceledException) when(session.IsCancellationRequested && !ct.IsCancellationRequested) { }
            catch (RemoteReadStoppedException e) when (!ct.IsCancellationRequested)
            {
                await db.Pairs.SetPairErrorAsync(current.Id, e.Cause.ToString(), ct);
                log.Line(LogLine.Of("Failed", nameof(PairLoop), current.RemoteRoot, e.Message, nameof(Outcome.Permanent)));
                return;
            }
            catch (Exception e) when (e is not RemoteReadStoppedException) { ct.ThrowIfCancellationRequested(); SessionFailed(e); failures++; failure=e; } // Stop wins over a failure the session would retry.
            finally
            {
                SetObservationSession(null); journalDiskFull = null; volume.Detach(current.Id); session.Cancel(); EndRename();
                if (feed != null) try { await feed; } catch (Exception) when (session.IsCancellationRequested) { }
            }
            if (failures != 0) await RetrySession(failures,failure,ct);
        }
    }
    // One session's start: binding, cursors and the requested or required Repair. Null when the root is refused.
    private async Task<(IRemoteReader Reader, IRemoteWriter Writer, bool Owned, JournalPosition? Pc, string? Cloud)?> OpenSessionAsync(CancellationToken ct)
    {
        rangeRetry.Clear(); interrupted.Clear(); lock (proven) proven.Clear();
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Observing };
        current = db.Pairs.Find(current.Id) ?? current;
        interrupted.UnionWith(current.Rules.Removals);
        var (eligible, binding) = rootState?.Invoke() ?? (false, (bool?)null);
        if (eligible && binding == false) { await RefuseRoot(ct); return null; }
        bool owned = await StartBindingAsync(eligible, binding, ct);
        var (reader, writer) = provider();
        var pc = await db.Observed.LocalCursorAsync(current.Id, ct);
#if WINDOWS
        if (owned && pc == null) await ActorFor((reader, writer), Signal).RestoreAsync(ct);
#endif
        var cloud = await db.Observed.RemoteCursorAsync(current.Id, ct);
        // Without a journal an item request stays queued until its own Repair has run, so a failed start walk keeps it.
        var request = volume.WalksEveryStart && Volatile.Read(ref repair) is { Range.Length: > 0, Requested: true } kept ? kept : Interlocked.Exchange(ref repair, null);
        var range = request?.Range;
        var first = current.Rules.FirstSyncs.Any(r => r.Path.Length == 0 && !r.Scanned);
        if (pc == null || cloud == null || first || volume.WalksEveryStart) range = "";
        if (range != null)
        {
            // Without a change journal every start walks; Dropbox is listed only for its missing cursor, a first sync or a whole-pair request.
            var listRemote = !volume.WalksEveryStart || cloud == null || first || request is { Range.Length: 0 };
            var result = await RequestedRepair(range,request?.Requested == true,reader,owned,ct,listRemote);
            activity.SetPhase(PairActivityKind.Starting);
            if (range.Length == 0) (pc, cloud) = (result.LocalStart, listRemote ? result.RemoteStart : cloud);
            if (volume.WalksEveryStart && request is { Range.Length: > 0, Requested: true } item) // An automatic recheck is served by the start walk alone.
            { await RequestedRepair(item.Range, true, reader, owned, ct, true); Interlocked.CompareExchange(ref repair, null, item); }
        }
        return (reader, writer, owned, pc, cloud);
    }
    private void SessionFailed(Exception e)
    {
        var full = InsufficientSpaceException.IsDiskFull(e);
        if (full || status.Phase != PairPhase.DiskFull) Published = status with { Phase = full ? PairPhase.DiskFull : PairPhase.Observing };
        if (!full && e is (ListingCursorResetException or FileNotFoundException)) RequestRepair(requested:false); // A vanished listing path is settled by a full Repair, which checks the root first.
        log.Line(LogLine.Of("Wait", nameof(PairLoop), current.LocalRoot, e.Message, nameof(Outcome.Transient)));
    }
    private async Task RefuseRoot(CancellationToken ct) {
        await db.Pairs.SetPairErrorAsync(current.Id, nameof(TextKey.OnlineOnlyForeignRoot), ct);
        log.Line(LogLine.Of("Failed", nameof(PairLoop), current.LocalRoot, Text.Get(TextKey.OnlineOnlyForeignRoot, (TextArg.Path, current.LocalRoot)), nameof(Outcome.Permanent)));
    }
    private Task RetrySession(int failures,Exception? failure,CancellationToken ct) {
        var delay=settings.Backoff.RetryDelay(failures); activity.SetPhase(PairActivityKind.WaitForRetry,due:clock.GetUtcNow()+delay,reason:failure?.Message,path:failure switch {ItemFailedException e=>e.Path,FileNotFoundException e=>e.FileName,_=>null});
        return settings.Backoff.WaitAsync(delay,clock,ct);
    }

    private async Task RunTurnsAsync(IRemoteReader reader, IRemoteWriter writer, RemoteFeed.RemoteFeed remote, Task feed,
        Action onIdle, CancellationTokenSource session, bool owned, CancellationToken ct)
    {
        var sessionToken=session.Token;
        // Keep a fixed observation boundary through retries; a fresh feed signal starts a new one.
        var head = volume.Head();
        while (Volatile.Read(ref repair) == null)
        {
            sessionToken.ThrowIfCancellationRequested();
            if (feed.IsCompleted) await feed;
            // Never decide from a tombstone page while its continuation is still being observed.
            if (!remote.CaughtUp || journalDiskFull?.Invoke() == true)
            {
                activity.SetPhase(PairActivityKind.WaitForObservations,read:Side.Remote);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                await Task.WhenAny(feed, wake.Reader.WaitToReadAsync(wait.Token).AsTask());
                wait.Cancel(); wake.Reader.TryRead(out _); continue;
            }
            var now = clock.GetUtcNow();
            var caught = volume.CaughtUp(current.Id, head);
            var (batch, nextDueMs) = DueBatch.Read(db, current.Id, now.ToUnixTimeMilliseconds(), writer.UploadBatchMaximum, ct);
            current = batch.Pair; scope = batch.Scope;
            if (await RunRemoval(ActorFor((reader, writer), session.Cancel), sessionToken) || await RunRename(ActorFor((reader, writer), session.Cancel), sessionToken)) continue;
            var (ranRanges, rangeDueMs) = await ObserveRanges(reader, owned, session);
            if (ranRanges) continue;
            if (batch.Rows.Count != 0)
            {
                var acting = status with { Phase = PairPhase.Acting, Dirty = batch.Rows.Count };
                if (status.Phase != PairPhase.DiskFull) Published = acting;
                var (refreshHead, held) = await Turn(ActorFor((reader, writer), session.Cancel), batch, reader, remote, caught, owned, now, sessionToken);
                Published = acting;
                if (held) { activity.SetPhase(PairActivityKind.WaitForObservations,read:caught?Side.Remote:Side.Local); using var wait = CancellationTokenSource.CreateLinkedTokenSource(sessionToken); await Task.WhenAny(volume.ReachedAsync(current.Id, head), feed, wake.Reader.WaitToReadAsync(wait.Token).AsTask()); wait.Cancel(); wake.Reader.TryRead(out _); } // Wait for the feed to arrive, not for a timer.
                if (refreshHead) head = volume.Head(); // A replacement or moved subtree can look absent until its journal page completes.
                continue;
            }
            if (await SettleRanges(ct)) continue;
            if (await Idle(rangeDueMs is long r && (nextDueMs is not long d || r < d) ? r : nextDueMs,feed,onIdle,sessionToken,ct)) head=volume.Head();
        }
    }
    private async Task<bool> Idle(long? due,Task feed,Action onIdle,CancellationToken sessionToken,CancellationToken ct)
    {
        var retry = due is long msDue && msDue != long.MaxValue ? DateTimeOffset.FromUnixTimeMilliseconds(msDue) : (DateTimeOffset?)null;
        activity.SetPhase(retry != null ? PairActivityKind.WaitForRetry : PairActivityKind.Idle,due:retry);
        onIdle(); Published = status with { Phase = PairPhase.Idle, Dirty = 0 };
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var signal = wake.Reader.WaitToReadAsync(idle.Token).AsTask();
        if (due is long ms && ms != long.MaxValue)
            await Task.WhenAny(signal, feed, settings.Backoff.WaitAsync(DateTimeOffset.FromUnixTimeMilliseconds(ms) - clock.GetUtcNow(), clock, idle.Token));
        else await Task.WhenAny(signal, feed);
        idle.Cancel();
        return wake.Reader.TryRead(out _) || due == null || due == long.MaxValue;
    }
    private static bool Unread(ItemRow r) => r.Local?.Size == -1 || r.Remote?.Size < 0;
    private static async Task PlanMoves(Actor actor, PathScope scope, IReadOnlyList<MoveMatch> moves, Dictionary<string,ItemRow> rows, List<Step> steps, Dictionary<string,string> notes, CancellationToken ct)
    {
        bool Outside(ItemRow r) => scope.Excludes(r.Path, r.Path, r.Local?.IsFolder ?? r.Remote?.IsFolder ?? false);
        foreach (var group in moves.GroupBy(m => m.From.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            bool twice = group.Select(m => m.MovedOn).Distinct().Count() > 1;
            var ordered = group.OrderBy(m => m.To.Key, StringComparer.Ordinal).ToArray();
            foreach (var m in ordered)
            {
                using var planning=PairActivitySlot.Current.Value?.At(PairActivityKind.Compare,m.From.Path);
                if (!rows.ContainsKey(m.To.Key) || Outside(m.From) || Unread(m.From) || Unread(m.To)) continue;
                var (move, note) = Decider.ForMove(m.From, m.To, m.MovedOn, twice);
                // Dropbox and Windows move a folder with its current contents, so one folder move is mirrored only while the other side's subtree is unchanged.
                if (move != null && m.From.Base?.IsFolder == true)
                {
                    var whole = await actor.MovesWhole(m.From,m.To, m.MovedOn == Side.Local ? Side.Remote : Side.Local, ct);
                    if (whole == null) { rows.Remove(m.From.Key); rows.Remove(m.To.Key); }
                    if (whole != true) continue;
                }
                if (move != null)
                {
                    steps.Add(move);
                    // The move carries the subtree; its rows are decided again once the move is recorded.
                    foreach (var k in rows.Keys.Where(k => PathNames.IsSelfOrUnderKey(k, m.From.Key) || PathNames.IsSelfOrUnderKey(k, m.To.Key)).ToList()) rows.Remove(k);
                }
                else if (note != null && (!twice || m == ordered[0] && ordered[0].To.Key != ordered[^1].To.Key))
                    notes[m.To.Key] = note;
            }
        }
    }
    private async ValueTask<(bool Online, bool ReadAncestor)> Residency(ItemRow row, bool owned, PairRules rules, CancellationToken ct)
    {
        if (!owned) return (false, false);
        if (row.Local is { IsFolder: false } file)
            return (LocalFacts.IsOnlineOnlyAttributes(file.Cloud) ? !file.Cloud.HasFlag(LocalFacts.Pinned) : file.Cloud.HasFlag(LocalFacts.Unpinned), false);
        if (row.Local != null || row.Remote is not { IsFolder: false }) return (false, false);
        if (rules.NewFilesOnlineOnly) return (true, false);
        return (await db.Observed.PinnedAncestorAsync(current.Id, row.Key, ct) == true, true);
    }
    private static void PlanUnread(ItemRow row, List<Step> steps, ref string? recheck)
    {
        var reason = row.Local?.Size != -1 ? nameof(TextKey.FailRemoteUnreadable)
            : LocalFacts.IsSkipped(row.LastError) ? row.LastError : nameof(TextKey.FailLocalUnreadable);
        if (reason == nameof(TextKey.FailLocalUnreadable) && row.Tries > 0)
        {
            if (recheck != null) return; // Leave other due ranges for the next turn instead of promoting them to a full Repair.
            recheck = row.Key;
        }
        steps.Add(new(Op.Fail, row, Note: reason));
    }
    private async Task<(bool,bool)> Turn(Actor actor, DueBatch batch, IRemoteReader reader, RemoteFeed.RemoteFeed remote, bool caught, bool owned, DateTimeOffset now, CancellationToken ct)
    {
        activity.SetPhase(PairActivityKind.Compare,batch.Rows.Count);
        var rows = batch.Rows.ToDictionary(r => r.Key); var notes = new Dictionary<string,string>();
        var steps = new List<Step>();
        await PlanMoves(actor, batch.Scope, batch.Moves, rows, steps, notes, ct);
        var inputs = new Dictionary<string,DecideInput>();
        int ancestorReads = 0; string? recheck = null;
        foreach (var r in rows.Values)
        {
            using var planning=activity.At(PairActivityKind.Compare,r.Path);
            if (r.Remote?.Size == RemoteFacts.NonDownloadable) { steps.Add(new(Op.ExportOnly, r)); continue; }
            var range = batch.Scope.Range(r.Key);
            if (range is { Scanned: false }) continue; // Held until its range is scanned.
            if (Unread(r)) { PlanUnread(r, steps, ref recheck); continue; }
            var deleted = range is { OneSide: OneSidePolicy.RespectDeletes } && (range.Path.Length == 0 || range.Since != null) &&
                r.Base == null && r.Local != null && r.Remote == null && await db.Observed.IsDeletedNameAsync(current.Id, r.Key, ct);
            var (wantOnline, readAncestor) = await Residency(r, owned, batch.Pair.Rules, ct);
            if (readAncestor) ancestorReads++;
            var input = new DecideInput(r, range, now, null, deleted, null, reader.Clock, settings.CaseRenameSuffix, wantOnline);
            inputs.Add(r.Key, input); steps.Add(Decider.For(input));
        }
        if (ancestorReads != 0) log.Line(LogLine.Of("Stage", nameof(IObservedStore.PinnedAncestorAsync), "", ancestorReads.ToString(System.Globalization.CultureInfo.InvariantCulture), LogLine.EndedOutcome));
        var needs = steps.Where(s => s.Op is Op.NeedHash or Op.NeedDeletion).ToArray();
        if (needs.Length != 0)
        {
            steps.RemoveAll(s => s.Op is Op.NeedHash or Op.NeedDeletion);
            var ready = await actor.PrepareAsync(needs, ct);
            foreach (var p in ready) { using var planning=activity.At(PairActivityKind.Compare,p.Row.Path); steps.Add(Decider.For(inputs[p.Row.Key] with {LocalHash = p.LocalHash, Deletion = p.Deletion})); }
        }
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Note == null && notes.TryGetValue(steps[i].Row.Key, out var note)) steps[i] = steps[i] with {Note = note};
        lock(activity) activity.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Count,ProcessedChanges:0);
        var named = new System.Collections.Concurrent.ConcurrentQueue<ItemRow>(); var held=await actor.RunAsync(steps, remote.CaughtUp && caught, ct, ownedRoot: owned, named: named); await FixNames(actor, named, ct);
        if (recheck != null) RequestRepair(recheck, requested:false);
        return (steps.Any(s => s.Op == Op.Download && s.Row.Local != null ||
            !held && s.Op == Op.MoveLocal && s.Row.Base?.IsFolder == true),held);
    }
}
