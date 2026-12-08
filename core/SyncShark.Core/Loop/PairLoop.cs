using System.Threading.Channels;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

// One pair owns observation, wakeups and the ordered turn that records its results.
public sealed class PairLoop(PairDef pair, Db db, VolumeFeed volume, Func<(IRemoteReader, IRemoteWriter)> provider,
    EngineSettings settings, ILog log, TimeProvider clock, Func<(bool Eligible, bool? Binding)>? rootState = null,
    Func<bool, CancellationToken, Task>? setBound = null, Action? statusChanged = null)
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
    // Pending ranges whose Repair completed (durably Scanned, or this session), failed range Repairs waiting to retry, and removals found at session start.
    private readonly HashSet<string> observedRanges = new(PathNames.Comparer);
    private readonly Dictionary<string, (int Failures, DateTimeOffset Due)> rangeRetry = new(PathNames.Comparer);
    private readonly HashSet<PendingRemoval> interrupted = [];
    public PairStatus Status
    {
        get
        {
            var pending = Volatile.Read(ref repair) != null;
            var snapshot = status;
            if (journalDiskFull?.Invoke() == true) return snapshot with { Phase = PairPhase.DiskFull };
            return pending && snapshot.Phase == PairPhase.Idle ? snapshot with { Phase = PairPhase.Observing } : snapshot;
        }
    }
    private Actor ActorFor((IRemoteReader Reader, IRemoteWriter Writer) account, Action relist) =>
        new(current, () => scope, db.Observed, db.Base, account.Reader, account.Writer, settings, log, clock, relist);
    public Task RestoreAsync(CancellationToken ct) => ActorFor(provider(), Signal).RestoreAsync(ct);
    public Task MaterializeAsync(CancellationToken ct, string? under = null) => ActorFor(provider(), Signal).MaterializeAsync(ct, under);
    public Task FetchAsync((long Connection, long Transfer, long RequestKey) request, string path,
        (string Rev, string Hash, long Size)? version, long offset, long length, CancellationToken ct) =>
        ActorFor(provider(), Signal).FetchAsync(request, path, version, offset, length, ct);
    public void Pin(string path, bool pinned) => ActorFor(provider(), Signal).Pin(path, pinned);
    public Task ForgetLocalCursorAsync(CancellationToken ct) => db.Observed.ForgetLocalCursorAsync(current.Id, ct);
    private void Signal() => wake.Writer.TryWrite(true);
    public void RequestRepair(string? rangeKey = null, bool requested = true)
    {
        PendingRepair? previous;
        do { previous = Volatile.Read(ref repair); }
        while (!ReferenceEquals(Interlocked.CompareExchange(ref repair, new(previous == null ? rangeKey ?? "" : "", requested || previous?.Requested == true), previous), previous));
        Signal();
    }
    public async Task UpdateRulesAsync(PairRules rules, string range, CancellationToken ct)
    {
        await db.Pairs.SetRulesAsync(current.Id, rules, ct);
        scope = new(current with { Rules = rules }, new DriveInfo(Path.GetPathRoot(current.LocalRoot)!).DriveType);
        RequestRepair(range);
    }
    /// <summary>A Save stored new folder states: observe with them at once; range Repairs and removals run as the loop's next work.</summary>
    public void RulesSaved(PairRules rules)
    {
        scope = new(current with { Rules = rules }, new DriveInfo(Path.GetPathRoot(current.LocalRoot)!).DriveType);
        Signal();
    }
    /// <summary>Fresh caught-up check: the PC journal is read to its tail and one Dropbox continue call on the saved cursor is the
    /// last page with nothing in the range or at any ancestor of it, the pair root included. Anything else, an unavailable probe included, is false.</summary>
    public async Task<bool> CaughtUpAsync(string path, CancellationToken ct)
    {
        try
        {
            if (!volume.CaughtUp(current.Id, volume.Head()) || await db.Observed.RemoteCursorAsync(current.Id, ct) is not { } cursor) return false;
            var page = await provider().Item1.ContinueAsync(cursor, ct);
            var key = PathNames.Key(path); var root = PathNames.TrimDropboxRoot(current.RemoteRoot);
            return !page.HasMore && !page.Entries.Any(e => PathNames.RelativeUnderDropboxRoot(root, e.Path) is not { } rel || rel.Length == 0 ||
                PathNames.IsSelfOrUnderKey(PathNames.Key(rel), key) || PathNames.IsUnderKey(key, PathNames.Key(rel)));
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return false; }
    }
    // Host reports a containing foreign root as ineligible. setBound(true) ensures registration and connection;
    // setBound(false) disconnects, unregisters and confirms absence. Both can run after a restart.
    private async Task<bool> StartBindingAsync(bool eligible, bool? binding, CancellationToken ct)
    {
        if (binding == true)
        {
            await setBound!(true, ct);
            if (eligible) return true;
            await MaterializeAsync(ct);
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
            observedRanges.Clear(); rangeRetry.Clear(); interrupted.Clear();
            try
            {
                if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Observing };
                current = db.Pairs.Find(current.Id) ?? current;
                interrupted.UnionWith(current.Rules.Removals);
                observedRanges.UnionWith(current.Rules.FirstSyncs.Where(r => r.Scanned).Select(r => PathNames.Key(r.Path)));
                var (eligible, binding) = rootState?.Invoke() ?? (false, (bool?)null);
                if (eligible && binding == false) { await RefuseRoot(ct); return; }
                bool owned = await StartBindingAsync(eligible, binding, ct);
                var (reader, writer) = provider();
                var pc = await db.Observed.LocalCursorAsync(current.Id, ct);
                if (owned && pc == null) await ActorFor((reader, writer), Signal).RestoreAsync(ct);
                var cloud = await db.Observed.RemoteCursorAsync(current.Id, ct);
                var request = Interlocked.Exchange(ref repair, null);
                var range = request?.Range;
                if (pc == null || cloud == null || current.Rules.FirstSyncs.Any(r => r.Path.Length == 0 && !r.Scanned)) range = "";
                if (range != null)
                {
                    var result = await RequestedRepair(range,request?.Requested == true,reader,owned,ct);
                    activity.SetPhase(PairActivityKind.Starting); if (range.Length == 0) (pc, cloud) = (result.LocalStart, result.RemoteStart);
                }
                journalDiskFull = await volume.AttachAsync(current, () => scope, pc!, Signal, () => { RequestRepair(requested:false); session.Cancel(); }, ct, owned: owned, reconcile: owned ? ReconcilePin : null);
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
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                var full = InsufficientSpaceException.IsDiskFull(e);
                if (full || status.Phase != PairPhase.DiskFull) Published = status with { Phase = full ? PairPhase.DiskFull : PairPhase.Observing };
                if (!full && e is (ListingCursorResetException or FileNotFoundException)) RequestRepair(requested:false); // A vanished listing path is settled by a full Repair, which checks the root first.
                log.Line(LogLine.Of("Wait", nameof(PairLoop), current.LocalRoot, e.Message, nameof(Outcome.Transient)));
                failures++; failure=e;
            }
            finally
            {
                journalDiskFull = null; volume.Detach(current.Id); session.Cancel();
                if (feed != null) try { await feed; } catch (Exception) when (session.IsCancellationRequested) { }
            }
            if (failures != 0) await RetrySession(failures,failure,ct);
        }
    }
    private async Task RefuseRoot(CancellationToken ct) {
        await db.Pairs.SetPairErrorAsync(current.Id, nameof(TextKey.OnlineOnlyForeignRoot), ct);
        log.Line(LogLine.Of("Failed", nameof(PairLoop), current.LocalRoot, Text.Get(TextKey.OnlineOnlyForeignRoot, (TextArg.Path, current.LocalRoot)), nameof(Outcome.Permanent)));
    }
    private Task RetrySession(int failures,Exception? failure,CancellationToken ct) {
        var delay=settings.Backoff.RetryDelay(failures); activity.SetPhase(PairActivityKind.WaitForRetry,due:clock.GetUtcNow()+delay,reason:failure?.Message,path:failure switch {ItemFailedException e=>e.Path,FileNotFoundException e=>e.FileName,_=>null});
        return settings.Backoff.WaitAsync(delay,clock,ct);
    }
    private void ReconcilePin(string path,long id,bool excluded) => Actor.ReconcilePin(current,path,id,excluded,log);

    private async Task<RepairResult> RequestedRepair(string range,bool requested,IRemoteReader reader,bool owned,CancellationToken ct)
    {
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Repairing };
        try
        {
            var whole = range.Length == 0 ? current.Rules.FirstSyncs.FirstOrDefault(r => r.Path.Length == 0) : null;
            var result = await RangeRepair(range, whole, reader, owned, requested, ct);
            if (whole != null) { await db.Pairs.MarkScannedAsync(current.Id, whole, ct); observedRanges.Add(""); }
            if (owned && range.Length == 0) Actor.MarkAgreedRoot(current,log);
            Published = status with { LastRepairEnd = range.Length == 0 ? clock.GetUtcNow() : status.LastRepairEnd, Phase = PairPhase.Observing };
            return result;
        }
        catch { RequestRepair(range, requested:false); throw; }
    }
    // A range's first-sync Repair; only a Respect deletes range with a whole-pair scope or a Since lists and stages Dropbox deleted names.
    private async Task<RepairResult> RangeRepair(string key, FirstSyncRange? first, IRemoteReader reader, bool owned, bool requested, CancellationToken ct)
    {
        var history = first is { OneSide: OneSidePolicy.RespectDeletes } && (first.Path.Length == 0 || first.Since != null);
        if (history) await db.Pairs.BeginFirstSyncAsync(current.Id, key, ct);
        var result = await Repair.RunAsync(current,scope,volume,db.Observed,reader,history,key.Length == 0 ? null : key,log,ct,owned,owned ? ReconcilePin : null, requested);
        if (!result.LocalComplete || !result.RemoteComplete) throw new IOException(result.LocalComplete ? nameof(TextKey.ReadDropboxFailed) : nameof(TextKey.ReadLocalFailed));
        return result;
    }
    // One Repair per pending range not yet observed this session, never through the single repair slot; a failure waits for its own retry.
    private async Task<(bool Ran, long? NextMs)> ObserveRanges(IRemoteReader reader, bool owned, CancellationToken ct)
    {
        bool ran = false; long? next = null;
        foreach (var range in current.Rules.FirstSyncs)
        {
            var key = PathNames.Key(range.Path); var now = clock.GetUtcNow();
            if (observedRanges.Contains(key)) continue;
            if (rangeRetry.TryGetValue(key, out var wait) && wait.Due > now) { next = Math.Min(next ?? long.MaxValue, wait.Due.ToUnixTimeMilliseconds()); continue; }
            ran = true;
            try { await RangeRepair(key, range, reader, owned, false, ct); await db.Pairs.MarkScannedAsync(current.Id, range, ct); observedRanges.Add(key); rangeRetry.Remove(key); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is not (RemoteReadStoppedException or InsufficientSpaceException))
            {
                var failures = wait.Failures + 1;
                rangeRetry[key] = (failures, now + settings.Backoff.RetryDelay(failures));
                log.Line(LogLine.Of("Wait", nameof(Repair), range.Path, e.Message, nameof(Outcome.Transient)));
            }
        }
        return (ran, next);
    }
    // Settles each observed range with no owned dirty row and no pending range inside it.
    private async Task<bool> SettleRanges(CancellationToken ct)
    {
        var settled = false;
        foreach (var range in current.Rules.FirstSyncs.Where(r => observedRanges.Contains(PathNames.Key(r.Path))).ToArray())
            settled |= await db.Pairs.SettleAsync(current.Id, range, ct);
        return settled;
    }
    // The next confirmed removal: one step only for a removal this session's Save wrote and a fresh caught-up check passed.
    private async Task<bool> RunRemoval(Actor actor, CancellationToken ct)
    {
        if (current.Rules.Removals is not [var removal, ..]) return false;
        var oneStep = !interrupted.Contains(removal) && await CaughtUpAsync(removal.Path, ct);
        var left = await actor.RemoveAsync(removal, oneStep, () => db.Pairs.Find(current.Id)?.Rules.Removals.Contains(removal) == true, ct);
        if (left != null) await db.Pairs.FinishRemovalAsync(current.Id, removal, left == 0 ? null : nameof(TextKey.FailRemovalLeftItems), ct);
        interrupted.Remove(removal);
        return true;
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
            var (batch, nextDueMs) = DueBatch.Read(db, current.Id, now.ToUnixTimeMilliseconds(), writer.UploadBatchMaximum, ct, observedRanges);
            current = batch.Pair; scope = batch.Scope;
            if (await RunRemoval(ActorFor((reader, writer), session.Cancel), sessionToken)) continue;
            var (ranRanges, rangeDueMs) = await ObserveRanges(reader, owned, sessionToken);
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
        // Rows in a pending range are not move candidates at either end.
        bool Outside(ItemRow r) => scope.Excludes(r.Path, r.Path, r.Local?.IsFolder ?? r.Remote?.IsFolder ?? false) || scope.Range(r.Key) != null;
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
            if (range != null && !observedRanges.Contains(PathNames.Key(range.Path))) continue; // A move match can bring a held row along.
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
        var held=await actor.RunAsync(steps, remote.CaughtUp && caught, ct, ownedRoot: owned);
        if (recheck != null) RequestRepair(recheck, requested:false);
        return (steps.Any(s => s.Op == Op.Download && s.Row.Local != null ||
            !held && s.Op == Op.MoveLocal && s.Row.Base?.IsFolder == true),held);
    }
}
