using System.Collections.Concurrent;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // One temporary pair with an open store and a one-byte content digest, shared by the actor timing checks.
    internal static async Task WithPair(Func<PairDef,PathScope,Db,Provider,byte[],string,Task> body)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(root.FullName); var scope=new PathScope(pair,DriveType.Fixed);
            await using var db=await Db.OpenAsync(Path.Combine(root.FullName,"fixture.db"),default);
            await db.Pairs.AddAsync(pair,default);
            var provider=new Provider(); byte[] bytes=[7]; using var hash=provider.NewHash(); hash.Append(bytes);
            await body(pair,scope,db,provider,bytes,hash.Finish());
        }
        finally {root.Delete(true);}
    }

    internal static Task EffectTiming() => WithPair(async (pair,scope,db,provider,bytes,digest) =>
        {
            var version=new RemoteFacts(false,"id","rev",digest,bytes.Length,1);
            string[] paths=["first","second"]; var seen=paths.Select(p=>new RemoteSeen(p,version with {Id=p})).ToArray();
            await db.Observed.ApplyRemoteAsync(pair.Id,seen,null,default);
            var rows=new ConcurrentQueue<string>(); var firstDone=Signal();
            string Line(Op op,string path)=>LogLine.Effect(op.ToString(),path,"",op==Op.Upload?"Remote":"Local",bytes.Length);
            var reported=new ConcurrentQueue<(string Path,long Done)>();
            var log=new Loop.RepairChecks.Log(line=>{
                if(line==Line(Op.Download,paths[0]) || line==Line(Op.Download,paths[1]))
                    foreach(var file in PairActivitySlot.Current.Value!.Files.Where(f=>line==Line(Op.Download,f.Path))) reported.Enqueue((file.Path,file.Done));
                 if(line.StartsWith("Effect\t",StringComparison.Ordinal)) rows.Enqueue(line); if(line==Line(Op.Download,paths[0])) firstDone.TrySetResult(); });
            var attempts = new ConcurrentQueue<string>();
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),provider,provider,SettingsParser.Load(),new Loop.RepairChecks.Log(line=>{log.Line(line);if(line.StartsWith("Issue\t",StringComparison.Ordinal))attempts.Enqueue(line);}),TimeProvider.System,()=>{});
            ItemRow Row(string path)=>db.Pairs.Find(pair.Id,PathNames.Key(path))!;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var watch=timeout.Token;
            var previous=PairActivitySlot.Current.Value;
            var counted=Signal();
            var counts=new List<long>();
            var slot=new PairActivitySlot(()=>{
                if(PairActivitySlot.Current.Value?.Phase?.ProcessedChanges is not {} done || counts.LastOrDefault()==done) return;
                counts.Add(done);
                if(done==1) counted.TrySetResult();
            });
            PairActivitySlot.Current.Value=slot;
            void Reset(int total) {
                counts.Clear();
                slot.Phase=new(PairActivityKind.Apply,PlannedChanges:total,ProcessedChanges:0);
            }
            try {
                await DownloadEffects();
                await UploadEffects();
                await ParentAndRecord();
            }
            finally { PairActivitySlot.Current.Value=previous; }

            async Task DownloadEffects()
            {
                Reset(2);
                provider.Open=(_,_)=>throw new HttpRequestException("open failed");
                await actor.RunAsync([new(Op.Download,Row("first"))],true,watch);
                provider.Open=(_,_)=>throw new HttpRequestException(null,null,System.Net.HttpStatusCode.TooManyRequests);
                await actor.RunAsync([new(Op.Download,Row("first"))],true,watch);
                Check.Require(attempts.SequenceEqual([LogLine.Of("Issue","Download","first","HttpRequestException: open failed","Waiting")]),"Transient lost or shared pause echoed");
                attempts.Clear();
                Check.Require(slot.Phase?.ProcessedChanges==2 && Row("first") is {Tries:0,LastError:null},"Waiting downloads changed tries, notices or progress");
                Reset(paths.Length);
                counted=Signal();
                var held=Signal();
                var release=Signal();
                provider.Open=(path,_)=>Task.FromResult<Stream>(path=="/second"?new HeldBody(bytes,held,release.Task):new MemoryStream(bytes));
                var run=actor.RunAsync(paths.Select(p=>new Step(Op.Download,Row(p))).ToArray(),true,watch);
                try {
                    await Task.WhenAll(held.Task,firstDone.Task,counted.Task).WaitAsync(watch);
                    Check.Require(slot.Read() is {ProcessedChanges:1,PlannedChanges:2},"Held download did not show first completion");
                    Check.Require(!run.IsCompleted && rows.SequenceEqual([Line(Op.Download,paths[0])]) && paths.All(p=>Row(p).Base==null),"First placement must be visible before its batch records; pending placement must not be visible");
                }
                finally {
                    release.TrySetResult();
                    await run;
                }
                Check.Require(slot.Files.Length==0 && reported.SequenceEqual(paths.Select(p=>(p,(long)bytes.Length))),"Transfer vanished before reporting or outlived the result");
                Check.Require(slot.Read() is {ProcessedChanges:2,PlannedChanges:2} && counts.SequenceEqual([1L,2L]),"Download group counted twice");
                Check.Require(rows.SequenceEqual(paths.Select(p=>Line(Op.Download,p))) && paths.All(p=>Row(p).Base!=null),"Expected one effect per installed download");
            }

            async Task UploadEffects()
            {
                rows.Clear();
                Reset(paths.Length);
                var pending=Signal();
                var commit=Signal();
                provider.Upload=async item=>{
                    item.File!.Start(Op.Upload,item.RemoteRelativePath!,total:item.Source.Size);
                    item.File.Update(item.Source.Size);
                    if(item.RemotePath=="/second") {
                        pending.TrySetResult();
                        await commit.Task.WaitAsync(watch);
                    }
                    return new(Outcome.Done,version with {Id=item.RemotePath},null,null);
                };
                var run=actor.RunAsync(paths.Select(p=>new Step(Op.Upload,Row(p))).ToArray(),true,watch);
                try {
                    await pending.Task.WaitAsync(watch);
                    Check.Require(slot.Files.Length==2 && slot.Files.All(f=>f.Done==bytes.Length),"Staged upload disappeared during commit");
                    Check.Require(rows.IsEmpty,"Uncommitted upload produced an effect");
                    Check.Require(slot.Phase?.ProcessedChanges==0,"Upload counted before the batch returned");
                }
                finally {
                    commit.TrySetResult();
                    await run;
                }
                Check.Require(slot.Files.Length==0,"Reported upload still visible");
                Check.Require(counts.SequenceEqual([2L]),"Upload did not publish one returned batch delta");
                Check.Require(rows.SequenceEqual(paths.Select(p=>Line(Op.Upload,p))),"Expected one effect per confirmed upload");
                Reset(4);
                provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Changed,null,null,null));
                for(int i=0;i<2;i++) await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
                provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Transient,null,nameof(TextKey.WaitTooManyWrites),null));
                await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
                provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Transient,null,nameof(TextKey.WaitTooManyWrites),TimeSpan.FromSeconds(1)));
                await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
                var refused = LogLine.Of("Issue","Upload","first","","Refused");
                Check.Require(attempts.SequenceEqual([refused,refused,LogLine.Of("Issue","Upload","first","","Waiting")]),"Missed repeated refusals or conflated a member busy reply with a shared pause");
                Check.Require(slot.Phase?.ProcessedChanges==4,"Refused or waiting uploads were not counted");
            }

            async Task ParentAndRecord()
            {
                const string child="absent/child";
                Directory.CreateDirectory(Path.Combine(pair.LocalRoot,"absent"));
                var path=Path.Combine(pair.LocalRoot,child);
                File.WriteAllBytes(path,bytes);
                await db.Observed.ApplyLocalAsync(pair.Id,[new(child,SyncShark.Core.LocalFeed.LocalStat.Read(path))],null,watch);
                Reset(2);
                provider.CreateParent=Outcome.Transient;
                var submitted=new List<string>();
                provider.Upload=item=>{
                    Check.Require(slot.Phase?.ProcessedChanges==1,"Parent Waiting was not visible before submission");
                    submitted.Add(item.RemotePath);
                    return Task.FromResult(new WriteResult(Outcome.Done,version,null,null));
                };
                await actor.RunAsync([new(Op.Upload,Row(child)),new(Op.Upload,Row("first"))],true,watch);
                Check.Require(counts.SequenceEqual([1L,2L]) && submitted.SequenceEqual(["/first"]) && Row(child).Base==null && Row("first").Base?.RemoteId==version.Id,"Parent Waiting and returned upload must count separately");
                Reset(paths.Length);
                await actor.RunAsync(paths.Select(p=>new Step(Op.Record,Row(p))).ToArray(),true,watch);
                Check.Require(counts.SequenceEqual([1L,2L]),"Record must publish each completed row of a fresh plan");
                Reset(1);
                using var cancel=CancellationTokenSource.CreateLinkedTokenSource(watch);
                provider.Admit=(_,ct)=>{
                    cancel.Cancel();
                    return Task.FromCanceled(ct);
                };
                try {
                    await actor.RunAsync([new(Op.Download,Row("first"))],true,cancel.Token);
                    throw new InvalidDataException("Cancelled download succeeded");
                }
                catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
                Check.Require(slot.Phase?.ProcessedChanges==0,"Cancelled admission advanced the new plan");
            }
        });
}
