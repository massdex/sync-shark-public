using SyncShark.Core.Act;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

// Pending first-sync ranges and confirmed removals, and the between-batch wait that schedules them: run in the pair's ordered turn.
public sealed partial class PairLoop
{
    private PendingRepair? repair = db.Pairs.RepairOwed(pair.Id);
    // A restored drive stops the pair; local root or binding loss retries the session; any other loss makes the next start walk and explains it.
    private (string Reason, int? Native)? observationLost;
    /// <summary>Queues one whole-pair Repair, keeping the first cause and any explicit user request.</summary>
    public void RequestRepair(bool requested = true, string reason = LogLine.Requested, bool userOnly = false)
    {
        var cause = Cause(reason);
        PublishRepair(previous => Fold(previous, requested, cause, userOnly));
    }
    private void PublishRepair(Func<PendingRepair?, PendingRepair> next)
    {
        PendingRepair? previous;
        PendingRepair replacement;
        do
        {
            previous = Volatile.Read(ref repair);
            replacement = next(previous);
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref repair, replacement, previous), previous));
        Signal();
    }
    /// <summary>Keep the first cause; a rule edit supplies no separate cause.</summary>
    public static PendingRepair Fold(PendingRepair? previous, bool requested, string? cause, bool userOnly = false) =>
        new(requested || previous?.Requested == true, previous?.Cause ?? cause ?? Cause(LogLine.Requested),
            userOnly && previous?.UserOnly != false);
    /// <summary>Save the live slot before accepting or taking it; clear only when no successor is waiting.</summary>
    public Task<PendingRepair?> SaveRepairAsync(CancellationToken ct, bool clear = false, Action<PendingRepair?>? take = null) =>
        db.Pairs.SetRepairOwedAsync(current.Id, () => Volatile.Read(ref repair), clear, ct, take);
    private static string Cause(string reason, int? native = null) => Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, reason),
        (TextArg.Value, native?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""));
    // A failed walk still owes the same recovery. Only the next attachment replaces its cause.
    private string StartCause(JournalPosition? pc, string? cloud, bool first, PendingRepair? request)
    {
        var lost = observationLost is var (reason, native) ? Cause(reason, native) : null;
        if (!volume.WalksEveryStart && lost != null) return lost;
        return pc == null ? lost ?? Cause(nameof(IObservedStore.LocalCursorAsync)) : cloud == null ? Cause(nameof(IObservedStore.RemoteCursorAsync))
            : first ? Cause(nameof(FirstSyncRange)) : request?.Cause ?? lost ?? Cause(nameof(ILocalObserver.WalksEveryStart));
    }
    // Removals found at session start are finished item by item.
    private readonly HashSet<PendingRemoval> interrupted = [];
    // Removals whose Save proved, before hiding the folder, that every observation was caught up; only these may go in one step.
    private readonly HashSet<PendingRemoval> proven = [];
    /// <summary>Edits the current rules and publishes the committed scope and whole-pair request only on change. An edit of only the
    /// new-files switch needs neither: the next turn reads it with the pair.</summary>
    public Task UpdateRulesAsync(Func<PairRules, PairRules> edit, CancellationToken ct)
    {
        PairRules? before = null;
        Action? publish = null;
        return db.Pairs.SetRulesAsync(current.Id, rules => edit(before = rules), ct, next => {
            PendingRepair? request;
            (request, publish) = PrepareRules(next, before!);
            return request;
        }, _ => publish!());
    }
    /// <summary>Prepare under the store writer; publish the matching scope and scan only after its commit.</summary>
    public (PendingRepair? Request, Action? Publish) PrepareRules(PairDef next, PairRules before)
    {
        var rules = next.Rules;
        if (before with { Ignores = rules.Ignores, GlobalIgnores = rules.GlobalIgnores, NewFilesOnlineOnly = rules.NewFilesOnlineOnly } == rules &&
            before.InForce().ToHashSet(IgnoreRule.ByKindAndValue).SetEquals(rules.InForce())) return default;
        var prepared = new PathScope(next);
        var request = Fold(Volatile.Read(ref repair), true, null);
        return (request, () => {
            Volatile.Write(ref scope, prepared);
            Volatile.Write(ref repair, request);
            Signal();
        });
    }
    /// <summary>A Save stored new folder states, and this is its publish callback: observe with them at once; range Repairs and removals run as the loop's next work.
    /// provenRemovals are the removals the Save proved caught up before it hid their folders.</summary>
    public void RulesSaved(PairRules rules, IEnumerable<PendingRemoval>? provenRemovals = null)
    {
        // Only the latest Save's proofs stand: a cancelled or replaced confirmation never keeps an older proof.
        lock (proven) { proven.Clear(); proven.UnionWith(provenRemovals ?? []); }
        Volatile.Write(ref scope, new(current with { Rules = rules }));
        Signal();
    }
    /// <summary>One fresh caught-up check shared by every path of a Save: the PC observation has recorded the journal up to its end as it
    /// stood when the check began, and one Dropbox continue call on the saved cursor is the last page. A path is caught up when that page
    /// has nothing in it or at any ancestor of it; with an entry at the pair root or outside it, or a page with more, none is. Returns the
    /// caught-up paths, each looked at only when the caller comes to it, or null when either side could not be asked.</summary>
    public async Task<IEnumerable<string>?> CaughtUpAsync(IEnumerable<string> paths, CancellationToken ct)
    {
        if (!paths.Any()) return [];
        try
        {
            // A fixed boundary: writes made on the volume after the check began never fail it.
            var observer = volume; // A new session can read another drive.
            var start = observer.Head();
            var reached = observer.ReachedAsync(current.Id, start);
            // A failing or stopped observer makes no progress to wait for: no proof now. Read after registering, so a failure
            // that released the waiters before this registration is still seen.
            if (!reached.IsCompleted && observer.Stalled) return null;
            await reached.WaitAsync(ct);
            if (!observer.CaughtUp(current.Id, start) || await db.Observed.RemoteCursorAsync(current.Id, ct) is not { } cursor) return null;
            var page = await (await provider(ct)).Item1.ContinueAsync(cursor, ct, retry: false);
            var root = PathNames.TrimDropboxRoot(current.RemoteRoot);
            var changed = new PrefixSet();
            foreach (var entry in page.Entries) if (PathNames.RelativeUnderDropboxRoot(root, entry.Path) is { Length: > 0 } rel) changed.Add(PathNames.Key(rel)); else return [];
            if (page.HasMore) return [];
            return paths.Where(path => !changed.Overlaps(PathNames.Key(path))); // Overlaps: a changed key is the path's self, above it or below it, by whole path segments.
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return null; }
    }
    private static Func<bool>? StillLinked(PairDef pair, bool owned) =>
#if WINDOWS
        owned ? () => LocalFeed.CloudFiles.Binding(pair.LocalRoot, pair.Id) == true : null;
#else
        null;
#endif
    // Only a Windows Cloud Files root is ever owned; it reconciles pin state while it is observed.
    private Action<string,long,bool>? Reconcile(bool owned) =>
#if WINDOWS
        owned ? (path,id,excluded) => ExplorerMarks.ReconcilePin(current,path,id,excluded,log) : null;
#else
        null;
#endif
    // A range's first-sync Repair; only a Respect deletes range with a whole-pair scope or a Since lists and stages Dropbox deleted names.
    private async Task<RepairResult> RangeRepair(string path, FirstSyncRange? first, IRemoteReader reader, bool owned, bool requested, string cause, CancellationToken ct, bool listRemote = true, Func<bool>? retire = null)
    {
        counting.Stop?.Cancel();
        var key = PathNames.Key(path);
        var history = listRemote && first is { OneSide: OneSidePolicy.RespectDeletes } && (first.Path.Length == 0 || first.Since != null);
        // A scan that can be cancelled comes after the one that began the list: it adds to the names, so a cancelled one leaves them as they were.
        if (history && retire == null) await db.Pairs.BeginFirstSyncAsync(current.Id, key, ct);
        // Every Repair starts here: say why in the pair's own log just before its start line.
        log.Line(LogLine.Of(LogLine.StageKind, nameof(RequestRepair), key, cause, requested ? LogLine.Requested : LogLine.Automatic));
        return await Repair.RunAsync(current,volume,db.Observed,reader,history,path,log,ct,owned,Reconcile(owned), requested, listRemote, retire, StillLinked(current, owned), clock.GetUtcNow(), first != null);
    }
    // Home shows this failure as the reason of the wait. Its cause stands in the log.
    private void RequireComplete(RepairResult result, bool listRemote, string range)
    {
        if (result.LocalComplete && (!listRemote || result.RemoteComplete)) return;
        var (sentence, root) = result.LocalComplete ? (TextKey.ReadDropboxFailed, current.RemoteRoot) : (TextKey.ReadLocalFailed, current.LocalRoot);
        throw new IOException(NotRead(sentence, range.Length == 0 ? root : range));
    }
    // Held by the Dropbox feed while it stores what changed, by the scan of a range from its listing until it is stored, and by a change of capitals
    // in Dropbox. So a listing never goes over something newer, and no name between two renames is stored: the feed then reads on from where it stood before.
    private readonly SemaphoreSlim storing = new(1);
    // The row of a range's folder while the folder is unread.
    private ItemRow? UnreadRow(FirstSyncRange range) => db.Pairs.Find(current.Id, PathNames.Key(range.Path)) is { Local.Size: -1 } row ? row : null;
    private IEnumerable<FirstSyncRange> Unscanned => current.Rules.FirstSyncs.Where(range => !range.Scanned && UnreadRow(range) is not { Tries: > 0 });
    private bool ScanWaits { get { lock (asked) if (asked.Count != 0) return true; return Unscanned.Any(); } }
    // A folder that cannot be scanned on the PC is skipped: it stays unscanned and unread, and its row counts the failed scan. It is scanned again
    // once a change made it readable, or once a Retry or the start of the pair took that count back; time never starts it. Any other failed scan
    // leaves the range unscanned for the next session.
    private async Task<bool> ObserveRanges(IRemoteReader reader, bool owned, CancellationTokenSource session)
    {
        var ran = false;
        foreach (var range in Unscanned) ran |= await ObserveItem(PathNames.Key(range.Path), range, reader, owned, session);
        return ran;
    }
    // Scans one item on both sides: a range for its first sync, any other item for a press on its Retry. True when it was scanned. The scan answers a
    // press made before it began; one made while it runs asks again.
    private async Task<bool> ObserveItem(string key, FirstSyncRange? range, IRemoteReader reader, bool owned, CancellationTokenSource session)
    {
        var ct = session.Token;
        var press = TakePress(key);
        try
        {
            string path; var folder = true;
            if (range != null) path = range.Path;
            else if (db.Pairs.Find(current.Id, key) is { } row && press?.AnsweredBy(row) == false) (path, folder) = (row.Path, (row.Local?.IsFolder ?? row.Remote?.IsFolder) == true);
            else return false;
            if (scope.Ignores(path, folder)) return false;
            RepairResult result;
            activity.SetPhase(PairActivityKind.WaitForObservations); // The last batch is over, and its phase would hide the scan.
            await storing.WaitAsync(ct);
            try
            {
                result = await RangeRepair(path, range, reader, owned, range == null, Cause(range == null ? LogLine.Requested : nameof(FirstSyncRange)), ct);
                var skipped = result is { Unread: true, RemoteComplete: true };
                if (!skipped) RequireComplete(result, true, path);
                if (range != null) await (skipped ? db.Pairs.MarkSkippedAsync(current.Id, range, ct) : db.Pairs.MarkScannedAsync(current.Id, range, ct));
            }
            finally { storing.Release(); }
            // The attachment continues from what it had recorded, or the walk's start if earlier: the scan stored older facts over what was
            // recorded while it ran, and a change made meanwhile is an ordinary one now that the scan is over. The store put its place back with
            // those facts, but the reader that is still attached can have moved it on since.
            var done = await db.Observed.LocalCursorAsync(current.Id, ct);
            await AttachAsync(done is { } d && d.JournalId == result.LocalStart.JournalId && d.NextUsn < result.LocalStart.NextUsn ? d : result.LocalStart, session, owned, ct);
            return true;
        }
        catch when (press != null) { KeepPress(press); throw; }
    }
    // Keep the saved position: only a missing registration should put deleted placeholders back.
    private async Task AttachAsync(JournalPosition start, CancellationTokenSource session, bool owned, CancellationToken ct)
    {
        SetObservationSession(null);
        var observed = current;
#if WINDOWS
        int status = 0;
#endif
        journalDiskFull = await volume.AttachAsync(observed, () => new(db.Pairs.Find(current.Id) ?? current), start, Signal, (cause, native) =>
        {
#if WINDOWS
            // The query sets its HRESULT even when it throws. After S_OK keep the identity check's own error.
            if (cause == nameof(LocalFeed.CloudFiles.Binding) && status != 0) native = status;
#endif
            observationLost = (cause, native);
            session.Cancel(); statusChanged?.Invoke();
        }, ct,
#if WINDOWS
            owned ? () => LocalFeed.CloudFiles.Binding(observed.LocalRoot, observed.Id, out _, out status) == true : null,
#else
            null,
#endif
            Reconcile(owned));
        SetObservationSession(session);
    }
    // Settles each observed range with no owned dirty row and no pending range inside it.
    private async Task<bool> SettleRanges(CancellationToken ct)
    {
        var settled = false;
        foreach (var range in current.Rules.FirstSyncs.Where(r => r.Scanned).ToArray())
            if (await db.Pairs.SettleAsync(current.Id, range, ct)) { settled = true; appLog.Result(nameof(SettleRanges),nameof(Outcome.Done),range.Path,current.Id); }
        return settled;
    }
    // Why the change journal's end could not be read, and how many reads in a row failed; null while it can be read.
    private (string Reason, int Count)? unreadHead;
    // An unknown end counts as not caught up: steps that need the PC side observed wait, and the rest of the turn goes on.
    private JournalPosition? ReadHead()
    {
        try
        {
            var head = volume.Head();
            unreadHead = null;
            return head;
        }
        catch (IOException e) when (!volume.WalksEveryStart)
        {
            VerifyLocalRoot(); // A missing or replaced root fails the same read and still ends the session.
            unreadHead = (e.Message, (unreadHead?.Count ?? 0) + 1);
            log.Line(LogLine.Of("Wait", nameof(PairLoop), current.LocalRoot, e.Message, nameof(Outcome.Transient)));
            return null;
        }
    }
    // Ends when the PC side has come up to head or its observer has failed, when either side tells something, or at the next try that is due.
    private async Task WaitForHead(JournalPosition head, long? due, Side read, Task feed, CancellationToken ct)
    {
        activity.SetPhase(PairActivityKind.WaitForObservations, read: read);
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await Task.WhenAny(volume.ReachedAsync(current.Id, head), feed, wake.Reader.WaitToReadAsync(wait.Token).AsTask(), DueAsync(due, wait.Token));
        wait.Cancel(); wake.Reader.TryRead(out _);
    }
    // Match the store's millisecond clock: Task.Delay truncates a fractional remainder to zero.
    private Task DueAsync(long? due, CancellationToken ct) => due is long ms && ms != long.MaxValue
        ? ClockWait.WaitAsync(TimeSpan.FromMilliseconds(ms - clock.GetUtcNow().ToUnixTimeMilliseconds()), clock, ct) : Task.Delay(Timeout.Infinite, ct);
    // The between-batch wait: sleeps until the next due item, feed event, request or retry of the head.
    private async Task Idle(long? due,string? file,Task feed,CancellationToken sessionToken,CancellationToken ct)
    {
        counting.Stop?.Cancel();
        if (unreadHead is { } unread) due = Math.Min(due ?? long.MaxValue, (clock.GetUtcNow() + settings.Backoff.RetryDelay(unread.Count)).ToUnixTimeMilliseconds());
        var retry = due is long msDue && msDue != long.MaxValue ? DateTimeOffset.FromUnixTimeMilliseconds(msDue) : (DateTimeOffset?)null;
        if (unreadHead != null) file = null; // The whole pair waits for the journal, not one file.
        activity.Phase = new(retry != null ? PairActivityKind.WaitForRetry : PairActivityKind.Idle,ReadPath:file,RetryAtUtc:retry,WaitReason:unreadHead?.Reason) { IsFolder = file == null ? null : false };
        retries.Succeeded();
        Published = status with { Phase = unreadHead == null ? PairPhase.Idle : PairPhase.Observing };
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var signal = wake.Reader.WaitToReadAsync(idle.Token).AsTask();
        await Task.WhenAny(signal, feed, DueAsync(due, idle.Token));
        idle.Cancel();
        wake.Reader.TryRead(out _);
    }
    // An untick of a folder that was not in sync: its rule is written and its removal starts once nothing of the folder is known to be on its way, neither in Dropbox's answer nor in the store, and if the rules this turn was judged by are still in force.
    // What Dropbox still has for it is stored by the feed, which then wakes the loop. If a side could not be asked, the removal goes item by item.
    private async Task<bool> StartRemoval(PathScope judged, CancellationToken ct)
    {
        var waiting = current.Rules.Removals.Where(r => !r.Started).ToArray();
        if (waiting.Length == 0) return false;
        var syncing = db.Pairs.StillToSync(current.Id, [.. waiting.Select(r => PathNames.Key(r.Path))], starting: true);
        var ready = waiting.Select(r => r.Path).Where(path => !syncing.Contains(PathNames.Key(path))); // Only as far as the first one that can start.
        var caughtUp = await CaughtUpAsync(ready, ct);
        if ((caughtUp ?? ready).FirstOrDefault() is not { } path || waiting.FirstOrDefault(r => r.Path == path) is not { } next) return false;
        var started = await db.Pairs.SaveRulesAsync<PairRules?>(current.Id, null, (pair, find, _) =>
        {
            if (Volatile.Read(ref scope) != judged || !pair.Rules.Removals.Contains(next)) return (pair.Rules, [], null); // Saved since, whatever it says, or moved by a rename, which is no Save.
            if (db.Pairs.StillToSync(pair.Id, [PathNames.Key(next.Path)], starting: true).Count != 0) return (pair.Rules, [], null); // No change is stored between this look and the start: this write holds the store.
            // Nothing was observed under a rule that this one replaces.
            if (pair.Rules.Exclusions.Any(e => PathNames.IsUnderKey(PathNames.Key(e.Path), PathNames.Key(next.Path)))) caughtUp = null;
            var (saved, effect) = pair.Rules.KeepOneSide(next.Path, next.Kept, find(PathNames.Key(next.Path)));
            return (saved, effect == null ? [] : [effect], saved);
        }, ct, saved => RulesSaved(saved!, saved!.Removals.Where(r => caughtUp != null && r.Path == next.Path)));
        if (started != null) appLog.Result(nameof(StartRemoval), nameof(Outcome.Done), next.Path, current.Id);
        return true;
    }
    // The next confirmed removal: one step only for a removal this session's Save wrote and a fresh caught-up check passed. The proof covers
    // only the removal that runs straight after it: once any removal has run, later ones go item by item, each bound to its recorded version.
    private async Task<bool> RunRemoval(Actor actor, CancellationToken ct)
    {
        if (current.Rules.Removals.FirstOrDefault(r => r.Started) is not { } removal) return false;
        bool oneStep; lock (proven) { oneStep = proven.Contains(removal) && !interrupted.Contains(removal); proven.Clear(); }
        int? left = null;
        try {
            left = await actor.RemoveAsync(removal, oneStep, () => db.Pairs.Find(current.Id)?.Rules.Removals.Contains(removal) == true, ct);
            if (left != null) await db.Pairs.FinishRemovalAsync(current.Id, removal, left == 0 ? null : nameof(TextKey.FailRemovalLeftItems), ct);
        } finally { appLog.Result(nameof(RunRemoval), left == null ? LogLine.Stopped : LogLine.EndedOutcome, removal.Path, left == null ? current.Id : current.Id + " " + left.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        interrupted.Remove(removal);
        return true;
    }
    /// <summary>Claims only this session's user scan. A missing handle means saving won or the scan is mandatory.</summary>
    public Task<bool>? CancelRepair()
    {
        var slot = activity;
        lock (slot)
        {
            if (cancelRepair is not {} cancel) return null;
            cancelRepair = null;
            var result = cancel();
            statusChanged?.Invoke();
            return result;
        }
    }
    private async Task<RepairResult> WholeRepair(IRemoteReader reader,bool owned,bool requested,string cause,CancellationToken ct,bool listRemote,Func<bool>? retire)
    {
        var whole = current.Rules.FirstSyncs.FirstOrDefault(r => r.Path.Length == 0);
        var result = await RangeRepair("", whole, reader, owned, requested, cause, ct, listRemote, retire);
        RequireComplete(result, listRemote, "");
        if (listRemote) await RemoteFeed.RemoteFeed.SaveStartAsync(db.Observed, current.Id, result.RemoteStart, ct);
        // Also after a walk of the PC alone, which only a range that was scanned before can have: a file it found equal to Dropbox's is synced, and its next edit is a change.
        if (whole != null) await db.Pairs.MarkScannedAsync(current.Id, whole, ct);
#if WINDOWS
        if (owned) ExplorerMarks.MarkAgreedRoot(current,log);
#endif
        // The walk proved the local root; only a completed listing also proved the saved Dropbox root, or gave a new position for a refused one.
        if (result.RemoteComplete && current.LastError is nameof(TextKey.FailRootChanged) or nameof(TextKey.FolderListIncomplete))
            await ReplaceRootNotice(current.LastError, null, ct);
        Published = status with { LastRepairEnd = clock.GetUtcNow(), Phase = PairPhase.Observing };
        return result;
    }
    private async Task SettleCancellation(Task callbacks,TaskCompletionSource<bool> settled,CancellationToken member)
    {
        var cleared = false;
        try {
            await callbacks;
            await SaveRepairAsync(member, clear: true);
            cleared = true;
        } finally { settled.SetResult(cleared); }
    }
    private async Task<RepairResult> RequestedRepair(PendingRepair? request,string cause,IRemoteReader reader,bool owned,CancellationToken ct,bool listRemote,CancellationTokenSource? session)
    {
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Repairing };
        var slot = activity;
        Task? callbacks = null;
        TaskCompletionSource<bool>? settled = null;
        bool Retire()
        {
            lock (slot)
            {
                if (cancelRepair != null) { cancelRepair = null; statusChanged?.Invoke(); }
                return callbacks != null;
            }
        }
        try
        {
            if (session != null)
            {
                settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (slot) cancelRepair = () => { callbacks = session.CancelAsync(); return settled.Task; };
                statusChanged?.Invoke();
            }
            return await WholeRepair(reader,owned,request?.Requested == true,cause,session?.Token ?? ct,listRemote,session == null ? null : Retire);
        }
        catch (Exception e) when (listRemote && (request != null || LocalErrors.RootStop(e) == null))
        {
            if (session != null && Retire())
            {
                try { await SettleCancellation(callbacks!,settled!,ct); }
                catch { RestoreRequest(); throw; }
            }
            else if (request == null) RequestRepair(requested: false, reason: e.GetType().Name);
            else RestoreRequest();
            throw;
        }
        void RestoreRequest() => PublishRepair(live => live == null ? request! : Fold(request, live.Requested, live.Cause, live.UserOnly));
    }
}
