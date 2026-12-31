using SyncShark.Core.Store;
using static SyncShark.Core.LocalFeed.UsnRecord;

namespace SyncShark.Core.LocalFeed;

/// <summary>The Windows observer: reads the NTFS change journal for every pair on one volume and walks with held handles.</summary>
public sealed class VolumeFeed(string volumeRoot, IObservedStore store, ILog log, EngineSettings settings) : ILocalObserver
{
    private readonly Dictionary<string,VolumeMember> pairs=[];
    private readonly IVolumeJournal journal=new UsnJournal();
    internal VolumeFeed(string root,IObservedStore store,ILog log,IVolumeJournal journal,EngineSettings? settings=null) : this(root,store,log,settings ?? SettingsParser.Load()) => this.journal=journal;
    /// <summary>Observes the volume that holds <paramref name="root"/>, with the default settings.</summary>
    public VolumeFeed(string root,IObservedStore store,ILog log) : this(root,store,log,SettingsParser.Load()) { }
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? wake;
    private Task? running;
    private volatile bool stalled;
    /// <inheritdoc/>
    public bool Stalled => stalled;
    private readonly RetryWait retries=new();
    /// <inheritdoc/>
    public void TryNow() => retries.Restart();
    // Where the last failed interval starts: it is read again after the back-off, and that read ends the marker.
    private JournalPosition? failed;

    /// <summary>False: the change journal resumes from the stored position, so a start walks only when that position is missing.</summary>
    public bool WalksEveryStart => false;
    /// <inheritdoc/>
    public IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null) =>
        LocalWalk.WalkAsync(pair.LocalRoot, pair.Roots!, scope, rangeRoot, ct, nominate: owned, reconcile: reconcile, settings: settings);
    /// <inheritdoc/>
    public LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string,long,bool>? reconcile) =>
        LocalWalk.ReadRangeRoot(pair.LocalRoot, pair.Roots!, path, owned, scope, reconcile);
    /// <inheritdoc/>
    public JournalPosition Head() => journal.Retained(volumeRoot).Tail;
    /// <inheritdoc/>
    public bool CaughtUp(string id,JournalPosition head)
    {
        lock(pairs) return pairs.TryGetValue(id,out var m) && m.Cursor.JournalId==head.JournalId && m.Cursor.NextUsn>=head.NextUsn;
    }
    /// <inheritdoc/>
    public Task ReachedAsync(string id,JournalPosition head)
    {
        lock(pairs)
        {
            if(!pairs.TryGetValue(id,out var m) || m.Cursor.JournalId==head.JournalId && m.Cursor.NextUsn>=head.NextUsn) return Task.CompletedTask;
            if(!m.Waits.TryGetValue(head,out var wait)) m.Waits[head]=wait=new(TaskCreationOptions.RunContinuationsAsynchronously);
            return wait.Task;
        }
    }
    /// <inheritdoc/>
    // The returned reader reports the state of this attachment, not a later session for the same pair.
    public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string,int?> repair, CancellationToken ct, Func<bool>? stillLinked = null, Action<string,long,bool>? reconcile = null)
    {
        await store.ApplyLocalAsync(pair.Id,[],start,ct);
        var member=new VolumeMember(pair,scope,start,changed,repair,stillLinked,reconcile);
        lock(pairs) { if(pairs.Remove(pair.Id,out var old)) Release(old,_=>true); pairs[pair.Id]=member; wake?.Cancel(); }
        return () => member.DiskFull;
    }
    /// <inheritdoc/>
    public void Detach(string id) { lock(pairs) if(pairs.Remove(id,out var m)) { Release(m,_=>true); wake?.Cancel(); } }
    // Call under the pairs lock.
    private static void Release(VolumeMember m,Func<JournalPosition,bool> passed)
    {
        foreach(var (head,wait) in m.Waits.Where(w=>passed(w.Key)).ToArray()) { m.Waits.Remove(head); wait.SetResult(); }
    }
    // A failed pass or a stopped pump settles every wait now; each waiter decides from CaughtUp, not after the back-off.
    // Set stalled first: a wait registered after this release reads it (PairLoop.CaughtUpAsync).
    private void ReleaseAll() { lock(pairs) foreach(var m in pairs.Values) Release(m,_=>true); }
    private void Retry(VolumeMember m,string cause,int? native=null) { lock(pairs) if(pairs.GetValueOrDefault(m.Pair.Id)==m) { Detach(m.Pair.Id); m.Repair(cause,native); } }
    /// <inheritdoc/>
    public Task RunAsync(CancellationToken ct) { lock(pairs) return running ??= Task.Run(async ()=>{ try { await Pump(ct); } finally { stalled=true; ReleaseAll(); } }); }
    // One function: a journal page is applied to the attached pairs before its cursor advances, and the second read of a failed interval belongs to the same turn.
    private async Task Pump(CancellationToken ct)
    {
        var pages=new PageObserver(store,settings,Retry,Advance);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        while(!stop.IsCancellationRequested)
        {
            using var interrupt=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            VolumeMember[] members; lock(pairs) { wake=interrupt; members=pairs.Values.ToArray(); }
            try
            {
                if(members.Length==0) { await Task.Delay(Timeout.Infinite,interrupt.Token); continue; }
                var range=journal.Retained(volumeRoot);
                var valid=members.Where(m=>m.Cursor.JournalId==range.Tail.JournalId && m.Cursor.NextUsn>=range.First && m.Cursor.NextUsn<=range.Tail.NextUsn).ToArray();
                foreach(var m in members.Except(valid))
                    Retry(m,m.Cursor.JournalId!=range.Tail.JournalId ? nameof(NtfsUsnPageStatus.JournalChanged) :
                        m.Cursor.NextUsn>range.Tail.NextUsn ? nameof(TextKey.FailDriveRestored) : nameof(NtfsUsnPageStatus.HistoryLost));
                if(valid.Length==0) { await Task.Delay(Timeout.Infinite,interrupt.Token); continue; }
                var start=valid.MinBy(m=>m.Cursor.NextUsn)!.Cursor;
                var page=await journal.ReadAsync(volumeRoot,start,start==range.Tail ? null : range.Tail,settings.JournalPageBufferBytes,interrupt.Token);
                var retry=start==failed; failed=null;
                if(page.Status==NtfsUsnPageStatus.HistoryLost) { foreach(var m in valid) Retry(m,page.Status.ToString(),page.NativeError); continue; }
                if(page.Records==null)
                {
                    if(!retry) { if(start!=range.Tail) failed=start; throw UsnJournal.Failure(page.Status,page.NativeError); }
                    // Only a pair at this start has had its interval read twice; a pair further on still gets its own read and retry.
                    foreach(var m in valid.Where(m=>m.Cursor==start)) Retry(m,page.Status.ToString(),page.NativeError);
                    continue;
                }
                // A rename is judged whole: the read ends before the first old name whose new name it lacks. One that starts it cannot end it, so each read moves on.
                var named=page.Records.Where(r=>(r.Reason&New)!=0).ToLookup(r=>r.FileId,r=>r.Usn);
                var half=page.Records.FirstOrDefault(r=>r.Usn>start.NextUsn && (r.Reason&(Old|New))==Old && named[r.FileId].LastOrDefault()<r.Usn);
                var next=start with {NextUsn=half?.Usn ?? page.ConsumedNextUsn};
                foreach(var m in valid.Where(m=>m.Cursor.NextUsn<next.NextUsn))
                {
                    try { await pages.Apply(m,page.Records,next,interrupt.Token); }
                    catch (Exception e) when (LocalErrors.RootStop(e) is {} reason) { Retry(m, reason.ToString()); }
                    // A pair folder that refuses is that pair's own failure too; the other pairs read on.
                    catch (ChangedUnderneathException e) when (e.Path==m.Pair.LocalRoot && e.InnerException is {} refused && LocalErrors.RootReadCause(refused) is {} cause) { Retry(m, cause.ToString()); }
                    catch (InsufficientSpaceException) { m.DiskFull=true; throw; }
                }
                retries.Succeeded(); stalled=false;
            }
            catch(OperationCanceledException) when(interrupt.IsCancellationRequested) { }
            catch(Exception e) when(!stop.IsCancellationRequested) { await BackOffAsync(e,stop.Token); }
            finally { lock(pairs) wake=null; }
        }
    }
    private Task BackOffAsync(Exception e,CancellationToken ct)
    {
        log.Line(LogLine.Of("Wait",nameof(PageObserver.Apply),"","",nameof(Outcome.Transient),e));
        stalled=true; ReleaseAll();
        retries.Failed();
        return retries.WaitAsync(settings.Backoff.RetryDelay,settings.Clock,ct);
    }
    // Called once the rows of the page are stored, never before.
    private void Advance(VolumeMember m,JournalPosition next,bool named)
    {
        bool resumed;
        lock(pairs) { resumed=m.DiskFull; m.DiskFull=false; m.Cursor=next; Release(m,head=>next.JournalId==head.JournalId && next.NextUsn>=head.NextUsn); }
        if(named || resumed) m.Changed();
    }
    /// <summary>Stops the reader and waits until it has ended.</summary>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); Task? task; lock(pairs) task=running;
        try { if(task is not null) await task; } catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }
}
