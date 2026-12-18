using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

/// <summary>The Windows observer: reads the NTFS change journal for every pair on one volume and walks with held handles.</summary>
public sealed class VolumeFeed(string volumeRoot, IObservedStore store, ILog log, EngineSettings settings) : ILocalObserver
{
    // winioctl.h USN_REASON_DATA_*, FILE_CREATE, FILE_DELETE, RENAME_*, HARD_LINK_CHANGE, REPARSE_POINT_CHANGE, CLOSE.
    private const uint Content=7, Create=0x100, Delete=0x200, Old=0x1000, New=0x2000, Links=0x10000, Reparse=0x100000, Close=0x80000000;
    private sealed record Member(PairDef Pair, Func<PathScope> Scope, JournalPosition Start, Action Changed, Action<string,int?> Repair, bool Owned, Action<string,long,bool>? Reconcile)
    {
        internal readonly PairActivitySlot? Activity = PairActivitySlot.Current.Value;
        internal JournalPosition Cursor = Start;
        internal volatile bool DiskFull;
        // One waiter per position asked while the reader is behind it; each is released when the reader passes it, fails or stops.
        internal readonly Dictionary<JournalPosition,TaskCompletionSource> Waits=[];
        // A subscription is one live reader, not a value: Cursor and Waits change while the loop compares members.
        public bool Equals(Member? other) => ReferenceEquals(this, other);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }
    private readonly Dictionary<string,Member> pairs=[];
    private readonly IVolumeJournal journal=new UsnJournal();
    internal VolumeFeed(string root,IObservedStore store,ILog log,IVolumeJournal journal) : this(root,store,log) => this.journal=journal;
    /// <summary>Observes the volume that holds <paramref name="root"/>, with the default settings.</summary>
    public VolumeFeed(string root,IObservedStore store,ILog log) : this(root,store,log,SettingsParser.Load()) { }
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? wake;
    private Task? running;
    private volatile bool stalled;
    public bool Stalled => stalled;

    /// <summary>False: the change journal resumes from the stored position, so a start walks only when that position is missing.</summary>
    public bool WalksEveryStart => false;
    /// <inheritdoc/>
    public IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, LocalSeen? rangeRoot, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null) =>
        LocalWalk.WalkAsync(pair.LocalRoot, pair.Roots!, scope, rangeRoot, ct, nominate: owned, reconcile: reconcile, settings: settings);
    public LocalSeen? ReadRangeRoot(PairDef pair, string path, bool owned, PathScope scope, Action<string,long,bool>? reconcile) =>
        LocalWalk.ReadRangeRoot(pair.LocalRoot, pair.Roots!, path, owned, scope, reconcile);
    public JournalPosition Head() => journal.Retained(volumeRoot).Tail;
    public bool CaughtUp(string id,JournalPosition head)
    {
        lock(pairs) return pairs.TryGetValue(id,out var m) && m.Cursor.JournalId==head.JournalId && m.Cursor.NextUsn>=head.NextUsn;
    }
    // Completes when this pair's reader has passed the given journal position, or when it fails or stops first.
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
    public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string,int?> repair, CancellationToken ct, bool owned = false, Action<string,long,bool>? reconcile = null)
    {
        await store.ApplyLocalAsync(pair.Id,[],start,ct);
        var member=new Member(pair,scope,start,changed,repair,owned,reconcile);
        lock(pairs) { if(pairs.Remove(pair.Id,out var old)) Release(old,_=>true); pairs[pair.Id]=member; wake?.Cancel(); }
        return () => member.DiskFull;
    }
    public void Detach(string id) { lock(pairs) { if(pairs.Remove(id,out var m)) Release(m,_=>true); wake?.Cancel(); } }
    // Call under the pairs lock.
    private static void Release(Member m,Func<JournalPosition,bool> passed)
    {
        foreach(var (head,wait) in m.Waits.Where(w=>passed(w.Key)).ToArray()) { m.Waits.Remove(head); wait.SetResult(); }
    }
    // A failed pass or a stopped pump settles every wait now; each waiter decides from CaughtUp, not after the back-off.
    // Set stalled first: a wait registered after this release reads it (PairLoop.CaughtUpAsync).
    private void ReleaseAll() { lock(pairs) foreach(var m in pairs.Values) Release(m,_=>true); }
    private void Retry(Member m,string cause,int? native=null) { lock(pairs) if(pairs.GetValueOrDefault(m.Pair.Id)==m) { Detach(m.Pair.Id); m.Repair(cause,native); } }
    // A managed exception's HResult is not a native result, so only these carry one.
    private static int? Native(Exception e) => e is JournalSourceException j ? j.NativeError : LocalErrors.NativeError(e);
    public Task RunAsync(CancellationToken ct) { lock(pairs) return running ??= Task.Run(async ()=>{ try { await Pump(ct); } finally { stalled=true; ReleaseAll(); } }); }
    private async Task Pump(CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        int failures=0;
        while(!stop.IsCancellationRequested)
        {
            using var interrupt=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            Member[] unread=[];
            Member[] members; lock(pairs) { wake=interrupt; members=pairs.Values.ToArray(); }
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
                if(page.Status is NtfsUsnPageStatus.HistoryLost or NtfsUsnPageStatus.JournalChanged) { foreach(var m in valid) Retry(m,page.Status.ToString(),page.NativeError); continue; }
                if(page.Records==null)
                {
                    unread=valid.Where(m=>m.Cursor.NextUsn<range.Tail.NextUsn).ToArray();
                    throw UsnJournal.Failure(page.Status,page.NativeError);
                }
                var next=start with {NextUsn=page.ConsumedNextUsn};
                foreach(var m in valid.Where(m=>m.Cursor.NextUsn<next.NextUsn))
                {
                    try { await Apply(m,page.Records,next,interrupt.Token); }
                    catch (Exception e) when (LocalErrors.RootStop(e) is {} reason) { Retry(m, reason.ToString()); }
                    catch (ItemFailedException e) when (e.Cause is TextKey.SettingsSaveFailed or TextKey.RequestFailed) { Retry(m, e.Cause.ToString()); }
                    catch (InsufficientSpaceException) { m.DiskFull=true; throw; }
                }
                failures=0; stalled=false;
            }
            catch(OperationCanceledException) when(interrupt.IsCancellationRequested) { }
            catch(Exception e) when(!stop.IsCancellationRequested) { failures=await BackOffAsync(e,unread,failures+1,stop.Token); }
            finally { lock(pairs) wake=null; }
        }
    }
    private async Task<int> BackOffAsync(Exception e,Member[] unread,int attempts,CancellationToken ct)
    {
        log.Line(LogLine.Of("Wait",nameof(Apply),"",e.GetType().Name,nameof(Outcome.Transient)));
        stalled=true; ReleaseAll();
        await settings.Backoff.WaitAsync(settings.Backoff.RetryDelay(attempts),settings.Clock,ct);
        foreach(var m in unread) Retry(m,e is JournalSourceException j ? j.Status.ToString() : e.GetType().Name,Native(e));
        return attempts;
    }
    // A journal page must be applied to attached pairs before its cursor advances.
    private async Task Apply(Member m,IReadOnlyList<UsnRecord> records,JournalPosition next,CancellationToken ct)
    {
        PairActivitySlot.Current.Value=m.Activity; // The volume pump serves more than one pair.
        var pair=m.Pair; var scope=m.Scope(); var expected=LocalWalk.Expected(pair.Roots!);
        void CheckRoot() => DriveIdentity.Open(pair.LocalRoot, expectedRoot: expected).Dispose();
        bool rootReported=false;
        var relevant=records.Where(r=> {
            if(r.Usn<m.Cursor.NextUsn || (r.Reason&(Content|Create|Delete|Old|New|Links|Reparse|Close))==0) return false;
            if(r.FileId!=expected.FileId) return true;
            rootReported=true;
            return false;
        }).ToArray();
        // Placement can reconcile pins, so check a reported root before placing even the first child.
        if(rootReported) CheckRoot();
        var names=await PlaceRecords(m,relevant,expected,scope,ct);
        var slot=names.Count==0 ? null : m.Activity;
        if(slot!=null) lock(slot) { slot.JournalItems=names.Count; slot.LocalReadToken++; }
        try
        {
            var (seen, folders, hasAbsence) = ReadChanges(m, names, ct);
            if(hasAbsence)
            {
                if(!rootReported) CheckRoot();
                if(m.Owned && BindingLost(m)) return;
            }
            await WalkFolders(m,scope,folders,seen,ct);
            // Advance only after all chunks; cursor-only acknowledgements of unrelated activity would feed the journal.
            if(names.Count!=0) await store.ApplyLocalAsync(pair.Id,seen,next,ct);
            bool resumed;
            lock(pairs) { resumed=m.DiskFull; m.DiskFull=false; m.Cursor=next; Release(m,head=>next.JournalId==head.JournalId && next.NextUsn>=head.NextUsn); }
            if(names.Count!=0 || resumed) m.Changed();
        }
        finally { if(slot!=null) lock(slot) slot.LocalReadToken--; }
    }
    private static (List<LocalSeen> Seen, List<LocalSeen> Folders, bool HasAbsence) ReadChanges(Member m,
        Dictionary<string,(bool Folder,bool Arrival,long? Unread)> names, CancellationToken ct)
    {
        List<LocalSeen> seen=[], folders=[];
        bool hasAbsence=false;
        foreach(var (path,entry) in names)
        {
            using var reading=m.Activity?.At(PairActivityKind.ReadLocal,path);
            ct.ThrowIfCancellationRequested(); LocalSeen item;
            // An item whose place or facts cannot be read is observed unread: one notice for it, retried, cleared by its next change.
            if(entry.Unread is {} id) item=new(path, LocalFacts.Unread(entry.Folder) with { FileId=id });
            else try {
                var composed=PathNames.Composed(path);
                item=path!=composed && LocalStat.Read(Path.Combine(m.Pair.LocalRoot,path)) is {} literal
                    ? new(path,literal) : LocalStat.ReadComposed(m.Pair,composed);
            }
            catch(Exception e) when(LocalErrors.IsFileFailure(e)) { item=new(path,LocalFacts.Unread(entry.Folder)); }
            hasAbsence |= item.Facts==null;
            if(entry.Folder && (item.Facts==null || entry.Arrival && item.Facts is {IsFolder:true, Size:>=0})) folders.Add(item);
            else seen.Add(item);
        }
        return (seen, folders, hasAbsence);
    }

    // An absence under an owned root stands only while the root is still this pair's Cloud Files binding; otherwise retry the page in the next session.
    private bool BindingLost(Member m)
    {
        bool ours; int status=0; Exception? failure=null;
        try { ours = CloudFiles.Binding(m.Pair.LocalRoot,m.Pair.Id,out _,out status) == true; }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is System.Runtime.InteropServices.COMException or InvalidDataException) { ours = false; failure = e; }
        if (ours) return false;
        // The query's own HRESULT tells a missing registration (native error) from a foreign one (S_OK, blank); a failure after
        // an S_OK query is the root identity check that follows it, with that check's own native error.
        int? native = status != 0 ? status : failure == null ? null : Native(failure);
        Retry(m, nameof(CloudFiles.Binding), native);
        return true;
    }
    private async Task WalkFolders(Member m,PathScope scope,List<LocalSeen> folders,List<LocalSeen> seen,CancellationToken ct)
    {
        var pair=m.Pair;
        if(folders.Any(p=>p.Facts!=null))
        {
            // Carry the old folder's exclusions before publishing anything observed beneath its new name.
            await store.ApplyLocalAsync(pair.Id,folders,null,ct);
            foreach(var parent in folders.Where(p=>p.Facts!=null))
            {
                await using var walk=LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,scope,parent,ct,reconcile:m.Reconcile,settings:settings).GetAsyncEnumerator();
                while(true)
                {
                    try { if(!await walk.MoveNextAsync()) break; }
                    // Missing or replaced folders replay the page; only a failed read marks the folder unreadable.
                    catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is InventoryIncompleteException || e is ChangedUnderneathException changed && !PathNames.Comparer.Equals(changed.Path,parent.Path) && changed.Path!=pair.LocalRoot)
                    { seen.Add(new(parent.Path,LocalFacts.Unread(true))); break; }
                    var batch=walk.Current;
                    var rows=batch.Seen.Concat(batch.Unread.Select(row=>new LocalSeen(row.Key,LocalFacts.Unread(row.IsFolder)))).ToArray();
                    await store.ApplyLocalAsync(pair.Id,rows,null,ct); m.Changed();
                }
            }
        }
        else seen.AddRange(folders);
    }
    private async Task<Dictionary<string,(bool Folder,bool Arrival,long? Unread)>> PlaceRecords(Member m,UsnRecord[] relevant,DirectoryIdentity expected,PathScope scope,CancellationToken ct)
    {
        var pair=m.Pair;
        var ids=relevant.SelectMany(r=>new[]{unchecked((long)r.FileId),unchecked((long)r.ParentId)}).Distinct().ToArray();
        var bindings=await store.PathsByLocalIdAsync(pair.Id,ids,ct);
        var names=new Dictionary<string,(bool Folder,bool Arrival,long? Unread)>(PathNames.Comparer);
        foreach(var r in relevant)
        {
            ct.ThrowIfCancellationRequested();
            // The unprivileged journal can omit the leaf even for a rename under a bound parent.
            var unnamedChild=r.Name==null && (r.ParentId==expected.FileId || bindings.Contains(unchecked((long)r.ParentId)));
            IReadOnlyList<string> found=[]; long? unread=null;
            if((r.Reason&Links)!=0 || unnamedChild)
            {
                try { found=IdentityPaths.NamesById(pair.LocalRoot,expected,r.FileId,(r.Reason&Links)!=0,ct); }
                // Any failed lookup of this file that is not gone (NamesById returns gone ids empty) leaves this record's places
                // unconfirmed; a changed root (its path is the pair root) is not this file's failure and replays the page. A file's places keep
                // its id, so the next change through any one name still finds its other names; a folder's keep none (no move may use it).
                // shortcut: an unnamed record with an unbound id has no place to mark, so its file waits for its next journal change; upgrade if that is ever seen to strand a file.
                catch(Exception e) when(LocalErrors.IsFileFailure(e) && !InsufficientSpaceException.IsDiskFull(e) || e is ChangedUnderneathException changed && changed.Path!=pair.LocalRoot)
                { unread=(r.Attributes&FileAttributes.Directory)!=0 ? 0 : unchecked((long)r.FileId); }
            }
            foreach(var path in bindings[unchecked((long)r.FileId)]) Add(names,scope,m,path,r,unread);
            if(PathNames.IsSingleSegment(r.Name))
            {
                IEnumerable<string> parents=r.ParentId==expected.FileId ? [string.Empty] : bindings[unchecked((long)r.ParentId)];
                foreach(var parent in parents) Add(names,scope,m,PathNames.Child(parent,r.Name!),r,unread);
            }
            foreach(var full in found)
                if(PathNames.RelativeUnderLocalRoot(pair.LocalRoot,full) is {} rel) Add(names,scope,m,rel,r,unread);
        }
        return names;
    }
    private static void Add(Dictionary<string,(bool Folder,bool Arrival,long? Unread)> names,PathScope scope,Member m,string path,UsnRecord r,long? unread)
    {
        var folder=(r.Attributes&FileAttributes.Directory)!=0;
        if(path.Length==0 || LocalWalk.LeftOut(scope,path,r.Attributes,unchecked((long)r.FileId),
            (r.Reason&(Create|New))!=0 ? m.Reconcile : null)) return;
        names.Remove(path,out var prior); // Assignment alone would keep the stored key instead of the journal spelling.
        var arrives=prior.Arrival || folder && (r.Reason&(New|Create))!=0;
        names[path]=(folder,arrives,unread); // The latest record decides: a later placeable change reads the item again.
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); Task? task; lock(pairs) task=running;
        try { if(task is not null) await task; } catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }
}
