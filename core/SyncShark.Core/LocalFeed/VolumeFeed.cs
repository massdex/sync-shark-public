using SyncShark.Core.Store;

namespace SyncShark.Core.LocalFeed;

public sealed class VolumeFeed(string volumeRoot, IObservedStore store, ILog log) : IAsyncDisposable
{
    // winioctl.h USN_REASON_DATA_*, FILE_CREATE, FILE_DELETE, RENAME_*, HARD_LINK_CHANGE, REPARSE_POINT_CHANGE, CLOSE.
    private const uint Content=7, Create=0x100, Delete=0x200, Old=0x1000, New=0x2000, Links=0x10000, Reparse=0x100000, Close=0x80000000;
    private sealed class Drain
    {
        internal JournalPosition? End;
        internal readonly TaskCompletionSource Done=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Member(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string> stop, Action repair)
    {
        internal readonly PairDef Pair=pair;
        internal readonly Func<PathScope> Scope=scope;
        internal readonly Action Changed=changed, Repair=repair;
        internal readonly Action<string> Stop=stop;
        internal JournalPosition Cursor=start;
        internal readonly List<Drain> Drains=[];
    }
    private readonly Dictionary<string,Member> pairs=[];
    private readonly UsnJournal journal=new();
    private readonly EngineSettings settings=SettingsParser.Load();
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? wake;
    private Task? running;

    public JournalPosition Head() => journal.Current(volumeRoot);
    public void Attach(PairDef pair, Func<PathScope> scope, JournalPosition start, Action changed, Action<string> stop, Action needRepair)
    {
        lock(pairs) { Detach(pair.Id); pairs.Add(pair.Id,new(pair,scope,start,changed,stop,needRepair)); wake?.Cancel(); }
    }
    public void Detach(string pairId)
    {
        lock(pairs) if(pairs.Remove(pairId,out var member)) { foreach(var d in member.Drains) d.Done.TrySetCanceled(); wake?.Cancel(); }
    }
    public Task DrainAsync(string pairId,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock(pairs)
        {
            var member=pairs[pairId]; var drain=new Drain();
            member.Drains.Add(drain); wake?.Cancel(); return drain.Done.Task.WaitAsync(ct);
        }
    }
    public Task RunAsync(CancellationToken ct)
    {
        lock(pairs) return running ??= Task.Run(()=>Pump(ct));
    }
    private async Task Pump(CancellationToken ct)
    {
        var failures=0;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,lifetime.Token);
        try
        {
            while(true)
            {
                stop.Token.ThrowIfCancellationRequested();
                using var interrupt=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                Member[] members; Drain[] requests;
                lock(pairs) { wake=interrupt; members=pairs.Values.ToArray(); requests=members.SelectMany(m=>m.Drains).Where(d=>d.End is null).ToArray(); }
                try
                {
                    if(members.Length==0) { await Task.Delay(Timeout.Infinite,interrupt.Token); continue; }
                    (ulong First,JournalPosition Tail) range;
                    try { range=journal.Retained(volumeRoot); }
                    catch(JournalSourceException e) when(e.NativeError is 0 or UsnJournal.ErrorJournalDeleteInProgress or UsnJournal.ErrorJournalNotActive) { foreach(var m in members) End(m,null); continue; }
                    foreach(var request in requests) request.End=range.Tail;
                    List<Member> valid=[];
                    foreach(var m in members)
                    {
                        try { using var root=DriveIdentity.Open(m.Pair.LocalRoot,expectedRoot:LocalWalk.Expected(m.Pair.Roots!)); }
                        catch(ChangedUnderneathException e) when(e.InnerException is null) { End(m,"FailRootChanged"); continue; }
                        if(m.Cursor.JournalId!=range.Tail.JournalId || m.Cursor.NextUsn<range.First) { End(m,null); continue; }
                        if(m.Cursor.NextUsn>range.Tail.NextUsn) { End(m,"FailDriveRestored"); continue; }
                        CompleteDrains(m); valid.Add(m);
                    }
                    if(valid.Count==0) continue;
                    var start=valid.MinBy(m=>m.Cursor.NextUsn)!.Cursor;
                    var page=await journal.ReadAsync(volumeRoot,start,start==range.Tail ? null : range.Tail,settings.JournalPageBufferBytes,interrupt.Token);
                    if(page.Status is NtfsUsnPageStatus.HistoryLost or NtfsUsnPageStatus.JournalChanged) { foreach(var m in valid) End(m,null); continue; }
                    if(page.Records is null) throw UsnJournal.Failure(page.Status,page.NativeError);
                    var next=start with {NextUsn=page.ConsumedNextUsn};
                    foreach(var m in valid.Where(m=>m.Cursor.NextUsn<next.NextUsn))
                    {
                        lock(pairs) if(pairs.GetValueOrDefault(m.Pair.Id)!=m) continue;
                        try { await Apply(m,page.Records,next,stop.Token); CompleteDrains(m); }
                        catch(ChangedUnderneathException e) when(e.Path==m.Pair.LocalRoot && e.InnerException is null) { End(m,"FailRootChanged"); }

                    }
                    failures=0;
                }
                catch(Exception e) when(LocalErrors.IsFileFailure(e) || e is ChangedUnderneathException or InventoryIncompleteException)
                {
                    if(failures++==0) log.Line(LogLine.Of(nameof(VolumeFeed),nameof(Apply),volumeRoot,e.Message,nameof(Outcome.Transient)));
                    lock(pairs) foreach(var m in members) { foreach(var d in m.Drains) d.Done.TrySetException(e); m.Drains.Clear(); }
                    await settings.Backoff.WaitAsync(settings.Backoff.RetryDelay(failures),settings.Clock,stop.Token);
                }
                catch(OperationCanceledException) when(interrupt.IsCancellationRequested && !stop.IsCancellationRequested) { }
                finally { lock(pairs) wake=null; }
            }
        }
        finally { lock(pairs) foreach(var m in pairs.Values) foreach(var d in m.Drains) d.Done.TrySetCanceled(); }
    }
    private void CompleteDrains(Member m)
    {
        lock(pairs) m.Drains.RemoveAll(d=>d.End is {} end && end.JournalId==m.Cursor.JournalId && end.NextUsn<=m.Cursor.NextUsn && d.Done.TrySetResult());
    }
    private void End(Member m,string? reason)
    {
        lock(pairs) { if(pairs.GetValueOrDefault(m.Pair.Id)!=m) return; Detach(m.Pair.Id); }
        if(reason is null) m.Repair(); else m.Stop(reason);
    }
    private async Task Apply(Member m,IReadOnlyList<UsnRecord> records,JournalPosition next,CancellationToken ct)
    {
        var pair=m.Pair; var scope=m.Scope(); var expected=LocalWalk.Expected(pair.Roots!);
        using var bound=DriveIdentity.Open(pair.LocalRoot,expectedRoot:expected);
        var bindings=new Dictionary<ulong,IReadOnlyList<string>>();
        async Task<IReadOnlyList<string>> Paths(ulong id) => bindings.TryGetValue(id,out var paths) ? paths : bindings[id]=await store.PathsByLocalIdAsync(pair.Id,unchecked((long)id),ct);
        var names=new Dictionary<string,(bool Folder,bool Arrival)>(PathNames.Comparer);
        void Add(string path,UsnRecord r)
        {
            var folder=(r.Attributes&FileAttributes.Directory)!=0;
            if(path.Length==0 || scope.Excludes(path,null,folder) || (!folder && StageNames.IsStage(PathNames.Name(path)))) return;
            var arrives=names.GetValueOrDefault(path).Arrival || folder && (r.Reason&New)!=0;
            if((r.Reason&New)!=0) names.Remove(path); // Keep the new leaf spelling on a case-only rename.
            names[path]=(folder,arrives);
        }
        foreach(var r in records)
        {
            ct.ThrowIfCancellationRequested();
            if(r.Usn<m.Cursor.NextUsn || (r.Reason&(Content|Create|Delete|Old|New|Links|Reparse|Close))==0 || r.FileId==expected.FileId) continue;
            var known=await Paths(r.FileId);
            foreach(var path in known) Add(path,r);
            bool placed=false;
            if(PathNames.IsSingleSegment(r.Name))
            {
                IReadOnlyList<string> parents=r.ParentId==expected.FileId ? [string.Empty] : await Paths(r.ParentId);
                foreach(var parent in parents) { Add(PathNames.Child(parent,r.Name!),r); placed=true; }
            }
            if(!placed || (r.Reason&Links)!=0)
            {
                var (full,aliases)=IdentityPaths.ResolveLinksById(pair.LocalRoot,expected,r.FileId,(r.Reason&Links)!=0,ct);
                foreach(var name in aliases ?? (full is null ? [] : new[]{full}))
                    if(PathNames.RelativeUnderLocalRoot(pair.LocalRoot,name) is {} rel) Add(rel,r);
            }
        }
        List<LocalSeen> seen=[];
        foreach(var (path,entry) in names)
        {
            ct.ThrowIfCancellationRequested(); LocalFacts? facts;
            try { facts=LocalStat.Read(Path.Combine(pair.LocalRoot,path)); }
            catch(Exception e) when(LocalErrors.IsFileFailure(e)) { facts=new(entry.Folder,0,-1,0); }
            seen.Add(new(path,facts));
            if(entry.Folder && facts is null) await store.MarkLocalSubtreeAbsentAsync(pair.Id,PathNames.Key(path),ct);
            if(entry.Arrival && facts is {IsFolder:true, Size:>=0})
                await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,scope,path,ct))
                {
                    var items=batch.Seen.Concat(batch.Unread.Concat(batch.Skipped).Select(row=>new LocalSeen(row.Key,new(row.IsFolder,0,-1,0)))).ToArray();
                    await store.ApplyLocalAsync(pair.Id,items,null,ct);
                }
        }
        // An unrelated volume event must not write the database and thereby generate another event of its own.
        if(seen.Count!=0) await store.ApplyLocalAsync(pair.Id,seen,next,ct);
        m.Cursor=next; if(seen.Count!=0) m.Changed();
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); Task? task; lock(pairs) task=running;
        try { if(task is not null) await task; } catch(OperationCanceledException) when(lifetime.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }
}
