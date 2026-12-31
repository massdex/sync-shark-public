using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

/// <summary>Owns one pair's observation sessions, wakeups and ordered turns.</summary>
public sealed partial class PairLoop(PairDef pair, Db db, ILocalObserver volume, ILocalFiles files, Func<CancellationToken,ValueTask<(IRemoteReader, IRemoteWriter)>> provider,
    EngineSettings settings, ILog log, TimeProvider clock, Func<(bool Eligible, bool? Binding)>? rootState = null,
    Func<bool, CancellationToken, Task>? setBound = null, Action? statusChanged = null, Func<bool>? fixNamesApp = null, ILog? appLog = null)
{
    /// <summary>Signals a change to the visible operation without invalidating full pair status.</summary>
    public Action? ActivityChanged { private get; init; }
    /// <summary>The change reader of the drive the pair's folder is on now, asked once a session has opened the folder.</summary>
    public Func<ILocalObserver>? Observer { private get; init; }
    /// <summary>The loop this pair had before a pause: the start of a first sync or a Repair goes on with its copying.</summary>
    public PairLoop? Before { init => activity.Attempt = value?.activity.Attempt; }
    /// <summary>Executing files in this pair's current session.</summary>
    public PairActivitySlot.WorkingFile[] Files => activity.Files;
    private volatile PairActivitySlot activity = new() { Phase = new(PairActivityKind.Starting) };
    private (Task Work, CancellationTokenSource? Stop) counting = (Task.CompletedTask, null);
    private volatile Func<Task<bool>>? cancelRepair; // Set and claimed under the lock of the session's activity slot.
    public PairActivityInfo? Activity => activity.Read();
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private PairDef current = pair;
    private PathScope scope = new(pair);
    private volatile PairStatus status = new(pair.Id, PairPhase.Observing, null);
    private PairStatus Published { set { if (value != status) { status = value; statusChanged?.Invoke(); } } }
    private volatile Func<bool>? journalDiskFull;
    private volatile CancellationTokenSource? observationSession;
    private readonly RetryWait retries = new();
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
            var cancel = cancelRepair != null;
            return cancel || attached != snapshot.ObservationAttached || phase != snapshot.Phase
                ? snapshot with { Phase = phase, ObservationAttached = attached, CanCancelRepair = cancel } : snapshot;
        }
    }
    private Actor ActorFor((IRemoteReader Reader, IRemoteWriter Writer) account, Action relist, Action<Exception>? activityFailed = null) =>
        new(current, () => Volatile.Read(ref scope), db.Observed, db.Base, files, account.Reader, account.Writer, settings, log, clock, relist, appLog,
            () => new(db.Pairs.Find(current.Id) ?? throw new ChangedUnderneathException(current.LocalRoot)), activityFailed, storing);
#if WINDOWS
    public async Task RestoreAsync(CancellationToken ct) => await ActorFor(await provider(ct), Signal).RestoreAsync(ct);
    /// <summary>Downloads every online-only file of the pair's folder; without <paramref name="download"/> it only counts them and their size.</summary>
    public async Task<(long Files, long Bytes)> MaterializeAsync(CancellationToken ct, bool download = true) =>
        download ? await ActorFor(await provider(ct), Signal).MaterializeAsync(ct) : await Actor.MaterializeAsync(current, ct, false, appLog);
    public async Task FetchAsync((long Connection, long Transfer, long RequestKey) request, string path,
        (string Rev, string Hash, long Size)? version, long offset, long length, CancellationToken ct) =>
        await ActorFor(await provider(ct), Signal).FetchAsync(request, path, version, offset, length, ct);
    /// <summary>Whether Windows may move the file, after the download of an online-only one that leaves sync. The caller releases it once it has answered.
    /// Filled is null when no download ran, and otherwise says whether the contents arrived.</summary>
    public (bool Allowed, bool? Filled, IDisposable? Held, Exception? Error) LeaveSync(string from, string to, long fileId, CancellationToken ct)
    {
        var connected = current;
        return Actor.LeaveSync(connected, from, fileId, () =>
        {
            // The rules as they are saved: a paused loop has not read the last change.
            if (db.Pairs.Find(connected.Id) is not {} saved || !saved.SameEndpoints(connected)) throw new ChangedUnderneathException(from);
            var rules = new PathScope(saved);
            return !rules.Excludes(from, null, false) && rules.ExcludesOutsideBin(to, false) &&
                !StageNames.IsStage(PathNames.Name(from)) && !StageNames.IsStage(PathNames.Name(to));
        }, ct);
    }
    public void Pin(string path, bool pinned) => ExplorerMarks.Pin(current, Volatile.Read(ref scope), path, pinned);
#endif
    public Task ForgetLocalCursorAsync(CancellationToken ct) => db.Observed.ForgetLocalCursorAsync(current.Id, ct);
    /// <summary>Wakes the loop to take its due rows now. It asks for no scan; <see cref="Retry"/> does.</summary>
    public void Signal() => wake.Writer.TryWrite(true);
    /// <summary>Gives a file back this device's version that its notice names, while it is still the synced file; false when that version has left the bin.</summary>
    public static Task<bool> UseKeptAsync(PairDef pair, ItemRow row, string entry, ILocalFiles files, Db db, CancellationToken ct) =>
        row is { Local: {} local, Remote: {} remote, Base: { IsFolder: false } saved } && Decider.LocalChanged(local, saved, null) == false && !Decider.RemoteChanged(remote, saved)
            ? Actor.UseKeptAsync(pair, row, entry, files, db.Base, ct) : throw new ChangedUnderneathException(row.Path);
    private void VerifyLocalRoot()
    {
        try
        {
            var (serial, file, _) = files.RootIdentity(current.LocalRoot);
            if (current.Roots is {} saved && (serial, file) != (saved.VolumeSerial, saved.LocalRootFileId))
                throw LocalErrors.RootFailure(current.LocalRoot, TextKey.FailRootChanged);
        }
        catch (Exception e) when (LocalErrors.RootReadCause(e) == TextKey.LocalRootMissing)
        {
            throw LocalErrors.RootFailure(current.LocalRoot, TextKey.LocalRootMissing, e);
        }
    }
    // Host reports a containing foreign root as ineligible. setBound(true) ensures registration and connection;
    // setBound(false) disconnects, unregisters and confirms absence. Both can run after a restart.
    private async ValueTask<bool?> StartBindingAsync(CancellationToken ct)
    {
#if WINDOWS
        try { VerifyLocalRoot(); }
        catch (ItemFailedException e) when(e.Cause==TextKey.DriveImagesInsidePair) { await RefuseRoot(ct,e.Cause); return null; }
        catch (Exception e) when (LocalErrors.RootStop(e) == null && LocalErrors.RootReadCause(e) is {} cause)
        {
            if (current.LastError is var shown && shown != cause.ToString() && (shown == null || IsLocalRead(shown)))
                await ReplaceRootNotice(shown, cause.ToString(), ct);
            throw; // The session is tried again, as after any failure.
        }
#else
        // Legacy Android pairs could only be created on primary storage. FUSE renumbers its device on remount.
        if (OperatingSystem.IsAndroid() && current.Roots is { } saved)
        {
            var (serial, inode, _) = files.RootIdentity(current.LocalRoot);
            var legacy = saved.VolumeSerial >= 0;
            if (serial != RootIds.AndroidPrimary || !legacy && saved.VolumeSerial != serial || inode != saved.LocalRootFileId)
                throw LocalErrors.RootFailure(current.LocalRoot, TextKey.FailRootChanged);
            if (legacy) current = await db.MigratePrimaryAsync(current, ct);
        }
#endif
        var (eligible, binding) = rootState?.Invoke() ?? (false, (bool?)null);
        if (eligible && binding == false) { await RefuseRoot(ct); LogBinding(eligible, binding); return null; }
        if (binding == true)
        {
            await setBound!(true, ct);
            if (eligible) return LogBinding(eligible, binding);
#if WINDOWS
            await MaterializeAsync(ct);
#endif
        }
        else if (!eligible) return LogBinding(eligible, binding);
        await ForgetLocalCursorAsync(ct); // Persist before Windows can change the tree, including a crash before Repair.
        await setBound!(eligible, ct);
        return LogBinding(eligible, binding);
    }
    // One line for each opened session on Windows: what it had registered, and what was done, in the words of the registration's own lines. It names no folder.
    private bool LogBinding(bool eligible, bool? binding)
    {
#if WINDOWS
        const string found = "found", missing = "missing", foreign = "foreign", connected = "Connect", registered = "Register", unregistered = "Unregister", unused = "Unused";
        log.Result(nameof(StartBindingAsync), (eligible, binding) switch {
            (true, false) => nameof(RefuseRoot), (true, true) => connected, (true, null) => registered, (false, true) => unregistered, _ => unused },
            detail: binding switch { true => found, false => foreign, null => missing });
#endif
        return eligible;
    }
    // Repair selects the cursors for this feed session; attachment, cancellation and detachment must share its retry boundary.
    public async Task RunAsync(CancellationToken ct)
    {
        Exception? failure = null;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cancelRepair = null;
            PairActivitySlot.Current.Value = activity = new(ActivityChanged, activity.Attempt);
            activity.SetPhase(PairActivityKind.Starting);
            Task? feed = null;
            try
            {
                if (await OpenSessionAsync(failure, session, ct) is not var (reader, writer, owned, pc, cloud)) return;
                failure = null;
                observationLost = null;
                await AttachAsync(pc!, session, owned, ct);
                if (current.LastError != null)
                    await ClearAttachedRootNotice(owned, session.Token);
                var remote = new RemoteFeed.RemoteFeed(current, reader, db.Observed, storing);
                feed = remote.RunAsync(cloud!, Signal, session.Token);
                await RunTurnsAsync(reader, writer, remote, feed, session, owned, ct, error => {
                    // Stop the next operation, not the recording of replies already received.
                    if (Interlocked.CompareExchange(ref failure, ActivityFailure(error), null) == null) session.Cancel();
                });
                if (failure != null) throw failure;
            }
            catch (OperationCanceledException) when(session.IsCancellationRequested && !ct.IsCancellationRequested && (feed == null || failure == null)) { }
            catch (Exception e) when (LocalErrors.RootStop(e) is {} reason) { observationLost = (reason.ToString(), null); }
            catch (RemoteReadStoppedException e)
            {
                ct.ThrowIfCancellationRequested();
                await db.Pairs.SetPairErrorAsync(current.Id, e.Cause.ToString(), ct);
                log.Line(LogLine.Of("Failed", nameof(TextKey.ReadDropboxFailed), current.RemoteRoot, "", nameof(Outcome.Permanent), e));
                return;
            }
            catch (Exception e) {
                ct.ThrowIfCancellationRequested();
                if (feed == null || failure == null) failure = e;
                SessionFailed(failure); retries.Failed();
            }
            finally
            {
                SetObservationSession(null); journalDiskFull = null; volume.Detach(current.Id); session.Cancel(); EndRename();
                await counting.Work;
                counting.Stop?.Dispose();
                counting = (Task.CompletedTask, null);
                if (feed != null) try { await feed; } catch (Exception) when (session.IsCancellationRequested) { }
            }
            (var ended, failure) = await FinishSessionAsync(failure, feed, ct);
            if (ended) return;
        }
    }
    private async Task<(bool Ended, Exception? Failure)> FinishSessionAsync(Exception? failure, Task? feed, CancellationToken ct)
    {
        var reason = observationLost?.Reason;
        // A remote or legacy FailRootChanged must never be cleared by a local identity check.
        var notice = reason == nameof(TextKey.FailRootChanged) ? nameof(TextKey.RootLocalIdentityChanged) : reason;
        if (IsLocalRead(notice))
        {
            observationLost = null;
            try { if (await UpdateRootNotice(notice, ct)) Published = status with { Phase = PairPhase.Observing }; }
            catch (Exception unsaved) when (!ct.IsCancellationRequested) { SessionFailed(unsaved); }
            SessionFailed(new ItemFailedException(current.LocalRoot, Enum.Parse<TextKey>(notice!), null)); // Log every stop, whichever notice the guard keeps.
            retries.Failed();
        }
        if (reason == nameof(TextKey.FailDriveRestored))
        {
            observationLost = null;
            while (true)
                try { await RefuseRoot(ct, TextKey.FailDriveRestored); break; }
                catch (Exception unsaved) when (!ct.IsCancellationRequested) { SessionFailed(unsaved); retries.Failed(); await RetrySession(unsaved, ct); }
            return (true, null);
        }
        if (failure is ListingCursorResetException)
            try { await SaveRepairAsync(ct); }
            catch (Exception unsaved) when (!ct.IsCancellationRequested) { SessionFailed(unsaved); }
        await RetrySession(failure, ct);
        return (false, feed?.Exception?.InnerException);
    }
    // One session's start: binding, cursors and the requested or required Repair. Null when the root is refused.
    private async Task<(IRemoteReader Reader, IRemoteWriter Writer, bool Owned, JournalPosition? Pc, string? Cloud)?> OpenSessionAsync(Exception? feedFailure, CancellationTokenSource session, CancellationToken ct)
    {
        interrupted.Clear(); lock (proven) proven.Clear();
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Observing };
        var opening = Volatile.Read(ref scope);
        current = db.Pairs.Find(current.Id) ?? current;
        Interlocked.CompareExchange(ref scope, new(current), opening);
        interrupted.UnionWith(current.Rules.Removals);
        if (await StartBindingAsync(ct) is not bool owned) return null;
        volume = Observer?.Invoke() ?? volume;
        CheckActivity();
        var (reader, writer) = await provider(ct);
        // The start of the pair, not of a later session: a folder whose scan was skipped is scanned again, as after a Retry.
        if (verified == null)
            foreach (var range in current.Rules.FirstSyncs.Where(r => !r.Scanned && UnreadRow(r) != null)) await db.Pairs.RetryAsync(current.Id, range.Path, ct);
        // Once for each connection: the account can have moved while nothing was listening, and the same path can then name another folder.
        // A missing feed path or a gap in the Windows journal can also hide a change of root.
        if (verified != reader || feedFailure is FileNotFoundException || !volume.WalksEveryStart && observationLost != null) await VerifyRootAsync(reader, ct);
        var pc = await db.Observed.LocalCursorAsync(current.Id, ct);
#if WINDOWS
        if (owned && pc == null) await ActorFor((reader, writer), Signal).RestoreAsync(ct);
#endif
        var cloud = await db.Observed.RemoteCursorAsync(current.Id, ct);
        var request = Volatile.Read(ref repair) == null ? null :
            await SaveRepairAsync(ct, take: saved => Interlocked.CompareExchange(ref repair, null, saved));
        var first = current.Rules.FirstSyncs.Any(r => r.Path.Length == 0 && !r.Scanned);
        var needsList = cloud == null || first || pc == null && !volume.WalksEveryStart && (owned || !current.FirstSyncDone);
        var listRemote = needsList || request != null;
        if (listRemote || pc == null || volume.WalksEveryStart || observationLost != null)
        {
            // A user request cannot cancel the walk needed to recover a lost journal.
            var cancellable = request?.UserOnly == true && !needsList && (volume.WalksEveryStart || pc != null && observationLost == null);
            var result = await RequestedRepair(request,StartCause(pc,cloud,first,request),reader,owned,ct,listRemote,cancellable ? session : null);
            if (request != null) await SaveRepairAsync(ct, clear: true);
            activity.SetPhase(PairActivityKind.Starting);
            (pc, cloud) = (result.LocalStart, listRemote ? result.RemoteStart : cloud);
        }
        return (reader, writer, owned, pc, cloud);
    }
    // The connection whose Dropbox folder this loop has checked.
    private IRemoteReader? verified;
    // The same folder in another space: the pair goes on there after one full comparison. Any other folder stops it.
    private async Task VerifyRootAsync(IRemoteReader reader, CancellationToken ct)
    {
        var space = await Repair.VerifyRemoteRootAsync(current, reader, ct);
        if (current.Roots is {} saved && saved.RemoteNamespaceId != space)
        {
            // The comparison is owed before the space is saved: a stop between the two only checks again.
            RequestRepair(requested:false, reason:nameof(TextKey.AccountMoved));
            await SaveRepairAsync(ct);
            var moved = saved with { RemoteNamespaceId = space };
            await db.Pairs.AcceptRootsAsync(current, moved, null, ct);
            current = current with { Roots = moved, LastError = null };
        }
        verified = reader;
    }
    private Exception ActivityFailure(Exception error) => files.IsDiskFull(error)
        ? new InsufficientSpaceException(error) : new IOException(Text.Get(TextKey.WaitActivityWrite), error);
    private void CheckActivity() {
        if (log.LastFailure == null) return;
        log.Line(LogLine.Of("Wait", nameof(Activity), current.LocalRoot, Text.Get(TextKey.WaitActivityWrite), nameof(Outcome.Transient)));
        if (log.LastFailure is {} error) throw ActivityFailure(error);
    }
    private void SessionFailed(Exception e)
    {
        var full = InsufficientSpaceException.IsDiskFull(e);
        if (full || status.Phase != PairPhase.DiskFull) Published = status with { Phase = full ? PairPhase.DiskFull : PairPhase.Observing };
        if (!full && e is ListingCursorResetException) RequestRepair(requested:false, reason:e.GetType().Name); // A reset cursor lost continuity.
        var detail = WriteResult.LogRefusal(log, nameof(PairLoop), current.LocalRoot, e) ? Text.Get(TextKey.WaitItemRetry) : e.Message;
        log.Line(LogLine.Of("Wait", nameof(PairLoop), current.LocalRoot, detail, nameof(Outcome.Transient)));
        var cause = e.GetBaseException(); // Its kind and the method it came from, never its text, which can name a file.
        appLog.Result(nameof(SessionFailed), cause.GetType().Name, detail: current.Id + " " + cause.TargetSite?.DeclaringType?.Name + " " + cause.TargetSite?.Name);
    }
    private async Task RefuseRoot(CancellationToken ct,TextKey reason=TextKey.OnlineOnlyForeignRoot) {
        await db.Pairs.SetPairErrorAsync(current.Id, reason.ToString(), ct);
        log.Line(LogLine.Of("Failed", nameof(RefuseRoot), current.LocalRoot, Text.Get(reason, (TextArg.Path, current.LocalRoot)), nameof(Outcome.Permanent)));
    }
    // The notices of a folder on this device that could not be read. A new reading replaces one of them, never a notice about Dropbox.
    private static bool IsLocalRead(string? error) => error is nameof(TextKey.LocalRootMissing) or nameof(TextKey.RootLocalIdentityChanged)
        or nameof(TextKey.RootLocalAccessDenied) or nameof(TextKey.RootLocalIdentityUnavailable)
        or nameof(TextKey.RootLocalNetworkUnsupported) or nameof(TextKey.RootLocalFormatUnsupported) or nameof(TextKey.RootLocalNoWatchLeft);
    private Task ClearAttachedRootNotice(bool owned, CancellationToken ct)
    {
        if (current.Roots != null && (IsLocalRead(current.LastError) || current.LastError is nameof(TextKey.DriveImagesInsidePair)
            or nameof(TextKey.AccountMoved) or nameof(TextKey.AccountMissing) or nameof(TextKey.PairNotSyncing)
            or nameof(TextKey.GoogleReconnect) or nameof(TextKey.GoogleConnectAgain) or nameof(TextKey.FolderUnavailable)
            || owned && current.LastError == nameof(TextKey.OnlineOnlyForeignRoot)))
            return ReplaceRootNotice(current.LastError, null, ct);
        return UpdateRootNotice(null, ct);
    }
    private Task<bool> UpdateRootNotice(string? error, CancellationToken ct) =>
        current.LastError is null or nameof(TextKey.LocalRootMissing) or nameof(TextKey.RootLocalIdentityChanged) or nameof(TextKey.RootLocalNoWatchLeft)
            ? ReplaceRootNotice(current.LastError, error, ct) : Task.FromResult(false);
    private async Task<bool> ReplaceRootNotice(string? expected, string? error, CancellationToken ct)
    {
        if (!await db.Pairs.TrySetPairErrorAsync(current.Id, expected, error, ct)) return false;
        current = current with { LastError = error };
        if (error == null && expected != null)
            log.Line(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRootNoticeCleared), current.LocalRoot, expected, LogLine.EndedOutcome));
        statusChanged?.Invoke();
        return true;
    }
    private static string NotRead(TextKey sentence, string path) => Text.Get(sentence, (TextArg.Path, path), (TextArg.Message, "")).TrimEnd();
    private Task RetrySession(Exception? failure, CancellationToken ct)
    {
        var reason = failure == null ? null : Text.Of(failure); // The log has the exact text already.
#if WINDOWS
        if (observationLost is (nameof(LocalFeed.CloudFiles.Binding), var native))
        {
            observationLost = null;
            SessionFailed(new IOException(Cause(nameof(LocalFeed.CloudFiles.Binding), native))); // The log keeps the cause; Home shows a sentence as the reason of the wait.
            (failure, reason) = (null, NotRead(TextKey.ReadLocalFailed, current.LocalRoot));
            retries.Failed();
        }
#endif
        return retries.WaitAsync(failures => { var delay=settings.Backoff.RetryDelay(failures); activity.SetPhase(PairActivityKind.WaitForRetry,due:clock.GetUtcNow()+delay,reason:reason,path:failure switch {ItemFailedException e=>e.Path,FileNotFoundException e=>e.FileName,_=>null});
            return delay; }, clock, ct);
    }

    private async Task CountChanges(PairDef pair, CancellationTokenSource stop)
    {
        var ct = stop.Token;
        var slot = activity;
        var done = slot.Phase?.ProcessedChanges ?? 0;
        try
        {
            var left = await DueBatch.CountWaiting(db, pair, db.NowMs, ct);
            lock (slot)
            {
                if (ct.IsCancellationRequested || slot.Phase is not { } phase) return;
                var floor = phase.Kind == PairActivityKind.Apply ? phase.ItemCount : phase.ProcessedChanges;
                slot.Phase = phase with { PlannedChanges = Math.Max(done + left, floor ?? done), ProcessedChanges = phase.ProcessedChanges ?? done };
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested) return;
            stop.Cancel(); // A failed count leaves the total as it was, known or not; the next portion counts again.
            (appLog ?? log).Result(nameof(CountChanges), e.GetType().Name, detail: pair.Id, error: e);
        }
    }

    // An end of the change journal serves one turn, and only for the rows that were read before it was asked for and are still the same: what the reader stored later can be the middle of a move.
    // It stays while a step is held, and while a scan or an untick waits for the reader to come up to it, so a busy drive puts none of them off for ever. A later end takes its place
    // only when the reader is there already. A scan or rules saved since start a new one.
    private async Task RunTurnsAsync(IRemoteReader reader, IRemoteWriter writer, RemoteFeed.RemoteFeed remote, Task feed,
        CancellationTokenSource session, bool owned, CancellationToken ct, Action<Exception> activityFailed)
    {
        var sessionToken=session.Token;
        JournalPosition? head = null; PathScope? ruled = null; // The rules that the last turn put in force.
        HashSet<ItemRow> before = []; // What was read before head was asked for, and is still the same.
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
            var reading = Volatile.Read(ref scope);
            if (reading != ruled)
            {
                head = null; // A folder may have changed between the end and the Save, whatever the Save says.
                counting.Stop?.Cancel();
            }
            var now = clock.GetUtcNow();
            var caught = head != null && volume.CaughtUp(current.Id, head);
            var (batch, nextDueMs) = DueBatch.Read(db, current.Id, now.ToUnixTimeMilliseconds(), writer.UploadBatchMaximum, ct);
            var read = batch.MayWait;
            if (head != null) before.IntersectWith(read);
            // Behind the reading, and only once Dropbox is complete, so it comes after what the PC did while the pages came.
            if (head == null || caught && before.Count != read.Count)
            {
                var end = ReadHead();
                var reached = end != null && volume.CaughtUp(current.Id, end);
                if (head == null || reached) (head, before, caught) = (end, read, reached);
                if (reached && read.Count != 0)
                {
                    now = clock.GetUtcNow(); // The turn sees what the reader stored up to this end.
                    (batch, nextDueMs) = DueBatch.Read(db, current.Id, now.ToUnixTimeMilliseconds(), writer.UploadBatchMaximum, ct);
                    before.IntersectWith(batch.MayWait);
                }
            }
            // Rules saved during the read stay in force, and the batch is read again with them.
            if (Interlocked.CompareExchange(ref scope, batch.Scope, reading) != reading) continue;
            (current, ruled) = (batch.Pair, batch.Scope);
            CheckActivity();
            var actor = ActorFor((reader, writer), session.Cancel, activityFailed);
            // The feed can commit a tombstone page during the snapshot and finish its rename before we return.
            if (cursor != remote.CompletedCursor || await RunRemoval(actor, sessionToken) || await RunRename(actor, sessionToken)) continue;
            // A Repair wanted since this turn began comes before the rows it read; they stay due.
            if (Volatile.Read(ref repair) != null) continue;
            // A scan is stored over what the observer told, so it starts only once every move reported up to that boundary is stored.
            if (caught && await ObserveRanges(reader, owned, session)) { head = null; continue; } // The scan saw the disk later than that boundary.
            var (judged, held) = (false, false);
            if (batch.Rows.Count != 0)
            {
                var acting = status with { Phase = PairPhase.Acting };
                if (status.Phase != PairPhase.DiskFull) Published = acting;
                activity.SetPhase(PairActivityKind.Compare, batch.Rows.Count);
                if (counting.Work.IsCompleted && (counting.Stop is not { IsCancellationRequested: false } ||
                    activity.Phase is not { PlannedChanges: { } total, ProcessedChanges: { } done } || done + batch.Rows.Count > total))
                {
                    counting.Stop?.Dispose();
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
                    counting = (CountChanges(batch.Pair, stop), stop);
                }
                (judged, held) = await BatchPlanner.Turn(this, actor, batch,
                    reader, remote, caught, owned, now, db, settings, log, activity, sessionToken,
                    unreadHead is { } unread ? settings.Backoff.RetryDelay(unread.Count) : null, [.. before.Select(r => r.Key)]);
                // A folder leaving either side can take its descendants out of the queue in one step.
                if (judged && before.Any(r => r.Base?.IsFolder == true && (r.Local?.IsFolder != true || r.Remote?.IsFolder != true))) counting.Stop?.Cancel();
                Published = acting;
            }
            // One press between two batches: the rest of the pair syncs meanwhile, and no batch decided before a scan acts after it.
            if (caught && await ObservePressed(reader, owned, session)) { head = null; continue; }
            if (batch.Rows.Count != 0)
            {
                if (held && !judged) await WaitForHead(head!, null, caught ? Side.Remote : Side.Local, feed, sessionToken); // Wait for the feed to arrive, not for a timer.
                if (judged || !held && (caught || !ScanWaits)) head = null; // What such a turn still held was read too late for this end.
                continue;
            }
            if (await SettleRanges(ct) || caught && await StartRemoval(batch.Scope, sessionToken)) continue;
            if (head != null && !caught && (ScanWaits || current.Rules.Removals.Any(r => !r.Started)))
            {
                Published = status with { Phase = PairPhase.Observing };
                await WaitForHead(head, nextDueMs, Side.Local, feed, sessionToken);
                continue; // The boundary stays, so a busy volume cannot put the scan or the removal off for ever.
            }
            await Idle(nextDueMs,batch.WaitingFile,feed,sessionToken,ct); head = null;
        }
    }
}
