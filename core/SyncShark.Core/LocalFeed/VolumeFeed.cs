using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

/// <summary>The Windows observer: reads the NTFS change journal for every pair on one volume and walks with held handles.</summary>
public sealed class VolumeFeed(string volumeRoot, IObservedStore store, ILog log, EngineSettings settings) : ILocalObserver
{
    // winioctl.h USN_REASON_DATA_*, FILE_CREATE, FILE_DELETE, RENAME_*, HARD_LINK_CHANGE, REPARSE_POINT_CHANGE, CLOSE.
    private const uint Content=7, Create=0x100, Delete=0x200, Old=0x1000, New=0x2000, Links=0x10000, Reparse=0x100000, Close=0x80000000;
    private sealed record Member(PairDef Pair, Func<PathScope> Scope, JournalPosition Start, Action Changed, Action<string,int?> Repair, Func<bool>? StillLinked, Action<string,long,bool>? Reconcile)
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
        var member=new Member(pair,scope,start,changed,repair,stillLinked,reconcile);
        lock(pairs) { if(pairs.Remove(pair.Id,out var old)) Release(old,_=>true); pairs[pair.Id]=member; wake?.Cancel(); }
        return () => member.DiskFull;
    }
    /// <inheritdoc/>
    public void Detach(string id) { lock(pairs) if(pairs.Remove(id,out var m)) { Release(m,_=>true); wake?.Cancel(); } }
    // Call under the pairs lock.
    private static void Release(Member m,Func<JournalPosition,bool> passed)
    {
        foreach(var (head,wait) in m.Waits.Where(w=>passed(w.Key)).ToArray()) { m.Waits.Remove(head); wait.SetResult(); }
    }
    // A failed pass or a stopped pump settles every wait now; each waiter decides from CaughtUp, not after the back-off.
    // Set stalled first: a wait registered after this release reads it (PairLoop.CaughtUpAsync).
    private void ReleaseAll() { lock(pairs) foreach(var m in pairs.Values) Release(m,_=>true); }
    private void Retry(Member m,string cause,int? native=null) { lock(pairs) if(pairs.GetValueOrDefault(m.Pair.Id)==m) { Detach(m.Pair.Id); m.Repair(cause,native); } }
    /// <inheritdoc/>
    public Task RunAsync(CancellationToken ct) { lock(pairs) return running ??= Task.Run(async ()=>{ try { await Pump(ct); } finally { stalled=true; ReleaseAll(); } }); }
    // One function: a journal page is applied to the attached pairs before its cursor advances, and the second read of a failed interval belongs to the same turn.
    private async Task Pump(CancellationToken ct)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        while(!stop.IsCancellationRequested)
        {
            using var interrupt=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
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
                    try { await Apply(m,page.Records,next,interrupt.Token); }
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
        log.Line(LogLine.Of("Wait",nameof(Apply),"","",nameof(Outcome.Transient),e));
        stalled=true; ReleaseAll();
        retries.Failed();
        return retries.WaitAsync(settings.Backoff.RetryDelay,settings.Clock,ct);
    }
    // A journal page must be applied to attached pairs before its cursor advances.
    private async Task Apply(Member m,IReadOnlyList<UsnRecord> records,JournalPosition next,CancellationToken ct)
    {
        PairActivitySlot.Current.Value=m.Activity; // The volume pump serves more than one pair.
        var pair=m.Pair; var expected=LocalWalk.Expected(pair.Roots!);
        void CheckRoot() => DriveIdentity.Open(pair.LocalRoot, expectedRoot: expected).Dispose();
        bool rootReported=false;
        var relevant=records.Where(r=> {
            var counts=(r.Reason&(Delete|Old|New|Links|Reparse|Close))!=0 || (r.Attributes&FileAttributes.Directory)!=0 && (r.Reason&(Content|Create))!=0;
            if(r.Usn<m.Cursor.NextUsn || r.Usn>=next.NextUsn || !counts) return false;
            if(r.FileId!=expected.FileId) return true;
            rootReported=true;
            return false;
        }).ToArray();
        // Check a reported root before placing even the first child.
        if(rootReported) CheckRoot();
        var marks=new List<(string Path,UsnRecord Record)>();
        // The rules as saved when this page begins: an earlier page can have moved one. A page that names nothing in the pair asks for none.
        var scope=new Lazy<PathScope>(m.Scope);
        var (names,stored)=await PlaceRecords(m,relevant,expected,scope,marks,ct);
        var slot=names.Count==0 ? null : m.Activity;
        if(slot!=null) lock(slot) { slot.JournalItems=names.Count; slot.LocalReadToken++; }
        try
        {
            var (seen, folders, hasAbsence) = ReadChanges(m, names, relevant, scope, ct);
            if(hasAbsence)
            {
                if(!rootReported) CheckRoot();
                if(BindingLost(m)) return;
            }
            if(await WalkFolders(m,scope,folders,seen,stored,ct) is not {} read) return;
            seen=read;
            // Advance only after all chunks; cursor-only acknowledgements of unrelated activity would feed the journal.
            if(names.Count!=0) scope=new(await store.ApplyLocalAsync(pair.Id,seen,next,scope.Value,ct));
            // Explorer's marks go by the rules as the page leaves them, as its listings do: a left-out item keeps its mark where it is now.
            if(m.Reconcile!=null) foreach(var (path,r) in marks)
                LocalWalk.MatchPin(scope.Value,path,r.Attributes,unchecked((long)r.FileId),LocalWalk.LeftOut(scope.Value,path,(r.Attributes&FileAttributes.Directory)!=0).Excluded,m.Reconcile);
            bool resumed;
            lock(pairs) { resumed=m.DiskFull; m.DiskFull=false; m.Cursor=next; Release(m,head=>next.JournalId==head.JournalId && next.NextUsn>=head.NextUsn); }
            if(names.Count!=0 || resumed) m.Changed();
        }
        finally { if(slot!=null) lock(slot) slot.LocalReadToken--; }
    }
    private static (List<LocalSeen> Seen, List<LocalSeen> Folders, bool HasAbsence) ReadChanges(Member m,
        Dictionary<string,(bool Folder,bool Arrival,long FileId,bool Unplaced)> names, UsnRecord[] relevant, Lazy<PathScope> scope, CancellationToken ct)
    {
        List<LocalSeen> seen=[], folders=[];
        bool hasAbsence=false;
        // What the page says left its name, or has another one too.
        var left=relevant.Where(r=>(r.Reason&(Old|Delete|Links))!=0).Select(r=>unchecked((long)r.FileId)).Concat(names.Values.CountBy(n=>n.FileId).Where(n=>n.Value>1).Select(n=>n.Key)).ToHashSet();
        foreach(var (path,entry) in names)
        {
            using var reading=m.Activity?.At(PairActivityKind.ReadLocal,path);
            ct.ThrowIfCancellationRequested(); LocalSeen item;
            // An item whose place or facts cannot be read is observed unread with its id: one notice for it, retried, cleared by its next change.
            LocalSeen Unread() => new(path, LocalFacts.Unread(entry.Folder) with { FileId=entry.FileId });
            if(entry.Unplaced) item=Unread();
            else try {
                var composed=PathNames.Composed(path);
                item=path!=composed && LocalStat.Read(Path.Combine(m.Pair.LocalRoot,path)) is {} literal
                    ? new(path,literal) : LocalStat.ReadComposed(m.Pair,composed);
            }
            catch(Exception e) when(LocalErrors.IsFileFailure(e)) { item=!entry.Folder && scope.Value.IsRuleRoot(PathNames.Key(path)) && StandsElsewhere(m.Pair,path,entry.FileId,ct) ? new(path,null) : Unread(); }
            // Another item has the name already, and the page does not know where this one went: a page behind it tells of both together.
            if(item.Facts is {} read && read.FileId!=entry.FileId && !left.Contains(entry.FileId)) continue;
            hasAbsence |= item.Facts==null;
            if(entry.Folder && (item.Facts==null || entry.Arrival && item.Facts.IsFolder)) folders.Add(item);
            else seen.Add(item);
        }
        return (seen, folders, hasAbsence);
    }

    // A left-out file whose old name cannot be read is gone only when Windows names it elsewhere in the pair and nowhere at this name; every other file stays unread.
    private static bool StandsElsewhere(PairDef pair,string path,long fileId,CancellationToken ct)
    {
        IReadOnlyList<string> names;
        try { names=IdentityPaths.NamesById(pair.LocalRoot,LocalWalk.Expected(pair.Roots!),unchecked((ulong)fileId),enumerateLinks:true,ct); }
        catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException) { return false; }
        var places=names.Select(name=>IdentityPaths.PlaceInPair(pair,name)).Where(place=>place is not null).ToArray();
        return places.Length!=0 && !places.Any(place=>PathNames.Same(place,path));
    }

    // A lost link invalidates the absence, not the journal. Replay from the saved position next session.
    private bool BindingLost(Member m)
    {
        int? native = null;
        try { if (m.StillLinked?.Invoke() != false) return false; }
        catch (Exception e) when (LocalErrors.IsFileFailure(e) || e is System.Runtime.InteropServices.COMException or InvalidDataException)
        { native = LocalErrors.NativeError(e); }
        Retry(m, nameof(CloudFiles.Binding), native);
        return true;
    }
    // What is listed as unread, what is stored before any listing, and what is stored after all of them.
    private async Task<(List<LocalSeen> Unlisted,List<LocalSeen> First,List<LocalSeen> Last)> Arrange(PairDef pair,List<LocalSeen> folders,List<LocalSeen> seen,ILookup<long,string> bindings,CancellationToken ct)
    {
        // A folder stored as unread is listed at its next change and stays unread until then, so nothing it held counts as deleted.
        // One that is not stored yet arrives now, whatever its record says. One that arrives with a number stored under another name was renamed:
        // it is unread too, whatever has its old name now. So is one at the name of another stored folder, unless that one arrives elsewhere in this
        // page and waits there. It is listed first: while it is unread, what this page moved out of the old folder would count as new.
        List<LocalSeen> last=[], unlisted=[], first=[];
        // Both names of a moved item are stored in one write: only there does its exclusion follow it. The end of another name is stored last, a folder's
        // too: a listing can find the item under a name that this page left out, and it knows the item by the number stored with its old name.
        var moved=new HashSet<string>(PathNames.Comparer);
        foreach(var item in folders.Concat(seen))
            foreach(var name in item.Facts is {} read ? bindings[read.FileId].Where(name=>!PathNames.Same(name,item.Path)) : []) { moved.Add(item.Path); moved.Add(name); }
        foreach(var (item,arrives) in folders.Select(p=>(p,true)).Concat(seen.Select(p=>(p,false))))
        {
            if(item.Facts is not {IsFolder:true,Size:>=0} facts) { (arrives && item.Facts!=null || moved.Contains(item.Path) ? first : last).Add(item); continue; }
            var stored=arrives && moved.Contains(item.Path) ? null : await store.LocalAsync(pair.Id,item.Path,ct);
            if(stored is {IsFolder:true} && stored.FileId!=facts.FileId) { unlisted.Insert(0,item); continue; }
            IEnumerable<string> known=arrives || stored==null ? (await store.PathsByLocalIdAsync(pair.Id,[facts.FileId],ct))[facts.FileId] : [];
            (stored is {Size:<0} || known.Any(name=>!PathNames.Same(name,item.Path)) ? unlisted : arrives || stored==null ? first : last).Add(item);
        }
        return (unlisted,first,last);
    }
    // Returns what is stored together with the new journal position, or null when the root is no longer this pair's binding.
    private async Task<List<LocalSeen>?> WalkFolders(Member m,Lazy<PathScope> scope,List<LocalSeen> folders,List<LocalSeen> seen,ILookup<long,string> bindings,CancellationToken ct)
    {
        var pair=m.Pair;
        var (unlisted,first,last)=await Arrange(pair,folders,seen,bindings,ct);
        LocalSeen[] walked=[..unlisted,..first.Where(p=>p.Facts is {IsFolder:true,Size:>=0})];
        static bool Within(string path,HashSet<string> places) => PathNames.Ancestors(PathNames.Key(path)).Any(places.Contains);
        // A folder in another one of these is listed as part of it.
        var places=walked.Select(p=>PathNames.Key(p.Path)).ToHashSet();
        var there=walked.Length==0 ? [] : await StillThere(pair,scope.Value.Exclusions.Select(e=>e.Path).Where(path=>Within(path,places)),ct);
        // What moved into a folder that waits for its listing waits with it: until then its old name must not count as deleted.
        var unlistedKeys=unlisted.Select(p=>PathNames.Key(p.Path)).ToHashSet();
        var waiting=unlisted.Concat(first.Where(p=>p.Facts is {Size:>=0} && Within(p.Path,unlistedKeys))).Select(p=>p.Path).ToHashSet(PathNames.Comparer);
        // A parent is always stored before what is in it: another folder at a stored name clears everything below that name.
        first=[..unlisted.Concat(first).Concat(there).Select(p=>waiting.Contains(p.Path) ? p with {Facts=LocalFacts.Unread(p.Facts!.IsFolder,listedId:p.Facts.FileId)} : p).OrderBy(p=>PathNames.Key(p.Path).Length)];
        if(walked.Length!=0)
        {
            // Carry the old folder's exclusions before publishing anything observed beneath its new name. A folder that is still unread is
            // published with its number first: if it is another folder, the old tree goes before the listing, never what the listing found.
            // The listings go by the rules as this write leaves them: what has the old name of a left-out item now is not left out for it.
            scope=new(await store.ApplyLocalAsync(pair.Id,first,null,scope.Value,ct));
            for(var i=0;i<walked.Length;i++)
            {
                var parent=walked[i];
                if(Within(parent.Path,places) || scope.Value.Hides(parent.Path,null,true)) continue;
                LocalSeen? unread=null;
                var listed=new Dictionary<string,LocalSeen>(PathNames.Comparer);
                // A folder that was unread is stored as a scan stores a range: whole, and what it held before and no longer holds is gone.
                await using var listing=i<unlisted.Count ? await store.OpenRepairAsync(pair.Id,false,PathNames.Key(parent.Path),ct) : null;
                if(listing!=null) await listing.AddLocalAsync([parent],ct);
                await using var walk=LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,scope.Value,parent,ct,reconcile:m.Reconcile,settings:settings).GetAsyncEnumerator();
                while(true)
                {
                    try { if(!await walk.MoveNextAsync()) break; }
                    // Missing or replaced folders replay the page; only a failed read marks the folder unreadable.
                    catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is InventoryIncompleteException || e is ChangedUnderneathException changed && !PathNames.Comparer.Equals(changed.Path,parent.Path) && changed.Path!=pair.LocalRoot)
                    { unread=new(parent.Path,LocalFacts.Unread(true,listedId:parent.Facts!.FileId)); break; }
                    var batch=walk.Current;
                    var rows=batch.Seen.Concat(batch.Unread).ToArray();
                    if(await MovedBehind(pair,rows,ct) is {Count:>0} moved)
                    {
                        if(BindingLost(m)) return null;
                        waiting.UnionWith(moved.Where(p=>p.Facts!=null).Select(p=>p.Path));
                        scope=new(await store.ApplyLocalAsync(pair.Id,moved,null,scope.Value,ct));
                    }
                    if(listing!=null) { await listing.AddLocalAsync(rows,ct); continue; }
                    // What waits counts as read only once all of this listing is stored; what cannot be read after all stays unread.
                    foreach(var row in rows.Where(r=>waiting.Contains(r.Path)))
                        if(row.Facts is {Size:>=0}) listed[row.Path]=row; else listed.Remove(row.Path);
                    await store.ApplyLocalAsync(pair.Id,listed.Count==0 ? rows : [..rows.Where(r=>!listed.ContainsKey(r.Path))],null,ct); m.Changed();
                }
                if(unread!=null) { last.Add(unread); continue; }
                if(listing==null) { last.AddRange(listed.Values); continue; } // An arrived folder is stored already.
                if(BindingLost(m)) return null;
                await listing.MergeAsync(true,false,ct); m.Changed();
                last.Add(parent); // With the end of its old name: rules of an old name without a number follow the number that arrives with it.
            }
        }
        else last.AddRange(first);
        return last;
    }
    // What is left out below a folder of the page and still has its stored number there is named in the write that stores the folder: another folder
    // at a stored name clears what was below it, and the exclusion would go with the folder that had the name before.
    private async Task<IEnumerable<LocalSeen>> StillThere(PairDef pair,IEnumerable<string> paths,CancellationToken ct)
    {
        List<LocalSeen> found=[];
        foreach(var path in paths)
        {
            try { if(LocalStat.Read(pair,path) is {Facts.FileId:not 0} item) found.Add(item); }
            catch(Exception e) when(LocalErrors.IsFileFailure(e)) { } // Not known to be there: the listing stores it as unread.
        }
        if(found.Count==0) return [];
        var stored=await store.PathsByLocalIdAsync(pair.Id,[..found.Select(item=>item.Facts!.FileId)],ct);
        return found.Where(item=>stored[item.Facts!.FileId].Any(name=>PathNames.Same(name,item.Path)));
    }
    // What a listing finds while it is stored under a name it no longer has was moved by a change behind this page. Both its names go into one write,
    // the new one unread until the listing is stored. Its number at the new name proves that it is not deleted.
    private async Task<List<LocalSeen>> MovedBehind(PairDef pair,IReadOnlyList<LocalSeen> rows,CancellationToken ct)
    {
        var stored=await store.PathsByLocalIdAsync(pair.Id,[..rows.Select(r=>r.Facts!.FileId).Where(id=>id!=0)],ct);
        List<LocalSeen> gone=[], found=[];
        foreach(var row in rows.Where(r=>r.Facts is {Size:>=0}))
            foreach(var name in stored[row.Facts!.FileId].Where(name=>!PathNames.Same(name,row.Path)))
            {
                try { if(LocalStat.Read(pair,name).Facts?.FileId==row.Facts.FileId) continue; }
                catch(Exception e) when(LocalErrors.IsFileFailure(e)) { continue; } // Not known to be gone: the change that moved it tells.
                gone.Add(new(name,null)); found.Add(row with {Facts=LocalFacts.Unread(row.Facts.IsFolder,listedId:row.Facts.FileId)});
            }
        return [..gone,..found];
    }
    // One function: all records of a page are placed against the same stored names, and one answer for an item's number serves every record of it in the page.
    private async Task<(Dictionary<string,(bool Folder,bool Arrival,long FileId,bool Unplaced)> Names,ILookup<long,string> Bindings)> PlaceRecords(Member m,UsnRecord[] relevant,DirectoryIdentity expected,Lazy<PathScope> scope,List<(string Path,UsnRecord Record)> marks,CancellationToken ct)
    {
        var pair=m.Pair;
        var ids=relevant.SelectMany(r=>new[]{unchecked((long)r.FileId),unchecked((long)r.ParentId)}).Distinct().ToArray();
        var bindings=await store.PathsByLocalIdAsync(pair.Id,ids,ct);
        var names=new Dictionary<string,(bool Folder,bool Arrival,long FileId,bool Unplaced)>(PathNames.Comparer);
        // In a page in which a folder arrives, the stored name of a parent can be missing or old.
        var folderArrives=relevant.Any(r=>(r.Attributes&FileAttributes.Directory)!=0 && (r.Reason&(Create|New))!=0);
        // One answer serves the whole page: a name that changes after it has a record behind this page. A failed lookup is not kept.
        var looked=new Dictionary<(ulong FileId,bool Links),IReadOnlyList<string>>();
        foreach(var r in relevant)
        {
            ct.ThrowIfCancellationRequested();
            // A record's name, which only an administrator gets, is the one it had then. Where the item is now is asked by its number.
            var child=r.ParentId==expected.FileId || bindings.Contains(unchecked((long)r.ParentId));
            var links=(r.Reason&Links)!=0;
            // A stored item that moved: only Windows knows where it is now, at any depth.
            var moved=folderArrives && (r.Reason&New)!=0 && bindings.Contains(unchecked((long)r.FileId));
            IReadOnlyList<string>? found=null; bool unplaced=false;
            if((links || child || moved) && !looked.TryGetValue((r.FileId,links),out found))
            {
                try { looked[(r.FileId,links)]=found=IdentityPaths.NamesById(pair.LocalRoot,expected,r.FileId,links,ct); }
                // Any failed lookup of this file that is not gone (NamesById returns gone ids empty) leaves this record's places
                // unconfirmed; a changed root (its path is the pair root) is not this file's failure and replays the page. The places keep
                // its id, so the next change through any one name still finds the others.
                // shortcut: an unnamed record with an unbound id has no place to mark, so its file waits for its next journal change; with this change the close is the only try for such a file; upgrade if that is ever seen to strand a file.
                catch(Exception e) when(LocalErrors.IsFileFailure(e) && !InsufficientSpaceException.IsDiskFull(e) || e is ChangedUnderneathException changed && changed.Path!=pair.LocalRoot)
                { unplaced=true; }
            }
            foreach(var path in bindings[unchecked((long)r.FileId)]) Add(names,scope,marks,path,r,unplaced);
            if(PathNames.IsSingleSegment(r.Name))
            {
                IEnumerable<string> parents=r.ParentId==expected.FileId ? [string.Empty] : bindings[unchecked((long)r.ParentId)];
                foreach(var parent in parents) Add(names,scope,marks,PathNames.Child(parent,r.Name!),r,unplaced);
            }
            foreach(var full in found ?? [])
                if(IdentityPaths.PlaceInPair(pair,full) is {} rel) Add(names,scope,marks,rel,r,unplaced);
        }
        return (names,bindings);
    }
    private static void Add(Dictionary<string,(bool Folder,bool Arrival,long FileId,bool Unplaced)> names,Lazy<PathScope> scope,List<(string Path,UsnRecord Record)> marks,string path,UsnRecord r,bool unplaced)
    {
        if(path.Length==0) return;
        var folder=(r.Attributes&FileAttributes.Directory)!=0;
        if((r.Reason&(Create|New))!=0) marks.Add((path,r));
        if(LocalWalk.LeftOut(scope.Value,path,folder).Hidden) return;
        names.Remove(path,out var prior); // Assignment alone would keep the stored key instead of the journal spelling.
        var arrives=prior.Arrival || folder && (r.Reason&(New|Create))!=0;
        names[path]=(folder,arrives,unchecked((long)r.FileId),unplaced); // The latest record decides: a later placeable change reads the item again.
    }
    /// <summary>Stops the reader and waits until it has ended.</summary>
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); Task? task; lock(pairs) task=running;
        try { if(task is not null) await task; } catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }
}
