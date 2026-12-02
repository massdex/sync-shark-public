using System.Security.Cryptography;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static class ActorChecks
{
    private sealed class Sink : ILog { public void Line(string text) { } }
    private sealed class Provider : IRemoteWriter, IRemoteReader
    {
        internal readonly List<DeleteItem> Deletes=[];
        internal Outcome DeleteOutcome = Outcome.Changed;
        public int UploadBatchMaximum => throw new InvalidOperationException();
        internal int Downloads { get; private set; }
        internal byte[]? DownloadBytes;
        internal Action? Paused;
        string IRemoteReader.Provider => "fixture";
        public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => null;
        public Task<Stream> DownloadAsync(string path,string rev,CancellationToken ct) { Downloads++; return Task.FromResult<Stream>(Paused is {} paused ? new Fakes.GatedBody(DownloadBytes!,paused) : new MemoryStream(DownloadBytes ?? throw new InvalidOperationException())); }
        public Task<(string FolderId,string NamespaceId)> RootIdAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<RemoteSeen> ReadOneAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public IAsyncEnumerable<RemotePage> ListAsync(string path,bool deleted,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<RemotePage> ContinueAsync(string cursor,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<bool> WaitForChangeAsync(string cursor,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<DeletionRecord?> LastDeletionAsync(string path,CancellationToken ct)=>throw new InvalidOperationException();
        public IContentHash NewHash()=>new SyncShark.Dropbox.ContentHash();
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items,CancellationToken ct)
        {
            Deletes.AddRange(items);
            return Task.FromResult<IReadOnlyList<WriteResult>>(items.Select(_=>new WriteResult(DeleteOutcome,null,null,null)).ToList());
        }
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items,CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<WriteResult>>(items.Select(_=>new WriteResult(Outcome.Permanent,null,"too_many_files",null)).ToList());
        public Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items,CancellationToken ct)=>throw new InvalidOperationException();
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> paths,CancellationToken ct)=>throw new InvalidOperationException();
    }
    internal static async Task PackagedLongPath()
    {
        var dir=Directory.CreateTempSubdirectory();
        var pair=LocalWalkChecks.Pair(dir.FullName); var name="leaf";
        while(Path.Combine(pair.LocalRoot,name).Length<=260) name="long-folder/"+name;
        using var target=new LocalWrites.Target(pair,name,true);
        var original=RandomNumberGenerator.GetBytes(32); File.WriteAllBytes(target.Full,original);
        var winner=RandomNumberGenerator.GetBytes(32); using var hash=new SyncShark.Dropbox.ContentHash(); hash.Append(winner);
        using var incoming=new MemoryStream(winner); using var verify=new SyncShark.Dropbox.ContentHash();
        await LocalWrites.Place(pair,name,new(false,"id","rev",hash.Finish(),winner.Length,1),LocalStat.Read(target.Full),incoming,verify,()=>Task.FromResult(false),default);
        Check.Require(File.ReadAllBytes(target.Full).SequenceEqual(winner) && new RecycleBinReader().RecoveredVersions(dir.FullName).Contains(VersionLedger.Id(original)),"Long-path replacement did not preserve original bytes in the shell Recycle Bin");
        Console.WriteLine($"Packaged long-path replacement: {target.Full.Length} characters; replacement and recycled bytes verified");
    }
    private static async Task DownloadRaces(PairDef pair, Provider reader, Actor actor, Db db)
    {
        byte[] bytes = [1, 2, 3], old = [4], arrival = [5];
        using var hash = reader.NewHash(); hash.Append(bytes);
        var source = new RemoteFacts(false, "id", "revision", hash.Finish(), bytes.Length, 1);
        foreach (var action in new[] { "rename", "recycle", "replacement", "case", "late", "interrupt", "corrupt", "unchanged" })
        {
            var parent = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, action)).FullName;
            var path = action + "/leaf"; var leaf = Path.Combine(parent,"leaf"); var moved = parent + "-moved";
            if (action is not ("late" or "replacement")) File.WriteAllBytes(leaf,old);
            await db.Observed.ApplyLocalAsync(pair.Id,[new(path,LocalStat.Read(leaf))],null,default);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new(path,source)],null,default);
            using var c = db.Connect(); var row = c.Find(pair.Id,PathNames.Key(path))!;
            reader.DownloadBytes = action == "corrupt" ? [3, 2, 1] : bytes;
            bool paused = false;
            reader.Paused = () => {
                paused = true;
                switch (action) {
                    case "rename": Directory.Move(parent,moved); break;
                    case "recycle": Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(parent, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin); break;
                    case "replacement": Directory.Move(parent,moved); Directory.CreateDirectory(parent); break;
                    case "case": Directory.Move(parent,moved); Directory.Move(moved,parent.ToUpperInvariant()); break;
                    case "late": File.WriteAllBytes(leaf,arrival); break;
                    case "interrupt": throw new IOException("body interrupted");
                }
            };
            await actor.RunAsync([new(Op.Download,row)],true,default);
            Check.Require(paused && !Directory.EnumerateFiles(pair.LocalRoot).Any(p => StageNames.IsStage(Path.GetFileName(p))),action + ": body not gated or stage leaked");
            var result = c.Find(pair.Id,row.Key)!;
            if (action == "unchanged") {
                Check.Require(result.Base != null && File.ReadAllBytes(leaf).SequenceEqual(bytes) && File.GetLastWriteTimeUtc(leaf)==DateTimeOffset.FromUnixTimeSeconds(source.Modified).UtcDateTime,"Verified download not installed");
                Check.Require(new RecycleBinReader().RecoveredVersions(parent).Contains(VersionLedger.Id(old)),"Old leaf not recoverable");
            } else {
                Check.Require(result.Base == null && result.Tries > 0, action + ": stale transfer recorded or not due for retry");
                if (action is "rename" or "recycle") Check.Require(!Directory.Exists(parent),"Recreated old path");
                if (action == "rename") Check.Require(File.ReadAllBytes(Path.Combine(moved,"leaf")).SequenceEqual(old),"Touched moved leaf");
                if (action == "replacement") Check.Require(!File.Exists(leaf),"Published into replacement");
                if (action is "case" or "late" or "interrupt" or "corrupt") Check.Require(File.ReadAllBytes(leaf).SequenceEqual(action == "late" ? arrival : old),action + ": touched existing version");
            }
        }
        reader.Paused = null;
        var guarded = Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"guarded")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(guarded,"folder")).FullName;
        var blocked = false;
        using var input = new MemoryStream(bytes); using var verify = reader.NewHash();
        try {
            await LocalWrites.Place(pair,"guarded/folder",source,LocalStat.Read(folder),input,verify,() => {
                try { Directory.Move(guarded,guarded + "-moved"); }
                catch (IOException ex) when (LocalErrors.Cause(ex,TextKey.FailLocalUnreadable)==TextKey.FailLocalInUse) { blocked = true; }
                return Task.FromResult(false);
            },default);
        } catch (ItemFailedException ex) when (ex.Cause == TextKey.FailKindDiffers) { }
        Check.Require(blocked && Directory.Exists(folder),"Parent not guarded during final replacement check");
        Directory.Move(guarded,guarded + "-moved");
    }
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(dir.FullName); var writer=new Provider();
            await using var db=await Db.OpenAsync(Path.Combine(dir.FullName,"fixture.db"),default);
            await db.Pairs.AddAsync(pair,default);
            var clock=new TestDoubles.FakeTimeProvider();
            var settings=SettingsParser.Load();
            settings=settings with { Backoff=settings.Backoff with { BackoffJitter=0 } };
            bool relist=false;
            var actor=new Actor(pair,()=>new(pair,DriveType.Fixed),db.Observed,db.Base,writer,writer,settings,new Sink(),clock,()=>relist=true);
            var current=new RemoteFacts(false,"id","current","hash",1,1);
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("CON",current)],null,default);
            var forbidden=(await db.Observed.TakeDueAsync(pair.Id,0,1,default)).Rows.Single();
            await actor.RunAsync([new(Op.Download,forbidden)],true,default);
            var notices=new List<Notice>();
            await foreach(var notice in db.Pairs.NoticesAsync(pair.Id,default)) notices.Add(notice);
            Check.Require(notices is [{ Path:"CON",Error:nameof(TextKey.FailNameForbidden),NextTryMs:long.MaxValue }]
                && writer.Downloads==0,"A forbidden name must produce one rename notice and no download or timed retry");
            await db.Observed.ApplyRemoteAsync(pair.Id,[new("file",current)],null,default);
            var row=new ItemRow(PathNames.Key("file"),"file",null,"file",null,current,new(false,null,null,null,"id","previous","hash",1,1),0,null);
            var noBase=row with {Key="other",Path="other",RemoteName="other",Base=null};
            await actor.RunAsync([new(Op.DeleteRemote,row)],false,default);
            Check.Require(writer.Deletes.Count==0,"Mirrored a PC absence before the journal observed the completed write");
            await actor.RunAsync([new(Op.DeleteRemote,row),new(Op.DeleteRemote,noBase)],true,default);
            Check.Require(writer.Deletes.SequenceEqual([new DeleteItem("/file","current")]),"A delete used a stale revision or had no base");
            var due=(clock.GetUtcNow()+settings.Backoff.RetryDelay(row.Tries+1)).ToUnixTimeMilliseconds();
            Check.Require(await db.Observed.NextDueAsync(pair.Id,default)==due,"Refused did not schedule the existing backoff");
            writer.DeleteOutcome=Outcome.Lost;
            var retry=(await db.Observed.TakeDueAsync(pair.Id,due,1,default)).Rows.Single();
            await actor.RunAsync([new(Op.DeleteRemote,retry with {Base=row.Base})],true,default);
            Check.Require(relist && await db.Observed.NextDueAsync(pair.Id,default)==0,"Lost reply did not restart observation");
            await actor.RunAsync([new(Op.MoveRemote,row,"next",Other:noBase with {Key="next",Path="next"})],true,default);
            Check.Require((await db.Observed.TakeDueAsync(pair.Id,0,1,default)).Rows.Single().Key==row.Key,"An oversized move must leave the source due for replanning");
            var path=Path.Combine(dir.FullName,"leaf"); var bytes=RandomNumberGenerator.GetBytes(32); await File.WriteAllBytesAsync(path,bytes);
            Check.Require(((IFileOperationProgressSink)new DeleteSink(path)).PreDeleteItem(0, IntPtr.Zero) < 0, "Shell delete without recycling must be vetoed");
            // The fixture is a fixed-drive path backed by a volume where the shell refuses recycling.
            if (Environment.GetEnvironmentVariable("SYNCSHARK_TEST_NO_RECYCLE_ROOT") is { Length: > 0 } scratch)
            {
                var root = Directory.CreateDirectory(Path.Combine(scratch, Guid.NewGuid().ToString("N")));
                try
                {
                    var vetoPair = LocalWalkChecks.Pair(root.FullName) with { Id = "veto", FirstSyncDone = false };
                    var leaf = Path.Combine(root.FullName,"leaf"); await File.WriteAllBytesAsync(leaf,bytes);
                    await db.Pairs.AddAsync(vetoPair,default);
                    await db.Observed.ApplyLocalAsync(vetoPair.Id,[new("leaf",LocalStat.Read(leaf))],null,default);
                    var vetoActor = new Actor(vetoPair,()=>new(vetoPair,DriveType.Fixed),db.Observed,db.Base,writer,writer,settings,new Sink(),clock,()=>{});
                    using var refusedHash = writer.NewHash(); refusedHash.Append(bytes); var refused = refusedHash.Finish();
                    foreach (var op in new[] { Op.DeleteLocal, Op.Download }) {
                        if (op == Op.Download) {
                            writer.DownloadBytes = [1]; using var hash = writer.NewHash(); hash.Append(writer.DownloadBytes);
                            await db.Observed.ApplyRemoteAsync(vetoPair.Id,[new("leaf",current with { Hash = hash.Finish() })],null,default);
                        }
                        using var c = db.Connect();
                        await vetoActor.RunAsync([new(op,c.Find(vetoPair.Id,PathNames.Key("leaf"))!)],true,default);
                        using var output = new StringWriter();
                        await foreach (var n in db.Pairs.NoticesAsync(vetoPair.Id,default)) {
                            Check.Require(RecycleRefusal.BoundHash(vetoPair,n.Item,n.Argument) == refused, "Refusal bound the wrong bytes");
                            await SyncShark.Host.Render.Notice(n,vetoPair,db.Observed,output,default);
                        }
                        Check.Require(output.ToString().Contains("the Recycle Bin is not available") && output.ToString().Contains("notices delete") && (await File.ReadAllBytesAsync(leaf)).SequenceEqual(bytes),
                            "Shell veto did not keep the original and report why: " + output);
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
                try {await LocalWrites.Place(pair,"leaf",current,stat,bad,hash,()=>Task.FromResult(false),default); throw new InvalidDataException("Accepted a corrupt stage");}
                catch(ItemFailedException e) when(e.Cause==TextKey.DownloadIncomplete) { }
                Check.Require((await File.ReadAllBytesAsync(path)).SequenceEqual(bytes) && !Directory.EnumerateFiles(dir.FullName).Any(p=>StageNames.IsStage(Path.GetFileName(p))),"A rejected download lost its target or stage");
            }
            await DownloadRaces(pair,writer,actor,db);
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
                Check.Require(await RecycleBin.RecycleAsync(path,LocalStat.Read(path)!,default) && !File.Exists(path),"Shell did not recycle the test file");
                var recovered = new RecycleBinReader().RecoveredVersions(dir.FullName);
                Check.Require(recovered.Contains(Convert.ToHexString(SHA256.HashData(bytes))),"Recycled version not found under the probe root");
            }
        }
        finally {dir.Delete(true);}
    }
}
