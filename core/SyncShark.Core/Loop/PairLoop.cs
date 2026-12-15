using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

/// <summary>One pair's loop: it owns observation, wakeups and the ordered turn that records its results.</summary>
public sealed partial class PairLoop(PairDef pair, Db db, ILocalObserver volume, ILocalFiles files, Func<CancellationToken,(IRemoteReader, IRemoteWriter)> provider,
    EngineSettings settings, ILog log, TimeProvider clock, Func<(bool Eligible, bool? Binding)>? rootState = null,
    Func<bool, CancellationToken, Task>? setBound = null, Action? statusChanged = null, Func<bool>? fixNamesApp = null)
{
    /// <summary>Signals a change to the visible operation without invalidating full pair status.</summary>
    public Action? ActivityChanged { private get; init; }
    private volatile PairActivitySlot activity = new() { Phase = new(PairActivityKind.Starting) };
    public PairActivityInfo? Activity => activity.Read();
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private PairDef current = pair;
    private PathScope scope = new(pair);
    private volatile PairStatus status = new(pair.Id, PairPhase.Observing, 0, 0, null);
    private PairStatus Published { set { if (value != status) { status = value; statusChanged?.Invoke(); } } }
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
        new(current, () => Volatile.Read(ref scope), db.Observed, db.Base, files, account.Reader, account.Writer, settings, log, clock, relist);
#if WINDOWS
    public Task RestoreAsync(CancellationToken ct) => ActorFor(provider(ct), Signal).RestoreAsync(ct);
    public Task MaterializeAsync(CancellationToken ct, string? under = null) => ActorFor(provider(ct), Signal).MaterializeAsync(ct, under);
    public Task FetchAsync((long Connection, long Transfer, long RequestKey) request, string path,
        (string Rev, string Hash, long Size)? version, long offset, long length, CancellationToken ct) =>
        ActorFor(provider(ct), Signal).FetchAsync(request, path, version, offset, length, ct);
    public void Pin(string path, bool pinned) => Actor.Pin(current, Volatile.Read(ref scope), path, pinned);
#endif
    public Task ForgetLocalCursorAsync(CancellationToken ct) => db.Observed.ForgetLocalCursorAsync(current.Id, ct);
    /// <summary>Wakes the loop to take its due rows now, as a Retry needs; it starts no Repair.</summary>
    public void Signal() => wake.Writer.TryWrite(true);
    /// <summary>Binds account actions to the connected provider without starting a pair.</summary>
    public static AccountActions AccountFiles(IRemoteReader reader,IRemoteWriter writer,IAccountFiles? files)=>new(reader,writer,files);
    /// <summary>Creates one remote folder using the pair's existing writer.</summary>
    public static Task<WriteResult> CreateFolderAsync(IRemoteWriter writer,string path,CancellationToken ct) => Actor.CreateFolderAsync(writer,path,ct);
    // Host reports a containing foreign root as ineligible. setBound(true) ensures registration and connection;
    // setBound(false) disconnects, unregisters and confirms absence. Both can run after a restart.
    private async ValueTask<bool?> StartBindingAsync(CancellationToken ct)
    {
#if WINDOWS
        try { files.RootIdentity(current.LocalRoot); }
        catch (ItemFailedException e) when(e.Cause==TextKey.DriveImagesInsidePair) { await RefuseRoot(ct,e.Cause); return null; }
#else
        // Legacy Android pairs could only be created on primary storage. FUSE renumbers its device on remount.
        if (OperatingSystem.IsAndroid() && current.Roots is { } saved)
        {
            var (serial, inode, _) = files.RootIdentity(current.LocalRoot);
            var legacy = saved.VolumeSerial >= 0;
            if (serial != RootIds.AndroidPrimary || !legacy && saved.VolumeSerial != serial || inode != saved.LocalRootFileId)
            {
                await RefuseRoot(ct, TextKey.FailRootChanged);
                return null;
            }
            if (legacy) current = await db.MigratePrimaryAsync(current, ct);
        }
#endif
        var (eligible, binding) = rootState?.Invoke() ?? (false, (bool?)null);
        if (eligible && binding == false) { await RefuseRoot(ct); return null; }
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
        int failures = 0; Exception? failure = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            PairActivitySlot.Current.Value = activity = new(ActivityChanged);
            activity.SetPhase(PairActivityKind.Starting);
            Task? feed = null;
            try
            {
                if (await OpenSessionAsync(failure, ct) is not var (reader, writer, owned, pc, cloud)) return;
                failure = null;
                await AttachAsync(pc!, session, owned, ct);
                if (OperatingSystem.IsAndroid() && current.LastError == nameof(TextKey.LocalRootMissing))
                    await UpdateRootNotice(null, session.Token);
                var remote = new RemoteFeed.RemoteFeed(current, () => Volatile.Read(ref scope), reader, db.Observed);
                feed = remote.RunAsync(cloud!, Signal, session.Token);
                await RunTurnsAsync(reader, writer, remote, feed, () => failures = 0, session, owned, ct);
            }
            catch (OperationCanceledException) when(session.IsCancellationRequested && !ct.IsCancellationRequested) { }
            catch (Exception e) when (LocalErrors.RootStop(e) is {} reason) { observationLost = reason.ToString(); }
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
            if (observationLost is nameof(TextKey.FailRootChanged) or nameof(TextKey.LocalRootMissing))
            {
                var reason = Interlocked.Exchange(ref observationLost, null);
                if (reason == nameof(TextKey.FailRootChanged)) { await RefuseRoot(ct, TextKey.FailRootChanged); return; }
                await UpdateRootNotice(reason, ct);
                failures++;
            }
            if (observationLost == nameof(TextKey.FailDriveRestored)) { await RefuseRoot(ct, TextKey.FailDriveRestored); return; }
            await RetrySession(ref failures, failure, ct);
            failure = feed?.Exception?.InnerException;
        }
    }
    // One session's start: binding, cursors and the requested or required Repair. Null when the root is refused.
    private async Task<(IRemoteReader Reader, IRemoteWriter Writer, bool Owned, JournalPosition? Pc, string? Cloud)?> OpenSessionAsync(Exception? feedFailure, CancellationToken ct)
    {
        rangeRetry.Clear(); interrupted.Clear(); lock (proven) proven.Clear();
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Observing };
        var opening = Volatile.Read(ref scope);
        current = db.Pairs.Find(current.Id) ?? current;
        Interlocked.CompareExchange(ref scope, new(current), opening);
        interrupted.UnionWith(current.Rules.Removals);
        if (await StartBindingAsync(ct) is not bool owned) return null;
        var (reader, writer) = provider(ct);
        // A missing feed path can mean a lost root, not a lost cursor.
        if (feedFailure is FileNotFoundException) await Repair.VerifyRemoteRootAsync(current, reader, ct);
        AttachTrace();
        var pc = await db.Observed.LocalCursorAsync(current.Id, ct);
#if WINDOWS
        if (owned && pc == null) await ActorFor((reader, writer), Signal).RestoreAsync(ct);
#endif
        var cloud = await db.Observed.RemoteCursorAsync(current.Id, ct);
        var request = Volatile.Read(ref repair) == null ? null :
            await SaveRepairAsync(ct, take: saved => Interlocked.CompareExchange(ref repair, null, saved));
        var first = current.Rules.FirstSyncs.Any(r => r.Path.Length == 0 && !r.Scanned);
        if (pc == null || cloud == null || first || volume.WalksEveryStart || request != null)
        {
            // A missing journal position alone needs only a walk. Placeholder recovery and unfinished first sync need both inventories.
            var listRemote = cloud == null || first || request != null ||
                !volume.WalksEveryStart && (owned || feedFailure != null || !current.FirstSyncDone);
            var result = await RequestedRepair(request,StartCause(pc,cloud,first,request),reader,owned,ct,listRemote);
            if (request != null) await SaveRepairAsync(ct, clear: true);
            activity.SetPhase(PairActivityKind.Starting);
            (pc, cloud) = (result.LocalStart, listRemote ? result.RemoteStart : cloud);
        }
        return (reader, writer, owned, pc, cloud);
    }
    private void SessionFailed(Exception e)
    {
        var full = InsufficientSpaceException.IsDiskFull(e);
        if (full || status.Phase != PairPhase.DiskFull) Published = status with { Phase = full ? PairPhase.DiskFull : PairPhase.Observing };
        if (!full && e is ListingCursorResetException) RequestRepair(requested:false, reason:e.GetType().Name); // A reset cursor lost continuity.
        log.Line(LogLine.Of("Wait", nameof(PairLoop), current.LocalRoot, e.Message, nameof(Outcome.Transient)));
    }
    private async Task RefuseRoot(CancellationToken ct,TextKey reason=TextKey.OnlineOnlyForeignRoot) {
        if (reason == TextKey.FailRootChanged) await UpdateRootNotice(reason.ToString(), ct);
        else await db.Pairs.SetPairErrorAsync(current.Id, reason.ToString(), ct);
        log.Line(LogLine.Of("Failed", nameof(PairLoop), current.LocalRoot, Text.Get(reason, (TextArg.Path, current.LocalRoot)), nameof(Outcome.Permanent)));
    }
    private async Task UpdateRootNotice(string? error, CancellationToken ct)
    {
        if (!OperatingSystem.IsAndroid()) await db.Pairs.SetPairErrorAsync(current.Id, error, ct);
        else if (current.LastError is null or nameof(TextKey.LocalRootMissing) &&
            await db.Pairs.TrySetPairErrorAsync(current.Id, current.LastError, error, ct))
        {
            current = current with { LastError = error };
            statusChanged?.Invoke();
        }
    }
    private Task RetrySession(ref int failures, Exception? failure, CancellationToken ct)
    {
        if (!volume.WalksEveryStart && Interlocked.Exchange(ref observationLost, null) is { } reason)
        {
            failure = new IOException(reason);
            SessionFailed(failure);
            failures++;
        }
        if (failures == 0) return Task.CompletedTask;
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
            if (remote.CompletedCursor is not { } cursor || journalDiskFull?.Invoke() == true)
            {
                activity.SetPhase(PairActivityKind.WaitForObservations,read:Side.Remote);
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                await Task.WhenAny(feed, wake.Reader.WaitToReadAsync(wait.Token).AsTask());
                wait.Cancel(); wake.Reader.TryRead(out _); continue;
            }
            var now = clock.GetUtcNow();
            var caught = volume.CaughtUp(current.Id, head);
            var (batch, nextDueMs) = DueBatch.Read(db, current.Id, now.ToUnixTimeMilliseconds(), writer.UploadBatchMaximum, ct);
            current = batch.Pair; Volatile.Write(ref scope, batch.Scope);
            // The feed can commit a tombstone page during the snapshot and finish its rename before we return.
            if (cursor != remote.CompletedCursor || await RunRemoval(ActorFor((reader, writer), session.Cancel), sessionToken) || await RunRename(ActorFor((reader, writer), session.Cancel), sessionToken)) continue;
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
    // An unread item keeps its one notice and waits for its next change, exactly like a locked file; it never starts a Repair.
    private static Step PlanUnread(ItemRow row) => new(Op.Fail, row, Note: row.Local?.Size != -1 ? nameof(TextKey.FailRemoteUnreadable)
        : LocalFacts.IsSkipped(row.LastError) ? row.LastError : nameof(TextKey.FailLocalUnreadable));
    private async Task<(bool,bool)> Turn(Actor actor, DueBatch batch, IRemoteReader reader, RemoteFeed.RemoteFeed remote, bool caught, bool owned, DateTimeOffset now, CancellationToken ct)
    {
        activity.SetPhase(PairActivityKind.Compare,batch.Rows.Count);
        var rows = batch.Rows.ToDictionary(r => r.Key); var notes = new Dictionary<string,string>();
        var steps = new List<Step>();
        BeginDecisionTrace(batch);
        await PlanMoves(actor, batch.Scope, batch.Moves, rows, steps, notes, ct);
        var inputs = new Dictionary<string,DecideInput>();
        int ancestorReads = 0;
        foreach (var r in rows.Values)
        {
            using var planning=activity.At(PairActivityKind.Compare,r.Path);
            if (r.Remote?.Size == RemoteFacts.NonDownloadable) { steps.Add(new(Op.ExportOnly, r)); continue; }
            var range = batch.Scope.Range(r.Key);
            if (range is { Scanned: false }) continue; // Held until its range is scanned.
            if (Unread(r)) { steps.Add(PlanUnread(r)); continue; }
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
            foreach (var p in await actor.PrepareAsync(needs, ct)) { using var planning=activity.At(PairActivityKind.Compare,p.Row.Path); steps.Add(Decider.For(inputs[p.Row.Key] with {LocalHash = p.LocalHash, Deletion = p.Deletion})); }
        }
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Note == null && notes.TryGetValue(steps[i].Row.Key, out var note)) steps[i] = steps[i] with {Note = note};
        EndDecisionTrace(steps);
        lock(activity) activity.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Count,ProcessedChanges:0);
        var named = new System.Collections.Concurrent.ConcurrentQueue<ItemRow>(); var held=await actor.RunAsync(steps, remote.CaughtUp && caught, ct, ownedRoot: owned, named: named); await FixNames(actor, named, ct);
        return (steps.Any(s => s.Op == Op.Download && s.Row.Local != null ||
            !held && s.Op == Op.MoveLocal && s.Row.Base?.IsFolder == true),held);
    }
}
