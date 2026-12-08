using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

// Pending first-sync ranges and confirmed removals: scheduled between batches of the pair's ordered turn.
public sealed partial class PairLoop
{
    // Failed range Repairs waiting for their retry, and removals found at session start (finished item by item).
    private readonly Dictionary<FirstSyncRange, (int Failures, DateTimeOffset Due)> rangeRetry = [];
    private readonly HashSet<PendingRemoval> interrupted = [];
    // Removals whose Save proved, before hiding the folder, that every observation was caught up; only these may go in one step.
    private readonly HashSet<PendingRemoval> proven = [];
    // Counts Saves: a range scan that overlapped a Save may have read the replaced action's inventory, so it does not mark the range scanned.
    private int saves;
    /// <summary>A Save stored new folder states: observe with them at once; range Repairs and removals run as the loop's next work.
    /// provenRemovals are the removals the Save proved caught up before it hid their folders.</summary>
    public void RulesSaved(PairRules rules, IEnumerable<PendingRemoval>? provenRemovals = null)
    {
        Interlocked.Increment(ref saves);
        lock (proven) proven.UnionWith(provenRemovals ?? []);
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
            var page = await provider().Item1.ContinueAsync(cursor, ct, retry: false);
            var key = PathNames.Key(path); var root = PathNames.TrimDropboxRoot(current.RemoteRoot);
            return !page.HasMore && !page.Entries.Any(e => PathNames.RelativeUnderDropboxRoot(root, e.Path) is not { } rel || rel.Length == 0 ||
                PathNames.IsSelfOrUnderKey(PathNames.Key(rel), key) || PathNames.IsUnderKey(key, PathNames.Key(rel)));
        }
        catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { return false; }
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
            if (range.Scanned) continue;
            if (rangeRetry.TryGetValue(range, out var wait) && wait.Due > now) { next = Math.Min(next ?? long.MaxValue, wait.Due.ToUnixTimeMilliseconds()); continue; }
            ran = true;
            var before = Volatile.Read(ref saves);
            try { await RangeRepair(key, range, reader, owned, false, ct); if (before == Volatile.Read(ref saves)) await db.Pairs.MarkScannedAsync(current.Id, range, ct); rangeRetry.Remove(range); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is not (RemoteReadStoppedException or InsufficientSpaceException))
            {
                var failures = wait.Failures + 1;
                rangeRetry[range] = (failures, now + settings.Backoff.RetryDelay(failures));
                log.Line(LogLine.Of("Wait", nameof(Repair), range.Path, e.Message, nameof(Outcome.Transient)));
            }
        }
        return (ran, next);
    }
    // Settles each observed range with no owned dirty row and no pending range inside it.
    private async Task<bool> SettleRanges(CancellationToken ct)
    {
        var settled = false;
        foreach (var range in current.Rules.FirstSyncs.Where(r => r.Scanned).ToArray())
            settled |= await db.Pairs.SettleAsync(current.Id, range, ct);
        return settled;
    }
    // The next confirmed removal: one step only for a removal this session's Save wrote and a fresh caught-up check passed.
    private async Task<bool> RunRemoval(Actor actor, CancellationToken ct)
    {
        if (current.Rules.Removals is not [var removal, ..]) return false;
        bool oneStep; lock (proven) oneStep = proven.Remove(removal) && !interrupted.Contains(removal);
        var left = await actor.RemoveAsync(removal, oneStep, () => db.Pairs.Find(current.Id)?.Rules.Removals.Contains(removal) == true, ct);
        if (left != null) await db.Pairs.FinishRemovalAsync(current.Id, removal, left == 0 ? null : nameof(TextKey.FailRemovalLeftItems), ct);
        interrupted.Remove(removal);
        return true;
    }
    private async Task<RepairResult> RequestedRepair(string range,bool requested,IRemoteReader reader,bool owned,CancellationToken ct)
    {
        if (status.Phase != PairPhase.DiskFull) Published = status with { Phase = PairPhase.Repairing };
        try
        {
            var whole = range.Length == 0 ? current.Rules.FirstSyncs.FirstOrDefault(r => r.Path.Length == 0) : null;
            var result = await RangeRepair(range, whole, reader, owned, requested, ct);
            if (whole != null) await db.Pairs.MarkScannedAsync(current.Id, whole, ct);
            if (owned && range.Length == 0) Actor.MarkAgreedRoot(current,log);
            Published = status with { LastRepairEnd = range.Length == 0 ? clock.GetUtcNow() : status.LastRepairEnd, Phase = PairPhase.Observing };
            return result;
        }
        catch { RequestRepair(range, requested:false); throw; }
    }
}
