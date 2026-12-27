using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.TestDoubles;
using System.Security.AccessControl;
namespace SyncShark.Core.Tests.LocalFeed;
internal static partial class VolumeFeedChecks
{
    public static async Task Run()
    {
        using(var replayDeadline=new CancellationTokenSource(Check.HangLimit))
        {
            await MatchedActivity(replayDeadline.Token);
            await UnnamedRename(replayDeadline.Token);
            await RenameHalves(replayDeadline.Token);
            await ReplayOutcomes(replayDeadline.Token);
        }
        // A fixture with only a few journal records; the limit ends only a wait for something that never comes.
        using var deadline = new CancellationTokenSource(Check.HangLimit);
        try { await CheckVolume(deadline.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) {
            throw new TimeoutException("VolumeFeedChecks timed out waiting for the journal rename or catch-up boundary");
        }
    }
    private static async Task CheckVolume(CancellationToken ct)
    {
        await LostBinding(ct); await LostBindingOfUnreadFolder(ct); await LostBindingOfUnreadFolder(ct, moved: true);
        await CursorProgress();
        await MoveBeforeWalk(ct);
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var journal=new UsnJournal(); var start=journal.Retained(dir.FullName).Tail;
            var name="probe"; var path=Path.Combine(dir.FullName,name); File.WriteAllText(path,"journal fixture");
            var file=unchecked((ulong)LocalStat.Read(path)!.FileId); var parent=DriveIdentity.Read(dir.FullName).Identity.FileId;
            var end=journal.Retained(dir.FullName).Tail; var position=start; var found=false;
            while(position.NextUsn<end.NextUsn)
            {
                var page=await journal.ReadAsync(dir.FullName,position,end,SettingsParser.Load().JournalPageBufferBytes,ct);
                Check.Require(page.Records is not null && page.ConsumedNextUsn>position.NextUsn && page.ConsumedNextUsn<=end.NextUsn,$"Journal page {page.Status}, native error {page.NativeError}");
                found |= page.Records!.Any(row=>row.FileId==file && row.ParentId==parent && (row.Name==null || row.Name==name));
                position=position with {NextUsn=page.ConsumedNextUsn};
            }
            Check.Require(found,"Hosted NTFS journal did not return the closed fixture's V2 record");
            // The feed alone judges a saved position: beyond the end the drive was put back, which must stop the pair and not start a Repair.
            foreach(var lost in new[]{end with {JournalId=end.JournalId^1},end with {NextUsn=long.MaxValue}})
            {
                var page=await journal.ReadAsync(dir.FullName,lost,null,SettingsParser.Load().JournalPageBufferBytes,ct);
                Check.Require(page is {Status:NtfsUsnPageStatus.Unavailable,Records:null},$"The reader judged the position {lost} itself: {page.Status}, native error {page.NativeError}");
            }
            var pair=LocalWalkChecks.Pair(dir.FullName); var store=new Recorder();
            await using var feed=new VolumeFeed(dir.FullName,store,store);
            var alias=Path.Combine(dir.FullName,"alias"); IdentityPathsChecks.Link(alias,path);
            store.Known[unchecked((long)file)]=[name,"alias"];
            var cursor=feed.Head();
            var observed=new System.Collections.Concurrent.ConcurrentDictionary<string,bool>();
            foreach(var id in new[]{"one","two"})
            {
                var activity=PairActivitySlot.Current.Value=new();
                var member=pair with {Id=id}; await feed.AttachAsync(member,()=>new(member,DriveType.Fixed),cursor,()=>{ lock(activity) observed[id]=activity.LocalReadToken>0 && activity.JournalItems>0; },(_,_)=>throw new InvalidDataException("Unexpected repair"),default);
            }
            File.AppendAllText(path," changed");
            var folder=dir.CreateSubdirectory("staging"); File.WriteAllText(Path.Combine(folder.FullName,"child"),"child");
            Directory.Move(folder.FullName,Path.Combine(dir.FullName,"arrived"));
            var restricted=dir.CreateSubdirectory("pending"); var arrived=Path.Combine(dir.FullName,"MiXeD"); Directory.Move(restricted.FullName,arrived);
            var outside=Directory.CreateTempSubdirectory();
            try
            {
                var other=Path.Combine(outside.FullName,"unrelated"); File.WriteAllText(other,"outside");
                var outsideId=LocalStat.Read(other)!.FileId;
                var originalFile=AclFixture.Deny(other,(uint)FileSystemRights.ReadAttributes);
                try
                {
                    var originalFolder=AclFixture.Deny(arrived,(uint)FileSystemRights.ListDirectory);
                    try
                    {
                        var boundary=feed.Head(); File.AppendAllText(path," final");
                        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct); var running=feed.RunAsync(stop.Token);
                        while(new[]{"one","two"}.Any(id=>!store.Saves.Any(s=>s.Pair==id && s.Position?.NextUsn>boundary.NextUsn))) { ct.ThrowIfCancellationRequested(); if(running.IsCompleted) await running; await Task.Yield(); }
                        stop.Cancel();
                        try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
                        foreach(var id in new[]{"one","two"})
                            Check.Require(observed.GetValueOrDefault(id) && store.Seen.TryGetValue(id,out var rows) && rows.GetValueOrDefault(name)==LocalStat.Read(path) && rows.GetValueOrDefault("alias")==LocalStat.Read(alias) && rows.GetValueOrDefault("arrived/child") is {Size:5},"A member missed a hard link or renamed folder's child");
                        foreach(var id in new[]{"one","two"})
                        {
                            Check.Require(store.Seen[id].GetValueOrDefault("MiXeD") is {IsFolder:true,Size:-1},"Unlistable arrival was not recorded as present and unreadable");
                            Check.Require(store.Lookups.GetValueOrDefault((id,outsideId))>0,"Unrelated file did not reach the journal pass");
                        }
                        Console.WriteLine($"Journal pass: {store.Lookups.Values.Sum()} store ID lookups; {store.Lookups.Where(v=>v.Key.Id==outsideId).Sum(v=>v.Value)} for the unrelated file across both pairs.");
                    }
                    finally { AclFixture.Restore(arrived,originalFolder); }
                }
                finally { AclFixture.Restore(other,originalFile); }
            }
            finally { outside.Delete(true); }
        }
        finally { dir.Delete(true); }
    }
    private static async Task LostBinding(CancellationToken ct)
    {
        using var pc=new Convergence.PcUser(); var root=Directory.CreateDirectory(pc.At("pair")).FullName;
        var pair=LocalWalkChecks.Pair(root); var store=new Recorder(); await using var feed=new VolumeFeed(root,store,store);
        var leaf=Path.Combine(root,"deleted"); File.WriteAllText(leaf,"fixture");
        store.Known[LocalStat.Read(leaf)!.FileId]=["deleted"];
        var loss=new TaskCompletionSource<(string Cause,int? Native)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start=feed.Head(); await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(cause,native)=>loss.TrySetResult((cause,native)),ct,
            stillLinked:()=>throw new System.ComponentModel.Win32Exception(CloudFiles.ReadRootInfo(root,out _,out _)));
        File.Delete(leaf);
        await RunUntil(feed,loss.Task,ct);
        Check.Require(store.Saves.Count==1 && store.Saves.Single().Position==start && store.Seen[pair.Id].Count==0,
            "An absence under a lost binding must not publish rows or advance the cursor");
        // The fixture root has no registration: the callback reports the binding query's own native result, not a blank.
        var (cause,native)=await loss.Task;
        Check.Require(cause==nameof(CloudFiles.Binding) && native==CloudFiles.ReadRootInfo(root,out _,out _) && native!=0,
            "A lost binding must report the Cloud Files query's native result");
    }
    // A folder that was unread is listed whole under a lost binding: what is missing in it proves nothing, so nothing of the listing is stored.
    private static async Task LostBindingOfUnreadFolder(CancellationToken ct, bool moved = false)
    {
        using var pc=new Convergence.PcUser(); var root=Directory.CreateDirectory(pc.At("pair")).FullName;
        var pair=LocalWalkChecks.Pair(root); var store=new Recorder(); await using var feed=new VolumeFeed(root,store,store);
        var folder=Directory.CreateDirectory(Path.Combine(root,"folder")).FullName; var id=LocalStat.Read(folder)!.FileId;
        store.Known[id]=["folder"];
        if (moved)
        {
            var child=Path.Combine(folder,"child"); File.WriteAllText(child,"fixture");
            store.Known[LocalStat.Read(child)!.FileId]=["old"];
        }
        await store.ApplyLocalAsync(pair.Id,[new("folder",LocalFacts.Unread(true,listedId:id))],null,ct);
        var loss=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start=feed.Head(); await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>{},(cause,_)=>loss.TrySetResult(cause),ct,stillLinked:()=>false);
        File.SetAttributes(folder,FileAttributes.Directory|FileAttributes.NotContentIndexed);
        await RunUntil(feed,loss.Task,ct);
        Check.Require(await loss.Task==nameof(CloudFiles.Binding) && !store.Seen[pair.Id].ContainsKey("old") && store.Seen[pair.Id]["folder"] is {Size:-1} && store.Saves.Last(s=>s.Position!=null).Position==start,
            "A listing under a lost binding was stored or advanced the cursor");
    }
    private static async Task CursorProgress()
    {
        using var pc=new Convergence.PcUser(); var root=Directory.CreateDirectory(pc.At("pair")).FullName;
        var pair=LocalWalkChecks.Pair(root); var store=new Recorder(); await using var feed=new VolumeFeed(root,store,store);
        var start=feed.Head(); int notifications=0;
        await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),start,()=>Interlocked.Increment(ref notifications),(_,_)=>throw new InvalidDataException(),default);
        Check.Require(feed.ReachedAsync(pair.Id,start).IsCompletedSuccessfully,"Already observed position blocked");
        File.WriteAllText(pc.At("unrelated"),"advance journal outside pair"); var end=feed.Head();
        var reached=feed.ReachedAsync(pair.Id,end); Check.Require(end.NextUsn>start.NextUsn && !reached.IsCompleted,"Unobserved cursor released early");
        using var stop=new CancellationTokenSource(); var running=feed.RunAsync(stop.Token);
        try { await reached.WaitAsync(Check.HangLimit);
            Check.Require(notifications==0 && feed.CaughtUp(pair.Id,end),"Cursor-only page needed a relevant change");
            Check.Require(!feed.ReachedAsync(pair.Id,end with {JournalId=end.JournalId^1}).IsCompleted,"A different journal satisfied the waiter"); }
        finally {stop.Cancel(); try {await running;} catch(OperationCanceledException) when(stop.IsCancellationRequested){} }
    }
    private static async Task MoveBeforeWalk(CancellationToken ct)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var store=new Recorder();
            await using var feed=new VolumeFeed(dir.FullName,store,store);
            await feed.AttachAsync(pair,()=>new(pair,DriveType.Fixed),feed.Head(),()=>{},(_,_)=>throw new InvalidDataException("Unexpected repair"),default);
            var middle=dir.CreateSubdirectory("middle"); File.WriteAllText(Path.Combine(middle.FullName,"child"),"child");
            var moved=Path.Combine(dir.FullName,"moved"); var unread=false; JournalPosition? beforeMove=null, beforeAbsence=null;
            var renamed=new TaskCompletionSource<JournalPosition>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.Observed=row=>{
                if(row.Path!="middle") return;
                unread |= row.Facts is {Size:<0};
                if(row.Facts==null && beforeMove!=null) beforeAbsence ??= store.Saves.Last(s=>s.Position!=null).Position;
                if(row.Facts is not {Size:>=0} facts || renamed.Task.IsCompleted) return;
                store.Known[facts.FileId]=[row.Path]; // The old name is bound when the stat is saved, before the walk opens it.
                beforeMove=store.Saves.Last(s=>s.Position!=null).Position;
                Directory.Move(middle.FullName,moved); renamed.SetResult(feed.Head());
            };
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct); var running=feed.RunAsync(stop.Token);
            var boundary=await renamed.Task.WaitAsync(ct);
            while(!feed.CaughtUp(pair.Id,boundary)) { ct.ThrowIfCancellationRequested(); if(running.IsCompleted) await running; await Task.Yield(); }
            stop.Cancel(); try { await running; } catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
            var rows=store.Seen[pair.Id];
            Check.Require(beforeMove!=null && beforeAbsence==beforeMove,"The moved folder page advanced its cursor before replay recorded the old name absent");
            Check.Require(!unread && rows["middle"]==null && rows["moved"]==LocalStat.Read(moved) && rows["moved/child"]==LocalStat.Read(Path.Combine(moved,"child")),"A folder moved before its walk must be absent at the old path and readable at the new path");
        }
        finally { dir.Delete(true); }
    }
    // What a listing merges is recorded as one write, and nothing of a listing that is not merged.
    private sealed class Listing(Recorder store,string pair) : IRepairSession
    {
        private readonly List<LocalSeen> rows=[];
        public PathScope Scope => throw new NotSupportedException();
        public Task AddLocalAsync(IReadOnlyList<LocalSeen> batch,CancellationToken ct) { rows.AddRange(batch); return Task.CompletedTask; }
        public Task AddRemoteAsync(IReadOnlyList<RemoteSeen> batch,CancellationToken ct) => throw new NotSupportedException();
        public Task AddDeletedNamesAsync(IReadOnlyList<string> keys,CancellationToken ct) => throw new NotSupportedException();
        public async Task<int> MergeAsync(bool localComplete,bool remoteComplete,CancellationToken ct,JournalPosition? start=null) { await store.ApplyLocalAsync(pair,rows,null,ct); return rows.Count; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Recorder : IObservedStore, ILog
    {
        public Task<(string Entry, string Path)?> RecoveryAsync(string id, string hash, string after, CancellationToken ct) => throw new NotSupportedException();
        internal readonly System.Collections.Concurrent.ConcurrentQueue<(string Pair,JournalPosition? Position)> Saves=new();
        internal readonly Dictionary<long,IReadOnlyList<string>> Known=[];
        internal readonly Dictionary<string,Dictionary<string,LocalFacts?>> Seen=[];
        internal Action<LocalSeen>? Observed;
        public void Line(string text) => Console.WriteLine(text);
        internal readonly Dictionary<(string Pair,long Id),int> Lookups=[];
        public Task<ILookup<long,string>> PathsByLocalIdAsync(string pairId,long[] fileIds,CancellationToken ct)
        {
            foreach(var id in fileIds) Lookups[(pairId,id)]=Lookups.GetValueOrDefault((pairId,id))+1;
            return Task.FromResult(fileIds.SelectMany(id=>(Known.GetValueOrDefault(id) ?? []).Select(path=>(id,path))).ToLookup(r=>r.id,r=>r.path));
        }
        public Task<IReadOnlyList<string>> UnreadFoldersAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task ApplyLocalAsync(string pairId,IReadOnlyList<LocalSeen> seen,JournalPosition? cursor,CancellationToken ct)
        {
            if(!Seen.TryGetValue(pairId,out var rows)) Seen[pairId]=rows=new(PathNames.Comparer);
            foreach(var row in seen) { rows[row.Path]=row.Facts; Observed?.Invoke(row); }
            Saves.Enqueue((pairId,cursor));
            return Task.CompletedTask;
        }
        public Task ForgetLocalCursorAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool?> PinnedAncestorAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<ItemRow> OnlineOnlyListAsync(string pairId, CancellationToken ct, string after = "") => throw new NotSupportedException();
        public Task ApplyRemoteAsync(string pairId, IReadOnlyList<RemoteSeen> seen, string? cursor, CancellationToken ct) => throw new NotSupportedException();
        public Task<IRepairSession> OpenRepairAsync(string pairId, bool firstSync, string? rangeKey, CancellationToken ct) => Task.FromResult<IRepairSession>(new Listing(this, pairId));
        public IAsyncEnumerable<DirtyKey> DirtyKeysAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<JournalPosition?> LocalCursorAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> RemoteCursorAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<ItemRow> SubtreeAsync(string pairId, string key, CancellationToken ct, string after = "") => throw new NotSupportedException();
        public Task<LocalFacts?> LocalAsync(string pairId, string path, CancellationToken ct) => Task.FromResult(Seen.GetValueOrDefault(pairId)?.GetValueOrDefault(path));
        public Task<long?> NextDueAsync(string pairId, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlySet<string>> MovedOutAsync(string pairId, IReadOnlyList<string> keys, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, long>> MovedInDropboxAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> IsDeletedNameAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
        public IAsyncEnumerable<ItemRow> RemovalTargetsAsync(string pairId, string key, CancellationToken ct) => throw new NotSupportedException();
    }
}
