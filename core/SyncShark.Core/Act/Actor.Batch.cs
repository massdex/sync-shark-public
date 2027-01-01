using static System.Globalization.CultureInfo;
using System.Diagnostics;
using SyncShark.Core.Store;

namespace SyncShark.Core.Act;

// One batch lifetime: partition, run, report and record its steps in order; the small functions share the same step and result lists.
public sealed partial class Actor
{
    private static Side Destination(Op op) => op is Op.Upload or Op.MoveRemote or Op.RenameCaseRemote or Op.RenameRemote or Op.DeleteRemote or Op.CreateRemoteFolder ? Side.Remote : Side.Local;
    private static int Phase(Op op) => op switch {
        // An upload or folder creation at the final spelling could recreate a parent still at its intermediate name.
        Op.RenameCaseRemote=>1,Op.CreateLocalFolder or Op.CreateRemoteFolder=>2,Op.Upload=>3,_ when op.IsMove()=>4,
        Op.DeleteLocal or Op.DeleteRemote=>5,Op.Download or Op.Release or Op.PlaceOnline=>6,_=>0 };

    private static ILookup<Op?,Step> Partition(IReadOnlyList<Step> steps, HashSet<Step> owned)
    {
        var endpoints=new HashSet<string>(); var dependent=new HashSet<string>();
        foreach(var s in steps.Where(s=>Phase(s.Op)!=0))
        {
            endpoints.Add(s.Row.Key);
            if(s.Target!=null) endpoints.Add(s.Other?.Key ?? PathNames.Key(s.Target));
        }
        foreach(var key in endpoints) foreach(var ancestor in PathNames.Ancestors(key))
            if(endpoints.Contains(ancestor)) { dependent.Add(key); dependent.Add(ancestor); }
        return steps.Where(s=>!owned.Contains(s)).ToLookup(s=>Phase(s.Op)==6 && !dependent.Contains(s.Row.Key) ? (Op?)s.Op : null);
    }

    // One action batch holds execution results until store recording; order and cancellation apply to the same steps.
    /// <summary>Runs one action batch; true when a step was held for the feeds. named receives each row this batch recorded a names notice on,
    /// with that note. known has the keys that the feeds' ends answer for, or null for all.</summary>
    public async Task<bool> RunAsync(IReadOnlyList<Step> steps,bool feedsCaughtUp,CancellationToken ct,bool ownedRoot=false,System.Collections.Concurrent.ConcurrentQueue<ItemRow>? named=null,TimeSpan? unreadDelay=null,PathScope? planned=null,HashSet<string>? known=null)
    {
        this.named=named;
        decided=(planned ?? scope()).Rules;
        // Rows under a folder delete belong to it (plan rule 12) while they match their record: FolderDelete removes them whole or walks them
        // itself. Any other goes by its own decision, deepest first, so that a folder it leaves empty can go after it.
        var owners=steps.Where(s=>s.Op==Op.DeleteRemote && s.Row.Remote?.IsFolder==true || s.Op==Op.DeleteLocal && s.Row.Local?.IsFolder==true).Select(s=>(s.Op,s.Row.Key)).ToHashSet();
        var owned=steps.Where(s=>PathNames.Ancestors(s.Row.Key).Any(a=>owners.Contains((s.Op,a))) && Matches(s.Row,Destination(s.Op))).ToHashSet();
        var parts=Partition(steps,owned);
        Exception? full=null; using var stop=new CancellationTokenSource();
        // The first full disk, or the answer that stops the pair, cancels downloads still waiting to open; callbacks run off the throwing thread.
        Func<Exception,bool> diskFull=e=>
        {
            if(!InsufficientSpaceException.IsDiskFull(e) && !RemoteReadStoppedException.StopsPair(e)) return false;
            if(Interlocked.CompareExchange(ref full,e,null)==null) _=stop.CancelAsync();
            return true;
        };
        var spaceExhausted=stop.Token;
        try { return (await Task.WhenAll(parts.Select(RunPart))).Any(held=>held); }
        finally {
#if WINDOWS
            foreach(var kind in Interlocked.Exchange(ref unticked,new()).GroupBy(f=>(f.Error.GetType(),f.Error.HResult)))
                appLog.Result(nameof(ExplorerMarks.Badge),nameof(RecordKind.Failed),kind.First().Path,pair.Id+" "+Text.Get(TextKey.NoticeGroupNotDone,(TextArg.Count,kind.Count().ToString(InvariantCulture)),(TextArg.Reason,kind.First().Path)),kind.First().Error);
#endif
            if(full!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(full);
        }

        async Task<bool> RunPart(IGrouping<Op?,Step> part)
        {
            await Task.Yield();
            bool beside=part.Key.HasValue, held=false;
            var failed=beside ? null : new Dictionary<(Side,string),string?>(); var ensured=beside ? null : new HashSet<string>();
            var groups=part.GroupBy(s=>(phase:Phase(s.Op),depth:Phase(s.Op) switch {2=>s.Row.Path.Count(c=>c=='/'),5=>-s.Row.Path.Count(c=>c=='/'),_=>0},s.Op));
            try
            {
                foreach(var group in groups.OrderBy(g=>g.Key.phase).ThenBy(g=>g.Key.depth))
                {
                    var outcome=await RunGroup(group,failed,ensured,feedsCaughtUp,known,ownedRoot,unreadDelay,spaceExhausted,diskFull,ct);
                    held |= outcome.held;
                    if(outcome.stopped) return held;
                }
                if(failed!=null) await Record(owned.Where(s=>PathNames.Ancestors(s.Row.Key).Any(a=>failed.ContainsKey((Destination(s.Op),a)))).Select(s=>Status(s,RecordKind.Waiting,wait:unreadDelay)).ToList(),ct);
                return held;
            }
            // Rethrows unchanged; the filter records the first full disk so the other parts stop.
            catch(Exception e) when(diskFull(e)) {throw;}
        }
    }

    // One function: the steps of a group fill the same lists of results and of placements still running, and those have ended before the results not saved yet are recorded together,
    // however the group ends. At a stop only what is done is recorded.
    private async Task<(bool held,bool stopped)> RunGroup(IGrouping<(int phase,int depth,Op Op),Step> group,
        Dictionary<(Side,string),string?>? failed,HashSet<string>? ensured,bool feedsCaughtUp,HashSet<string>? known,bool ownedRoot,TimeSpan? unreadDelay,
        CancellationToken spaceExhausted,Func<Exception,bool> diskFull,CancellationToken ct)
    {
        bool held=false, stopped=false; var op=group.Key.Op; var side=Destination(op); var results=new List<Recorded>(); var remote=new List<Step>(); var matching=new List<Step>();
        var placements=op==Op.Download || (failed==null && op==Op.Release) ? new List<Task<Recorded?>>() : null;
        var folders=new HashSet<string>(); var staged=new Dictionary<string,bool>();
        bool Known(Step s)=>known==null || known.Contains(s.Row.Key) && (s.Other==null || known.Contains(s.Other.Key));
        try
        {
            foreach(var s in group)
            {
                if(op==Op.Download && placements is {Count:>0} && LocalFacts.IsPointer(s.Row.Local)) await Drain(placements,results);
                // After a full disk no download or Keep starts in any part; the ordered part's other steps still run.
                if(spaceExhausted.IsCancellationRequested && (failed==null || s.Op==Op.Download)) continue;
                ct.ThrowIfCancellationRequested(); var path=s.Target ?? s.Row.Path;
                using var file=new PairActivitySlot.WorkingFile();
                Recorded? completed=null; Exception? error=null;
                try
                {
                    // What was renamed on the PC, also in its capitals alone, goes on only once the PC was read up to its end: a name before that can be one in between. A new folder at the old place is settled only then too: until that, the number of the last sync tells where the old one went. Each row that can be held here is one of DueBatch.MayWait.
                    if(!(feedsCaughtUp && Known(s)) && (s.Op==Op.DeleteRemote || s.Row is {Local:{IsFolder:true,Size:>=0} now,Base:{IsFolder:true} last} && now.FileId!=last.LocalFileId || s.Op==Op.DeleteLocal && s.Row.Local?.IsFolder==true || s.Op is Op.MoveRemote or Op.RenameCaseRemote || s.Op==Op.MoveLocal && s.Row.Base?.IsFolder==true || s.Op==Op.Download && s.Row.Local?.IsFolder==true))
                    {
                        if(unreadDelay==null) { held=true; continue; }
                        completed=Status(s,RecordKind.Waiting,wait:unreadDelay);
                    }
                    else if(Excluded(s)) completed=Status(s,RecordKind.Waiting);
                    // What the rules hide in Dropbox does not go for an item of its name here: it stays, and that item waits with its notice.
                    else if(op==Op.DeleteRemote && KindChange(s.Row) && scope().Excludes(null,s.Row.Path,s.Row.Remote!.IsFolder)) completed=Status(s,RecordKind.Failed,nameof(TextKey.FailKindDiffers));
                    else if(failed!=null && BelowFailed(s,path,side,failed) is {} below) completed=below;
                    else if(side==Side.Remote && !(s.Op==Op.DeleteRemote && s.Row.Remote?.IsFolder==true)) remote.Add(s);
                    else if(op==Op.Record) matching.Add(s);
                    else if(placements!=null && (op==Op.Release || !LocalFacts.IsPointer(s.Row.Local) && InFolder(folders,On(s.Row,Side.Local))))
                        placements.Add(Finish(s,feedsCaughtUp,ownedRoot,spaceExhausted,side,diskFull,ct));
                    else if(await ApplyLocal(s,file,feedsCaughtUp,ownedRoot,ct,diskFull,failed!=null && op==Op.Release ? default : spaceExhausted,staged) is {} effect) completed=await effect;
                    else if(op==Op.Download && LocalFacts.IsPointer(s.Row.Local)) Advance(1);
                }
                catch(Exception e) when(diskFull(e)) {stopped=true; break;}
                catch(Exception e) when(!ct.IsCancellationRequested) { error=e; completed=Error(s,e,side); }
                if(completed==null) continue;
                if(await Completed(s,side,completed,error,ownedRoot) is {} unsaved) results.Add(unsaved);
            }
            if(op==Op.Record) {
                var settled=new Recorded?[matching.Count]; // As many at once as the PC has processors, the default of ForEachAsync.
                await Parallel.ForEachAsync(Enumerable.Range(0,settled.Length),ct,async (i,_)=>settled[i]=await Finish(matching[i],feedsCaughtUp,ownedRoot,spaceExhausted,side,diskFull,ct));
                results.AddRange(settled.OfType<Recorded>());
            }
            if(!stopped) await SendRemote(op,remote,results,failed,ensured,ownedRoot,ct);
            remote.Clear(); // When the sending breaks off they stay in it: what Dropbox confirmed of them, Submit has recorded.
        }
        finally {
            try { if(placements!=null) await Drain(placements,results); }
            finally {
                if(ct.IsCancellationRequested) results=[..results.Where(Confirmed).ExceptBy(remote.Select(s=>s.Row.Key),r=>r.Read.Key)];
                await RecordGroup(results,ownedRoot,CancellationToken.None);
            }
        }
        if(failed!=null) MarkDependencies(results,op,side,ensured!,failed);
        return (held,stopped);
    }

    private static bool Confirmed(Recorded r) => r.Kind is RecordKind.Synced or RecordKind.Unbase || r.Kind==RecordKind.Refused && r.Remote!=r.Read.Remote;

    private async Task SendRemote(Op op,List<Step> remote,List<Recorded> results,Dictionary<(Side,string),string?>? failed,
        HashSet<string>? ensured,bool ownedRoot,CancellationToken ct)
    {
        if(op is Op.CreateRemoteFolder or Op.Upload) {
            var before=results.Count;
            await EnsureParents(remote,results,failed!,ensured!,ct);
            Advance(results.Count-before);
        }
        var sentBefore=results.Count;
        // A file that has a new name on the PC goes up there first; its move takes it along, or its upload leaves the old name free. One that is back on the PC in the same kind stays.
        if(op==Op.DeleteRemote && remote.Count!=0) {
            var moved=await observed.MovedOutAsync(pair.Id,[..remote.Select(s=>s.Row.Key)],ct);
            results.AddRange(remote.Where(s=>moved.Contains(s.Row.Key)).Select(s=>Status(s,RecordKind.Refused)));
            remote.RemoveAll(s=>moved.Contains(s.Row.Key));
        }
#if WINDOWS
        if(op==Op.Upload && CopiesInDropbox && remote.ToLookup(s=>LocalFacts.IsPointer(s.Row.Local)) is var parts && parts.Contains(true))
        {
            await CopyInDropbox([..parts[true]],results,ownedRoot,ct);
            remote.Clear(); remote.AddRange(parts[false]); // Only now: at a stop they stay listed, because Submit has recorded what Dropbox confirmed.
        }
#endif
        await RemoteBatch(remote,results,ct,ownedRoot);
        Advance(results.Count-sentBefore);
    }

    private static void Advance(int count)
    {
        if(count>0 && PairActivitySlot.Current.Value is {} slot) lock(slot)
            if(slot.Phase is {Kind:PairActivityKind.Apply,ProcessedChanges:{} done} plan)
                slot.Phase=plan with {ProcessedChanges=done+count};
    }

    private async Task<Recorded?> Finish(Step s,bool caught,bool ownedRoot,CancellationToken spaceExhausted,Side side,Func<Exception,bool> diskFull,CancellationToken ct)
    {
        using var file=new PairActivitySlot.WorkingFile();
        Recorded completed; Exception? error=null;
        try {
#if WINDOWS
            if(s is {Op:Op.Record,Note:null,Row.LastError:nameof(TextKey.InfoNewestPcWon)} && CopiesInDropbox && LocalFacts.IsPointer(s.Row.Local) &&
                s.Row is {Base:{} prior,Remote:{} copy} && copy.Id!=prior.RemoteId && copy.Hash!=prior.RemoteHash) s=s with {Note=s.Row.LastError};
#endif
            if(await ApplyLocal(s,file,caught,ownedRoot,ct,diskFull,spaceExhausted) is not {} placement) return null;
            completed=await placement;
        }
        catch(Exception e) when(diskFull(e)) {return null;}
        catch(Exception e) when(!ct.IsCancellationRequested) { error=e; completed=Error(s,e,side); }
        return await Completed(s,side,completed,error,ownedRoot);
    }

    // Tells and counts a finished step and returns what its group still has to save. The notice of a replaced copy is saved at once, so that a crash
    // while the others run does not lose it. When that fails, the group saves it, and tells a failure that lasts.
    private async ValueTask<Recorded?> Completed(Step s,Side side,Recorded completed,Exception? error,bool ownedRoot)
    {
        var reported=Report(s,side,completed,error);
        Advance(1);
        if(!Confirmed(reported) || !NoticeKeys.ReplacedLocal(reported.Note)) return reported;
        try { await RecordGroup([reported],ownedRoot,CancellationToken.None); }
        catch(Exception e)
        {
            log.Line(LogLine.Of(LogLine.StageKind,nameof(store.RecordAsync),s.Row.Path,"",nameof(RecordKind.Failed),e));
            return reported;
        }
        return null;
    }

    // A Save invalidates decisions that take a copy away, even if the path is back in scope by now.
    private bool Stale => !ReferenceEquals(scope().Rules,decided);
    private Task<bool> ConfirmDelete(CancellationToken _) => Task.FromResult(!Stale);

    // A later turn still has to protect the copy a pending removal keeps. What stays on the kept side alone is asked only of a batch, after a Save: a step
    // of the rules in force was decided with them, and one that copies a synced item back comes without its record.
    private bool Excluded(Step s)
    {
        if((s.Op is Op.DeleteLocal or Op.DeleteRemote || s.Op==Op.Download && s.Row.Local!=null) && Stale) return true;
        var path=s.Target ?? s.Row.Path; var folder=s.Row.Local?.IsFolder ?? s.Row.Remote?.IsFolder ?? false;
        var rules=scope();
        return rules.Excludes(s.Row.Path,s.Row.Path,folder) || rules.Excludes(path,path,folder) || s.Op is Op.DeleteLocal or Op.DeleteRemote && rules.Keeps(s.Row) ||
            decided!=null && Stale && s.Row.Base==null && rules.StaysAlone(s.Row.Key,s.Row.Local!=null,s.Row.Remote!=null);
    }

    /// <summary>Renames each target in Dropbox (<see cref="Op.RenameRemote"/> steps) through the effect gate and the move route, and returns
    /// each step's outcome. A successful rename schedules the row for retry; other outcomes leave it unchanged.</summary>
    public async Task<IReadOnlyList<RenameOutcome>> RenameAsync(IReadOnlyList<Step> steps,CancellationToken ct)
    {
        var send=steps.Where(s=>!Excluded(s)).ToList(); var received=new Dictionary<Step,WriteResult?>(); var results=new List<Recorded>();
        await RemoteBatch(send,results,ct,received:received);
        if (results.Count != 0) await store.RecordAsync(pair.Id,results,ct);
        return [.. steps.Select(s=>received.TryGetValue(s,out var reply) ? Reply(reply) : RenameOutcome.Changed)];
    }
    private static RenameOutcome Reply(WriteResult? reply) => reply switch {
        {Outcome:Outcome.Done}=>RenameOutcome.Done, {Outcome:Outcome.Changed}=>RenameOutcome.Changed, {Outcome:Outcome.Transient}=>RenameOutcome.Busy,
        {Outcome:Outcome.Permanent,Error:nameof(TextKey.FailDropboxTooManyFiles)}=>RenameOutcome.TooMany, {Outcome:Outcome.Permanent}=>RenameOutcome.Refused,
        _=>RenameOutcome.Unconfirmed };
    private Recorded RemoteError(Step s,WriteResult w) => w.Outcome switch {
        Outcome.Changed=>Status(s,RecordKind.Refused),Outcome.Lost=>Status(s,RecordKind.Lost),
        Outcome.Transient=>Status(s,RecordKind.Waiting,Limited(w) || w == WriteResult.Cancelled ? null : s.Op.ToString(),w.Wait),
        Outcome.Permanent when s.Op==Op.MoveRemote && w.Error is nameof(TextKey.FailDropboxTooManyFiles)=>Status(s,RecordKind.Split),
        // A move is refused for its new name, so its notice names that one, as in Error.
        _=>Status(s,RecordKind.Failed,w.Error==nameof(TextKey.FailDropboxNameRejected) ? SavedNotice.Of(w.Error,s.Target) : w.Error ?? nameof(TextKey.FailRemoteUnreadable)) };

    // Joins the started placements once: their results go to the group record, also when a stop ended others, and the list is emptied. A Keep
    // holds its file while it transfers, so it waits here for the downloads already started, and a full disk they find stops it.
    private static async Task Drain(List<Task<Recorded?>> started,List<Recorded> results)
    {
        try { await Task.WhenAll(started); }
        finally { results.AddRange(started.Where(t=>t.IsCompletedSuccessfully).Select(t=>t.Result).OfType<Recorded>()); started.Clear(); }
    }

    // An ordinary download into a confirmed folder opens concurrently; the Dropbox transfer limiter bounds how many are in flight.
    // An unconfirmed folder (absent, or an ancestor missing) takes the one-at-a-time path, which creates it or reports why not.
    // A file found in the folder's place prevents this download attempt. The file's own turn decides its notice.
    private bool InFolder(HashSet<string> folders,string path)
    {
        var parent=PathNames.Parent(path);
        if(parent.Length==0 || folders.Contains(parent)) return true;
        try { return files.Read(pair,parent) switch { {IsFolder:true}=>folders.Add(parent), null=>false, _=>throw new ChangedUnderneathException(path) }; }
        catch(Exception e) when(e is UnauthorizedAccessException ||
            e is IOException && (LocalErrors.Missing(e.HResult) || (e.HResult & ushort.MaxValue)==LocalErrors.ErrorAccessDenied)) { return false; }
    }

    // What lies below a folder that failed waits for it. When that folder is refused for good, each new item below it fails with that reason.
    private Recorded? BelowFailed(Step s,string path,Side side,Dictionary<(Side,string),string?> failed)
    {
        foreach(var above in PathNames.Ancestors(path))
            if(failed.TryGetValue((side,PathNames.Key(above)),out var refused))
                return refused!=null && s.Op is Op.CreateRemoteFolder or Op.Upload ? Status(s,RecordKind.Failed,refused) : Status(s,RecordKind.Waiting);
        return null;
    }
    // Why nothing below this folder can go to the cloud: this device or Dropbox refused its name, or the service takes no writes. Null for any other failure, which can pass. Only the reason: a name behind it is the folder's own.
    private static string? NameRefused(string? note) => SavedNotice.Read(note).Reason is (nameof(TextKey.FailNameForbidden) or nameof(TextKey.FailDropboxNameRejected) or nameof(TextKey.FailDriveReadOnly)) and var reason ? reason : null;

    private static void MarkDependencies(List<Recorded> results,Op op,Side side,HashSet<string> ensured,Dictionary<(Side,string),string?> failed)
    {
        foreach(var x in results)
        {
            if(op==Op.CreateRemoteFolder && x.Kind==RecordKind.Synced) ensured.Add(x.Read.Key);
            if(x.Kind is not (RecordKind.Synced or RecordKind.Unbase)) failed[(side,x.Read.Key)]=NameRefused(x.Note);
        }
    }

    private Recorded Report(Step step,Side side,Recorded record,Exception? error=null,bool copied=false)
    {
        if (record.Kind == RecordKind.Failed)
        {
            log.Line(LogLine.Of(nameof(RecordKind.Failed),step.Op.ToString(),record.Read.Path,record.Note ?? "",nameof(RecordKind.Failed),
                WriteResult.LogRefusal(log,step.Op.ToString(),record.Read.Path,error) ? null : error));
            if (record.Note == nameof(TextKey.DownloadIncomplete) &&
                (error is ItemFailedException ? error.InnerException : error)?.Message is { Length: > 0 } message)
                return record with { Note = SavedNotice.Of(record.Note, message) };
        }
        if (record.Kind is not (RecordKind.Synced or RecordKind.Unbase)) return record;
        if (Phase(step.Op) != 0 && record.Note != nameof(TextKey.InfoFolderKept)) log.Line(copied
            ? LogLine.Effect(step.Op.ToString(),record.Read.Path,LogLine.CopiedInDropbox,side.ToString(),null) : EffectLine(step.Op,side,record));
        else if (!string.IsNullOrEmpty(record.Note)) log.Result(step.Op.ToString(),record.Note,record.Read.Path);
        return record;
    }

    internal static string EffectLine(Op op,Side side,Recorded record)
    {
        if (op == Op.Download && record.Recovery is {} copy)
            return LogLine.Effect(nameof(Op.MoveLocal), record.Read.Path, copy.Path, nameof(Side.Local), record.Local?.Size, false);
        var note = SavedNotice.KeptEntry(record.Note) == null ? record.Note ?? "" : SavedNotice.Read(record.Note).Reason!;
        // A deletion has no resulting file; its size belongs to the removed side before the effect.
        var local = op == Op.DeleteLocal ? record.Read.Local : record.Local;
        var remote = op == Op.DeleteRemote ? record.Read.Remote : record.Remote;
        var (folder, size) = side == Side.Local ? (local?.IsFolder, local?.Size) : (remote?.IsFolder, remote?.Size);
        return LogLine.Effect(op.ToString(),record.NewPath ?? record.Read.Path,record.NewPath == null ? note : On(record.Read,side),side.ToString(),size,folder == true);
    }

    private PairRules? decided;
    private System.Collections.Concurrent.ConcurrentQueue<ItemRow>? named;
    private async Task Record(List<Recorded> batch,CancellationToken ct)
    {
        if(batch.Count==0) return;
        var start=Stopwatch.GetTimestamp();
        await store.RecordAsync(pair.Id,batch,ct);
        if(named!=null) foreach(var r in batch) if(r.Kind==RecordKind.Failed && SavedNotice.Read(r.Note).Reason==nameof(TextKey.FailNameForbidden)) named.Enqueue(r.Read with {LastError=r.Note});
        foreach (var record in batch)
            if (record.Note != null && !Confirmed(record) && record.Kind is RecordKind.Refused or RecordKind.Lost or RecordKind.Split or RecordKind.ExportOnly or RecordKind.Waiting)
                log.Result(record.Note, record.Kind.ToString(), record.Read.Path);
        // The move reply names the folder, not the revisions or missing names beneath it.
        if(batch.Any(r=>r.Kind==RecordKind.Lost || r is {Kind:RecordKind.Synced,Other:not null,Read:{Remote:not null,Base.IsFolder:true}})) Relist();
        log.Line(LogLine.Of(LogLine.StageKind,"RecordAsync","",Text.Get(TextKey.RecordStageDetail,
            (TextArg.Count, batch.Count.ToString(InvariantCulture)),
            (TextArg.Elapsed, Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F0", InvariantCulture))),LogLine.EndedOutcome));
    }
    private Task RecordGroup(List<Recorded> results,bool ownedRoot,CancellationToken ct)
    {
        if(ownedRoot) for(int i=0;i<results.Count;i++)
            if(results[i] is {Kind:RecordKind.Synced,Local:{IsFolder:false,Size:>=0} local} record &&
                local.Cloud.HasFlag(LocalFacts.IsPointer(local)?LocalFacts.Pinned:LocalFacts.Unpinned)) results[i]=record with {Again=true};
        return Record(results,ct);
    }
}
