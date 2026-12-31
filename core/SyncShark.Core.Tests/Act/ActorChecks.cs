using SyncShark.Cases.Tests.Convergence;
using static System.Net.HttpStatusCode;
using System.Collections.Concurrent;
using SyncShark.Cli.Shared;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    private sealed class Sink : ILog { public void Line(string text) { } }
    internal sealed class Provider : IRemoteWriter, IRemoteReader
    {
        internal readonly List<DeleteItem> Deletes=[];
        internal readonly List<MoveItem> Moves=[];
        internal string MoveError=nameof(TextKey.FailDropboxTooManyFiles);
        internal Outcome DeleteOutcome = Outcome.Changed;
        public int UploadBatchMaximum => throw new InvalidOperationException();
        internal int Downloads { get; private set; }
        internal Func<CancellationToken,Task>? AdmitRestore;
        async Task<T> IRemoteReader.WithTransferAsync<T>(Func<Task<T>> work, CancellationToken ct)
        {
            if (AdmitRestore != null) await AdmitRestore(ct);
            ct.ThrowIfCancellationRequested();
            return await work();
        }
        internal byte[]? DownloadBytes;
        internal Action? Paused;
        internal Func<string,string,Task<Stream>>? Open;
        // Stands in for the transfer limiter's wait, which ends early when the open is cancelled.
        internal Func<string,CancellationToken,Task>? Admit;
        internal Func<DeleteItem,Task<WriteResult>>? Delete;
        internal Func<UploadItem,Task<WriteResult>>? Upload;
        internal Func<Task>? BeforeFresh;
        internal Outcome? CreateParent;
        internal RemoteFacts? Fresh;
        // Answers a read by its address, so a check can tell an ID read from a path read.
        internal Func<string,RemoteFacts?>? Seen;
        internal Func<MoveItem,WriteResult>? Move;
        internal Dictionary<string,byte[]> History = new();
        string IRemoteReader.Provider => "fixture";
        public IRemoteReader ForObserver() => this;
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
        public async Task<Stream> DownloadAsync(string path,string rev,CancellationToken ct)
        {
            if(Admit!=null) await Admit(path,ct);
            Downloads++; ct.ThrowIfCancellationRequested();
            if(Open!=null) return await Open(path,rev);
            var bytes=DownloadBytes ?? (History.TryGetValue(rev,out var saved)?saved:throw new FileNotFoundException(rev));
            return Paused is {} paused ? new GatedBody(bytes,paused) : new MemoryStream(bytes);
        }
        public Task<(string FolderId,string NamespaceId)> RootIdAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public async Task<RemoteSeen> ReadOneAsync(string path,CancellationToken ct) { if(BeforeFresh!=null) await BeforeFresh(); return new(path,Seen!=null ? Seen(path) : Fresh); }
        public IAsyncEnumerable<RemotePage> ListAsync(string path,bool deleted,CancellationToken ct)=>throw new InvalidOperationException();
        internal Func<string,IAsyncEnumerable<RemotePage>>? Children;
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) => Children?.Invoke(path) ?? throw new NotSupportedException();
        public Task<RemotePage> ContinueAsync(string cursor,CancellationToken ct,bool retry=true)=>throw new InvalidOperationException();
        public Task<bool> WaitForChangeAsync(string cursor,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<DeletionRecord?> LastDeletionAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public IContentHash NewHash()=>new SyncShark.Dropbox.ContentHash();
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items,CancellationToken ct)
        {
            Deletes.AddRange(items);
            return Reply(items.Select(Delete ?? (async item=>await FakeDropbox.Stopped(item,ct) ?? new WriteResult(DeleteOutcome,null,null,null))));
        }
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items,CancellationToken ct)
        {
            Moves.AddRange(items);
            return Task.FromResult<IReadOnlyList<WriteResult>>(items.Select(i=>Move?.Invoke(i) ?? new WriteResult(Outcome.Permanent,null,MoveError,null)).ToList());
        }
        private static async Task<IReadOnlyList<WriteResult>> Reply(IEnumerable<Task<WriteResult>> replies)=>await Task.WhenAll(replies);
        public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items,CancellationToken ct)=>Reply(items.Select(Upload ?? throw new InvalidOperationException()));
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> paths,CancellationToken ct)=>CreateParent is {} outcome ? Task.FromResult<IReadOnlyList<WriteResult>>(paths.Select(_=>new WriteResult(outcome,null,null,null)).ToArray()) : throw new InvalidOperationException();
    }
    private static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    // When the watchdog ends the wait, the failure names what was not observed; when the work that brings it ends first, that work's failure is reported at once.
    private static async Task Until(Func<bool> observed,CancellationToken watchdog,Task? from=null,[System.Runtime.CompilerServices.CallerArgumentExpression(nameof(observed))] string awaited="")
    {
        while(true)
        {
            var ended=from is {IsCompleted:true}; // Read first: the work may bring it and then end.
            if(observed()) return;
            if(ended) { await from!; throw new InvalidDataException("Ended without it: "+awaited); }
            if(watchdog.IsCancellationRequested) throw new TimeoutException($"Not within {Check.HangLimit}: {awaited}");
            await Task.Yield();
        }
    }
    private sealed class HeldBody(byte[] bytes,TaskCompletionSource entered,Task release) : MemoryStream(bytes,false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            entered.TrySetResult(); await release.WaitAsync(ct); return await base.ReadAsync(buffer,ct);
        }
    }
    // Windows drops online-only files when the pair loses its registration. One that could not be read when last seen is put back like the others,
    // so that its absence is no deletion. One that cannot be looked at loses its record: gone afterwards, it is put back and not deleted in Dropbox;
    // still there, it gets its record again from its equal version, without a download.
    private static Task UnreadOnlineOnly() => OnClock(async (unused, db, clock, reader, _) =>
    {
        clock.AdvanceSave();
        var pair = unused with { Id = Guid.NewGuid().ToString("N") }; const string name = "file"; var full = Path.Combine(pair.LocalRoot,name);
        await db.Pairs.AddAsync(pair,default);
        var version = Version([1, 2, 3]);
        const string inner = "closed/inner"; var closed = Path.Combine(pair.LocalRoot,"closed"); Directory.CreateDirectory(closed);
        var actor = new Actor(pair,() => new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),reader,reader,EvenBackoff(),new Sink(),clock,() => { });
        ItemRow Row() => db.Pairs.Find(pair.Id,PathNames.Key(name))!;
        ItemRow Inner() => db.Pairs.Find(pair.Id,PathNames.Key(inner))!;
        Step Next(string? hash = null) => SyncShark.Core.Decide.Decider.For(new(Row(),null,clock.GetUtcNow(),hash,false,null,null,SettingsParser.Load().CaseRenameSuffix,WantOnline:true));
        void Drop(string path) { using var held = NativeWrites.Open(path,LocalNative.ReadAttributes | LocalNative.DeleteAccess,FileShare.Read); NativeWrites.Discard(held); }
        CloudFiles.Register(pair);
        try
        {
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(name,version)],null,default);
            await actor.RunAsync([new(Op.PlaceOnline,Row())],true,default,true);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,LocalStat.Read(full))],null,default);
            var pointer = Row().Local!;
            Check.Require(LocalFacts.IsPointer(pointer),"The file was not online-only at the start");
            // The refusal is new, so the row still holds what was read before.
            var denied = TestDoubles.AclFixture.Deny(full,TestDoubles.AclFixture.MetadataAccess);
            try { await actor.RestoreAsync(default); } finally { TestDoubles.AclFixture.Restore(full,denied); }
            Check.Require(LocalStat.Read(full) == pointer,"A file that can no longer be looked at was changed");
            // Windows takes it off only now, and the scan can read its folder again.
            Drop(full); await db.Observed.ApplyLocalAsync(pair.Id,[new(name,null)],null,default);
            var next = Next();
            Check.Require(next.Op == Op.PlaceOnline,$"A file that could not be looked at and is gone gets {next.Op}");
            await actor.RunAsync([next],true,default,true); pointer = LocalStat.Read(full)!;
            Check.Require(LocalFacts.IsPointer(pointer) && Row() is { Base: not null } placed && placed.Local == pointer,"A file that was gone was not put back");
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,LocalFacts.Unread(false,listedId:pointer.FileId))],null,default);
            var rights = TestDoubles.AclFixture.Deny(full,TestDoubles.AclFixture.MetadataAccess);
            try { await actor.RestoreAsync(default); } finally { TestDoubles.AclFixture.Restore(full,rights); }
            Check.Require(LocalStat.Read(full) == pointer && Row() is { Local.Size: -1, Base: null },"A file that could not be looked at was changed or kept its record");
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,pointer)],null,default);
            var ready = await actor.PrepareAsync([Next()],default);
            await actor.RunAsync([Next(ready.Single().LocalHash)],true,default,true);
            Check.Require(LocalStat.Read(full) == pointer && Row() is { Base: not null } again && again.Local == pointer,"A file that can be looked at again did not get its record from its equal version");
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,LocalFacts.Unread(false,listedId:pointer.FileId))],null,default);
            // Another one is gone from a folder that cannot be opened. It comes first, and is no reason to leave out the rest: it loses its record, so
            // that its absence is no deletion.
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(inner,version with { Id = "inner", Rev = "inner" })],null,default);
            await actor.RunAsync([new(Op.PlaceOnline,Inner())],true,default,true);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(inner,LocalStat.Read(Path.Combine(closed,"inner")))],null,default);
            Check.Require(LocalFacts.IsPointer(Inner().Local) && Inner().Base != null,"The second file was not online-only at the start");
            Drop(full); Drop(Path.Combine(closed,"inner"));
            Check.Require(!File.Exists(full) && !File.Exists(Path.Combine(closed,"inner")),"The fixture did not take the files off the PC");
            rights = TestDoubles.AclFixture.Deny(closed,TestDoubles.AclFixture.MetadataAccess);
            try { await actor.RestoreAsync(default); } finally { TestDoubles.AclFixture.Restore(closed,rights); }
            Check.Require(Inner() is { Base: null, Remote: not null } && LocalStat.Read(Path.Combine(closed,"inner")) == null,"A file that could not be put back kept its record");
            Check.Require(LocalFacts.IsPointer(LocalStat.Read(full)) && reader.Downloads == 0 && reader.Deletes.Count == 0,"An online-only file that was unread when Windows dropped it was not put back");
        }
        finally { CloudFiles.Unregister(pair.Id); }
    });
    internal static async Task LongPathReplacement()
    {
        using var pc=new PcUser();
        var pair=LocalWalkChecks.Pair(pc.Root); var name="leaf";
        while(Path.Combine(pair.LocalRoot,name).Length<=260) name="long-folder/"+name;
        using var target=new HeldTarget(pair,name,true);
        var original=RandomNumberGenerator.GetBytes(32); File.WriteAllBytes(target.Full,original);
        var winner=RandomNumberGenerator.GetBytes(32); using var hash=new SyncShark.Dropbox.ContentHash(); hash.Append(winner);
        using var incoming=new MemoryStream(winner); using var verify=new SyncShark.Dropbox.ContentHash();
        await pc.Files.Place(pair,name,new(false,"id","rev",hash.Finish(),winner.Length,1),LocalStat.Read(target.Full),incoming,verify,()=>Task.FromResult(false),default);
        Check.Require(File.ReadAllBytes(target.Full).SequenceEqual(winner) && new RecycleBinReader().RecoveredVersions(pc.OwnBin).Contains(VersionLedger.Id(original)),"Long-path replacement did not preserve original bytes in the private recovery bin");
    }
    private static RemoteFacts Version(byte[] bytes)
    {
        using var hash = new SyncShark.Dropbox.ContentHash(); hash.Append(bytes);
        return new(false, "id", "revision", hash.Finish(), bytes.Length, 1);
    }
    private static Task DownloadRaces() => OnClock(async (pair, db, clock, reader, _) =>
    {
        byte[] bytes = [1, 2, 3], old = [4], arrival = [5]; var source = Version(bytes);
        var events = new System.Collections.Concurrent.ConcurrentQueue<RunEvent>();
        var capture = new Loop.RepairChecks.Log(line => events.Enqueue(RunEvent.Parse(line)));
        foreach (var action in new[] { "rename", "recycle", "replacement", "case", "late", "late-form", "interrupt", "corrupt", "unchanged", "replace-form" })
        {
            var bin = Path.Combine(pair.LocalRoot,action + "-bin"); // Every action displaces the same bytes, so each has its own bin.
            var tracing = new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(bin),reader,reader,SettingsParser.Load(),capture,clock,()=>{});
            var parent = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, action)).FullName;
            var alternate = action is "late-form" or "replace-form";
            var path = action + (alternate ? "/café" : "/leaf");
            var leaf = Path.Combine(parent, alternate ? "cafe\u0301" : "leaf"); var moved = parent + "-moved";
            if (action is not ("late" or "late-form" or "replacement")) File.WriteAllBytes(leaf,old);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(path,LocalStat.Read(leaf))],null,default);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(path,source)],null,default);
            using var c = db.Connect(); var row = c.Find(pair.Id,PathNames.Key(path))!;
            reader.DownloadBytes = action == "corrupt" ? [3, 2, 1] : bytes;
            var activity=PairActivitySlot.Current.Value=new(); bool observedDownload=false,paused=false;
            reader.Paused = () => {
                paused = true; lock(activity) observedDownload=activity.Operation is {Kind:PairActivityKind.Download,ReadSide:Side.Remote,WriteSide:Side.Local} op && op.BytesTotal==source.Size && op.ReadPath==path && op.WritePath==path &&
                    op.Reason==Text.Get(row.Local==null?TextKey.ReasonAddLocal:TextKey.ReasonUpdateLocal);
                Check.Require(activity.Files is [{Operation:Op.Download} work] && work.Path==path && work.Total==source.Size,"Executing download missing");
                Check.Require(activity.Operation?.FileSize==source.Size,"Download metadata size was not available while the body was paused");
                switch (action) {
                    case "rename": Directory.Move(parent,moved); break;
                    case "recycle": Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(parent, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); break;
                    case "replacement": Directory.Move(parent,moved); Directory.CreateDirectory(parent); break;
                    case "case": Directory.Move(parent,moved); Directory.Move(moved,parent.ToUpperInvariant()); break;
                    case "late": case "late-form": File.WriteAllBytes(leaf,arrival); break;
                    case "interrupt": throw new IOException("body interrupted");
                }
            };
            events.Clear();
            await tracing.RunAsync([new(Op.Download,row)],true,default);
            Check.Require(activity.Files.Length==0 && observedDownload && activity.Operation==null && paused && !Directory.EnumerateFiles(pair.LocalRoot).Any(p => StageNames.IsStage(Path.GetFileName(p))),action + ": body not gated or stage leaked");
            var result = c.Find(pair.Id,row.Key)!;
            if (alternate) Check.Require(!File.Exists(Path.Combine(pair.LocalRoot, path)), "A composed duplicate was created");
            if (action is "unchanged" or "replace-form") {
                Check.Require(result.Base != null && File.ReadAllBytes(leaf).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(leaf)==DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime,"Verified download not installed");
                Check.Require(new RecycleBinReader().RecoveredVersions(bin).Contains(VersionLedger.Id(old)),"Old leaf not recoverable");
            } else {
                Check.Require(result.Base == null && result.Tries > 0, action + ": stale transfer recorded or not due for retry");
                if (action == "interrupt") {
                    var attempt = events.Where(e => e.Kind != RunEventKind.Stage).Single();
                    Check.Require(attempt == new RunEvent(RunEventKind.Failed,"Download",path,"DownloadIncomplete; IOException: body interrupted","Failed") &&
                        result.LastError == "DownloadIncomplete\tbody interrupted" && result.Tries == row.Tries + 1, "Interrupted download lost the cause or counted twice");
                    Check.Require(new RunHistory(RunHistory.AutoSync,LogLine.Automatic,clock.GetUtcNow(),RunHistory.Running).Count(attempt) is {Failed:1,Downloads:0},
                        "A failed download counted as an effect");
                }
                if (action is "rename" or "recycle") Check.Require(!Directory.Exists(parent),"Recreated old path");
                if (action == "rename") Check.Require(File.ReadAllBytes(Path.Combine(moved,"leaf")).SequenceEqual(old),"Touched moved leaf");
                if (action == "replacement") Check.Require(!File.Exists(leaf),"Published into replacement");
                if (action is "case" or "late" or "late-form" or "interrupt" or "corrupt") Check.Require(File.ReadAllBytes(leaf).SequenceEqual(action is "late" or "late-form" ? arrival : old),action + ": touched existing version");
            }
        }
    });
    // A full disk ends the batch: what was already open is finished, the rest is neither opened nor counted and goes on once there is room.
    private static Task FullDiskStopsDownloads() => OnClock(async (pair, db, clock, reader, engine) =>
    {
        byte[] bytes = [1, 2, 3], old = [4]; var source = Version(bytes); var actor = engine(() => { });
        reader.DownloadBytes=bytes;
        string[] names=["F/good","F/full","A","B","C"];
        await db.Observed.ApplyRemoteAsync(pair.Id,names.Select(n=>new RemoteSeen(n,source with {Id=n})).Append(new("F",new(true,"folder",null,null,0,1))).ToArray(),null,default);
        using var rows=db.Connect(); ItemRow Row(string n)=>rows.Find(pair.Id,PathNames.Key(n))!;
        var displaced=new Dictionary<string,byte[]> { ["A"]="disk-full original A"u8.ToArray(), ["B"]="disk-full original B"u8.ToArray() };
        foreach(var (name,original) in displaced) File.WriteAllBytes(Full(name),original);
        await db.Observed.ApplyLocalAsync(pair.Id,displaced.Keys.Select(n=>new LocalSeen(n,LocalStat.Read(Path.Combine(pair.LocalRoot,n)))).ToArray(),null,default);
        var steps=names.Select(n=>new Step(Op.Download,Row(n))).Prepend(new(Op.CreateLocalFolder,Row("F"))).ToArray();
        using var timeout=new CancellationTokenSource(Check.HangLimit); var watch=timeout.Token;
        var a=Signal(); var b=Signal(); var waiting=Signal(); var release=Signal(); bool tried=false;
        string Full(string n)=>Path.Combine(pair.LocalRoot,n);
        File.WriteAllBytes(Full("F"),old); int beforeFailure=reader.Downloads;
        await actor.RunAsync([steps[0],steps[1]],true,watch);
        Check.Require(Row("F/good").Base==null && reader.Downloads==beforeFailure && !File.Exists(Full("F/good")),"Failed ancestor did not hold child");
        File.Move(Full("F"),Full("original-folder-blocker"));
        var placed=Signal();
        var log=new Loop.RepairChecks.Log(line=>{
            if(line==LogLine.Effect(nameof(Op.Download),"F/good","",nameof(Side.Local),bytes.Length)) placed.TrySetResult();
        });
        var logging=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),reader,reader,SettingsParser.Load(),log,clock,()=>{});
        var opened=new ConcurrentQueue<string>();
        reader.Open=async (path,_)=>{
            opened.Enqueue(path);
            if(path=="/A") return new HeldBody(bytes,a,release.Task);
            if(path=="/B") return new HeldBody(bytes,b,release.Task);
            if(path=="/F/full") {
                await Host.HostWaits.Comes("two held downloads, the one without a slot and the placed file",Task.WhenAll(a.Task,b.Task,waiting.Task,placed.Task));
                Check.Require(File.ReadAllBytes(Full("F/good")).SequenceEqual(bytes),"Ordered good bytes missing");
                return new GatedBody(bytes,()=>throw new System.ComponentModel.Win32Exception(112));
            }
            if(path=="/C") tried=true;
            return new MemoryStream(bytes);
        };
        // C waits for a transfer slot that only the full disk ends; that must leave C unopened.
        reader.Admit=(path,ct)=>{ if(path!="/C") return Task.CompletedTask; waiting.TrySetResult(); return Task.Delay(Timeout.Infinite,ct).WaitAsync(watch); };
        var progress=PairActivitySlot.Current.Value=new();
        progress.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Length,ProcessedChanges:0);
        var run=logging.RunAsync(steps.Select(s=>s with {Row=Row(s.Row.Path)}).ToArray(),true,watch);
        try { await Until(()=>Row("F/good").Base?.RemoteRev==source.Rev,watch,run); }
        finally { release.TrySetResult(); }
        try { await run; throw new InvalidDataException("Disk full did not stop the batch"); }
        catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==112) { }
        Check.Require(progress.Files.Length==0,"Abandoned download still visible");
        Check.Require(progress.Phase?.ProcessedChanges==steps.Length-2,"Full disk or cancelled admission counted as completed");
        Check.Require(opened.Order().SequenceEqual(new[]{"/F/good","/F/full","/A","/B"}.Order()) && progress.Read()?.Kind==PairActivityKind.Apply,
            "Full disk repeated or opened skipped work, or left a transfer visible after drain");
        progress.Phase=null;
        var due=DueBatch.Read(db, pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),int.MaxValue,default).Batch.Rows;
        var recovered=new RecycleBinReader().RecoveredVersions(PcUser.Bin).ToHashSet();
        Check.Require(!tried && displaced.Values.All(original=>recovered.Contains(VersionLedger.Id(original))) && displaced.Keys.All(n=>Row(n).Base?.RemoteRev==source.Rev && File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) &&
            new[]{"F/full","C"}.All(n=>due.Contains(Row(n)) && !File.Exists(Full(n))) && names.All(n=>db.Pairs.VisibleNotice(pair.Id,n)==null) &&
            !Directory.EnumerateFiles(pair.LocalRoot).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"Disk full lost admitted work, advanced an unstarted row or leaked a stage");
        reader.Open=null; reader.Admit=null; await actor.RunAsync([new(Op.Download,Row("F/full")),new(Op.Download,Row("C"))],true,watch);
        Check.Require(names.All(n=>Row(n).Base?.RemoteRev==source.Rev && File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) && File.ReadAllBytes(Full("original-folder-blocker")).SequenceEqual(old),"Space-return retry did not converge");
    });
    // A path-segment sibling can install while an upload holds the pass, but neither move endpoint's child can.
    private static Task DownloadsBesideAHeldUpload() => OnClock(async (pair, db, clock, reader, engine) =>
    {
        byte[] bytes = [1, 2, 3], old = [4], arrival = [5]; var source = Version(bytes); var actor = engine(() => { });
        reader.DownloadBytes=bytes;
        using var rows=db.Connect(); ItemRow Row(string n)=>rows.Find(pair.Id,PathNames.Key(n))!;
        string Full(string n)=>Path.Combine(pair.LocalRoot,n);
        using var timeout=new CancellationTokenSource(Check.HangLimit); var watch=timeout.Token;
        const string folderName="saved", child="saved/child", from="from", to="to";
        Directory.CreateDirectory(Full(folderName)); File.WriteAllBytes(Full(child),old);
        var folderFacts=new RemoteFacts(true,"saved-folder",null,null,0,1);
        var childFacts=Version(old) with {Id=child};
        await db.Observed.ApplyLocalAsync(pair.Id,[new(folderName,LocalStat.Read(Full(folderName))),new(child,LocalStat.Read(Full(child)))],null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folderName,folderFacts),new(child,childFacts),new(from,folderFacts),new(to,folderFacts)],null,default);
        await actor.RunAsync([new(Op.Record,Row(folderName)),new(Op.Record,Row(child))],true,watch);
        var prior=Row(child); var stamp=File.GetLastWriteTimeUtc(Full(child)); File.WriteAllBytes(Full(child),arrival); File.SetLastWriteTimeUtc(Full(child),stamp);
        Check.Require(LocalStat.Read(Full(child))==prior.Local,"Fixture changed the child identity, size or time");
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folderName,null),new(child,null)],null,default);
        string[] paths=["FROM/x","TO/y","together/z"];
        await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(n=>new RemoteSeen(n,source)).ToArray(),null,default);
        var pending=Signal(); var send=Signal(); byte[]? uploaded=null;
        var changed=childFacts with {Rev="edited",Hash=Version(arrival).Hash};
        reader.Upload=async item=>{ Check.Require(item.IfRev==null && item.RemotePath=="/"+child,"Deleted child must be uploaded as a new version"); pending.SetResult(); await send.Task.WaitAsync(watch); using var copy=new MemoryStream(); await item.Content.CopyToAsync(copy,watch); uploaded=copy.ToArray(); return new(Outcome.Done,changed,null,null); };
        // The child upload's parent already exists remotely after its recreation by the provider.
        reader.CreateParent=Outcome.Done;
        var ordered=actor.RunAsync(paths.Select(n=>new Step(Op.Download,Row(n))).Concat([new(Op.Upload,Row(child)),new(Op.DeleteLocal,Row(folderName)),new(Op.MoveRemote,Row(from),to,Other:Row(to))]).ToArray(),true,watch);
        try { await Host.HostWaits.Comes("the child's upload started",pending.Task,ordered); await Until(()=>Row(paths[2]).Base!=null,watch,ordered);
            Check.Require(paths.Take(2).All(n=>!File.Exists(Full(n))) && File.ReadAllBytes(Full(child)).SequenceEqual(arrival),"Move endpoint escaped the pass or folder deletion overtook upload"); }
        finally { send.TrySetResult(); await ordered; reader.Upload=null; reader.CreateParent=null; }
        Check.Require(paths.All(n=>File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) && Directory.Exists(Full(folderName)) && File.ReadAllBytes(Full(child)).SequenceEqual(arrival) && uploaded!.SequenceEqual(arrival) && Row(child).Base?.RemoteHash==changed.Hash,"Ordered effects did not retain the edited child and its uploaded version");
    });
    // A file from Dropbox takes a folder's place while something in the folder changed since it was last seen: the change is
    // kept, and the file waits without a notice about the kinds until the folder can go.
    private static Task ChildChangedForReplacement() => OnClock(async (unused, db, clock, reader, _) =>
    {
        clock.AdvanceSave();
        byte[] bytes = [1, 2, 3];
        var pair = unused with { Id = "changed", Rules = new([], [], FirstSyncs: [new FirstSyncRange("",FirstRunPolicy.DropboxWins,OneSidePolicy.KeepEverything) { Scanned = true }]) };
        await db.Pairs.AddAsync(pair,default);
        ItemRow Row(string name) => db.Pairs.Find(pair.Id,PathNames.Key(name))!;
        string Full(string name) => Path.Combine(pair.LocalRoot,name);
        const string folder = "folder", child = "folder/child";
        Directory.CreateDirectory(Full(folder)); File.WriteAllBytes(Full(child),[9]);
        Task Seen() => db.Observed.ApplyLocalAsync(pair.Id,[.. new[] { folder, child }.Select(name => new LocalSeen(name,LocalStat.Read(Full(name))))],null,default);
        await Seen(); File.WriteAllBytes(Full(child),[8, 8]);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folder,Version(bytes))],null,default);
        reader.DownloadBytes = bytes;
        var actor = new Actor(pair,() => new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),reader,reader,EvenBackoff(),new Sink(),clock,() => { });
        await actor.RunAsync([new(Op.Download,Row(folder))],true,default);
        Check.Require(Row(folder) is { LastError: null, Tries: 1 } && Row(child).LastError == null && File.ReadAllBytes(Full(child)).SequenceEqual(new byte[] { 8, 8 }),
            $"A folder with a file that changed: its notice {Row(folder).LastError}, the file's {Row(child).LastError}");
        await Seen();
        await actor.RunAsync([new(Op.Download,Row(folder))],true,default);
        Check.Require(File.ReadAllBytes(Full(folder)).SequenceEqual(bytes) && Row(folder).LastError == null,"The file did not take the folder's place once the change was seen");
    });
    private static Task ParentHeldForReplacement() => OnClock(async (pair, db, clock, reader, _) =>
    {
        byte[] bytes = [1, 2, 3]; var source = Version(bytes);
        var guarded = Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"guarded")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(guarded,"folder")).FullName;
        var blocked = false;
        using var input = new MemoryStream(bytes); using var verify = reader.NewHash();
        try {
            await PcUser.Device().Place(pair,"guarded/folder",source,LocalStat.Read(folder),input,verify,() => {
                try { Directory.Move(guarded,guarded + "-moved"); }
                catch (IOException ex) when (LocalErrors.Cause(ex,TextKey.FailLocalUnreadable)==TextKey.FailLocalInUse) { blocked = true; }
                return Task.FromResult(false);
            },default);
        } catch (ItemFailedException ex) when (ex.Cause == TextKey.FailKindDiffers) { }
        Check.Require(blocked && Directory.Exists(folder),"Parent not guarded during final replacement check");
        Directory.Move(guarded,guarded + "-moved");
    });
    private const string SignInRoute="oauth2/token";
    // One action on "folder" through the real Dropbox reader, writer and sign-in: the nth read of "at" (a route or a path) gets the given answer,
    // every other read finds the folder in place, empty, and without its excluded child.
    private static async Task<(int Sent,int Relists,Exception? Ended)> OverWire(PathScope scope,PairDef pair,Db db,TimeProvider clock,string at,int nth,Func<Task<HttpResponseMessage>> answer,Func<Actor,Task> act)
    {
        int sent=0,relists=0;
        using var http=new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire(async (request,token)=>{
            if(request.RequestUri==SyncShark.Dropbox.Routes.Endpoint(SignInRoute))
                return at==SignInRoute && --nth==0 ? await answer() : await Dropbox.DropboxProviderChecks.Json("""{"access_token":"fixture-access"}""");
            var route=SyncShark.Dropbox.Routes.NameOf(request.RequestUri);
            if(route==SyncShark.Dropbox.DropboxProtocol.GetCurrentAccount)
                return await Dropbox.DropboxProviderChecks.Json("""{"account_id":"fixture","root_info":{"root_namespace_id":"root","home_namespace_id":"home"}}""");
            using var body=System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var path=body.RootElement.GetProperty("path").GetString()!;
            var deleting=route==SyncShark.Dropbox.DropboxProtocol.Delete; var listing=route==SyncShark.Dropbox.DropboxProtocol.ListFolder;
            if(deleting) { sent++; Check.Require(path=="id","A folder delete was not bound to its identity"); }
            if((deleting || listing ? route : path)==at && --nth==0) return await answer();
            return await Dropbox.DropboxProviderChecks.Json(deleting ? """{"metadata":{"id":"id","path_display":"/folder"}}""" : listing ? """{"entries":[],"cursor":"c","has_more":false}""" :
                path=="/folder" ? """{".tag":"folder","id":"id","path_display":"/folder"}""" : """{".tag":"deleted","path_display":"/folder/keep"}""");
        }));
        var vault=new Dropbox.CredentialStoreChecks.Vault().Store(); var connection=SyncShark.Dropbox.Connections.CreateConnectionId("fixture"); vault.Save(connection,"fixture");
        var api=Dropbox.DropboxProviderChecks.BoundApi(http,TimeProvider.System);
        api=api.CreateAccountScope(new Sink(),SyncShark.Dropbox.SignIn.AccessTokenSource(api,vault,connection,"fixture","root","home"),"root");
        var provider=new SyncShark.Dropbox.DropboxProvider(api,new SyncShark.Dropbox.Dispatcher(api));
        var actor=new Actor(pair,()=>scope,db.Observed,db.Base,PcUser.Device(),provider,provider,SettingsParser.Load(),new Sink(),clock,()=>relists++);
        Exception? ended=null;
        try { await act(actor); } catch(Exception e) { ended=e; }
        return (sent,relists,ended);
    }
    private static Task<HttpResponseMessage> Refusal(System.Net.HttpStatusCode code,string body="{}")=>Task.FromResult(new HttpResponseMessage(code){Content=new StringContent(body)});
    // Every way a read can fail, and whether the item then waits without a notice or fails with one: the same as for a read before the wait.
    private static readonly (string What,Func<Task<HttpResponseMessage>> Answer,bool Notice)[] Unread=[
        ("429",()=>Refusal(TooManyRequests),false), ("503",()=>Refusal(ServiceUnavailable),false), ("408",()=>Refusal(RequestTimeout),false), ("timeout",()=>throw new TimeoutException(),false),
        ("offline",()=>throw new HttpRequestException("offline"),false), ("broken JSON",()=>Dropbox.DropboxProviderChecks.Json("{"),false),
        ("403",()=>Refusal(Forbidden),true), ("409 with a broken body",()=>Refusal(Conflict,"{"),false) ];
    // The first request of all, the sign-in, fails: nothing was asked, so nothing was sent.
    private static readonly (string What,Func<Task<HttpResponseMessage>> Answer,bool Notice)[] SignedOut=[
        ("a refused sign-in",()=>Refusal(BadRequest,"""{"error":"invalid_grant"}"""),true), ("a malformed sign-in",()=>Dropbox.DropboxProviderChecks.Json("{"),true) ];
    private static void Pass(TimeProvider clock,TimeSpan time)
    {
        var until=clock.GetUtcNow()+time;
        using var timer=clock.CreateTimer(_=>{},null,time,Timeout.InfiniteTimeSpan);
        while(clock.GetUtcNow()<until) ((FakeTimeProvider)clock).AdvanceToNextTimer();
    }
    // The questions after the wait: a failed one sends nothing, never relists, and leaves the retry and notice of the same read made before the wait.
    private static async Task UnreadAfterWaiting(PathScope scope,PairDef pair,Db db,TimeProvider clock,params string[] reads)
    {
        ItemRow Row()=>db.Pairs.Find(pair.Id,PathNames.Key("folder"))!;
        foreach(var (at,failures) in reads.Select(read=>(read,Unread)).Prepend((SignInRoute,SignedOut)))
        {
            foreach(var (what,answer,notice) in failures)
            {
                Pass(clock,TimeSpan.FromDays(1)); var tries=Row().Tries;
                var ended=await OverWire(scope,pair,db,clock,at,1,answer,actor=>actor.RunAsync([new(Op.DeleteRemote,Row())],true,default));
                var after=Row(); var due=await db.Observed.NextDueAsync(pair.Id,default);
                Check.Require(ended==(0,0,null) && after.LastError==(notice ? nameof(TextKey.FailRemoteUnreadable) : null) && (db.Pairs.VisibleNotice(pair.Id,"folder")!=null)==notice && after.Tries==tries+(notice ? 1 : 0) && due>clock.GetUtcNow().ToUnixTimeMilliseconds(),
                    $"Wrong folder deletion, relist, notice or retry after {what} at {at}: {ended}, {after.LastError}, tries {tries} to {after.Tries}, due {due}");
            }
            using var stop=new CancellationTokenSource(); var before=Row();
            var cancelled=await OverWire(scope,pair,db,clock,at,1,()=>{ stop.Cancel(); return Task.FromCanceled<HttpResponseMessage>(stop.Token); },actor=>actor.RunAsync([new(Op.DeleteRemote,Row())],true,stop.Token));
            Check.Require(cancelled is (0,0,OperationCanceledException) && Row()==before,$"A folder delete cancelled during its check at {at} was sent, relisted or recorded: {cancelled}");
        }
    }
    internal static async Task FolderReadErrors(PairDef pair,Db db,TimeProvider clock)
    {
        var row=new ItemRow(PathNames.Key("folder"),"folder",null,null,null,null,null,0,null);
        await db.Base.RecordAsync(pair.Id,[new(row,RecordKind.Synced,null,new(true,"id",null,null,0,0),null,null,0,Again:true)],default);
        var scope=new PathScope(pair with {Rules=new([new("folder/keep")],[])},DriveType.Fixed);
        ItemRow Row()=>db.Pairs.Find(pair.Id,row.Key)!;
        await UnreadAfterWaiting(scope,pair,db,clock,"/folder","/folder/keep");
        // A confirmed removal whose place cannot be read: the read's own failure ends the pass, so the removal stays pending.
        foreach(var oneStep in new[] { true, false })
        {
            Task Remove(Actor actor,CancellationToken ct)=>actor.RemoveAsync(new("folder",Side.Remote,"id"),oneStep,()=>true,ct);
            foreach(var (what,answer,_) in Unread)
            {
                var ended=await OverWire(scope,pair,db,clock,"/folder",oneStep ? 1 : 2,answer,actor=>Remove(actor,default));
                Check.Require(ended is (0,0,HttpRequestException or OperationCanceledException or TimeoutException or System.Text.Json.JsonException),$"A removal went on after {what} at its last look: one step {oneStep}, {ended}");
            }
            using var stop=new CancellationTokenSource();
            var cancelled=await OverWire(scope,pair,db,clock,"/folder",oneStep ? 1 : 2,()=>{ stop.Cancel(); return Task.FromCanceled<HttpResponseMessage>(stop.Token); },actor=>Remove(actor,stop.Token));
            Check.Require(cancelled is (0,0,OperationCanceledException),$"A removal cancelled at its last look went on: one step {oneStep}, {cancelled}");
        }
        Task Delete(Actor actor)=>actor.RunAsync([new(Op.DeleteRemote,Row())],true,default);
        foreach(var lost in new Exception[] { new HttpRequestException("lost"), new InvalidOperationException("lost") })
            Check.Require(await OverWire(scope,pair,db,clock,SyncShark.Dropbox.DropboxProtocol.Delete,1,()=>throw lost,Delete)==(1,1,null) && Row().Base!=null,$"A folder delete lost to {lost.GetType().Name} was not settled by observing again");
        Check.Require(await OverWire(scope,pair,db,clock,"",1,()=>throw new InvalidOperationException(),Delete)==(1,0,null) && db.Pairs.Find(pair.Id,row.Key)==null,"A checked folder was not deleted once");
    }
    // An ordinary folder delete is asked once its wait is over: only the folder it was decided on, still at its place, is deleted.
    private static async Task FolderPlaceAfterWaiting(PairDef pair,Db db,TimeProvider clock)
    {
        var original=new RemoteFacts(true,"original",null,null,0,0);
        var replacement=original with {Id="replacement"};
        var key=PathNames.Key("swapped");
        await db.Base.RecordAsync(pair.Id,[new(new ItemRow(key,"swapped",null,null,null,null,null,0,null),RecordKind.Synced,null,original,null,null,0,Again:true)],default);
        ItemRow Row()=>db.Pairs.Find(pair.Id,key)!;
        int asked=0,deleted=0,relists=0;
        Func<Task> whileWaiting=()=>Task.CompletedTask;
        var cloud=new Provider();
        cloud.Delete=async item=>{
            asked++;
            await whileWaiting();
            if(await FakeDropbox.Stopped(item,default) is {} stopped) return stopped;
            deleted++;
            return new(Outcome.Done,null,null,null);
        };
        var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),cloud,cloud,SettingsParser.Load(),new Sink(),clock,()=>relists++);
        foreach(var (what,seen) in new (string,RemoteFacts?)[] { ("replaced",replacement), ("moved",null) })
        {
            var tries=Row().Tries;
            cloud.Seen=_=>seen;
            await actor.RunAsync([new(Op.DeleteRemote,Row())],true,default);
            Check.Require(deleted==0 && Row() is {LastError:null} after && after.Tries==tries+1 && relists==0 && db.Pairs.VisibleNotice(pair.Id,"swapped")==null &&
                await db.Observed.NextDueAsync(pair.Id,default)>clock.GetUtcNow().ToUnixTimeMilliseconds(),
                $"A {what} folder was deleted, raised a notice, relisted or came back without back-off");
        }
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("swapped",replacement)],null,default);
        Check.Require(SyncShark.Core.Decide.Decider.For(new(Row(),null,clock.GetUtcNow(),null,false,null,null,SettingsParser.Load().CaseRenameSuffix)).Op!=Op.DeleteRemote,"An observed replacement was still to be deleted");
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("swapped",original)],null,default);
        cloud.Seen=_=>original;
        // The feed records the replacement while the delete waits: the row is due again at once, to be decided on what is there now.
        whileWaiting=()=>db.Observed.ApplyRemoteAsync(pair.Id,[new("swapped",replacement)],null,default);
        Pass(clock,TimeSpan.FromDays(1)); var tried=Row().Tries;
        await actor.RunAsync([new(Op.DeleteRemote,Row())],true,default);
        Check.Require(tried>0 && deleted==0 && relists==0 && Row() is {LastError:null} replaced && replaced.Remote==replacement && replaced.Tries==0 &&
            await db.Observed.NextDueAsync(pair.Id,default)==clock.GetUtcNow().ToUnixTimeMilliseconds(),"A folder replaced in the feed during the wait was deleted, relisted or not due at once");
        whileWaiting=()=>Task.CompletedTask;
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("swapped",original)],null,default);
        await actor.RunAsync([new(Op.DeleteRemote,Row())],true,default);
        Check.Require(deleted==1 && cloud.Deletes[^1] is {Id:"original",ParentRev:null} && relists==0,"An unchanged folder was not deleted once");
        // A change the feed records while the delete waits: the folder no longer goes whole, and the edit wins.
        const string child="swapped/child"; var file=new RemoteFacts(false,"child","rev","hash",1,1); var edited=file with {Rev="edited",Hash="edited"};
        foreach(var (name,facts) in new[] { ("swapped",original), (child,file) })
            await db.Base.RecordAsync(pair.Id,[new(new ItemRow(PathNames.Key(name),name,null,null,null,null,null,0,null),RecordKind.Synced,null,facts,null,null,0,Again:true)],default);
        whileWaiting=()=>db.Observed.ApplyRemoteAsync(pair.Id,[new(child,edited)],null,default);
        asked=0;
        await actor.RunAsync([new(Op.DeleteRemote,Row())],true,default);
        Check.Require(asked==1 && deleted==1 && relists==0,"A folder was deleted whole with an edit recorded while the delete waited, or never sent to wait");
        var kept=db.Pairs.Find(pair.Id,PathNames.Key(child))!;
        Check.Require(Row().LastError==nameof(TextKey.InfoFolderKept) && kept.Remote==edited &&
            SyncShark.Core.Decide.Decider.For(new(kept,null,clock.GetUtcNow(),null,false,null,null,SettingsParser.Load().CaseRenameSuffix)).Op==Op.Download,"The edit in a kept folder was not to be copied back");
        // The same edit under a folder that is a file on the PC: the notice's next try counts from the answer, not from before the wait.
        var clash=pair with {Id="clash"}; await db.Pairs.AddAsync(clash,default);
        foreach(var (name,facts) in new[] { ("swapped",original), (child,file) })
            await db.Base.RecordAsync(clash.Id,[new(new ItemRow(PathNames.Key(name),name,null,null,null,null,null,0,null),RecordKind.Synced,null,facts,null,null,0,Again:name!=child)],default);
        await db.Observed.ApplyLocalAsync(clash.Id,[new("swapped",new LocalFacts(false,1,1,1))],null,default);
        whileWaiting=async ()=>{ await db.Observed.ApplyRemoteAsync(clash.Id,[new(child,edited)],null,default); Pass(clock,TimeSpan.FromDays(1)); };
        actor=new Actor(clash,()=>new(clash,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),cloud,cloud,SettingsParser.Load(),new Sink(),clock,()=>relists++);
        await actor.RunAsync([new(Op.DeleteRemote,db.Pairs.Find(clash.Id,key)!)],true,default);
        var due=db.Notices.NoticesAsync(clash.Id,default).ToBlockingEnumerable().SingleOrDefault(n=>n.Path=="swapped")?.NextTryMs;
        Check.Require(asked==2 && deleted==1 && relists==0 && db.Pairs.Find(clash.Id,key) is {LastError:nameof(TextKey.FailKindDiffers)} && due>clock.GetUtcNow().ToUnixTimeMilliseconds(),
            $"A kept folder of another kind was deleted or was due before its answer: asked {asked}, {db.Pairs.Find(clash.Id,key)?.LastError}, due {due}");
    }
    // In a pending first sync a folder with no record goes once its own items are gone: after the wait it must still be empty, and then still be at its place.
    private static Task EmptiedFolderAfterWaiting() => OnClock(async (unused,db,clock,_,_) =>
    {
        clock.AdvanceSave();
        var first=unused with {Id="emptied",Rules=new([],[],FirstSyncs:[new FirstSyncRange("",FirstRunPolicy.LocalWins,OneSidePolicy.MatchExactly) {Scanned=true}])}; await db.Pairs.AddAsync(first,default);
        var folderRow=new ItemRow(PathNames.Key("folder"),"folder",null,null,null,null,null,0,null);
        await db.Base.RecordAsync(first.Id,[new(folderRow,RecordKind.Unbase,null,new(true,"id",null,null,0,0),null,null,0,Again:true)],default);
        await UnreadAfterWaiting(new(first,DriveType.Fixed),first,db,clock,"/folder",SyncShark.Dropbox.DropboxProtocol.ListFolder);
        foreach(var change in new[] { "none", "filled", "missing", "swapped-waiting", "swapped-listing", "too-many" })
        {
            // A pair for each, so its next due time is this folder's.
            Pass(clock,TimeSpan.FromSeconds(1)); var pair=first with {Id=change}; await db.Pairs.AddAsync(pair,default);
            var cloud=new FakeDropbox(clock); var folder=cloud.User.CreateFolder("/"+change); var key=PathNames.Key(change);
            await db.Base.RecordAsync(pair.Id,[new(new ItemRow(key,change,null,null,null,null,null,0,null),RecordKind.Unbase,null,folder,null,null,0,Again:true)],default);
            void Swap() { cloud.User.Move("/"+change,"/"+change+"-away"); cloud.User.CreateFolder("/"+change); }
            async IAsyncEnumerable<RemotePage> Listed(string path)
            {
                if(change=="missing") throw new FileNotFoundException();
                await foreach(var page in cloud.ChildrenAsync(path,default)) { if(change=="swapped-listing") Swap(); yield return page; }
            }
            int asked=0,relists=0;
            var provider=new Provider {
                Seen=path=>cloud.ReadOneAsync(path,default).GetAwaiter().GetResult().Facts, Children=Listed,
                Delete=async item=>{
                    asked++; Pass(clock,TimeSpan.FromDays(1));
                    if(change=="filled") cloud.User.Create("/"+change+"/new",[1]);
                    if(change=="swapped-waiting") Swap();
                    if(change=="too-many") return await FakeDropbox.Stopped(item,default) ?? new(Outcome.Permanent,null,nameof(TextKey.FailDropboxTooManyFiles),null);
                    return (await cloud.DeleteAsync([item],default)).Single();
                } };
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),provider,provider,SettingsParser.Load(),new Sink(),clock,()=>relists++);
            await actor.RunAsync([new(Op.DeleteRemote,db.Pairs.Find(pair.Id,key)!)],true,default);
            var stays=(await cloud.ReadOneAsync(folder.Id,default)).Facts!=null; var row=db.Pairs.Find(pair.Id,key);
            var due=await db.Observed.NextDueAsync(pair.Id,default);
            // Too many files is no refusal: the folder waits and its tries do not grow.
            Check.Require(asked==1 && relists==0 && stays==(change!="none") && (change=="none" ? row==null : row!=null && row.LastError==(change=="filled" ? nameof(TextKey.InfoFolderKept) : null) &&
                row.Tries==(change=="too-many" ? 0 : 1) && due>clock.GetUtcNow().ToUnixTimeMilliseconds()),
                $"An emptied folder got the wrong end: {change}, asked {asked}, stays {stays}, notice {row?.LastError}, tries {row?.Tries}, due {due}");
        }
    });
    private static async Task TwinUploads()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var clock = new FakeTimeProvider();
        await using var db = await Db.OpenAsync(pc.At("twins.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        const string composed = "café", decomposed = "cafe\u0301";
        LocalSeen Put(string name, byte value)
        {
            var full = Path.Combine(pair.LocalRoot, name);
            File.WriteAllBytes(full, [value]); return new(name, LocalStat.Read(full));
        }
        var first = Put(composed, 1); var second = Put(decomposed, 2);
        var cloud = new FakeDropbox(clock); var remote = cloud.User.Create("/" + composed, [3]);
        var relists = 0;
        var actor = new Actor(pair, () => new PathScope(pair, DriveType.Fixed), db.Observed, db.Base, PcUser.Device(), cloud, cloud,
            SettingsParser.Load(), new Sink(), clock, () => relists++);
        ItemRow Current() => db.Pairs.Find(pair.Id, PathNames.Key(composed))!;
        async Task Stage(LocalSeen left, LocalSeen right)
        {
            await using var pass = await db.Observed.OpenRepairAsync(pair.Id, false, PathNames.Key(composed), default);
            await pass.AddLocalAsync([left, right], default); await pass.AddRemoteAsync([new(composed, remote)], default);
            await pass.MergeAsync(true, true, default);
            Check.Require(Current().Local == right.Facts && db.Pairs.Find(pair.Id, PathNames.Key(decomposed)) == Current(), "Last staged twin facts were not retained");
        }
        await Stage(first, second);
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            await actor.RunAsync([new(Op.Upload, Current())], true, default);
            Check.Require(Current().Tries == attempt && await db.Observed.NextDueAsync(pair.Id, default) > clock.GetUtcNow().ToUnixTimeMilliseconds() &&
                cloud.History.Count == 1 && relists == 0, "A mismatched twin wrote bytes, lost a reply or skipped back-off");
        }
        var sibling = Put("sibling", 4);
        await db.Observed.ApplyLocalAsync(pair.Id, [sibling], null, default);
        await actor.RunAsync([new(Op.Upload, db.Pairs.Find(pair.Id, PathNames.Key(sibling.Path))!)], true, default);
        Check.Require((await cloud.ReadOneAsync("/sibling", default)).Facts != null, "Twin refusal stalled its sibling");
        await Stage(second, first);
        await actor.RunAsync([new(Op.Upload, Current())], true, default);
        var sent = (await cloud.ReadOneAsync("/" + composed, default)).Facts!;
        using var data = cloud.OpenRevision(sent.Rev!);
        Check.Require(data.ReadByte() == 1 && sent.Id == remote.Id && sent.Rev != remote.Rev && Current().Base?.RemoteRev == sent.Rev &&
            relists == 0 && Directory.EnumerateFiles(pair.LocalRoot).Count() == 3, "The first spelling did not settle the original revision");
    }

    private sealed class UnreadableSource : TestDoubles.PortableNames
    {
        public override LocalReadStream Source(PairDef pair,string path,LocalFacts? expected) => path switch {
            "open" => throw new IOException("source unavailable"),
            "read" => new(new GatedBody([1],()=>throw new IOException("source interrupted"))),
            _ => base.Source(pair,path,expected) };
    }

    private static Task FailureDetails() => WithPair(async (pair,scope,db,provider,bytes,digest) => {
        var events = new System.Collections.Concurrent.ConcurrentQueue<RunEvent>();
        var log = new Loop.RepairChecks.Log(line => { if (line.StartsWith("Failed\t",StringComparison.Ordinal)) events.Enqueue(RunEvent.Parse(line)); });
        var actor = new Actor(pair,()=>scope,db.Observed,db.Base,new UnreadableSource(),provider,provider,SettingsParser.Load(),log,TimeProvider.System,()=>{});
        ItemRow Row(string path) => db.Pairs.Find(pair.Id,PathNames.Key(path))!;
        var source = new RemoteFacts(false,"id","rev",digest,bytes.Length,1);
        const string body = "missing/body";
        string[] paths = [body,"lock","invalid"];
        await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,source with {Id=p,Rev=p=="invalid"?null:source.Rev})).ToArray(),null,default);
        await actor.RunAsync([new(Op.Fail,Row(body),Note:nameof(TextKey.FailLocalUnreadable))],true,default);
        Check.Require(events.Single() == new RunEvent(RunEventKind.Failed,"Fail",body,"FailLocalUnreadable","Failed") &&
            await db.Pairs.IgnoreAsync(pair.Id,body,default),"Decision failed to retain its bare reason");
        events.Clear();
        provider.Open=(path,_)=>Task.FromResult<Stream>(new GatedBody(bytes,()=> {
            if(path=="/lock") throw new IOException("locked",LocalErrors.SharingViolationHResult);
            throw new RefusedReadException("body dropped",null,null,new(Outcome.Transient,null,null,null));
        }));
        await actor.RunAsync([new(Op.Download,Row(body)),new(Op.Download,Row("lock")),new(Op.Download,Row("invalid"))],true,default);
        Check.Require(events.Count==3 && events.Single(e=>e.Path==body)==new RunEvent(RunEventKind.Failed,"Download",body,"DownloadIncomplete; RefusedReadException: body dropped","Failed") &&
            events.Single(e=>e.Path=="lock").Detail=="FailLocalInUse; IOException: locked" && events.Single(e=>e.Path=="invalid").Detail=="FailRemoteUnreadable" &&
            db.Pairs.VisibleNotice(pair.Id,body) is {Tries:2,LastError:"DownloadIncomplete\tbody dropped"} && await db.Pairs.IgnoreAsync(pair.Id,body,default),
            "A body failure waited, hid a changed cause or leaked into another download");
        await actor.RunAsync([new(Op.Download,Row(body))],true,default);
        Check.Require(Row(body).Tries==3 && db.Pairs.VisibleNotice(pair.Id,body)==null,"Repeating a cause reset Ignore or lost a try");
        const string detail = "déconnecté\tpart\nnext";
        foreach (var message in new[] { detail, "", null }) {
            provider.Open=(_,_)=>Task.FromResult<Stream>(new GatedBody(bytes,()=>throw new ItemFailedException(body,TextKey.DownloadIncomplete,
                message==null ? null : new IOException(message))));
            events.Clear();
            await actor.RunAsync([new(Op.Download,Row(body))],true,default);
            Check.Require(events.Count==1 && db.Pairs.VisibleNotice(pair.Id,body)?.LastError == (string.IsNullOrEmpty(message) ? nameof(TextKey.DownloadIncomplete) : "DownloadIncomplete\t"+message),
                "Changed issue stayed hidden, wrapper leaked or detail was lost");
        }
        provider.Open=null; provider.DownloadBytes=[];
        await actor.RunAsync([new(Op.Download,Row(body))],true,default);
        Check.Require(Row(body).LastError==nameof(TextKey.DownloadIncomplete) && Row("lock").LastError==nameof(TextKey.FailLocalInUse),"Length mismatch or lock acquired a message");
        Check.Require(await db.Pairs.IgnoreAsync(pair.Id,body,default,mute:true),"Mute before retry");
        provider.DownloadBytes=bytes;
        await actor.RunAsync([new(Op.Download,Row(body))],true,default);
        Check.Require(Row(body) is {Tries:0,LastError:null,Base:not null} && File.ReadAllBytes(Path.Combine(pair.LocalRoot,body)).SequenceEqual(bytes),"Retry did not recover");
        Check.Require((await db.Notices.NoticeCountsAsync(pair.Id,true,default))![nameof(TextKey.MutedItem)]==1,"Recovery lost the preference");
        events.Clear();
        provider.CreateParent=Outcome.Permanent;
        await db.Observed.ApplyLocalAsync(pair.Id,[new("reply",new(true,1,0,1))],null,default);
        await actor.RunAsync([new(Op.CreateRemoteFolder,Row("reply"))],true,default);
        Check.Require(events.Single()==new RunEvent(RunEventKind.Failed,"CreateRemoteFolder","reply","FailRemoteUnreadable","Failed"),"Permanent reply lost its operation");
        events.Clear();
        await db.Observed.ApplyLocalAsync(pair.Id,[new("open",new(false,1,1,1)),new("read",new(false,2,1,1))],null,default);
        await actor.PrepareAsync([new(Op.NeedHash,Row("open"))],default);
        provider.Upload=async item=> { await item.Content.CopyToAsync(Stream.Null); return new(Outcome.Done,source,null,null); };
        await actor.RunAsync([new(Op.Upload,Row("open")),new(Op.Upload,Row("read"))],true,default);
        Check.Require(events.SequenceEqual([
            new RunEvent(RunEventKind.Failed,"NeedHash","open","FailLocalUnreadable; IOException: source unavailable","Failed"),
            new RunEvent(RunEventKind.Failed,"Upload","open","FailLocalUnreadable; IOException: source unavailable","Failed"),
            new RunEvent(RunEventKind.Failed,"Upload","read","FailLocalUnreadable; IOException: source interrupted","Failed")]) &&
            Row("open") is {Tries:2,LastError:nameof(TextKey.FailLocalUnreadable)} && Row("read") is {Tries:1,LastError:nameof(TextKey.FailLocalUnreadable)},
            "Local source error was lost, relabelled or counted twice");
    });

    // One temporary pair with a store on a clock that only the check moves, a provider the check answers for, and the actor under test with an even back-off.
    private static async Task OnClock(Func<PairDef,Db,FakeTimeProvider,Provider,Func<Action,Actor>,Task> check)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var writer=new Provider(); var clock=new FakeTimeProvider();
            await using var db=await Db.OpenAsync(Path.Combine(dir.FullName,"fixture.db"),default,clock);
            await db.Pairs.AddAsync(pair,default);
            await check(pair,db,clock,writer,relist=>new(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),writer,writer,EvenBackoff(),new Sink(),clock,relist));
        }
        finally {dir.Delete(true);}
    }
    private static EngineSettings EvenBackoff()
    {
        var settings=SettingsParser.Load();
        return settings with { Backoff=settings.Backoff with { BackoffJitter=0 } };
    }

    public static Task Run() => Check.All(
        new(nameof(Recovery),Recovery),
        new(nameof(FailureDetails),FailureDetails),
        new(nameof(TwinUploads),TwinUploads),
        new(nameof(FolderReadErrors),()=>OnClock((pair,db,clock,_,_)=>FolderReadErrors(pair,db,clock))),
        new(nameof(FolderPlaceAfterWaiting),()=>OnClock((pair,db,clock,_,_)=>FolderPlaceAfterWaiting(pair,db,clock))),
        new(nameof(EmptiedFolderAfterWaiting),EmptiedFolderAfterWaiting),
        new(nameof(ForbiddenName),ForbiddenName),
        new(nameof(HeldDeletes),HeldDeletes),
        new(nameof(RefusedAndLostReplies),RefusedAndLostReplies),
        new(nameof(ConfirmedBeforeAStop),ConfirmedBeforeAStop),
        new(nameof(ConflictSavedBeforeItsGroup),ConflictSavedBeforeItsGroup),
        new(nameof(ConflictSaveRefused),ConflictSaveRefused),
        new(nameof(ReplacementWaitsForItsSave),ReplacementWaitsForItsSave),
        new(nameof(StoppedReplacement),StoppedReplacement),
        new(nameof(LeftOutDuringReplacement),LeftOutDuringReplacement),
        new(nameof(SavesOfAGroup),SavesOfAGroup),
        new(nameof(FolderDeletedBeforeAStop),FolderDeletedBeforeAStop),
        new(nameof(UnconfirmedRemoval),UnconfirmedRemoval),
        new(nameof(RefusedCustody),RefusedCustody),
        new(nameof(RefusedReplacement),RefusedReplacement),
        new(nameof(CaseRenameAfterEdit),CaseRenameAfterEdit),
        new(nameof(DownloadRaces),DownloadRaces),
        new(nameof(FullDiskStopsDownloads),FullDiskStopsDownloads),
        new(nameof(DownloadsBesideAHeldUpload),DownloadsBesideAHeldUpload),
        new(nameof(ParentHeldForReplacement),ParentHeldForReplacement),
        new(nameof(ChildChangedForReplacement),ChildChangedForReplacement),
        new(nameof(UnreadOnlineOnly),UnreadOnlineOnly),
        new(nameof(VerifiedRanges),VerifiedRanges),
        new(nameof(OnlineOnly),()=>OnClock((_,db,clock,_,_)=>
        {
            clock.AdvanceSave();
            return OnlineOnly(db,clock:clock);
        })),
        new(nameof(FolderFactsWithoutChildren),FolderFactsWithoutChildren),
        new(nameof(RecordedDeletion),RecordedDeletion),
        new(nameof(Loop.DownloadBelowFileCheck), Loop.DownloadBelowFileCheck.Run));

    private static Task ForbiddenName() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        var actor=engine(()=>{});
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("CON",current)],null,default);
        var forbidden=DueBatch.Read(db, pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),1,default).Batch.Rows.Single();
        await actor.RunAsync([new(Op.Download,forbidden)],true,default);
        var notices=new List<Notice>();
        await foreach(var notice in db.Notices.NoticesAsync(pair.Id,default)) notices.Add(notice);
        Check.Require(notices is [{ Path:"CON",Error:nameof(TextKey.FailNameForbidden),NextTryMs:long.MaxValue }]
            && writer.Downloads==0,"A forbidden name must produce one rename notice and no download or timed retry");
    });

    private static Task HeldDeletes() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        var actor=engine(()=>{});
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        var row=new ItemRow(PathNames.Key("file"),"file",null,"file",null,current,new(false,null,null,null,"id","previous","hash",1,1),0,null);
        var directory=Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"held"));
        var following=Path.Combine(pair.LocalRoot,"following"); File.WriteAllText(following,"original");
        var actual=LocalStat.Read(following)!;
        var stale=new ItemRow(PathNames.Key("following"),"following","following",null,actual with {Size=actual.Size+1},null,row.Base,0,null);
        var local=new ItemRow(PathNames.Key("held"),"held","held",null,LocalStat.Read(directory.FullName),null,new(true,null,null,null,null,null,null,null,null),0,null);
        var previous=PairActivitySlot.Current.Value;
        var attempted=new List<string?>();
        var slot=PairActivitySlot.Current.Value=new(()=>{
            if(PairActivitySlot.Current.Value?.Operation is {Kind:PairActivityKind.Delete,IsFolder:false} delete) attempted.Add(delete.WritePath);
        }) {Phase=new(PairActivityKind.Apply,PlannedChanges:3,ProcessedChanges:0)};
        try {
            var held=await actor.RunAsync([new(Op.DeleteRemote,row),new(Op.DeleteLocal,local),new(Op.DeleteLocal,stale)],false,default);
            Check.Require(held && attempted.SequenceEqual(["following"]) && Directory.Exists(directory.FullName) && File.ReadAllText(following)=="original" && slot.Read() is {Kind:PairActivityKind.Apply,ProcessedChanges:1,PlannedChanges:3},
                "Held deletes must leave both sides intact and count the following refusal exactly once");
        } finally { PairActivitySlot.Current.Value=previous; }
        Check.Require(writer.Deletes.Count==0,"Mirrored a PC absence before the journal observed the completed write");
    });

    // A refused delete backs off; one whose reply is lost, also when the pass is cancelled meanwhile, asks for a new observation instead of a second try.
    private static Task RefusedAndLostReplies() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        bool relist=false; var actor=engine(()=>relist=true);
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("file",current)],null,default);
        var row=new ItemRow(PathNames.Key("file"),"file",null,"file",null,current,new(false,null,null,null,"id","previous","hash",1,1),0,null);
        var noBase=row with {Key="other",Path="other",RemoteName="other",Base=null};
        await actor.RunAsync([new(Op.DeleteRemote,row),new(Op.DeleteRemote,noBase)],true,default);
        Check.Require(writer.Deletes is [var sent] && sent with {Confirm=null}==new DeleteItem("/file","current"),"A delete used a stale revision or had no base");
        var selected=await actor.RenameAsync([new(Op.RenameRemote,row,"next")],default);
        Check.Require(writer.Moves.Single()==new MoveItem("/file","/next",current.Id) && selected is [RenameOutcome.TooMany],"Selected rename lost its identity or refusal");
        writer.MoveError="too_many_files";
        Check.Require((await actor.RenameAsync([new(Op.RenameRemote,row,"next")],default)) is [RenameOutcome.Refused],"Actor interpreted a provider wire error");
        writer.MoveError=nameof(TextKey.FailDropboxTooManyFiles);
        var due=(clock.GetUtcNow()+EvenBackoff().Backoff.RetryDelay(row.Tries+1)).ToUnixTimeMilliseconds();
        Check.Require(await db.Observed.NextDueAsync(pair.Id,default)==due,"Refused did not schedule the existing backoff");
        writer.DeleteOutcome=Outcome.Lost;
        var retry=DueBatch.Read(db, pair.Id,due,1,default).Batch.Rows.Single();
        await actor.RunAsync([new(Op.DeleteRemote,retry with {Base=row.Base})],true,default);
        Check.Require(relist && await db.Observed.NextDueAsync(pair.Id,default) == clock.GetUtcNow().ToUnixTimeMilliseconds(),"Lost reply did not restart observation");
        using(var cancelled=new CancellationTokenSource()) {
            relist=false; writer.Delete=_=>{cancelled.Cancel();return Task.FromResult(new WriteResult(Outcome.Lost,null,null,null));};
            try {await actor.RunAsync([new(Op.DeleteRemote,row)],true,cancelled.Token);throw new InvalidDataException("engine swallowed cancellation after submission");}
            catch(OperationCanceledException) when(cancelled.IsCancellationRequested) { }
            Check.Require(relist,"uncertain cancelled commit did not request observation"); writer.Delete=null;
        }
        await actor.RunAsync([new(Op.MoveRemote,row,"next",Other:noBase with {Key="next",Path="next"})],true,default);
        Check.Require(DueBatch.Read(db, pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),1,default).Batch.Rows.Single().Key==row.Key,"An oversized move must leave the source due for replanning");
    });

    // The pair is stopped while one file of a group still waits: the file that Dropbox has confirmed is logged and recorded, the other one is neither.
    private static Task ConfirmedBeforeAStop() => OnClock(async (pair,db,clock,writer,_) =>
    {
        var events=new List<RunEvent>(); using var stop=new CancellationTokenSource(); const string sent="sent", waiting="waiting";
        var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(),writer,writer,EvenBackoff(),new Loop.RepairChecks.Log(line=>events.Add(RunEvent.Parse(line))),clock,()=>{});
        ItemRow Row(string name)=>db.Pairs.Find(pair.Id,PathNames.Key(name))!;
        foreach(var name in new[]{sent,waiting}) {
            var full=Path.Combine(pair.LocalRoot,name); File.WriteAllText(full,name);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(name,LocalStat.Read(full))],null,default);
        }
        var before=Row(waiting); var confirmed=Version(File.ReadAllBytes(Path.Combine(pair.LocalRoot,sent)));
        writer.Upload=item=>{
            if(item.RemotePath=="/"+sent) return Task.FromResult(new WriteResult(Outcome.Done,confirmed,null,null));
            stop.Cancel(); return Task.FromResult(WriteResult.Cancelled);
        };
        try { await actor.RunAsync([new(Op.Upload,Row(sent)),new(Op.Upload,Row(waiting))],true,stop.Token); throw new InvalidDataException("The stop was swallowed"); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        var told=events.Where(e=>e.Path.Length!=0).ToArray();
        Check.Require(told is [{Kind:RunEventKind.Effect,What:nameof(Op.Upload),Path:sent}],"Logged at the stop: "+string.Join("; ",told));
        Check.Require(Row(sent).Base?.RemoteRev==confirmed.Rev && Row(waiting)==before,$"Recorded at the stop: {Row(sent)}; {Row(waiting)}");
    });

    // Files that both sides have, each with a newer version in Dropbox that the check's provider serves; those that conflict carry the notice of it.
    private static async Task<Step[]> Newer(PairDef pair,Db db,Provider reader,string[] names,Func<string,bool> conflicts)
    {
        byte[] mine=[4];
        reader.DownloadBytes=[1,2,3];
        var source=Version(reader.DownloadBytes);
        foreach(var name in names) File.WriteAllBytes(Path.Combine(pair.LocalRoot,name),mine);
        await db.Observed.ApplyLocalAsync(pair.Id,names.Select(n=>new LocalSeen(n,LocalStat.Read(Path.Combine(pair.LocalRoot,n)))).ToArray(),null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,names.Select(n=>new RemoteSeen(n,source with {Id=n})).ToArray(),null,default);
        return names.Select(n=>new Step(Op.Download,db.Pairs.Find(pair.Id,PathNames.Key(n))!,Note:conflicts(n) ? nameof(TextKey.InfoNewestRemoteWon) : null)).ToArray();
    }

    // While another file of its group still runs, a second reader finds the notice of a conflict that is done: in the part that runs beside, in the ordered part, and where one step follows the other.
    private static Task ConflictSavedBeforeItsGroup() => OnClock(async (pair,db,clock,reader,_) =>
    {
        var bin=Path.Combine(pair.LocalRoot,"own-bin");
        using var second=db.Connect();
        ItemRow Row(string name)=>second.Find(pair.Id,PathNames.Key(name))!;
        Actor Logging(Action<string> line)=>new(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,PcUser.Device(bin),reader,reader,EvenBackoff(),new Loop.RepairChecks.Log(line),clock,()=>{});
        const string folder="folder", conflict="conflict", held="held";
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot,folder));
        await db.Observed.ApplyLocalAsync(pair.Id,[new(folder,LocalStat.Read(Path.Combine(pair.LocalRoot,folder)))],null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folder,new(true,folder,null,null,0,1))],null,default);
        List<string> failures=[];
        foreach(var (place,first) in new (string,Step[])[] { ("",[]), (folder+"/",[new(Op.CreateLocalFolder,Row(folder))]) })
        {
            var steps=await Newer(pair,db,reader,[place+conflict,place+held],name=>name==place+conflict);
            var entered=Signal();
            var release=Signal();
            var placed=Signal();
            var actor=Logging(line=>{ if(line.StartsWith($"Effect\tDownload\t{place+conflict}\t",StringComparison.Ordinal)) placed.TrySetResult(); });
            reader.Open=(path,_)=>Task.FromResult<Stream>(path=="/"+place+held ? new HeldBody(reader.DownloadBytes!,entered,release.Task) : new MemoryStream(reader.DownloadBytes!));
            var run=actor.RunAsync([..first,..steps],true,default);
            try
            {
                await Host.HostWaits.Comes("the conflict placed and the other download open",Task.WhenAll(placed.Task,entered.Task),run);
                using var soon=new CancellationTokenSource(Check.HangLimit);
                await Until(()=>Row(place+conflict).Base!=null,soon.Token,run);
                Check.Require(SavedNotice.KeptEntry(Row(place+conflict).LastError) is {} entry && File.ReadAllBytes(Path.Combine(bin,entry,conflict)) is [4],$"The saved notice does not name the replaced version: {Row(place+conflict)}");
                Check.Require(Row(place+held).Base==null && !run.IsCompleted,"The other download did not run any more");
            }
            catch(TimeoutException error) { failures.Add($"'{place}': {error.Message}"); }
            finally
            {
                release.TrySetResult();
                await run;
            }
            Check.Require(new[]{conflict,held}.All(name=>Row(place+name).Base!=null && File.ReadAllBytes(Path.Combine(pair.LocalRoot,place+name)) is [1,2,3]),"The group did not end with both files");
            Check.Require(SavedNotice.KeptEntry(Row(place+conflict).LastError)!=null && Row(place+held).LastError==null,"The group changed the saved notice, or an ordinary download has one");
        }
        reader.Open=null;

        // A file gives way to a folder of its name in Dropbox; the next one of the group is told only after it.
        string[] files=["first","next"];
        foreach(var name in files) File.WriteAllBytes(Path.Combine(pair.LocalRoot,name),[5]);
        await db.Observed.ApplyLocalAsync(pair.Id,files.Select(n=>new LocalSeen(n,LocalStat.Read(Path.Combine(pair.LocalRoot,n)))).ToArray(),null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,files.Select(n=>new RemoteSeen(n,new(true,n,null,null,0,1))).ToArray(),null,default);
        string? found=null;
        var ordered=Logging(line=>{ if(line.StartsWith("Effect\tDeleteLocal\tnext\t",StringComparison.Ordinal)) found=Row("first").LastError; });
        await ordered.RunAsync(files.Select(n=>new Step(Op.DeleteLocal,Row(n),Note:nameof(TextKey.InfoTieRemoteWon))).ToArray(),true,default);
        if(found!=nameof(TextKey.InfoTieRemoteWon)) failures.Add($"One after the other: the reader found '{found}'");
        Check.Require(files.All(n=>Row(n) is {LastError:nameof(TextKey.InfoTieRemoteWon)} && !File.Exists(Path.Combine(pair.LocalRoot,n))),"A file that gave way kept its place or has no notice");
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    });

    // Refuses the chosen saves, counted from 1, as a full disk does, and tells of each of the others once it stands.
    private sealed class RefusingBase(IBaseStore store,Func<int,bool> refuses,Action<int>? saved=null) : IBaseStore
    {
        internal readonly List<int> Asked=[];
        public IAsyncEnumerable<ItemRow> RestoreRowsAsync(string pairId,CancellationToken ct)=>store.RestoreRowsAsync(pairId,ct);
        public Task ForgetAsync(string pairId,IReadOnlyList<string> keys,CancellationToken ct)=>store.ForgetAsync(pairId,keys,ct);
        public async Task RecordAsync(string pairId,IReadOnlyList<Recorded> results,CancellationToken ct)
        {
            int save;
            lock(Asked)
            {
                Asked.Add(results.Count);
                save=Asked.Count;
            }
            if(refuses(save)) throw new InsufficientSpaceException(new IOException(nameof(RefusingBase)));
            await store.RecordAsync(pairId,results,ct);
            saved?.Invoke(save);
        }
    }

    // When the save right after the file fails, the result goes with its group: once saved and once told. A failure that lasts ends the batch as a full disk does.
    private static Task ConflictSaveRefused() => OnClock(async (pair,db,clock,reader,_) =>
    {
        List<string> failures=[];
        foreach(var lasting in new[]{false,true})
        {
            string conflict=$"{lasting}-conflict", other=$"{lasting}-other";
            var steps=await Newer(pair,db,reader,[conflict,other],name=>name==conflict);
            var store=new RefusingBase(db.Base,save=>lasting ? save>=2 : save==2); // The first save is the one before the replacement.
            var lines=new ConcurrentQueue<string>();
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,store,PcUser.Device(),reader,reader,EvenBackoff(),new Loop.RepairChecks.Log(lines.Enqueue),clock,()=>{});
            var progress=PairActivitySlot.Current.Value=new();
            progress.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Length,ProcessedChanges:0);
            bool ended=false;
            try { await actor.RunAsync(steps,true,default); }
            catch(InsufficientSpaceException) { ended=true; }
            finally { PairActivitySlot.Current.Value=null; }
            void Require(bool holds,string what)
            {
                if(!holds) failures.Add($"{(lasting ? "Lasting" : "Once")}: {what}");
            }
            var row=db.Pairs.Find(pair.Id,PathNames.Key(conflict))!;
            var notices=new List<Notice>();
            await foreach(var notice in db.Notices.NoticesAsync(pair.Id,default)) notices.Add(notice);
            Require(ended==lasting,ended ? "the batch ended" : "a failed save of the group was not told");
            Require(store.Asked.SequenceEqual([1,1,2]),"saves of "+string.Join(", ",store.Asked));
            Require(notices.Count(n=>n.Path==conflict)==(lasting ? 0 : 1) && (SavedNotice.KeptEntry(row.LastError)==null)==lasting && (row.Base==null)==lasting,$"the row is {row}");
            Require(lines.Count(line=>line.StartsWith($"Effect\tDownload\t{conflict}\t",StringComparison.Ordinal))==1,"the file was not told once");
            Require(lines.Count(line=>line.StartsWith($"Stage\t{nameof(IBaseStore.RecordAsync)}\t{conflict}\t",StringComparison.Ordinal) && line.Contains(nameof(RefusingBase),StringComparison.Ordinal))==1,"the failed save is not in the log");
            Require(!lines.Any(line=>line.StartsWith("Failed\t",StringComparison.Ordinal)),"the file counts as failed");
            Require(progress.Phase?.ProcessedChanges==steps.Length,$"counted {progress.Phase?.ProcessedChanges}");
        }
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    });

    private static readonly byte[] Mine=[4];
    // The steps in which something of the PC gives way in a conflict: a file to a newer file that is downloaded or comes from the bin, a folder to a file, and a file to a folder.
    private static async Task<Step[]> Losing(PairDef pair,Db db,Provider reader,ILocalFiles files,string prefix)
    {
        reader.DownloadBytes=[1,2,3];
        byte[] old=[9,9];
        string file=prefix+"file", kept=prefix+"kept", folder=prefix+"folder", taken=prefix+"taken";
        var newer=Version(reader.DownloadBytes) with {Modified=DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()};
        var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,files,reader,reader,EvenBackoff(),new Sink(),TimeProvider.System,()=>{});
        async Task Write(string name,byte[] bytes)
        {
            var full=Path.Combine(pair.LocalRoot,name);
            File.WriteAllBytes(full,bytes);
            File.SetLastWriteTimeUtc(full,DateTime.UtcNow.AddHours(-2));
            await Seen(pair,db,name);
        }
        Task Remote(string name,RemoteFacts? facts)=>db.Observed.ApplyRemoteAsync(pair.Id,[new(name,facts is null ? null : facts with {Id=name})],null,default);
        Task Run(Op op,string name)=>actor.RunAsync([new(op,db.Pairs.Find(pair.Id,PathNames.Key(name))!)],true,default);

        await Write(file,old);
        await Remote(file,Version(old));
        await Run(Op.Record,file);
        await Write(file,Mine);
        await Remote(file,newer);

        await Write(kept,reader.DownloadBytes);
        await Remote(kept,newer);
        await Run(Op.Record,kept);
        await Remote(kept,null);
        await Run(Op.DeleteLocal,kept);
        await Write(kept,Mine);
        await Remote(kept,newer);

        Directory.CreateDirectory(Path.Combine(pair.LocalRoot,folder));
        await Seen(pair,db,folder);
        await Write(folder+"/inside",Mine);
        await Remote(folder,newer);

        await Write(taken,Mine);
        await Remote(taken,new(true,taken,null,null,0,1));

        var steps=new[]{file,kept,folder,taken}.Select(name=>Decided(db,pair,name)).ToArray();
        Check.Require(steps.Select(s=>s.Op).SequenceEqual([Op.Download,Op.Download,Op.Download,Op.DeleteLocal]) && steps.All(s=>NoticeKeys.ReplacedLocal(s.Note)),"The steps are not the four conflicts: "+string.Join(", ",steps.Select(s=>$"{s.Op} {s.Note}")));
        return steps;
    }
    private static Task Seen(PairDef pair,Db db,string name)=>db.Observed.ApplyLocalAsync(pair.Id,[new(name,LocalStat.Read(Path.Combine(pair.LocalRoot,name)))],null,default);
    private static Step Decided(Db db,PairDef pair,string name)=>SyncShark.Core.Decide.Decider.For(new(db.Pairs.Find(pair.Id,PathNames.Key(name))!,null,DateTimeOffset.UtcNow,null,false,null,null,EvenBackoff().CaseRenameSuffix));
    // Collects what does not hold for this step, so that one run tells of all steps.
    private static Action<bool,string> Requires(List<string> failures,Step step)=>(holds,what)=>
    {
        if(!holds) failures.Add($"{step.Row.Path}: {what}");
    };
    // Whether the bin holds the version of Dropbox for this step, so that nothing is downloaded for it.
    private static bool FromBin(Step step)=>step.Row.Path.EndsWith("kept",StringComparison.Ordinal);
    // Whether the version of the PC stands in its place, unchanged.
    private static bool Stands(PairDef pair,Step step)
    {
        var full=Path.Combine(pair.LocalRoot,step.Row.Path);
        if(step.Row.Local!.IsFolder) full=Path.Combine(full,"inside");
        return File.Exists(full) && File.ReadAllBytes(full).SequenceEqual(Mine);
    }
    // Whether the PC holds what Dropbox has; a file that gives way to a folder has only left its place.
    private static bool Replaced(PairDef pair,Step step)
    {
        var full=Path.Combine(pair.LocalRoot,step.Row.Path);
        return step.Op==Op.DeleteLocal ? !Path.Exists(full) : File.Exists(full) && File.ReadAllBytes(full) is [1,2,3];
    }

    // While the database takes no save, what loses a conflict stays in its place; the same step carries the change and its notice once it does.
    private static Task ReplacementWaitsForItsSave() => OnClock(async (pair,db,clock,reader,_) =>
    {
        var files=PcUser.Device(Path.Combine(pair.LocalRoot,"own-bin"));
        List<string> failures=[];
        foreach(var step in await Losing(pair,db,reader,files,""))
        {
            var Require=Requires(failures,step);
            ItemRow Row()=>db.Pairs.Find(pair.Id,step.Row.Key)!;
            int downloads=reader.Downloads;
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,new RefusingBase(db.Base,save=>save==1),files,reader,reader,EvenBackoff(),new Sink(),clock,()=>{});
            bool ended=false;
            try
            {
                await actor.RunAsync([step],true,default);
            }
            catch(InsufficientSpaceException)
            {
                ended=true;
            }
            Require(ended,"the refused save did not end the batch");
            Require(Stands(pair,step),"the version of the PC left its place");
            Require(Row()==step.Row,$"the row changed: {Row()}");
            if(!Stands(pair,step)) continue;
            await actor.RunAsync([step],true,default);
            Require(Replaced(pair,step),"the next try did not carry the change");
            Require(!FromBin(step) || reader.Downloads==downloads,"the version did not come from the bin");
            Require(SavedNotice.Read(Row().LastError).Reason==step.Note,$"the notice is {Row().LastError}");
        }
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    });

    // A stop right after the save, and one after the version of the PC went to the bin. What the database then holds decides for Dropbox's version again, and nothing is deleted or sent there.
    private static Task StoppedReplacement() => OnClock(async (pair,db,clock,reader,_) =>
    {
        var bin=Path.Combine(pair.LocalRoot,"own-bin");
        List<string> failures=[];
        foreach(var left in new[]{false,true})
        {
            foreach(var step in await Losing(pair,db,reader,PcUser.Device(bin),left ? "left-" : "saved-"))
            {
                var Require=Requires(failures,step);
                int downloads=reader.Downloads;
                using var stop=new CancellationTokenSource();
                // The bin tells of a file it has taken before the new one is put in place.
                var told=new Loop.RepairChecks.Log(line=>
                {
                    if(!left || !line.Contains(nameof(ILocalFiles.Recycle),StringComparison.Ordinal)) return;
                    stop.Cancel();
                    stop.Token.ThrowIfCancellationRequested();
                });
                // A folder's items are saved after they went and before the file comes; after a file that gave way comes the save of its notice.
                var store=new RefusingBase(db.Base,save=>left && step.Op==Op.DeleteLocal && save>1,save=>
                {
                    if(save==(left ? 2 : 1)) stop.Cancel();
                });
                var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,store,new LocalWrites(told) {RecoveryRoot=bin},reader,reader,EvenBackoff(),new Sink(),clock,()=>{});
                bool ended=false;
                try
                {
                    await actor.RunAsync([step],true,stop.Token);
                }
                catch(Exception e) when(e is OperationCanceledException or InsufficientSpaceException)
                {
                    ended=true;
                }
                Require(ended,"the step was not stopped");
                Require(left ? !Path.Exists(Path.Combine(pair.LocalRoot,step.Row.Path)) : Stands(pair,step),"the stop came at another place");

                await using var reopened=await Db.OpenAsync(Path.Combine(pair.LocalRoot,"fixture.db"),default,clock);
                var row=reopened.Pairs.Find(pair.Id,step.Row.Key)!;
                Require(row with {Tries=step.Row.Tries}==step.Row,$"the save changed more than the tries: {row}");
                if(left) await Seen(pair,reopened,step.Row.Path);
                var again=Decided(reopened,pair,step.Row.Path);
                Require(left ? again.Op==(step.Op==Op.DeleteLocal ? Op.CreateLocalFolder : Op.Download) : again.Op==step.Op && again.Note==step.Note,$"decided again: {again.Op} {again.Note}");
                var next=new Actor(pair,()=>new(pair,DriveType.Fixed),reopened.Observed,reopened.Base,PcUser.Device(bin),reader,reader,EvenBackoff(),new Sink(),clock,()=>{});
                await next.RunAsync([again],true,default);
                Require(again.Op==Op.CreateLocalFolder ? Directory.Exists(Path.Combine(pair.LocalRoot,step.Row.Path)) : Replaced(pair,step),"the version of Dropbox is not in its place");
                Require(!FromBin(step) || reader.Downloads==downloads,"the version did not come from the bin");
            }
        }
        Check.Require(reader.Deletes.Count==0,"Something was deleted in Dropbox");
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    });

    // A folder is set to Not synced while the version that replaces something in it is still read, from Dropbox or from the bin, or while the row is saved right before the replacement.
    // What stands on the PC stays, without a notice and without a next try. Once the folder syncs again, and under rules that then stay the same, the same conflict goes through.
    private static Task LeftOutDuringReplacement() => OnClock(async (pair,db,clock,reader,_) =>
    {
        var bin=Path.Combine(pair.LocalRoot,"own-bin");
        string[] InBin()=>[..new RecycleBinReader().RecoveredVersions(bin).Order(StringComparer.Ordinal)];
        List<string> failures=[];
        foreach(var saving in new[]{false,true})
        {
            var folder=saving ? "saving" : "reading";
            Directory.CreateDirectory(Path.Combine(pair.LocalRoot,folder));
            foreach(var step in (await Losing(pair,db,reader,PcUser.Device(bin),folder+"/")).Where(s=>saving || s.Op==Op.Download))
            {
                var Require=Requires(failures,step);
                ItemRow Row()=>db.Pairs.Find(pair.Id,step.Row.Key)!;
                var rules=db.Pairs.Find(pair.Id)!;
                async Task Save(params Exclusion[] left)
                {
                    clock.AdvanceSave();
                    await db.Pairs.SetRulesAsync(pair.Id,now=>now with {Exclusions=left},default);
                    rules=db.Pairs.Find(pair.Id)!;
                }
                bool leftOut=false;
                void LeaveOut()
                {
                    if(leftOut) return;
                    leftOut=true;
                    Task.Run(()=>Save(new Exclusion(folder))).GetAwaiter().GetResult();
                }
                TaskCompletionSource entered=Signal(), release=Signal();
                reader.Open=(_,_)=>Task.FromResult<Stream>(new HeldBody([1,2,3],entered,release.Task));
                int downloads=reader.Downloads;
                var before=InBin();
                var lines=new ConcurrentQueue<string>();
                var store=new RefusingBase(db.Base,_=>false,_=>
                {
                    if(saving) LeaveOut();
                });
                var actor=new Actor(pair,()=>new(rules,DriveType.Fixed),db.Observed,store,PcUser.Device(bin),reader,reader,EvenBackoff(),new Loop.RepairChecks.Log(lines.Enqueue),clock,()=>{});
                // The version in the bin is shown as a move before its bytes are checked.
                PairActivitySlot.Current.Value=new(()=>
                {
                    if(!saving && PairActivitySlot.Current.Value?.Operation is {Kind:PairActivityKind.Move}) LeaveOut();
                });
                try
                {
                    var run=actor.RunAsync([step],true,default);
                    try
                    {
                        if(!saving && !FromBin(step))
                        {
                            using var watchdog=new CancellationTokenSource(Check.HangLimit);
                            await Until(()=>entered.Task.IsCompleted,watchdog.Token,run);
                            LeaveOut();
                        }
                    }
                    finally
                    {
                        release.SetResult();
                        await run;
                    }
                    Require(leftOut,"no rule was saved meanwhile");
                    Require(Stands(pair,step),"the version of the PC left its place");
                    Require(InBin().SequenceEqual(before),"the bin changed");
                    Require(!Directory.EnumerateFiles(pair.LocalRoot).Any(file=>StageNames.IsStage(Path.GetFileName(file))),"the download was left behind");
                    // Only the save before the replacement, when the rule came after it, has counted a try.
                    Require(Row()==step.Row with {Tries=step.Row.Tries+(saving ? 1 : 0)},$"the row is {Row()}");
                    Require(!await db.Notices.NoticesAsync(pair.Id,default).AnyAsync(notice=>notice.Path==step.Row.Path),"a notice stands");
                    Require(lines.Count(line=>line.Contains(step.Row.Path,StringComparison.Ordinal))==1 && lines.Any(line=>line.Contains($"{step.Op}\t{step.Row.Path}\t",StringComparison.Ordinal) && line.Contains(nameof(RecordKind.Refused),StringComparison.Ordinal)),"the log says "+string.Join(" | ",lines));
                    var later=clock.GetUtcNow().AddYears(1).ToUnixTimeMilliseconds();
                    Require(DueBatch.Read(db,pair.Id,later,int.MaxValue,default).Batch.Rows.All(row=>row.Key!=step.Row.Key),"a left-out item is due again");
                    if(!Stands(pair,step)) continue;

                    await Save();
                    var again=Decided(db,pair,step.Row.Path);
                    Require(again.Op==step.Op && again.Note==step.Note,$"decided again: {again.Op} {again.Note}");
                    await actor.RunAsync([again],true,default);
                    Require(Replaced(pair,step),"the same conflict did not go through under unchanged rules");
                    Require(SavedNotice.Read(Row().LastError).Reason==step.Note,$"the notice is {Row().LastError}");
                    Require(reader.Downloads-downloads==(step.Op==Op.Download && !FromBin(step) ? 2 : 0),$"{reader.Downloads-downloads} downloads");
                }
                finally
                {
                    PairActivitySlot.Current.Value=null;
                    reader.Open=null;
                    await Save();
                }
            }
        }
        // Choosing the recorded cloud version over a local edit drops the base in a second save.
        const string chosen="choice/file";
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"choice"));
        var full=Path.Combine(pair.LocalRoot,chosen);
        File.WriteAllBytes(full,reader.DownloadBytes!);
        await Seen(pair,db,chosen);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(chosen,Version(reader.DownloadBytes!))],null,default);
        ItemRow Choice()=>db.Pairs.Find(pair.Id,PathNames.Key(chosen))!;
        var agreed=Choice();
        await db.Base.RecordAsync(pair.Id,[new(agreed,RecordKind.Synced,agreed.Local,agreed.Remote,null,null,0)],default);
        File.WriteAllBytes(full,Mine);
        await Seen(pair,db,chosen);
        var current=pair;
        var savingChoice=new RefusingBase(db.Base,_=>false,save=>
        {
            if(save!=2) return;
            clock.AdvanceSave();
            db.Pairs.SetRulesAsync(pair.Id,now=>now with {Exclusions=[new("choice")]},default).GetAwaiter().GetResult();
            current=db.Pairs.Find(pair.Id)!;
        });
        var choosing=new Actor(pair,()=>new(current,DriveType.Fixed),db.Observed,savingChoice,PcUser.Device(bin),reader,reader,EvenBackoff(),new Sink(),clock,()=>{});
        var choice=new Step(Op.Download,Choice(),Note:nameof(TextKey.InfoTieRemoteWon));
        await choosing.RunAsync([choice],true,default);
        Requires(failures,choice)(current!=pair && Choice() is {Base:null,LastError:null} && Stands(pair,choice) &&
            DueBatch.Read(db,pair.Id,long.MaxValue,int.MaxValue,default).Batch.Rows.All(row=>row.Key!=choice.Row.Key),"the file changed or was due after the base was dropped");
        Check.Require(reader.Deletes.Count==0 && reader.Moves.Count==0,"Something was sent to Dropbox");
        Check.Require(failures.Count==0,string.Join(Environment.NewLine,failures));
    });

    // Ordinary downloads are saved together, however many they are and although they replace a file; each conflict among them costs two saves more, one before the replacement and one for its notice.
    private static Task SavesOfAGroup() => OnClock(async (pair,db,_,reader,engine) =>
    {
        async Task<int> Commits(string name,int ordinary,int conflicts)
        {
            var steps=await Newer(pair,db,reader,Enumerable.Range(0,ordinary+conflicts).Select(i=>$"{name}-{i}").ToArray(),file=>int.Parse(file[(name.Length+1)..],System.Globalization.CultureInfo.InvariantCulture)>=ordinary);
            int commits=0;
            await Harness.SqlTrace.TraceOpened(sql=>{ if(sql.StartsWith("COMMIT",StringComparison.OrdinalIgnoreCase)) Interlocked.Increment(ref commits); },()=>engine(()=>{}).RunAsync(steps,true,default));
            Check.Require(steps.All(s=>db.Pairs.Find(pair.Id,s.Row.Key) is {Base:not null} row && (row.LastError==null)==(s.Note==null)),"A download was not saved, or a notice is missing");
            return commits;
        }
        var saves=(await Commits("ten",10,0),await Commits("forty",40,0),await Commits("mixed",10,10));
        Console.WriteLine($"Saves of a group: 10 ordinary {saves.Item1}, 40 ordinary {saves.Item2}, 10 ordinary and 10 conflicts {saves.Item3}");
        Check.Require(saves is (1,1,21),$"Saves of 10 and 40 ordinary downloads and of 10 with 10 conflicts: {saves}");
    });

    // Dropbox confirms the deletion of a folder while the pair is being stopped: the folder's record goes with it.
    private static Task FolderDeletedBeforeAStop() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        using var stop=new CancellationTokenSource(); var folder=new RemoteFacts(true,"id",null,null,0,0); var key=PathNames.Key("folder");
        await db.Base.RecordAsync(pair.Id,[new(new ItemRow(key,"folder",null,null,null,null,null,0,null),RecordKind.Synced,null,folder,null,null,0,Again:true)],default);
        writer.Seen=_=>folder;
        writer.Delete=async item=>{
            if(await FakeDropbox.Stopped(item,default) is {} refused) return refused;
            stop.Cancel(); return new(Outcome.Done,null,null,null);
        };
        try { await engine(()=>{}).RunAsync([new(Op.DeleteRemote,db.Pairs.Find(pair.Id,key)!)],true,stop.Token); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        Check.Require(stop.IsCancellationRequested && writer.Deletes.Count==1 && db.Pairs.Find(pair.Id,key)==null,"A folder that Dropbox deleted before the stop kept its record");
    });

    // After an unconfirmed delete the path is empty (moved, unreadable) or holds a replacement; only the ID read may settle it.
    private static Task UnconfirmedRemoval() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        var actor=engine(()=>{});
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        var full=Path.Combine(pair.LocalRoot,"file"); File.WriteAllText(full,"kept");
        await db.Observed.ApplyLocalAsync(pair.Id,[new("file",LocalStat.Read(full))],null,default); await db.Observed.ApplyRemoteAsync(pair.Id,[new("file",current)],null,default);
        var recorded=db.Pairs.Find(pair.Id,PathNames.Key("file"))!; await db.Base.RecordAsync(pair.Id,[new(recorded,RecordKind.Synced,recorded.Local,recorded.Remote,null,null,0)],default);
        writer.DeleteOutcome=Outcome.Lost;
        var removal=new PendingRemoval("file",Side.Remote,current.Id,current.Rev);
        foreach(var (atPath,byId,settled) in new (RemoteFacts?,Func<RemoteFacts?>,bool)[] {
            (null,()=>current,false), (null,()=>throw new InvalidDataException(),false), (current with {Id="replacement"},()=>null,true) })
        {
            int before=writer.Deletes.Count; int? left=null;
            writer.Seen=address=>writer.Deletes.Count==before ? current : address==current.Id ? byId() : atPath;
            try { left=await actor.RemoveAsync(removal,false,()=>true,default); }
            catch(Exception e) when(e is ItemFailedException {Cause:TextKey.FailDropboxOutcomeUnknown} or InvalidDataException) { }
            Check.Require(writer.Deletes.Count==before+1 && writer.Deletes[^1] with {Confirm=null}==new DeleteItem("/file",current.Rev) && left==(settled ? 0 : null),
                "An unconfirmed delete was replayed, unbound or settled without reading its identity");
        }
    });

    // A regular file at the private root prevents custody before any rename.
    private static Task RefusedCustody() => OnClock(async (pair,db,clock,writer,_) =>
    {
        var blocked=Path.Combine(pair.LocalRoot,"blocked"); File.WriteAllText(blocked,"keep");
        var vetoPair=pair with {Id="veto",Rules=new([],[],FirstSyncs:[new FirstSyncRange("",FirstRunPolicy.NewestWins,OneSidePolicy.RespectDeletes)])};
        var leaf=Path.Combine(pair.LocalRoot,"leaf"); var bytes=RandomNumberGenerator.GetBytes(32); await File.WriteAllBytesAsync(leaf,bytes);
        clock.AdvanceSave();
        await db.Pairs.AddAsync(vetoPair,default);
        await db.Observed.ApplyLocalAsync(vetoPair.Id,[new("leaf",LocalStat.Read(leaf))],null,default);
        var vetoActor=new Actor(vetoPair,()=>new(vetoPair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites { RecoveryRoot = blocked },writer,writer,EvenBackoff(),new Sink(),clock,()=>{});
        var refused = Version(bytes).Hash;
        foreach (var op in new[] { Op.DeleteLocal, Op.Download }) {
            if (op == Op.Download) {
                writer.DownloadBytes = [1];
                await db.Observed.ApplyRemoteAsync(vetoPair.Id,[new("leaf",Version(writer.DownloadBytes))],null,default);
            }
            using var c = db.Connect();
            await vetoActor.RunAsync([new(op,c.Find(vetoPair.Id,PathNames.Key("leaf"))!)],true,default);
            var count = 0;
            await foreach (var n in db.Notices.NoticesAsync(vetoPair.Id,default)) {
                Check.Require(RecycleRefusal.BoundHash(vetoPair,n.Item,n.Argument) == refused, "Refusal bound the wrong bytes");
                count++; Check.Require(SyncShark.Host.Render.Reason(n,vetoPair).Contains("couldn't move it to the private recovery bin"), "Missing custody refusal reason");
            }
            Check.Require(count == 1 && (await File.ReadAllBytesAsync(leaf)).SequenceEqual(bytes),
                "Custody refusal did not keep the original and report why");
        }
    });

    private static Task RefusedReplacement() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        var path=Path.Combine(pair.LocalRoot,"leaf"); var bytes=RandomNumberGenerator.GetBytes(32); await File.WriteAllBytesAsync(path,bytes);
        var stat=LocalStat.Read(path)!;
        using var target=new HeldTarget(pair,"leaf");
        try {await ((ILocalFiles)PcUser.Device()).Recycle(pair,"leaf",stat with {Size=stat.Size+1},default); throw new InvalidDataException("Accepted a stale recycle");}
        catch(ChangedUnderneathException) { }
        Check.Require((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes),"A refused recycle changed the file");
        using var bad=new MemoryStream(bytes); using var hash=new SyncShark.Dropbox.ContentHash();
        try {await PcUser.Device().Place(pair,"leaf",current,stat,bad,hash,()=>Task.FromResult(false),default); throw new InvalidDataException("Accepted a corrupt stage");}
        catch(ItemFailedException e) when(e.Cause==TextKey.DownloadIncomplete) { }
        Check.Require((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes) && !Directory.EnumerateFiles(pair.LocalRoot).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"A rejected download lost its target or stage");
    });

    private static Task CaseRenameAfterEdit() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        var actor=engine(()=>{});
        var current=new RemoteFacts(false,"id","current","hash",1,1);
        var bytes=RandomNumberGenerator.GetBytes(32);
        const string caseName="case-edit";
        var upper=caseName.ToUpperInvariant(); var disk=Path.Combine(pair.LocalRoot,upper);
        await File.WriteAllBytesAsync(disk,bytes);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(caseName,current)],null,default);
        await db.Observed.ApplyLocalAsync(pair.Id,[new(upper,LocalStat.Read(disk))],null,default);
        var edit=Version(bytes) with {Rev="edited"}; byte[]? sent=null;
        writer.Upload=async item=>{ using var copy=new MemoryStream(); await item.Content.CopyToAsync(copy); sent=copy.ToArray(); return new(Outcome.Done,edit,null,null); };
        writer.Move=_=>new(Outcome.Done,edit,null,null);
        var edited=db.Pairs.Find(pair.Id,PathNames.Key(caseName))!;
        await actor.RunAsync([new(Op.Upload,edited)],true,default);
        IEnumerable<ItemRow> Due()=>DueBatch.Read(db,pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),int.MaxValue,default).Batch.Rows.Where(r=>r.Key==edited.Key);
        var spelled=Due().SingleOrDefault();
        Check.Require(sent!=null && sent.SequenceEqual(bytes) && spelled is {Base.RemoteRev:"edited"} && spelled.LocalName==upper && spelled.RemoteName==caseName,"Content settlement sent other bytes or swallowed a pending case rename");
        // The next turn decides the due row as the engine does and must apply the local spelling to the uploaded item.
        var rename=SyncShark.Core.Decide.Decider.For(new(spelled!,null,DateTimeOffset.UtcNow,null,false,null,writer.Clock,EvenBackoff().CaseRenameSuffix));
        Check.Require(rename.Op==Op.RenameCaseRemote,"A due case rename after an edit was not offered");
        await actor.RunAsync([rename],true,default);
        var final=db.Pairs.Find(pair.Id,edited.Key);
        Check.Require(writer.Moves[^1]==new MoveItem("/"+caseName,"/"+upper) && final is {} converged && converged.LocalName==upper && converged.RemoteName==upper && converged.Base?.RemoteHash==edit.Hash &&
            File.ReadAllBytes(disk).SequenceEqual(bytes) && !Due().Any(),"Edit plus case rename did not converge on the local spelling and uploaded bytes");
    });

    private static Task FolderFactsWithoutChildren() => OnClock(async (pair,db,clock,writer,engine) =>
    {
        using var folder=new HeldTarget(pair,"folder");
        using var renamed=new HeldTarget(pair,"renamed");
        Directory.CreateDirectory(folder.Full);
        var expected=LocalStat.Read(folder.Full)!;
        await File.WriteAllTextAsync(Path.Combine(folder.Full,"child"),"fixture");
        LocalFacts? walked=null;
        await foreach(var batch in LocalWalk.WalkAsync(pair.LocalRoot,pair.Roots!,new PathScope(pair,DriveType.Fixed),null,default))
            foreach(var entry in batch.Seen) if(entry.Path=="folder") walked=entry.Facts;
        Check.Require(expected.MtimeTicks==0 && walked==expected,"Adding a child changed the observed folder facts");
        Check.Require(LocalWrites.Move(folder,renamed,expected,false)==expected,"Folder rename changed its facts");
        File.Delete(Path.Combine(renamed.Full,"child"));
        await ((ILocalFiles)PcUser.Device()).Recycle(pair,"renamed",expected,default);
        Check.Require(!Directory.Exists(renamed.Full),"Removing a child prevented folder recycle");
    });

    private static Task RecordedDeletion() => OnClock(async (pair,db,_,_,engine) =>
    {
        var actor=engine(()=>{});
        var path=Path.Combine(pair.LocalRoot,"leaf"); var bytes=RandomNumberGenerator.GetBytes(32); await File.WriteAllBytesAsync(path,bytes);
        var version=VersionLedger.Id(bytes); int Kept()=>new RecycleBinReader().RecoveredVersions(PcUser.Bin).Count(v=>v==version);
        await db.Observed.ApplyLocalAsync(pair.Id,[new("leaf",LocalStat.Read(path))],null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("leaf",Version(bytes))],null,default);
        var leafKey=PathNames.Key("leaf");
        await actor.RunAsync([new(Op.Record,db.Pairs.Find(pair.Id,leafKey)!)],true,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new("leaf",null)],null,default);
        var keptBefore=Kept();
        await actor.RunAsync([new(Op.DeleteLocal,db.Pairs.Find(pair.Id,leafKey)!)],true,default);
        Check.Require(!File.Exists(path) && db.Pairs.Find(pair.Id,leafKey)==null,"Actor did not recycle and settle the test file");
        Check.Require(Kept()==keptBefore+1,"Recycling the test file did not add its version to the bin");
    });

    internal static async Task VerifiedRanges()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var provider=new Provider();
            // No stores: a fetch while paused has only the callback identity and the remote reader.
            var fetches = new List<string>();
            var log = new Loop.RepairChecks.Log(fetches.Add);
            var roots = pair.Roots!;
            ExplorerMarks.MarkAgreedRoot(pair with {Roots=roots with {VolumeSerial=~roots.VolumeSerial}},log);
            ExplorerMarks.ReconcilePin(pair,"missing",0,true,log);
            Check.Require(fetches.Select(RunEvent.Parse).ToArray() is
                [{What:"MarkAgreedRoot",Outcome:"Failed",Detail:var mark},{What:"ReconcilePin",Outcome:"Failed",Detail:var pin}] &&
                mark.StartsWith("ChangedUnderneathException: ",StringComparison.Ordinal) && pin.Contains("Exception: ",StringComparison.Ordinal),
                "Explorer status failures lost their exception types");
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),null!,null!,PcUser.Device(),provider,provider,SettingsParser.Load(),log,TimeProvider.System,()=>{});
            byte[] original=[1,2,3,4]; using var hash=provider.NewHash(); hash.Append(original);
            var first=new RemoteFacts(false,"id","first",hash.Finish(),original.Length,1); provider.History.Add(first.Rev!,original);
            // T8: no prefix can reach the destination from an unverified stage, even when the requested range is good.
            foreach(var (body,cancel) in new (byte[]? Body,bool Cancel)[] {(original[..^1],false),([1,2,3,9],false),(null,true),(null,false)})
            {
                using var stop=new CancellationTokenSource();
                var output=new List<byte>(); var progress=new List<(long Total,long Completed)>();
                bool partial=false,failed=false; long? start=null; long? stagedAtTransfer=null;
                provider.DownloadBytes=body;
                provider.Paused=()=>
                {
                    partial=progress.SequenceEqual([(first.Size,1L)]) && output.Count==0;
                    if(cancel) stop.Cancel();
                };
                fetches.Clear(); Exception? failure=null;
                await actor.TransferAsync("file",(first.Rev!,first.Hash!,first.Size),body==null?1:0,body==null?2:1,(at,n,b,error)=>
                {
                    if(b==null) { failed=true; failure=error; }
                    else { start??=at; stagedAtTransfer??=progress.LastOrDefault().Completed; output.AddRange(b.Take((int)n)); }
                },stop.Token,(total,completed)=>progress.Add((total,completed)));
                if (failed) Check.Require(failure != null && fetches.SequenceEqual([LogLine.Effect("Fetch","file",failure.GetType().Name + ": " + failure.Message,"Failed",first.Size)]),
                    "Failed fetch lost its exception or file size");
                Check.Require(partial,"First staged byte was not reported before the next read, or data was transferred early");
                Check.Require(progress.All(p=>p.Total==first.Size) && progress[^1].Completed==(cancel?1:(body??original).Length),"Incorrect staging progress");
                Check.Require(body!=null || cancel ? failed && output.Count==0 : !failed && start==1 && stagedAtTransfer==first.Size && output.SequenceEqual(original[1..3]),
                    "Incomplete, corrupt, cancelled or verified range incorrect");
            }
            provider.Paused=null;
            Check.Require(!Directory.EnumerateFileSystemEntries(dir.FullName).Any(),"Fetch left a stage or published a local file");
        }
        finally {dir.Delete(true);}
    }

    // A real disposable Windows root, an isolated store and an immutable, revision-addressed provider fixture.
    public static async Task FolderPinActivity()
    {
        var store=Directory.CreateTempSubdirectory();
        try { await using var db=await Db.OpenAsync(Path.Combine(store.FullName,"fixture.db"),default,TimeProvider.System); await OnlineOnly(db,store.FullName); }
        finally { store.Delete(true); }
    }
    private static async Task OnlineOnly(Db db,string? activityFolder=null,FakeTimeProvider? clock=null)
    {
        var dir=Directory.CreateTempSubdirectory();
        var pair=LocalWalkChecks.Pair(dir.FullName) with {Id=Guid.NewGuid().ToString("N"),Rules=new([],IgnoreRule.Defaults)};
        var scope=new PathScope(pair,DriveType.Fixed);
        var effects=new System.Collections.Concurrent.ConcurrentQueue<string>();
        var logPath=activityFolder==null ? null : new SyncShark.Cli.Shared.LogFiles().Resolve(activityFolder,pair.Id,"fixture")!;
        using var runLog=logPath==null ? null : new SyncShark.Host.RunLog(new SyncShark.Cli.Shared.LogFiles(),logPath,SettingsParser.Load().LogBufferCharacters);
        var issues = new System.Collections.Concurrent.ConcurrentQueue<RunEvent>();
        var log = new Loop.RepairChecks.Log(line => {
            runLog?.Line(line);
            if (line.StartsWith("Effect\t",StringComparison.Ordinal)) effects.Enqueue(line);
            else if (line.StartsWith("Failed\t",StringComparison.Ordinal) || line.StartsWith("Issue\t",StringComparison.Ordinal)) issues.Enqueue(RunEvent.Parse(line));
        });
        var settings=SettingsParser.Load();
        var provider=new Provider(); var actor=new Actor(pair,()=>scope,db.Observed,db.Base,PcUser.Device(),provider,provider,settings,log,TimeProvider.System,()=>{});
        await db.Pairs.AddAsync(pair,default);
        using var read=db.Connect();
        string Full(string path)=>Path.Combine(dir.FullName,path);
        ItemRow Row(string path)=>read.Find(pair.Id,PathNames.Key(path))!;
        RemoteFacts Rev(string rev,byte[] bytes)
        {
            using var hash=provider.NewHash(); hash.Append(bytes); provider.History.Add(rev,bytes);
            return new(false,"id",rev,hash.Finish(),bytes.Length,1);
        }
        async Task Observe(string path,RemoteFacts? remote)
        {
            await db.Observed.ApplyLocalAsync(pair.Id,[new(path,LocalStat.Read(Full(path)))],null,default);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(path,remote)],null,default);
        }
        Task Run(Op op,string path)=>actor.RunAsync([new(op,Row(path))],true,default,true);
        ((string Rev,string Hash,long Size)? Version,long Disk) Info(string path)
        {
            using var h=Track(path); return CloudFiles.CfGetPlaceholderInfo(h);
        }
        SafeFileHandle Track(string path)=>LocalNative.Open(Full(path),LocalNative.ReadAttributes,FileShare.ReadWrite|FileShare.Delete);
        bool Ticked(string path) { using var h=Track(path); CloudFiles.CfGetPlaceholderInfo(h,out var synced); return synced; }
        bool InBin(SafeFileHandle held,byte[] expected)
        {
            var path=IdentityPaths.FinalPath(held); var bin=PcUser.Bin;
            return PathNames.RelativeUnderLocalRoot(bin,path)!=null && File.ReadAllBytes(path).SequenceEqual(expected);
        }
        byte[] original=[1,2,3,4], replacement=[8,7,6,5,4];
        var first=Rev("first",original); var next=Rev("next",replacement);
        bool Staged()=>Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p)));
        async Task Overlap(string d,bool keep)
        {
            using var timeout=new CancellationTokenSource(Check.HangLimit); var watch=timeout.Token;
            var body=Signal(); var write=Signal(); var release=Signal();
            string parent=d+"-folder", r=parent+"/resident", x=d+"-delete", other=d+"-second";
            Directory.CreateDirectory(Full(parent)); await Observe(parent,new(true,parent,null,null,0,1));
            File.WriteAllBytes(Full(r),original); ExplorerMarks.Pin(pair,scope,r,false); await Observe(r,first); await Run(Op.Record,r);
            var remoteX=next with {Id=x}; await Observe(x,remoteX); await Run(Op.Record,x);
            await Observe(d,next); if(keep) {await Run(Op.PlaceOnline,d); ExplorerMarks.Pin(pair,scope,d,true); await Observe(d,next);} else await Observe(other,next);
            provider.Open=(path,rev)=>Task.FromResult<Stream>(path=="/"+d ? new HeldBody(provider.History[rev],body,release.Task) : new MemoryStream(provider.History[rev]));
            provider.Fresh=first; provider.BeforeFresh=async ()=>{
                await Host.HostWaits.Comes("the held download and the delete",Task.WhenAll(body.Task,write.Task));
                if(!keep) await Until(()=>File.Exists(Full(other)),watch);
                Check.Require(remoteX?.Rev==next.Rev && (keep || Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p)))),"Blockers or independent installation missing");
            };
            provider.Delete=async item=>{ write.TrySetResult(); await release.Task.WaitAsync(watch); Check.Require(item with {Confirm=null}==new DeleteItem("/"+x,remoteX!.Rev),"Unconditional fixture delete"); remoteX=null; return new(Outcome.Done,null,null,null); };
            List<Step> selected=[new(Op.Download,Row(d)),new(Op.Record,Row(parent)),new(Op.DeleteRemote,Row(x)),new(Op.Release,Row(r))];
            if(!keep) selected.Add(new(Op.Download,Row(other)));
            var run=actor.RunAsync(selected,true,watch,true);
            try { await Until(()=>LocalFacts.IsPointer(Row(r).Local) && Row(r).Base is {} b && b.RemoteRev==first.Rev && b.RemoteHash==first.Hash && Info(r).Disk==0,watch,run); }
            finally { release.TrySetResult(); await run; provider.Open=null; provider.Delete=null; provider.BeforeFresh=null; }
            Check.Require(File.ReadAllBytes(Full(d)).SequenceEqual(replacement),$"Joined batch did not install the decided bytes of {d}");
            Check.Require(Row(d).Base?.RemoteRev==next.Rev,$"Joined batch did not record the decided revision of {d}");
            Check.Require(keep || Row(other).Base?.RemoteRev==next.Rev,$"Joined batch did not record the decided revision of the second download {other}");
            Check.Require(keep || File.ReadAllBytes(Full(other)).SequenceEqual(replacement),$"Joined batch did not install the decided bytes of the second download {other}");
            Check.Require(remoteX==null,$"Joined batch did not delete {x} in Dropbox");
            Check.Require(read.Find(pair.Id,PathNames.Key(x))?.Base==null,$"Joined batch did not clear the base of {x}");
            Check.Require(provider.History[first.Rev!].SequenceEqual(original),$"Joined batch changed the history of {first.Rev}");
            // Windows can still end its last fetch when the bytes are there; a stage that is let go then disappears.
            if(keep) await Until(()=>!Staged(),watch,awaited:"no visible stage left behind after the hydration");
            else Check.Require(!Staged(),"Joined batch left a visible stage behind after the download");
            provider.Deletes.Clear();
        }
        try
        {
            CloudFiles.Register(pair);
            try
            {
                // Interrupt hydration after a page to leave a real, partly resident placeholder.
                int page=Environment.SystemPageSize; byte[] partialBytes=RandomNumberGenerator.GetBytes(2*page);
                var partial=Rev("partial",partialBytes); bool interrupt=false;
                CancellationToken fetchToken=default;

                long connection=CloudFiles.CfConnectSyncRoot(dir.FullName,(request,path,identity,at,n)=>
                {
                    var relative=Path.GetRelativePath(dir.FullName,path).Replace(Path.DirectorySeparatorChar,'/');
                    bool trace=relative.StartsWith("pin-group/",StringComparison.Ordinal);
                    void Trace(string when) { if(trace) Console.WriteLine($"{when} {relative} range={at}+{n} pin={File.GetAttributes(path)&LocalFacts.Excluded} disk={Info(relative).Disk}"); }
                    Trace("begin");
                    if(interrupt && identity?.Rev==partial.Rev)
                    {
                        long prefix=at==0?Math.Min(page,n):0;
                        if(prefix!=0) CloudFiles.CfExecute(request,at,prefix,partialBytes);
                        if(n>prefix) CloudFiles.CfExecute(request,at+prefix,n-prefix,null);
                    }
                    else if(identity?.Rev=="mixed") CloudFiles.CfExecute(request,at,n,new byte[n]);
                    else actor.FetchAsync(request,relative,identity,at,n,fetchToken).GetAwaiter().GetResult();
                    Trace("end");
                },_=>{},new Sink());
                try
                {
                    if(activityFolder!=null)
                    {
                        const string downloaded="engine-download";
                        await Observe(downloaded,next); await Run(Op.PlaceOnline,downloaded); await Observe(downloaded,next);
                        provider.DownloadBytes=[0]; await Run(Op.Download,downloaded);
                        string hydrated=LogLine.Effect(nameof(Op.Download),downloaded,"",nameof(Side.Local),next.Size);
                        Check.Require(!effects.Contains(hydrated),"Failed hydration reported a download");
                        provider.DownloadBytes=null; await Run(Op.Download,downloaded);
                        Check.Require(effects.Count(l=>l==hydrated)==1 && !effects.Contains(LogLine.Effect(nameof(Op.Keep),downloaded,"",nameof(Side.Local),next.Size)),"Engine hydration must report one download, not a Keep");
                        const string group="pin-group", coldFile=group+"/cold-file", part=group+"/partial-file", hot=group+"/resident-file";
                        Directory.CreateDirectory(Full(group));
                        foreach(var name in new[]{coldFile,part,hot}) { await Observe(name,partial); await Run(Op.PlaceOnline,name); }
                        Check.Require(File.ReadAllBytes(Full(hot)).SequenceEqual(partialBytes),"Ordinary open did not bring back the file");
                        interrupt=true;
                        try { File.ReadAllBytes(Full(part)); throw new InvalidDataException("Expected interrupted partial read"); }
                        catch(IOException) { } finally { interrupt=false; }
                        Check.Require(Info(coldFile).Disk==0 && Info(part).Disk>0 && Info(part).Disk<partial.Size && Info(hot).Disk>=partial.Size,"Folder pin needs a mixed residency seed");
                        async Task PinAndObserve()
                        {
                            ExplorerMarks.Pin(pair,scope,group,true);
                            foreach(var name in new[]{coldFile,part,hot})
                            {
                                await Observe(name,partial);
                                var step=SyncShark.Core.Decide.Decider.For(new(Row(name),null,DateTimeOffset.UtcNow,null,false,null,provider.Clock,settings.CaseRenameSuffix));
                                Console.WriteLine($"observed {name} op={step.Op} pin={File.GetAttributes(Full(name))&LocalFacts.Excluded} disk={Info(name).Disk}");
                                await actor.RunAsync([step],true,default,true);
                            }
                        }
                        await PinAndObserve();
                        using(var watchdog=new CancellationTokenSource(Check.HangLimit))
                            await Until(()=>Info(coldFile).Disk>=partial.Size && Info(part).Disk>=partial.Size,watchdog.Token);
                        await PinAndObserve();
                        runLog!.Dispose();
                        foreach(var name in new[]{coldFile,part,hot})
                        {
                            var count=effects.Count(line=>line==LogLine.Effect(nameof(Op.Keep),name,"",nameof(Side.Local),partial.Size));
                            var persisted=File.ReadLines(logPath!).Count(line=>line.EndsWith("\t"+LogLine.Effect(nameof(Op.Keep),name,"",nameof(Side.Local),partial.Size),StringComparison.Ordinal));
                            Console.WriteLine($"{name}: emitted={count} persisted={persisted}");
                            Check.Require(persisted==count && count==(name==hot?0:1),$"{name} produced {count} Keep effects after folder pin and repeat");
                        }
                        return;
                    }
                    const string unread="cannot-hydrate"; await Observe(unread,next); await Run(Op.PlaceOnline,unread);
                    provider.Open=(_,_)=>throw new System.ComponentModel.Win32Exception(112);
                    try { await actor.MaterializeAsync(default); throw new InvalidOperationException("Full volume materialized"); }
                    catch(Exception e) when(InsufficientSpaceException.IsDiskFull(e)) { }
                    provider.Open=null; provider.DownloadBytes=[0];
                    try { await actor.MaterializeAsync(default); throw new InvalidOperationException("Corrupt hydration succeeded"); }
                    catch(InvalidDataException e) { Check.Require(e.Message.Contains(unread) && e.InnerException!=null,"Hydration failure omitted the item: "+e.Message); }
                    provider.DownloadBytes=null; await actor.MaterializeAsync(default);
                    // Name-ignored files are made resident too: nothing may stay a pointer.
                    const string ignored="~$ignored";
                    CloudFiles.CfCreatePlaceholders(Full(""),ignored,(next.Rev!,next.Hash!,next.Size),DateTimeOffset.FromUnixTimeSeconds(next.Modified));
                    await actor.MaterializeAsync(default);
                    Check.Require(!LocalFacts.IsPointer(LocalStat.Read(Full(ignored))),"An ignored placeholder stayed online-only");
                    // An online-only file that Dropbox no longer has under its name goes up with the bytes of the version it names; one whose version
                    // cannot be fetched sends nothing and stays as it is.
                    const string alone="alone", spoiled="spoiled-version";
                    foreach(var name in new[]{alone,spoiled}) { await Observe(name,next); await Run(Op.PlaceOnline,name); await Observe(name,null); }
                    var again=next with {Id="again",Rev="again"}; var uploads=new List<byte[]>();
                    provider.Upload=async item=>{ using var copy=new MemoryStream(); await item.Content.CopyToAsync(copy); uploads.Add(copy.ToArray()); return new(Outcome.Done,again,null,null); };
                    provider.DownloadBytes=[0]; await Run(Op.Upload,spoiled); provider.DownloadBytes=null;
                    Check.Require(uploads.Count==0 && LocalFacts.IsPointer(LocalStat.Read(Full(spoiled))) && Row(spoiled) is {LastError:nameof(TextKey.FailLocalUnreadable),Tries:1},"A file whose version could not be fetched was sent, changed or not reported");
                    await Run(Op.Upload,alone); provider.Upload=null;
                    Check.Require(uploads.Count==1 && uploads[0].SequenceEqual(replacement) && File.ReadAllBytes(Full(alone)).SequenceEqual(replacement) && Row(alone).Base?.RemoteRev=="again" && !LocalFacts.IsPointer(Row(alone).Local),
                        $"An online-only file missing in Dropbox was not uploaded with the bytes of its version: {uploads.Count} uploads, {Row(alone)}, now {LocalStat.Read(Full(alone))}");

                    const string leaf="local"; File.WriteAllBytes(Full(leaf),original); ExplorerMarks.Pin(pair,scope,leaf,false);
                    await Observe(leaf,first); await Run(Op.Record,leaf);
                    Check.Require(DueBatch.Read(db, pair.Id,long.MaxValue,100,default).Batch.Rows.Any(r=>r.Key==PathNames.Key(leaf)),"Pushed resident record lost its pending Release");
                    // T7: each refusal preserves exactly the local version, not merely the name or the dirty flag.
                    provider.Fresh=first with {Rev="replacement-revision"}; await Run(Op.Release,leaf);
                    Check.Require(File.ReadAllBytes(Full(leaf)).SequenceEqual(original) && !LocalFacts.IsPointer(LocalStat.Read(Full(leaf))),"Fresh revision mismatch released the file");
                    provider.Fresh=first;
                    using(var writer=File.Open(Full(leaf),FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) await Run(Op.Release,leaf);
                    Check.Require(!LocalFacts.IsPointer(LocalStat.Read(Full(leaf))),"Release crossed a writer");
                    using(var map=System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(Full(leaf),FileMode.Open))
                    using(var view=map.CreateViewAccessor()) { await Run(Op.Release,leaf); Check.Require(view.ReadByte(0)==original[0] && !LocalFacts.IsPointer(LocalStat.Read(Full(leaf))),"Release crossed a mapped view"); }
                    var stamp=File.GetLastWriteTimeUtc(Full(leaf)); byte[] edit=[4,3,2,1]; File.WriteAllBytes(Full(leaf),edit); File.SetLastWriteTimeUtc(Full(leaf),stamp);
                    await Run(Op.Release,leaf); Check.Require(File.ReadAllBytes(Full(leaf)).SequenceEqual(edit),"Same-size same-time unsynced edit was lost");
                    File.WriteAllBytes(Full(leaf),original); File.SetLastWriteTimeUtc(Full(leaf),stamp); await Observe(leaf,first); await Run(Op.Release,leaf);
                    Check.Require(Info(leaf) is { Disk:0,Version.Rev:"first" },"Released version has no exact custody");
                    // A newly created but unrecorded pointer survives recovery without a body read or a synthetic Record.
                    const string interrupted="unrecorded"; await Observe(interrupted,next with {Id=interrupted});
                    CloudFiles.CfCreatePlaceholders(dir.FullName,interrupted,(next.Rev!,next.Hash!,next.Size),DateTimeOffset.FromUnixTimeSeconds(next.Modified));
                    await actor.RestoreAsync(default);
                    Check.Require(Info(interrupted) is {Disk:0,Version.Rev:"next"} && Row(interrupted).Base==null,"Repair preparation altered an interrupted create");
                    int downloads=provider.Downloads; var prepared=await actor.PrepareAsync([new(Op.NeedHash,Row(leaf))],default);
                    Check.Require(prepared.Single().LocalHash==first.Hash && provider.Downloads==downloads,"Pointer Prepare read content instead of identity");
                    // The last recorded PC view can still be pushed/resident after a native Release without a Record.
                    var old=Row(leaf); var before=old.Local! with {Cloud=LocalFacts.Unpinned};
                    await db.Observed.ApplyLocalAsync(pair.Id,[new(leaf,before)],null,default);
                    using(var h=NativeWrites.Open(Full(leaf),LocalNative.ReadAttributes|LocalNative.DeleteAccess,FileShare.Read)) NativeWrites.Discard(h);
                    await actor.RestoreAsync(default); await actor.RestoreAsync(default);
                    Check.Require(Info(leaf) is {Disk:0,Version.Rev:"first"} && Row(leaf).Local==before && provider.Downloads==downloads && provider.Deletes.Count==0,"Recovery rewrote a row or transferred a version");
                    await Observe(leaf,next); await Run(Op.PlaceOnline,leaf);
                    Check.Require(Info(leaf) is {Disk:0,Version.Rev:"next"},"Remote edit did not refresh pointer");

                    // In a conflict an online-only file names Dropbox's version only once the database has taken a save.
                    const string tied="online/tied";
                    Directory.CreateDirectory(Full("online"));
                    await Observe(tied,first);
                    await Run(Op.PlaceOnline,tied);
                    await Observe(tied,next);
                    var losing=new Step(Op.PlaceOnline,Row(tied),Note:nameof(TextKey.InfoTieRemoteWon));
                    var waiting=new Actor(pair,()=>scope,db.Observed,new RefusingBase(db.Base,save=>save==1),PcUser.Device(),provider,provider,settings,log,TimeProvider.System,()=>{});
                    bool refusedSave=false;
                    try
                    {
                        await waiting.RunAsync([losing],true,default,true);
                    }
                    catch(InsufficientSpaceException)
                    {
                        refusedSave=true;
                    }
                    Check.Require(refusedSave && Info(tied).Version?.Rev=="first" && Row(tied)==losing.Row,$"An online-only file changed although its save was refused: {Info(tied)}; {Row(tied)}");
                    var leaving=new RefusingBase(db.Base,_=>false,save=>
                    {
                        if(save!=1) return;
                        clock!.AdvanceSave();
                        db.Pairs.SetRulesAsync(pair.Id,now=>now with {Exclusions=[new("online")]},default).GetAwaiter().GetResult();
                        scope=new(db.Pairs.Find(pair.Id)!,DriveType.Fixed);
                    });
                    var changing=new Actor(pair,()=>scope,db.Observed,leaving,PcUser.Device(),provider,provider,settings,log,TimeProvider.System,()=>{});
                    await changing.RunAsync([losing],true,default,true);
                    Check.Require(scope.Exclusions.Count==1 && Info(tied).Version?.Rev=="first" && Row(tied).LastError==null &&
                        DueBatch.Read(db,pair.Id,long.MaxValue,int.MaxValue,default).Batch.Rows.All(row=>row.Key!=losing.Row.Key),$"A left-out online-only file changed or was due again: {scope.Exclusions.Count}, {Info(tied)}, {Row(tied)}");
                    clock!.AdvanceSave();
                    await db.Pairs.SetRulesAsync(pair.Id,now=>now with {Exclusions=[]},default);
                    scope=new(db.Pairs.Find(pair.Id)!,DriveType.Fixed);
                    await waiting.RunAsync([losing with {Row=Row(tied)}],true,default,true);
                    Check.Require(Info(tied) is {Disk:0,Version.Rev:"next"} && Row(tied).LastError==losing.Note,$"The next try did not carry the change and its notice: {Info(tied)}; {Row(tied)}");

                    // A failed incoming Keep leaves the old revision named; success changes bytes, Record and identity together.
                    // A changed-revision Keep after a started download waits for it; the full disk that download finds stops the Keep before it starts.
                    const string started="started", kept0="keep-after-full"; await Observe(kept0,next); await Run(Op.PlaceOnline,kept0); await Observe(kept0,first);
                    await Observe(started,first with {Id=started}); var entered=Signal(); var fill=Signal(); bool keepStarted=false;
                    provider.Admit=async (path,_)=>{
                        if(path=="/"+started) { entered.TrySetResult(); await fill.Task; throw new System.ComponentModel.Win32Exception(112); }
                        keepStarted=true;
                    };
                    var queued=actor.RunAsync([new(Op.Download,Row(started)),new(Op.Download,Row(kept0))],true,default,true);
                    try { await Host.HostWaits.Comes("the first download asked for its slot",entered.Task,queued); } finally { fill.TrySetResult(); }
                    try { await queued; throw new InvalidDataException("Disk full did not stop the batch"); }
                    catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==112) { }
                    finally { provider.Admit=null; }
                    Check.Require(!keepStarted && Info(kept0).Version?.Rev=="next" && Row(kept0).Base?.RemoteRev=="next" && Row(started).Base==null,"Keep started beside or after a full-disk download");
                    ExplorerMarks.Pin(pair,scope,leaf,true); await Observe(leaf,first); provider.DownloadBytes=[0]; await Run(Op.Download,leaf);
                    Check.Require(!Ticked(leaf) && Info(leaf).Version?.Rev=="next" && Row(leaf).Base?.RemoteRev=="next","Corrupt Keep advanced the pointer");
                    provider.DownloadBytes=null;
                    var previousSlot=PairActivitySlot.Current.Value;
                    var counted=PairActivitySlot.Current.Value=new() {Phase=new(PairActivityKind.Apply,PlannedChanges:1,ProcessedChanges:0)};
                    var previousStart=new PairActivitySlot.WorkingFile(); previousStart.Start(Op.Download,"previous"); previousStart.Dispose();
                    int rows=0; (Op,long,long?) shown=default; string? reason=null;
                    provider.Admit=(_,_)=>{ var live=counted.Files; rows=live.Length; reason=counted.Operation?.Reason; shown=(live[0].Operation,live[0].Sequence,live[0].Total); return Task.CompletedTask; };
                    try { await Run(Op.Download,leaf); }
                    finally { PairActivitySlot.Current.Value=previousSlot; provider.Admit=null; }
                    Check.Require(reason==Text.Get(TextKey.ReasonKeep),"A Keep gave another reason: "+reason);
                    Check.Require(rows==1 && counted.Files.Length==0,$"A Keep that fetches a changed version showed {rows} rows for one file");
                    Check.Require(shown==(Op.Keep,previousStart.Sequence+1,first.Size),$"A Keep that fetches a changed version was started again or left Keep during the download: {shown}");
                    Check.Require(counted.Phase?.ProcessedChanges==1,"Keep did not count once after recording its own effect");
                    Check.Require(!LocalFacts.IsPointer(LocalStat.Read(Full(leaf))) && File.ReadAllBytes(Full(leaf)).SequenceEqual(original) &&
                        Ticked(leaf) && Info(leaf).Version?.Rev=="first" && Row(leaf).Base?.RemoteRev=="first","Keep did not install and record the decided revision");
                    Check.Require(effects.Count(line=>line==LogLine.Effect(nameof(Op.Keep),leaf,"",nameof(Side.Local),first.Size))==1,"Changed-revision Keep must report one local effect for the installed revision");

                    const string kept="kept"; await Observe(kept,next); await Run(Op.PlaceOnline,kept);
                    async Task<Op> ApplyKeptObservation()
                    {
                        await db.Observed.ApplyLocalAsync(pair.Id,[new(kept,LocalStat.Read(Full(kept)))],null,default);
                        var step=SyncShark.Core.Decide.Decider.For(new(Row(kept),pair.Rules.FirstSyncs.FirstOrDefault(),DateTimeOffset.UtcNow,null,false,null,provider.Clock,settings.CaseRenameSuffix));
                        await actor.RunAsync([step],true,default,true);
                        return step.Op;
                    }
                    ExplorerMarks.Pin(pair,scope,kept,true); await ApplyKeptObservation();
                    // Windows can hydrate between observation and the actor's hold; the feed then observes the resident file.
                    if(Row(kept).Tries>0) Check.Require(await ApplyKeptObservation()==Op.Record,"Plain Keep retry did not recognize the resident revision");
                    var keptRow=Row(kept);
                    Check.Require(keptRow.Local?.Cloud.HasFlag(LocalFacts.Pinned)==true,$"Plain Keep missing recorded pin: {keptRow.Local}");
                    Check.Require(!LocalFacts.IsPointer(keptRow.Local),$"Plain Keep still recorded a pointer: {keptRow.Local}; error={keptRow.LastError}");
                    Check.Require(keptRow.Base?.RemoteRev==next.Rev,$"Plain Keep recorded revision {keptRow.Base?.RemoteRev}, expected {next.Rev}");
                    await foreach(var dirty in db.Observed.DirtyKeysAsync(pair.Id,default))
                        Check.Require(dirty.Key!=keptRow.Key,"Plain Keep is still pending after the resident observation");
                    Check.Require(Info(kept).Disk>0,"Plain Keep has no resident bytes before opening the file");
                    Check.Require(File.ReadAllBytes(Full(kept)).SequenceEqual(replacement),"Plain Keep installed different bytes");

                    // Same length and identity, but the held resident bytes are not the decided version.
                    const string mixed="mixed"; var good=Rev(mixed,replacement);
                    await Observe(mixed,good); await Run(Op.PlaceOnline,mixed); ExplorerMarks.Pin(pair,scope,mixed,true); await Observe(mixed,good);
                    await Run(Op.Download,mixed);
                    Check.Require(Info(mixed).Disk>0 && LocalFacts.IsPointer(Row(mixed).Local) && Row(mixed).Tries>0,"Keep recorded a mixed resident body as synced");

                    const string opened="opened"; await Observe(opened,next); await Run(Op.PlaceOnline,opened);
                    Check.Require(File.ReadAllBytes(Full(opened)).SequenceEqual(replacement),"Open did not hydrate the decided bytes");
                    using var openedHandle=Track(opened); await Observe(opened,null); await Run(Op.DeleteLocal,opened);
                    Check.Require(effects.Single(line=>line.StartsWith("Effect	DeleteLocal	opened	",StringComparison.Ordinal)).Split(LogLine.FieldSeparator) is [_,_,_,_,"Local","5"], "Delete did not log the five removed bytes");
                    Check.Require(!File.Exists(Full(opened)) && InBin(openedHandle,replacement),"Opened placeholder did not reach the private recovery bin intact");

                    const string ranged="partial"; await Observe(ranged,partial); await Run(Op.PlaceOnline,ranged);
                    interrupt=true;
                    try { File.ReadAllBytes(Full(ranged)); throw new InvalidOperationException("Interrupted hydration succeeded"); }
                    catch(IOException) { } finally { interrupt=false; }
                    var disk=Info(ranged).Disk;
                    Check.Require(disk>0 && disk<partial.Size && LocalFacts.IsPointer(LocalStat.Read(Full(ranged))),"Interrupted fetch did not leave a partly resident pointer");
                    using var rangeHandle=Track(ranged); await Observe(ranged,null);
                    provider.Open=(_,_)=>throw new System.ComponentModel.Win32Exception(112);
                    try { await Run(Op.DeleteLocal,ranged); throw new InvalidOperationException("Full volume did not stop recycle"); }
                    catch(Exception e) when(InsufficientSpaceException.IsDiskFull(e)) { }
                    provider.Open=null; await Run(Op.DeleteLocal,ranged);
                    Check.Require(!File.Exists(Full(ranged)) && InBin(rangeHandle,partialBytes),"Partly resident version did not reach the private recovery bin intact");

                    // A partly read online-only file gives way to a folder of its name: its version goes to the bin, and its notice is saved while the next deletion waits to hydrate.
                    const string conflict="conflict";
                    const string nextName="next";
                    string[] names=[conflict,nextName];
                    using var conflictTimeout=new CancellationTokenSource(Check.HangLimit);
                    var conflictWatch=conflictTimeout.Token;
                    fetchToken=conflictWatch;
                    try
                    {
                        foreach(var name in names)
                        {
                            CloudFiles.CfCreatePlaceholders(dir.FullName,name,(partial.Rev!,partial.Hash!,partial.Size),DateTimeOffset.FromUnixTimeSeconds(partial.Modified));
                        }

                        interrupt=true;
                        try
                        {
                            foreach(var name in names)
                            {
                                try
                                {
                                    await File.ReadAllBytesAsync(Full(name),conflictWatch);
                                    throw new InvalidDataException("Expected an interrupted partial read");
                                }
                                catch(IOException)
                                {
                                }
                            }
                        }
                        finally
                        {
                            interrupt=false;
                        }

                        foreach(var name in names)
                        {
                            var partlyDisk=Info(name).Disk;
                            Check.Require(LocalFacts.IsPointer(LocalStat.Read(Full(name))) && partlyDisk>0 && partlyDisk<partial.Size,"The file was not left as a partly read pointer: "+name);
                            await Observe(name,new(true,name,null,null,0,1));
                        }

                        var steps=names.Select(name=>SyncShark.Core.Decide.Decider.For(new(Row(name),pair.Rules.FirstSyncs.FirstOrDefault(),DateTimeOffset.UtcNow,null,false,null,provider.Clock,settings.CaseRenameSuffix))).ToArray();
                        Check.Require(steps.All(s=>s.Op==Op.DeleteLocal && s.Note==nameof(TextKey.InfoTieRemoteWon)),"The steps are not the replacement by a folder of each file: "+string.Join(", ",steps.Select(s=>$"{s.Op} {s.Note}")));

                        var heldEntered=Signal();
                        var release=Signal();
                        provider.Admit=async (path,ct)=>{
                            if(path=="/next")
                            {
                                heldEntered.TrySetResult();
                                await release.Task.WaitAsync(ct);
                            }
                        };

                        using var conflictHandle=Track(conflict);
                        var run=actor.RunAsync(steps,true,conflictWatch);
                        try
                        {
                            await Host.HostWaits.Comes("the next deletion waits to hydrate",heldEntered.Task,run);
                            Check.Require(SavedNotice.Read(Row(conflict).LastError).Reason==nameof(TextKey.InfoTieRemoteWon),"The notice is not saved while the next deletion runs: "+Row(conflict).LastError);
                        }
                        finally
                        {
                            provider.Admit=null;
                            release.TrySetResult();
                            try
                            {
                                await run;
                            }
                            catch(Exception e) when(conflictWatch.IsCancellationRequested)
                            {
                                throw new TimeoutException($"Not within {Check.HangLimit}: the held deletion ends",e);
                            }
                        }

                        Check.Require(names.All(name=>!File.Exists(Full(name)) && Row(name) is { LastError:nameof(TextKey.InfoTieRemoteWon), Base:null }),"A replaced file kept its place or lost its notice");
                        Check.Require(InBin(conflictHandle,partialBytes),"The partly read version did not reach the bin");
                    }
                    finally
                    {
                        fetchToken=default;
                        provider.Admit=null;
                    }

                    foreach(var folder in new[]{"replace","locked"})
                    {
                        var pointer=folder+"/cold"; var resident=folder+"/resident";
                        Directory.CreateDirectory(Full(folder)); var remoteFolder=new RemoteFacts(true,"folder",null,null,0,1);
                        await Observe(folder,remoteFolder); await Run(Op.Record,folder);
                        File.WriteAllBytes(Full(resident),original); await Observe(resident,first); await Run(Op.Record,resident);
                        await Observe(pointer,first); await Run(Op.PlaceOnline,pointer); var cold=Row(pointer).Local!;
                        Check.Require(Info(pointer) is {Disk:0,Version.Rev:"first"} && !RecycleBin.NoResidentBytes(cold,true,1) &&
                            !RecycleBin.NoResidentBytes(cold,false,0) && !RecycleBin.NoResidentBytes(cold with {Cloud=FileAttributes.ReparsePoint},true,0),"Partially resident, foreign or hot names could be discarded");
                        await db.Observed.ApplyRemoteAsync(pair.Id,[new(pointer,null),new(resident,null),new(folder,next)],null,default);
                        // A child that cannot be read must stop the replacement before the first eligible child is touched.
                        File.WriteAllBytes(Full(resident),replacement); await db.Observed.ApplyLocalAsync(pair.Id,[new(resident,LocalStat.Read(Full(resident))! with {Size=-1})],null,default); await Run(Op.Download,folder);
                        Check.Require(Directory.Exists(Full(folder)) && Info(pointer).Version?.Rev=="first" && File.ReadAllBytes(Full(resident)).SequenceEqual(replacement),"Kind change removed unread contents");
                        File.WriteAllBytes(Full(resident),original); File.SetLastWriteTimeUtc(Full(resident),new DateTime(Row(resident).Base!.LocalMtimeTicks!.Value,DateTimeKind.Utc));
                        await Observe(resident,null);
                        if(folder=="locked")
                        {
                            issues.Clear();
                            using(var locked=File.Open(Full(resident),FileMode.Open,FileAccess.Read,FileShare.Read)) await Run(Op.Download,folder);
                            Check.Require(issues.Where(e=>e.Kind==RunEventKind.Failed).Select(e=>(e.What,e.Path)).SequenceEqual([("DeleteLocal",resident),("Download",folder)]) &&
                                issues.Any(e=>e.Kind==RunEventKind.Failed && e.What=="DeleteLocal" && e.Path==resident && e.Detail.StartsWith("RecycleFailed; ",StringComparison.Ordinal)) &&
                                issues.Count(e=>e==new RunEvent(RunEventKind.Issue,"DeleteLocal",folder,"RecycleFailed","Failed"))==1,
                                "Nested replacement counted an intermediate deletion or lost a child failure or its error");
                            Check.Require(Row(folder).LastError==nameof(TextKey.RecycleFailed) && Directory.Exists(Full(folder)) && File.ReadAllBytes(Full(resident)).SequenceEqual(original),"Failed child recycle lost its bytes or the parent failure reason");
                            await Run(Op.Download,folder);
                            Check.Require(File.Exists(Full(folder)) && File.ReadAllBytes(Full(folder)).SequenceEqual(replacement),"Unlocked folder did not converge on retry");
                            continue;
                        }
                        using var residentHandle=Track(resident);
                        await Run(Op.Download,folder);
                        Check.Require(File.Exists(Full(folder)) && File.ReadAllBytes(Full(folder)).SequenceEqual(replacement) &&
                            InBin(residentHandle,original),$"Mixed folder replacement lost the incoming file or a child version: {Row(folder)}; {string.Join(" | ",issues)}");
                    }

                    const string deleted="deleted"; await Observe(deleted,next); await Run(Op.PlaceOnline,deleted);
                    ExplorerMarks.Pin(pair,scope,deleted,true); await Observe(deleted,first); provider.DownloadBytes=[0]; await Run(Op.Download,deleted);
                    provider.DownloadBytes=null; downloads=provider.Downloads; await Observe(deleted,null); await Run(Op.DeleteLocal,deleted);
                    Check.Require(!File.Exists(Full(deleted)) && provider.Downloads==downloads,"Failed Keep followed by delete hydrated or lost the original version");
                    var empty=Rev("empty",[]); const string hidden="excluded/nested",zero="empty";
                    await Observe(hidden,next); await Run(Op.PlaceOnline,hidden); await Observe(zero,empty); await Run(Op.PlaceOnline,zero);
                    scope=new(pair with { Rules=new([new("excluded")],[]) },DriveType.Fixed);
                    var blocked=Full("held"); File.WriteAllText(blocked,"fixture");
                    var acl=TestDoubles.AclFixture.Deny(blocked,TestDoubles.AclFixture.MetadataAccess);
                    try
                    {
                        bool refused=false; try {await actor.MaterializeAsync(default);} catch(ChangedUnderneathException){refused=true;}
                        Check.Require(refused && CloudFiles.Binding(dir.FullName,pair.Id)==true,"Teardown did not report an unread name");
                    }
                    finally {TestDoubles.AclFixture.Restore(blocked,acl);}
                    await actor.MaterializeAsync(default);
                    await Overlap("download",false); await Overlap("hydrate",true);
                }
                finally { CloudFiles.CfDisconnectSyncRoot(connection); }
            }
            finally { CloudFiles.Unregister(pair.Id); }
            Check.Require(effects.Count(line=>line==LogLine.Effect(nameof(Op.Keep),"kept","",nameof(Side.Local),next.Size))==1 &&
                !effects.Contains(LogLine.Effect(nameof(Op.Keep),"opened","",nameof(Side.Local),next.Size)),
                "Keep must report one local file effect; an ordinary open must not report Keep");
            Check.Require(File.ReadAllBytes(Full("excluded/nested")).SequenceEqual(replacement) && File.ReadAllBytes(Full("empty")).Length==0 && provider.Deletes.Count==0,
                "Materialization did not preserve every version through unregister");
        }
        finally {dir.Delete(true);}
    }
}
