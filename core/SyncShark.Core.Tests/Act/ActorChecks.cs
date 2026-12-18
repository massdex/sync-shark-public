using static System.Net.HttpStatusCode;
using System.Collections.Concurrent;
using SyncShark.Cli.Shared;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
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
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
        public async Task<Stream> DownloadAsync(string path,string rev,CancellationToken ct)
        {
            if(Admit!=null) await Admit(path,ct);
            Downloads++; ct.ThrowIfCancellationRequested();
            if(Open!=null) return await Open(path,rev);
            var bytes=DownloadBytes ?? (History.TryGetValue(rev,out var saved)?saved:throw new FileNotFoundException(rev));
            return Paused is {} paused ? new Fakes.GatedBody(bytes,paused) : new MemoryStream(bytes);
        }
        public Task<(string FolderId,string NamespaceId)> RootIdAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public async Task<RemoteSeen> ReadOneAsync(string path,CancellationToken ct) { if(BeforeFresh!=null) await BeforeFresh(); return new(path,Seen!=null ? Seen(path) : Fresh); }
        public IAsyncEnumerable<RemotePage> ListAsync(string path,bool deleted,CancellationToken ct)=>throw new InvalidOperationException();
        public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) => throw new NotSupportedException();
        public Task<RemotePage> ContinueAsync(string cursor,CancellationToken ct,bool retry=true)=>throw new InvalidOperationException();
        public Task<bool> WaitForChangeAsync(string cursor,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<DeletionRecord?> LastDeletionAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public IContentHash NewHash()=>new SyncShark.Dropbox.ContentHash();
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items,CancellationToken ct)
        {
            Deletes.AddRange(items);
            if(Delete!=null) return Reply(items.Select(Delete));
            return Task.FromResult<IReadOnlyList<WriteResult>>(items.Select(_=>new WriteResult(DeleteOutcome,null,null,null)).ToList());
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
    private static async Task Until(Func<bool> observed,CancellationToken watchdog)
    {
        while(!observed()) { watchdog.ThrowIfCancellationRequested(); await Task.Yield(); }
    }
    private sealed class HeldBody(byte[] bytes,TaskCompletionSource entered,Task release) : MemoryStream(bytes,false)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            entered.TrySetResult(); await release.WaitAsync(ct); return await base.ReadAsync(buffer,ct);
        }
    }
    internal static async Task LongPathReplacement()
    {
        using var pc=new PcUser();
        var pair=LocalWalkChecks.Pair(pc.Root); var name="leaf";
        while(Path.Combine(pair.LocalRoot,name).Length<=260) name="long-folder/"+name;
        using var target=new LocalWrites.Target(pair,name,true);
        var original=RandomNumberGenerator.GetBytes(32); File.WriteAllBytes(target.Full,original);
        var winner=RandomNumberGenerator.GetBytes(32); using var hash=new SyncShark.Dropbox.ContentHash(); hash.Append(winner);
        using var incoming=new MemoryStream(winner); using var verify=new SyncShark.Dropbox.ContentHash();
        await new LocalWrites().Place(pair,name,new(false,"id","rev",hash.Finish(),winner.Length,1),LocalStat.Read(target.Full),incoming,verify,()=>Task.FromResult(false),default);
        Check.Require(File.ReadAllBytes(target.Full).SequenceEqual(winner) && new RecycleBinReader().RecoveredVersions(pc.Root).Contains(VersionLedger.Id(original)),"Long-path replacement did not preserve original bytes in the shell Recycle Bin");
    }
    private static async Task DownloadRaces(PairDef pair, Provider reader, Actor actor, Db db, TimeProvider clock)
    {
        byte[] bytes = [1, 2, 3], old = [4], arrival = [5];
        using var hash = reader.NewHash(); hash.Append(bytes);
        var source = new RemoteFacts(false, "id", "revision", hash.Finish(), bytes.Length, 1);
        var events = new System.Collections.Concurrent.ConcurrentQueue<RunEvent>();
        var capture = new Loop.RepairChecks.Log(line => events.Enqueue(RunEvent.Parse(line)));
        var tracing = new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),reader,reader,SettingsParser.Load(),capture,clock,()=>{});
        foreach (var action in new[] { "rename", "recycle", "replacement", "case", "late", "late-form", "interrupt", "corrupt", "unchanged", "replace-form" })
        {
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
                paused = true; lock(activity) observedDownload=activity.Operation is {Kind:PairActivityKind.Download,ReadSide:Side.Remote,WriteSide:Side.Local,BytesTotal:null} op && op.ReadPath==path && op.WritePath==path &&
                    op.Reason==Text.Get(row.Local==null?TextKey.ReasonAddLocal:TextKey.ReasonUpdateLocal);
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
            Check.Require(observedDownload && activity.Operation==null && paused && !Directory.EnumerateFiles(pair.LocalRoot).Any(p => StageNames.IsStage(Path.GetFileName(p))),action + ": body not gated or stage leaked");
            var result = c.Find(pair.Id,row.Key)!;
            if (alternate) Check.Require(!File.Exists(Path.Combine(pair.LocalRoot, path)), "A composed duplicate was created");
            if (action is "unchanged" or "replace-form") {
                Check.Require(result.Base != null && File.ReadAllBytes(leaf).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(leaf)==DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime,"Verified download not installed");
                Check.Require(new RecycleBinReader().RecoveredVersions(parent).Contains(VersionLedger.Id(old)),"Old leaf not recoverable");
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
        reader.Paused=null; reader.DownloadBytes=bytes;
        string[] names=["F/good","F/full","A","B","C"];
        await db.Observed.ApplyRemoteAsync(pair.Id,names.Select(n=>new RemoteSeen(n,source with {Id=n})).Append(new("F",new(true,"folder",null,null,0,1))).ToArray(),null,default);
        using var rows=db.Connect(); ItemRow Row(string n)=>rows.Find(pair.Id,PathNames.Key(n))!;
        var displaced=new Dictionary<string,byte[]> { ["A"]="disk-full original A"u8.ToArray(), ["B"]="disk-full original B"u8.ToArray() };
        foreach(var (name,original) in displaced) File.WriteAllBytes(Full(name),original);
        await db.Observed.ApplyLocalAsync(pair.Id,displaced.Keys.Select(n=>new LocalSeen(n,LocalStat.Read(Path.Combine(pair.LocalRoot,n)))).ToArray(),null,default);
        var steps=names.Select(n=>new Step(Op.Download,Row(n))).Prepend(new(Op.CreateLocalFolder,Row("F"))).ToArray();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var watch=timeout.Token;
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
        var logging=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),reader,reader,SettingsParser.Load(),log,clock,()=>{});
        var opened=new ConcurrentQueue<string>();
        reader.Open=async (path,_)=>{
            opened.Enqueue(path);
            if(path=="/A") return new HeldBody(bytes,a,release.Task);
            if(path=="/B") return new HeldBody(bytes,b,release.Task);
            if(path=="/F/full") {
                await Task.WhenAll(a.Task,b.Task,waiting.Task,placed.Task).WaitAsync(watch);
                Check.Require(File.ReadAllBytes(Full("F/good")).SequenceEqual(bytes),"Ordered good bytes missing");
                return new Fakes.GatedBody(bytes,()=>throw new System.ComponentModel.Win32Exception(112));
            }
            if(path=="/C") tried=true;
            return new MemoryStream(bytes);
        };
        // C waits for a transfer slot that only the full disk ends; that must leave C unopened.
        reader.Admit=(path,ct)=>{ if(path!="/C") return Task.CompletedTask; waiting.TrySetResult(); return Task.Delay(Timeout.Infinite,ct).WaitAsync(watch); };
        var progress=PairActivitySlot.Current.Value!;
        progress.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Length,ProcessedChanges:0);
        var run=logging.RunAsync(steps.Select(s=>s with {Row=Row(s.Row.Path)}).ToArray(),true,watch);
        try { await Until(()=>Row("F/good").Base?.RemoteRev==source.Rev,watch); }
        finally { release.TrySetResult(); }
        try { await run; throw new InvalidDataException("Disk full did not stop the batch"); }
        catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==112) { }
        Check.Require(progress.Phase?.ProcessedChanges==steps.Length-2,"Full disk or cancelled admission counted as completed");
        Check.Require(opened.Order().SequenceEqual(new[]{"/F/good","/F/full","/A","/B"}.Order()) && progress.Read()?.Kind==PairActivityKind.Apply,
            "Full disk repeated or opened skipped work, or left a transfer visible after drain");
        progress.Phase=null;
        var due=DueBatch.Read(db, pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),int.MaxValue,default).Batch.Rows;
        var recovered=new RecycleBinReader().RecoveredVersions(pair.LocalRoot).ToHashSet();
        Check.Require(!tried && displaced.Values.All(original=>recovered.Contains(VersionLedger.Id(original))) && displaced.Keys.All(n=>Row(n).Base?.RemoteRev==source.Rev && File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) &&
            new[]{"F/full","C"}.All(n=>due.Contains(Row(n)) && !File.Exists(Full(n))) && names.All(n=>db.Pairs.VisibleNotice(pair.Id,n)==null) &&
            !Directory.EnumerateFiles(pair.LocalRoot).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"Disk full lost admitted work, advanced an unstarted row or leaked a stage");
        reader.Open=null; reader.Admit=null; await actor.RunAsync([new(Op.Download,Row("F/full")),new(Op.Download,Row("C"))],true,watch);
        Check.Require(names.All(n=>Row(n).Base?.RemoteRev==source.Rev && File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) && File.ReadAllBytes(Full("original-folder-blocker")).SequenceEqual(old),"Space-return retry did not converge");
        // A path-segment sibling can install while an upload holds the pass, but neither move endpoint's child can.
        const string folderName="saved", child="saved/child", from="from", to="to";
        Directory.CreateDirectory(Full(folderName)); File.WriteAllBytes(Full(child),old);
        var folderFacts=new RemoteFacts(true,"saved-folder",null,null,0,1);
        using var oldHash=reader.NewHash(); oldHash.Append(old);
        var childFacts=source with {Id=child,Size=old.Length,Hash=oldHash.Finish()};
        await db.Observed.ApplyLocalAsync(pair.Id,[new(folderName,LocalStat.Read(Full(folderName))),new(child,LocalStat.Read(Full(child)))],null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folderName,folderFacts),new(child,childFacts),new(from,folderFacts),new(to,folderFacts)],null,default);
        await actor.RunAsync([new(Op.Record,Row(folderName)),new(Op.Record,Row(child))],true,watch);
        var prior=Row(child); var stamp=File.GetLastWriteTimeUtc(Full(child)); File.WriteAllBytes(Full(child),arrival); File.SetLastWriteTimeUtc(Full(child),stamp);
        Check.Require(LocalStat.Read(Full(child))==prior.Local,"Fixture changed the child identity, size or time");
        await db.Observed.ApplyRemoteAsync(pair.Id,[new(folderName,null),new(child,null)],null,default);
        string[] paths=["FROM/x","TO/y","together/z"];
        await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(n=>new RemoteSeen(n,source)).ToArray(),null,default);
        var pending=Signal(); var send=Signal(); byte[]? uploaded=null; using var newHash=reader.NewHash(); newHash.Append(arrival);
        var changed=childFacts with {Rev="edited",Hash=newHash.Finish()};
        reader.Upload=async item=>{ Check.Require(item.IfRev==null && item.RemotePath=="/"+child,"Deleted child must be uploaded as a new version"); pending.SetResult(); await send.Task.WaitAsync(watch); using var copy=new MemoryStream(); await item.Content.CopyToAsync(copy,watch); uploaded=copy.ToArray(); return new(Outcome.Done,changed,null,null); };
        // The child upload's parent already exists remotely after its recreation by the provider.
        reader.CreateParent=Outcome.Done;
        var ordered=actor.RunAsync(paths.Select(n=>new Step(Op.Download,Row(n))).Concat([new(Op.Upload,Row(child)),new(Op.DeleteLocal,Row(folderName)),new(Op.MoveRemote,Row(from),to,Other:Row(to))]).ToArray(),true,watch);
        try { await pending.Task.WaitAsync(watch); await Until(()=>Row(paths[2]).Base!=null,watch);
            Check.Require(paths.Take(2).All(n=>!File.Exists(Full(n))) && File.ReadAllBytes(Full(child)).SequenceEqual(arrival),"Move endpoint escaped the pass or folder deletion overtook upload"); }
        finally { send.TrySetResult(); await ordered; reader.Upload=null; reader.CreateParent=null; }
        Check.Require(paths.All(n=>File.ReadAllBytes(Full(n)).SequenceEqual(bytes)) && Directory.Exists(Full(folderName)) && File.ReadAllBytes(Full(child)).SequenceEqual(arrival) && uploaded!.SequenceEqual(arrival) && Row(child).Base?.RemoteHash==changed.Hash,"Ordered effects did not retain the edited child and its uploaded version");
        var guarded = Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"guarded")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(guarded,"folder")).FullName;
        var blocked = false;
        using var input = new MemoryStream(bytes); using var verify = reader.NewHash();
        try {
            await new LocalWrites().Place(pair,"guarded/folder",source,LocalStat.Read(folder),input,verify,() => {
                try { Directory.Move(guarded,guarded + "-moved"); }
                catch (IOException ex) when (LocalErrors.Cause(ex,TextKey.FailLocalUnreadable)==TextKey.FailLocalInUse) { blocked = true; }
                return Task.FromResult(false);
            },default);
        } catch (ItemFailedException ex) when (ex.Cause == TextKey.FailKindDiffers) { }
        Check.Require(blocked && Directory.Exists(folder),"Parent not guarded during final replacement check");
        Directory.Move(guarded,guarded + "-moved");
    }
    internal static async Task FolderReadErrors(PairDef pair,Db db,TimeProvider clock)
    {
        var writer=new Provider {DeleteOutcome=Outcome.Done};
        var row=new ItemRow(PathNames.Key("folder"),"folder",null,null,null,null,null,0,null);
        await db.Base.RecordAsync(pair.Id,[new(row,RecordKind.Synced,null,new(true,"id",null,null,0,0),null,null,0,Again:true)],default);
        var scope=new PathScope(pair with {Rules=new([new("folder/keep")],[])},DriveType.Fixed);
        foreach(var code in new System.Net.HttpStatusCode?[]{TooManyRequests,ServiceUnavailable,RequestTimeout,null,Forbidden,OK})
        {
            using var http=new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_,_)=>code is null ? throw new TimeoutException() :
                Task.FromResult(new HttpResponseMessage(code.Value){Content=new StringContent("""{".tag":"deleted","path_display":"/folder/keep"}""")})));
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),Dropbox.DropboxProviderChecks.Provider(http),writer,SettingsParser.Load(),new Sink(),clock,()=>{});
            await actor.RunAsync([new(Op.DeleteRemote,db.Pairs.Find(pair.Id,row.Key)!)],true,default);
            Check.Require(code==OK ? writer.Deletes.SequenceEqual([new DeleteItem("/folder",null)]) : writer.Deletes.Count==0 &&
                (code==Forbidden ? db.Pairs.VisibleNotice(pair.Id,row.Path)!=null : db.Pairs.Find(pair.Id,row.Key) is {LastError:null,Tries:0} &&
                await db.Observed.NextDueAsync(pair.Id,default)>clock.GetUtcNow().ToUnixTimeMilliseconds()),$"Wrong folder deletion or retry after {code}");
        }
    }
    private static async Task TwinUploads()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var clock = new TestDoubles.FakeTimeProvider();
        await using var db = await Db.OpenAsync(pc.At("twins.db"), default, clock);
        await db.Pairs.AddAsync(pair, default);
        const string composed = "café", decomposed = "cafe\u0301";
        LocalSeen Put(string name, byte value)
        {
            var full = Path.Combine(pair.LocalRoot, name);
            File.WriteAllBytes(full, [value]); return new(name, LocalStat.Read(full));
        }
        var first = Put(composed, 1); var second = Put(decomposed, 2);
        var cloud = new Fakes.FakeDropbox(clock); var remote = cloud.User.Create("/" + composed, [3]);
        var relists = 0;
        var actor = new Actor(pair, () => new PathScope(pair, DriveType.Fixed), db.Observed, db.Base, new LocalWrites(), cloud, cloud,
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
            "read" => new(new Fakes.GatedBody([1],()=>throw new IOException("source interrupted"))),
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
        provider.Open=(path,_)=>Task.FromResult<Stream>(new Fakes.GatedBody(bytes,()=> {
            if(path=="/lock") throw new IOException("locked",LocalErrors.SharingViolationHResult);
            var error = new HttpRequestException("body dropped");
            error.Data[typeof(WriteResult)] = new WriteResult(Outcome.Transient,null,null,null);
            throw error;
        }));
        await actor.RunAsync([new(Op.Download,Row(body)),new(Op.Download,Row("lock")),new(Op.Download,Row("invalid"))],true,default);
        Check.Require(events.Count==3 && events.Single(e=>e.Path==body)==new RunEvent(RunEventKind.Failed,"Download",body,"DownloadIncomplete; HttpRequestException: body dropped","Failed") &&
            events.Single(e=>e.Path=="lock").Detail=="FailLocalInUse; IOException: locked" && events.Single(e=>e.Path=="invalid").Detail=="FailRemoteUnreadable" &&
            db.Pairs.VisibleNotice(pair.Id,body) is {Tries:2,LastError:"DownloadIncomplete\tbody dropped"} && await db.Pairs.IgnoreAsync(pair.Id,body,default),
            "A body failure waited, hid a changed cause or leaked into another download");
        await actor.RunAsync([new(Op.Download,Row(body))],true,default);
        Check.Require(Row(body).Tries==3 && db.Pairs.VisibleNotice(pair.Id,body)==null,"Repeating a cause reset Ignore or lost a try");
        const string detail = "déconnecté\tpart\nnext";
        foreach (var message in new[] { detail, "", null }) {
            provider.Open=(_,_)=>Task.FromResult<Stream>(new Fakes.GatedBody(bytes,()=>throw new ItemFailedException(body,TextKey.DownloadIncomplete,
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
        Check.Require((await db.Pairs.NoticeCountsAsync(pair.Id,true,default))![nameof(TextKey.MutedItem)]==1,"Recovery lost the preference");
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

    public static async Task Run()
    {
        await FailureDetails();
        await TwinUploads();
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var writer=new Provider();
            var clock=new TestDoubles.FakeTimeProvider();
            await using var db=await Db.OpenAsync(Path.Combine(dir.FullName,"fixture.db"),default,clock);
            await db.Pairs.AddAsync(pair,default);
            await FolderReadErrors(pair,db,clock);
            var settings=SettingsParser.Load();
            settings=settings with { Backoff=settings.Backoff with { BackoffJitter=0 } };
            bool relist=false;
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),writer,writer,settings,new Sink(),clock,()=>relist=true);
            var current=new RemoteFacts(false,"id","current","hash",1,1);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("CON",current)],null,default);
            var forbidden=DueBatch.Read(db, pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),1,default).Batch.Rows.Single();
            await actor.RunAsync([new(Op.Download,forbidden)],true,default);
            var notices=new List<Notice>();
            await foreach(var notice in db.Pairs.NoticesAsync(pair.Id,default)) notices.Add(notice);
            Check.Require(notices is [{ Path:"CON",Error:nameof(TextKey.FailNameForbidden),NextTryMs:long.MaxValue }]
                && writer.Downloads==0,"A forbidden name must produce one rename notice and no download or timed retry");
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("file",current)],null,default);
            var row=new ItemRow(PathNames.Key("file"),"file",null,"file",null,current,new(false,null,null,null,"id","previous","hash",1,1),0,null);
            var noBase=row with {Key="other",Path="other",RemoteName="other",Base=null};
            var directory=Directory.CreateDirectory(Path.Combine(dir.FullName,"held"));
            var following=Path.Combine(dir.FullName,"following"); File.WriteAllText(following,"original");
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
            await actor.RunAsync([new(Op.DeleteRemote,row),new(Op.DeleteRemote,noBase)],true,default);
            Check.Require(writer.Deletes.SequenceEqual([new DeleteItem("/file","current")]),"A delete used a stale revision or had no base");
            var selected=await actor.RenameAsync([new(Op.RenameRemote,row,"next")],default);
            Check.Require(writer.Moves.Single()==new MoveItem("/file","/next",current.Id) && selected is [RenameOutcome.TooMany],"Selected rename lost its identity or refusal");
            writer.MoveError="too_many_files";
            Check.Require((await actor.RenameAsync([new(Op.RenameRemote,row,"next")],default)) is [RenameOutcome.Refused],"Actor interpreted a provider wire error");
            writer.MoveError=nameof(TextKey.FailDropboxTooManyFiles);
            var due=(clock.GetUtcNow()+settings.Backoff.RetryDelay(row.Tries+1)).ToUnixTimeMilliseconds();
            Check.Require(await db.Observed.NextDueAsync(pair.Id,default)==due,"Refused did not schedule the existing backoff");
            writer.DeleteOutcome=Outcome.Lost;
            var removal=new PendingRemoval("file",Side.Remote,current.Id,current.Rev);
            // After an unconfirmed delete the path is empty (moved, unreadable) or holds a replacement; only the ID read may settle it.
            foreach(var (atPath,byId,settled) in new (RemoteFacts?,Func<RemoteFacts?>,bool)[] {
                (null,()=>current,false), (null,()=>throw new InvalidDataException(),false), (current with {Id="replacement"},()=>null,true) })
            {
                int before=writer.Deletes.Count; int? left=null;
                writer.Seen=address=>writer.Deletes.Count==before ? current : address==current.Id ? byId() : atPath;
                try { left=await actor.RemoveAsync(removal,false,()=>true,default); }
                catch(Exception e) when(e is ItemFailedException {Cause:TextKey.FailDropboxOutcomeUnknown} or InvalidDataException) { }
                Check.Require(writer.Deletes.Count==before+1 && writer.Deletes[^1]==new DeleteItem("/file",current.Rev,current.Id) && left==(settled ? 0 : null),
                    "An unconfirmed delete was replayed, unbound or settled without reading its identity");
            }
            writer.Seen=null;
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
            var path=Path.Combine(dir.FullName,"leaf"); var bytes=RandomNumberGenerator.GetBytes(32); await File.WriteAllBytesAsync(path,bytes);
            var full = unchecked((int)0x80070070); var handleFull = unchecked((int)0x80070027);
            int other = new UnauthorizedAccessException().HResult;
            foreach (var (item,operation,finish) in new[] { (full,other,0), (0,handleFull,0), (other,0,full) }) {
                var sink = new DeleteSink(path); var callbacks = (IFileOperationProgressSink)sink;
                callbacks.PostDeleteItem(0,IntPtr.Zero,item,IntPtr.Zero); callbacks.FinishOperations(finish);
                try { sink.Succeeded(operation); throw new InvalidDataException("Shell lost explicit disk full"); }
                catch (System.Runtime.InteropServices.COMException e) when (e.HResult == (operation == handleFull ? handleFull : full)) { }
            }
            var veto = new DeleteSink(path);
            Check.Require(!veto.Succeeded(other) && veto.Succeeded(0), "Ordinary Shell results changed");
            Check.Require(((IFileOperationProgressSink)veto).PreDeleteItem(0,IntPtr.Zero) < 0, "Shell delete without recycling must be vetoed");
            try { veto.Succeeded(full); throw new InvalidDataException("Shell lost its recycle veto"); }
            catch (ItemFailedException ex) when (ex.Cause == TextKey.RecycleUnavailable) { }
            // The fixture is a fixed-drive path backed by a volume where the shell refuses recycling.
            if (Environment.GetEnvironmentVariable("SYNCSHARK_TEST_NO_RECYCLE_ROOT") is { Length: > 0 } scratch)
            {
                var root = Directory.CreateDirectory(Path.Combine(scratch, Guid.NewGuid().ToString("N")));
                try
                {
                    var vetoPair = LocalWalkChecks.Pair(root.FullName) with { Id = "veto", Rules = new([], [], FirstSyncs: [new FirstSyncRange("",FirstRunPolicy.NewestWins,OneSidePolicy.RespectDeletes)]) };
                    var leaf = Path.Combine(root.FullName,"leaf"); await File.WriteAllBytesAsync(leaf,bytes);
                    await db.Pairs.AddAsync(vetoPair,default);
                    await db.Observed.ApplyLocalAsync(vetoPair.Id,[new("leaf",LocalStat.Read(leaf))],null,default);
                    var vetoActor = new Actor(vetoPair,()=>new(vetoPair,DriveType.Fixed),db.Observed,db.Base,new LocalWrites(),writer,writer,settings,new Sink(),clock,()=>{});
                    using var refusedHash = writer.NewHash(); refusedHash.Append(bytes); var refused = refusedHash.Finish();
                    foreach (var op in new[] { Op.DeleteLocal, Op.Download }) {
                        if (op == Op.Download) {
                            writer.DownloadBytes = [1]; using var hash = writer.NewHash(); hash.Append(writer.DownloadBytes);
                            await db.Observed.ApplyRemoteAsync(vetoPair.Id,[new("leaf",current with { Hash = hash.Finish() })],null,default);
                        }
                        using var c = db.Connect();
                        await vetoActor.RunAsync([new(op,c.Find(vetoPair.Id,PathNames.Key("leaf"))!)],true,default);
                        var count = 0;
                        await foreach (var n in db.Pairs.NoticesAsync(vetoPair.Id,default)) {
                            Check.Require(RecycleRefusal.BoundHash(vetoPair,n.Item,n.Argument) == refused, "Refusal bound the wrong bytes");
                            count++; Check.Require(SyncShark.Host.Render.Reason(n,vetoPair).Contains("the Recycle Bin is not available"), "Missing shell veto reason");
                        }
                        Check.Require(count == 1 && (await File.ReadAllBytesAsync(leaf)).SequenceEqual(bytes),
                            "Shell veto did not keep the original and report why");
                    }
                }
                finally { root.Delete(true); }
            }
            var stat=LocalStat.Read(path)!;
            using(var target=new LocalWrites.Target(pair,"leaf"))
            {
                try {await LocalWrites.Recycle(target,stat with {Size=stat.Size+1},default); throw new InvalidDataException("Accepted a stale recycle");}
                catch(ChangedUnderneathException) { }
                Check.Require((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes),"A refused recycle changed the file");
                using var bad=new MemoryStream(bytes); using var hash=new SyncShark.Dropbox.ContentHash();
                try {await new LocalWrites().Place(pair,"leaf",current,stat,bad,hash,()=>Task.FromResult(false),default); throw new InvalidDataException("Accepted a corrupt stage");}
                catch(ItemFailedException e) when(e.Cause==TextKey.DownloadIncomplete) { }
                Check.Require((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes) && !Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"A rejected download lost its target or stage");
            }
            const string caseName="case-edit";
            var upper=caseName.ToUpperInvariant(); var disk=Path.Combine(pair.LocalRoot,upper);
            await File.WriteAllBytesAsync(disk,bytes);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(caseName,current)],null,default);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(upper,LocalStat.Read(disk))],null,default);
            using var editHash=writer.NewHash(); editHash.Append(bytes);
            var edit=current with {Rev="edited",Hash=editHash.Finish(),Size=bytes.Length}; byte[]? sent=null;
            writer.Upload=async item=>{ using var copy=new MemoryStream(); await item.Content.CopyToAsync(copy); sent=copy.ToArray(); return new(Outcome.Done,edit,null,null); };
            writer.Move=_=>new(Outcome.Done,edit,null,null);
            var edited=db.Pairs.Find(pair.Id,PathNames.Key(caseName))!;
            await actor.RunAsync([new(Op.Upload,edited)],true,default);
            IEnumerable<ItemRow> Due()=>DueBatch.Read(db,pair.Id,clock.GetUtcNow().ToUnixTimeMilliseconds(),int.MaxValue,default).Batch.Rows.Where(r=>r.Key==edited.Key);
            var spelled=Due().SingleOrDefault();
            Check.Require(sent!=null && sent.SequenceEqual(bytes) && spelled is {Base.RemoteRev:"edited"} && spelled.LocalName==upper && spelled.RemoteName==caseName,"Content settlement sent other bytes or swallowed a pending case rename");
            // The next turn decides the due row as the engine does and must apply the local spelling to the uploaded item.
            var rename=SyncShark.Core.Decide.Decider.For(new(spelled!,null,DateTimeOffset.UtcNow,null,false,null,writer.Clock,settings.CaseRenameSuffix));
            Check.Require(rename.Op==Op.RenameCaseRemote,"A due case rename after an edit was not offered");
            await actor.RunAsync([rename],true,default);
            var final=db.Pairs.Find(pair.Id,edited.Key);
            Check.Require(writer.Moves[^1]==new MoveItem("/"+caseName,"/"+upper) && final is {} converged && converged.LocalName==upper && converged.RemoteName==upper && converged.Base?.RemoteHash==edit.Hash &&
                File.ReadAllBytes(disk).SequenceEqual(bytes) && !Due().Any(),"Edit plus case rename did not converge on the local spelling and uploaded bytes");
            writer.Upload=null; writer.Move=null;
            await DownloadRaces(pair,writer,actor,db,clock);
            await VerifiedRanges();
            await OnlineOnly(db);
            using var folder=new LocalWrites.Target(pair,"folder");
            using var renamed=new LocalWrites.Target(pair,"renamed");
            Directory.CreateDirectory(folder.Full);
            var expected=LocalStat.Read(folder.Full)!;
            await File.WriteAllTextAsync(Path.Combine(folder.Full,"child"),"fixture");
            LocalFacts? walked=null;
            await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,new PathScope(pair,DriveType.Fixed),null,default))
                foreach(var entry in batch.Seen) if(entry.Path=="folder") walked=entry.Facts;
            Check.Require(expected.MtimeTicks==0 && walked==expected,"Adding a child changed the observed folder facts");
            Check.Require(LocalWrites.Move(folder,renamed,expected,false)==expected,"Folder rename changed its facts");
            File.Delete(Path.Combine(renamed.Full,"child"));
            if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted")
            {
                await LocalWrites.Recycle(renamed,expected,default);
                Check.Require(!Directory.Exists(renamed.Full),"Removing a child prevented folder recycle");
                await db.Observed.ApplyLocalAsync(pair.Id,[new("leaf",LocalStat.Read(path))],null,default);
                using var oldLeafHash=writer.NewHash(); oldLeafHash.Append(bytes);
                await db.Observed.ApplyRemoteAsync(pair.Id,[new("leaf",current with {Hash=oldLeafHash.Finish(),Size=bytes.Length})],null,default);
                var leafKey=PathNames.Key("leaf");
                await actor.RunAsync([new(Op.Record,db.Pairs.Find(pair.Id,leafKey)!)],true,default);
                await db.Observed.ApplyRemoteAsync(pair.Id,[new("leaf",null)],null,default);
                await actor.RunAsync([new(Op.DeleteLocal,db.Pairs.Find(pair.Id,leafKey)!)],true,default);
                Check.Require(!File.Exists(path) && db.Pairs.Find(pair.Id,leafKey)==null,"Actor did not recycle and settle the test file");
                var recovered = new RecycleBinReader().RecoveredVersions(dir.FullName);
                Check.Require(recovered.Contains(Convert.ToHexString(SHA256.HashData(bytes))),"Recycled version not found under the probe root");
            }
        }
        finally {dir.Delete(true);}
    }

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
            Actor.MarkAgreedRoot(pair with {Roots=roots with {VolumeSerial=~roots.VolumeSerial}},log);
            Actor.ReconcilePin(pair,"missing",0,true,log);
            Check.Require(fetches.Select(RunEvent.Parse).ToArray() is
                [{What:"MarkAgreedRoot",Outcome:"Failed",Detail:var mark},{What:"ReconcilePin",Outcome:"Failed",Detail:var pin}] &&
                mark.StartsWith("ChangedUnderneathException: ",StringComparison.Ordinal) && pin.Contains("Exception: ",StringComparison.Ordinal),
                "Explorer status failures lost their exception types");
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),null!,null!,new LocalWrites(),provider,provider,SettingsParser.Load(),log,TimeProvider.System,()=>{});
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
    private static async Task OnlineOnly(Db db,string? activityFolder=null)
    {
        var dir=Directory.CreateTempSubdirectory();
        var pair=LocalWalkChecks.Pair(dir.FullName) with {Id=Guid.NewGuid().ToString("N")};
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
        var provider=new Provider(); var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),provider,provider,settings,log,TimeProvider.System,()=>{});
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
            var path=LocalNative.FinalPath(held); var bin=Path.Combine(Path.GetPathRoot(dir.FullName)!,ResourceNames.WindowsBinFolder);
            return PathNames.RelativeUnderLocalRoot(bin,path)!=null && File.ReadAllBytes(path).SequenceEqual(expected);
        }
        byte[] original=[1,2,3,4], replacement=[8,7,6,5,4];
        var first=Rev("first",original); var next=Rev("next",replacement);
        async Task Overlap(string d,bool keep)
        {
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var watch=timeout.Token;
            var body=Signal(); var write=Signal(); var release=Signal();
            string parent=d+"-folder", r=parent+"/resident", x=d+"-delete", other=d+"-second";
            Directory.CreateDirectory(Full(parent)); await Observe(parent,new(true,parent,null,null,0,1));
            File.WriteAllBytes(Full(r),original); actor.Pin(r,false); await Observe(r,first); await Run(Op.Record,r);
            var remoteX=next with {Id=x}; await Observe(x,remoteX); await Run(Op.Record,x);
            await Observe(d,next); if(keep) {await Run(Op.PlaceOnline,d); actor.Pin(d,true); await Observe(d,next);} else await Observe(other,next);
            provider.Open=(path,rev)=>Task.FromResult<Stream>(path=="/"+d ? new HeldBody(provider.History[rev],body,release.Task) : new MemoryStream(provider.History[rev]));
            provider.Fresh=first; provider.BeforeFresh=async ()=>{
                await Task.WhenAll(body.Task,write.Task).WaitAsync(watch);
                if(!keep) await Until(()=>File.Exists(Full(other)),watch);
                Check.Require(remoteX?.Rev==next.Rev && (keep || Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p)))),"Blockers or independent installation missing");
            };
            provider.Delete=async item=>{ write.TrySetResult(); await release.Task.WaitAsync(watch); Check.Require(item==new DeleteItem("/"+x,remoteX!.Rev),"Unconditional fixture delete"); remoteX=null; return new(Outcome.Done,null,null,null); };
            List<Step> selected=[new(Op.Download,Row(d)),new(Op.Record,Row(parent)),new(Op.DeleteRemote,Row(x)),new(Op.Release,Row(r))];
            if(!keep) selected.Add(new(Op.Download,Row(other)));
            var run=actor.RunAsync(selected,true,watch,true);
            try { await Until(()=>LocalFacts.IsPointer(Row(r).Local) && Row(r).Base is {} b && b.RemoteRev==first.Rev && b.RemoteHash==first.Hash && Info(r).Disk==0,watch); }
            finally { release.TrySetResult(); await run; provider.Open=null; provider.Delete=null; provider.BeforeFresh=null; }
            Check.Require(File.ReadAllBytes(Full(d)).SequenceEqual(replacement) && Row(d).Base?.RemoteRev==next.Rev && (keep || Row(other).Base?.RemoteRev==next.Rev && File.ReadAllBytes(Full(other)).SequenceEqual(replacement)) && remoteX==null && read.Find(pair.Id,PathNames.Key(x))?.Base==null && provider.History[first.Rev!].SequenceEqual(original) && !Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"Joined batch did not preserve custody or record completed effects");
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
                    else actor.FetchAsync(request,relative,identity,at,n,default).GetAwaiter().GetResult();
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
                            actor.Pin(group,true);
                            foreach(var name in new[]{coldFile,part,hot})
                            {
                                await Observe(name,partial);
                                var step=SyncShark.Core.Decide.Decider.For(new(Row(name),null,DateTimeOffset.UtcNow,null,false,null,provider.Clock,settings.CaseRenameSuffix));
                                Console.WriteLine($"observed {name} op={step.Op} pin={File.GetAttributes(Full(name))&LocalFacts.Excluded} disk={Info(name).Disk}");
                                await actor.RunAsync([step],true,default,true);
                            }
                        }
                        await PinAndObserve();
                        using(var watchdog=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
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
                    // Before Only on this PC, online-only files under that folder alone are downloaded.
                    Directory.CreateDirectory(Full("scoped")); const string inside="scoped/inside", outside="outside-scope";
                    await Observe(inside,next); await Run(Op.PlaceOnline,inside); await Observe(outside,next); await Run(Op.PlaceOnline,outside);
                    await actor.MaterializeAsync(default,"scoped");
                    Check.Require(!LocalFacts.IsPointer(LocalStat.Read(Full(inside))) && LocalFacts.IsPointer(LocalStat.Read(Full(outside))),"Materialize under a folder must hydrate only that folder");
                    // Name-ignored files under the folder and a file at the rule path are made resident too: nothing kept on the PC may stay a pointer.
                    const string ignored="scoped/~$ignored", fileRoot="file-root";
                    CloudFiles.CfCreatePlaceholders(Full("scoped"),"~$ignored",(next.Rev!,next.Hash!,next.Size),DateTimeOffset.FromUnixTimeSeconds(next.Modified));
                    await Observe(fileRoot,next); await Run(Op.PlaceOnline,fileRoot);
                    await actor.MaterializeAsync(default,"scoped"); await actor.MaterializeAsync(default,fileRoot);
                    Check.Require(!LocalFacts.IsPointer(LocalStat.Read(Full(ignored))) && !LocalFacts.IsPointer(LocalStat.Read(Full(fileRoot))),"An ignored placeholder or a file root stayed online-only");

                    const string leaf="local"; File.WriteAllBytes(Full(leaf),original); actor.Pin(leaf,false);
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
                    const string interrupted="unrecorded"; await Observe(interrupted,next);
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
                    // A failed incoming Keep leaves the old revision named; success changes bytes, Record and identity together.
                    // A changed-revision Keep after a started download waits for it; the full disk that download finds stops the Keep before it starts.
                    const string started="started", kept0="keep-after-full"; await Observe(kept0,next); await Run(Op.PlaceOnline,kept0); await Observe(kept0,first);
                    await Observe(started,first with {Id=started}); var entered=Signal(); var fill=Signal(); bool keepStarted=false;
                    provider.Admit=async (path,_)=>{
                        if(path=="/"+started) { entered.TrySetResult(); await fill.Task; throw new System.ComponentModel.Win32Exception(112); }
                        keepStarted=true;
                    };
                    var queued=actor.RunAsync([new(Op.Download,Row(started)),new(Op.Download,Row(kept0))],true,default,true);
                    try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(30)); } finally { fill.TrySetResult(); }
                    try { await queued; throw new InvalidDataException("Disk full did not stop the batch"); }
                    catch(System.ComponentModel.Win32Exception e) when(e.NativeErrorCode==112) { }
                    finally { provider.Admit=null; }
                    Check.Require(!keepStarted && Info(kept0).Version?.Rev=="next" && Row(kept0).Base?.RemoteRev=="next" && Row(started).Base==null,"Keep started beside or after a full-disk download");
                    actor.Pin(leaf,true); await Observe(leaf,first); provider.DownloadBytes=[0]; await Run(Op.Download,leaf);
                    Check.Require(!Ticked(leaf) && Info(leaf).Version?.Rev=="next" && Row(leaf).Base?.RemoteRev=="next","Corrupt Keep advanced the pointer");
                    provider.DownloadBytes=null;
                    var previousSlot=PairActivitySlot.Current.Value;
                    var counted=PairActivitySlot.Current.Value=new() {Phase=new(PairActivityKind.Apply,PlannedChanges:1,ProcessedChanges:0)};
                    try { await Run(Op.Download,leaf); }
                    finally { PairActivitySlot.Current.Value=previousSlot; }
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
                    actor.Pin(kept,true); await ApplyKeptObservation();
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
                    await Observe(mixed,good); await Run(Op.PlaceOnline,mixed); actor.Pin(mixed,true); await Observe(mixed,good);
                    await Run(Op.Download,mixed);
                    Check.Require(Info(mixed).Disk>0 && LocalFacts.IsPointer(Row(mixed).Local) && Row(mixed).Tries>0,"Keep recorded a mixed resident body as synced");

                    const string opened="opened"; await Observe(opened,next); await Run(Op.PlaceOnline,opened);
                    Check.Require(File.ReadAllBytes(Full(opened)).SequenceEqual(replacement),"Open did not hydrate the decided bytes");
                    using var openedHandle=Track(opened); await Observe(opened,null); await Run(Op.DeleteLocal,opened);
                    Check.Require(effects.Single(line=>line.StartsWith("Effect	DeleteLocal	opened	",StringComparison.Ordinal)).Split(LogLine.FieldSeparator) is [_,_,_,_,"Local","5"], "Delete did not log the five removed bytes");
                    Check.Require(!File.Exists(Full(opened)) && InBin(openedHandle,replacement),"Opened placeholder did not reach the Recycle Bin intact");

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
                    Check.Require(!File.Exists(Full(ranged)) && InBin(rangeHandle,partialBytes),"Partly resident version did not reach the Recycle Bin intact");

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
                        // A changed child must stop the replacement before the first eligible child is touched.
                        File.WriteAllBytes(Full(resident),replacement); await Observe(resident,null); await Run(Op.Download,folder);
                        Check.Require(Directory.Exists(Full(folder)) && Info(pointer).Version?.Rev=="first" && File.ReadAllBytes(Full(resident)).SequenceEqual(replacement),"Kind change removed changed contents");
                        File.WriteAllBytes(Full(resident),original); File.SetLastWriteTimeUtc(Full(resident),new DateTime(Row(resident).Base!.LocalMtimeTicks!.Value,DateTimeKind.Utc));
                        await Observe(resident,null);
                        if(folder=="locked")
                        {
                            issues.Clear();
                            using(var locked=File.Open(Full(resident),FileMode.Open,FileAccess.Read,FileShare.Read)) await Run(Op.Download,folder);
                            Check.Require(issues.Where(e=>e.Kind==RunEventKind.Failed).Select(e=>(e.What,e.Path)).SequenceEqual([("DeleteLocal",resident),("Download",folder)]) &&
                                issues.Count(e=>e==new RunEvent(RunEventKind.Issue,"DeleteLocal",folder,"RecycleFailed","Failed"))==1,
                                "Nested replacement counted an intermediate deletion or lost a child failure");
                            Check.Require(Row(folder).LastError==nameof(TextKey.RecycleFailed) && Directory.Exists(Full(folder)) && File.ReadAllBytes(Full(resident)).SequenceEqual(original),"Failed child recycle lost its bytes or the parent failure reason");
                            await Run(Op.Download,folder);
                            Check.Require(File.Exists(Full(folder)) && File.ReadAllBytes(Full(folder)).SequenceEqual(replacement),"Unlocked folder did not converge on retry");
                            continue;
                        }
                        using var residentHandle=Track(resident);
                        await Run(Op.Download,folder);
                        Check.Require(File.Exists(Full(folder)) && File.ReadAllBytes(Full(folder)).SequenceEqual(replacement) &&
                            InBin(residentHandle,original),"Mixed folder replacement lost the incoming file or a child version");
                    }

                    const string deleted="deleted"; await Observe(deleted,next); await Run(Op.PlaceOnline,deleted);
                    actor.Pin(deleted,true); await Observe(deleted,first); provider.DownloadBytes=[0]; await Run(Op.Download,deleted);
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
