using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

/// <summary>Owns one pair's observation sessions, wakeups and ordered turns.</summary>
public sealed partial class PairLoop(PairDef pair, Db db, ILocalObserver volume, ILocalFiles files, Func<CancellationToken,(IRemoteReader, IRemoteWriter)> provider,
    EngineSettings settings, ILog log, TimeProvider clock, Func<(bool Eligible, bool? Binding)>? rootState = null,
    Func<bool, CancellationToken, Task>? setBound = null, Action? statusChanged = null, Func<bool>? fixNamesApp = null, ILog? appLog = null)
{
    /// <summary>Signals a change to the visible operation without invalidating full pair status.</summary>
    public Action? ActivityChanged { private get; init; }
    /// <summary>Executing files in this pair's current session.</summary>
    public PairActivitySlot.WorkingFile[] Files => activity.Files;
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
            var cancel = activity.CancelRepair != null;
            return cancel || attached != snapshot.ObservationAttached || phase != snapshot.Phase
                ? snapshot with { Phase = phase, ObservationAttached = attached, CanCancelRepair = cancel } : snapshot;
        }
    }
    private Actor ActorFor((IRemoteReader Reader, IRemoteWriter Writer) account, Action relist) =>
        new(current, () => Volatile.Read(ref scope), db.Observed, db.Base, files, account.Reader, account.Writer, settings, log, clock, relist, appLog);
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
        catch (ItemFailedException e) when(e.Cause==TextKey.DriveImagesInsidePair) { await RefuseRoot(ct,e.Cause); return null; }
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
                if (await OpenSessionAsync(failure, session, ct) is not var (reader, writer, owned, pc, cloud)) return;
                failure = null;
                await AttachAsync(pc!, session, owned, ct);
                if (current.LastError != null)
                    await ClearAttachedRootNotice(owned, session.Token);
                var remote = new RemoteFeed.RemoteFeed(current, () => Volatile.Read(ref scope), reader, db.Observed);
                feed = remote.RunAsync(cloud!, Signal, session.Token);
                await RunTurnsAsync(reader, writer, remote, feed, () => failures = 0, session, owned, ct);
            }
            catch (OperationCanceledException) when(session.IsCancellationRequested && !ct.IsCancellationRequested) { }
            catch (Exception e) when (LocalErrors.RootStop(e) is {} reason) { observationLost = reason.ToString(); }
            catch (RemoteReadStoppedException e) when (!ct.IsCancellationRequested)
            {
                await db.Pairs.SetPairErrorAsync(current.Id, e.Cause.ToString(), ct);
                log.Line(LogLine.Of("Failed", nameof(TextKey.ReadDropboxFailed), current.RemoteRoot, "", nameof(Outcome.Permanent), e));
                return;
            }
            catch (Exception e) when (e is not RemoteReadStoppedException) { ct.ThrowIfCancellationRequested(); SessionFailed(e); failures++; failure=e; } // Stop wins over a failure the session would retry.
            finally
            {
                SetObservationSession(null); journalDiskFull = null; volume.Detach(current.Id); session.Cancel(); EndRename();
                if (feed != null) try { await feed; } catch (Exception) when (session.IsCancellationRequested) { }
            }
            if (await FinishSessionAsync(failures, failure, feed, ct) is not { } next)
                return;
            (failures, failure) = next;
        }
    }
    private async Task<(int Failures, Exception? Failure)?> FinishSessionAsync(
        int failures, Exception? failure, Task? feed, CancellationToken ct)
    {
        if (observationLost is nameof(TextKey.FailRootChanged) or nameof(TextKey.LocalRootMissing))
        {
            var reason = Interlocked.Exchange(ref observationLost, null);
            // A remote or legacy FailRootChanged must never be cleared by a local identity check.
            var notice = reason == nameof(TextKey.FailRootChanged) ? TextKey.RootLocalIdentityChanged : TextKey.LocalRootMissing;
            await UpdateRootNotice(notice.ToString(), ct);
            SessionFailed(new ItemFailedException(current.LocalRoot, notice, null)); // product-v4-0201: log every stop, whichever notice the guard keeps.
            failures++;
        }
        if (observationLost == nameof(TextKey.FailDriveRestored))
        {
            await RefuseRoot(ct, TextKey.FailDriveRestored);
            return null;
        }
        await RetrySession(ref failures, failure, ct);
        return (failures, feed?.Exception?.InnerException);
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
        var needsScan = pc == null || cloud == null || first || volume.WalksEveryStart;
        if (needsScan || request != null)
        {
            var settled = current.FirstSyncDone;
            var needsList = needsScan && (cloud == null || first || !volume.WalksEveryStart && (owned || !settled));
            var listRemote = needsList || request != null;
            var cancellable = request?.UserOnly == true && !needsList && settled;
            var result = await RequestedRepair(request,StartCause(pc,cloud,first,request),reader,owned,ct,listRemote,cancellable ? session : null);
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
        await db.Pairs.SetPairErrorAsync(current.Id, reason.ToString(), ct);
        log.Line(LogLine.Of("Failed", nameof(RefuseRoot), current.LocalRoot, Text.Get(reason, (TextArg.Path, current.LocalRoot)), nameof(Outcome.Permanent)));
    }
    private Task ClearAttachedRootNotice(bool owned, CancellationToken ct)
    {
        if (current.Roots != null && (current.LastError is nameof(TextKey.RootLocalAccessDenied)
            or nameof(TextKey.RootLocalIdentityUnavailable) or nameof(TextKey.RootLocalNetworkUnsupported)
            or nameof(TextKey.RootLocalFormatUnsupported) or nameof(TextKey.DriveImagesInsidePair)
            || owned && current.LastError == nameof(TextKey.OnlineOnlyForeignRoot)))
            return ReplaceRootNotice(current.LastError, null, ct);
        return UpdateRootNotice(null, ct);
    }
    private Task UpdateRootNotice(string? error, CancellationToken ct) =>
        current.LastError is null or nameof(TextKey.LocalRootMissing) or nameof(TextKey.RootLocalIdentityChanged)
            ? ReplaceRootNotice(current.LastError, error, ct) : Task.CompletedTask;
    private async Task<bool> ReplaceRootNotice(string? expected, string? error, CancellationToken ct)
    {
        if (!await db.Pairs.TrySetPairErrorAsync(current.Id, expected, error, ct)) return false;
        current = current with { LastError = error };
        if (error == null && expected != null)
            log.Line(LogLine.Of("Stage", nameof(TextKey.StageRootNoticeCleared), current.LocalRoot, expected, LogLine.EndedOutcome));
        statusChanged?.Invoke();
        return true;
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

    // Keep a fixed observation boundary through retries; a fresh feed signal starts a new one.
    private async Task RunTurnsAsync(IRemoteReader reader, IRemoteWriter writer, RemoteFeed.RemoteFeed remote, Task feed,
        Action onIdle, CancellationTokenSource session, bool owned, CancellationToken ct)
    {
        var sessionToken=session.Token;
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
            if (await ObserveRanges(reader, owned, session)) continue;
            if (batch.Rows.Count != 0)
            {
                var acting = status with { Phase = PairPhase.Acting, Dirty = batch.Rows.Count };
                if (status.Phase != PairPhase.DiskFull) Published = acting;
                var (refreshHead, held) = await BatchPlanner.Turn(this, ActorFor((reader, writer), session.Cancel), batch,
                    reader, remote, caught, owned, now, db, settings, log, activity, sessionToken);
                Published = acting;
                if (held) { activity.SetPhase(PairActivityKind.WaitForObservations,read:caught?Side.Remote:Side.Local); using var wait = CancellationTokenSource.CreateLinkedTokenSource(sessionToken); await Task.WhenAny(volume.ReachedAsync(current.Id, head), feed, wake.Reader.WaitToReadAsync(wait.Token).AsTask()); wait.Cancel(); wake.Reader.TryRead(out _); } // Wait for the feed to arrive, not for a timer.
                if (refreshHead) head = volume.Head(); // A replacement or moved subtree can look absent until its journal page completes.
                continue;
            }
            if (await SettleRanges(ct)) continue;
            if (await Idle(nextDueMs,feed,onIdle,sessionToken,ct)) head=volume.Head();
        }
    }
}
