using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // Every open waits on one shared reply: independent downloads in one batch must all be open together, not one per reply.
    internal static Task ConcurrentDownloads() => WithPair(async (pair,scope,db,provider,bytes,digest) =>
        {
            ItemRow Row(string p)=>db.Pairs.Find(pair.Id,PathNames.Key(p))!;
            string Full(string p)=>Path.Combine(pair.LocalRoot,p);
            var version=new RemoteFacts(false,"id","rev",digest,bytes.Length,1);
            string[] paths=["a","b","c","d"];
            await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,version with {Id=p})).ToArray(),null,default);
            var lines=new System.Collections.Concurrent.ConcurrentQueue<string>();
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,Convergence.PcUser.Device(),provider,provider,SettingsParser.Load(),new Loop.RepairChecks.Log(lines.Enqueue),TimeProvider.System,()=>{});
            using var timeout=new CancellationTokenSource(Check.HangLimit);
            var watch=timeout.Token;
            var reply=Signal();
            int opened=0;
            provider.Open=async (_,_)=>
            {
                Interlocked.Increment(ref opened);
                await reply.Task.WaitAsync(watch);
                return new MemoryStream(bytes);
            };
            var run=actor.RunAsync(paths.Select(p=>new Step(Op.Download,Row(p))).ToArray(),true,watch);
            try { await Until(()=>Volatile.Read(ref opened)==paths.Length,watch); }
            finally
            {
                reply.TrySetResult();
                await run;
            }
            Check.Require(provider.Downloads==paths.Length && paths.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Base!=null && File.ReadAllBytes(Full(p)).SequenceEqual(bytes)),
                "Expected one open per independent download and every download installed");
            // A missing fresh version refuses every release, but their independent reads must overlap.
            var together=Signal();
            int reads=0;
            provider.BeforeFresh=()=>
            {
                if(Interlocked.Increment(ref reads)==paths.Length) together.SetResult();
                return together.Task.WaitAsync(watch);
            };
            await actor.RunAsync(paths.Select(p=>new Step(Op.Release,Row(p))).ToArray(),true,watch);
            Check.Require(together.Task.IsCompletedSuccessfully && paths.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Tries>0 && Row(p).LastError==null && File.ReadAllBytes(Full(p)).SequenceEqual(bytes)),
                "Independent releases did not read together or changed a refused file");
            // A lasting failure names its cause to the user and in the log; a dropped connection only waits.
            provider.BeforeFresh=()=>throw new UnauthorizedAccessException("denied");
            await actor.RunAsync([new(Op.Release,Row("a"))],true,watch);
            Check.Require(Row("a").LastError==nameof(TextKey.FailLocalUnreadable) && lines.Any(l=>l.StartsWith("Failed\tRelease\ta\t",StringComparison.Ordinal) && l.Contains("UnauthorizedAccessException: denied")),
                $"A failed release hid its cause: {Row("a").LastError}");
            provider.BeforeFresh=()=>throw new HttpRequestException("dropped");
            await actor.RunAsync([new(Op.Release,Row("b"))],true,watch);
            Check.Require(Row("b").LastError==null && lines.Any(l=>l.StartsWith("Issue\tRelease\tb\t",StringComparison.Ordinal) && l.Contains("HttpRequestException: dropped")),
                $"A dropped connection during a release left a notice or no log line: {Row("b").LastError}");
            provider.BeforeFresh=null;
            // Two files whose folder is missing and not in the batch: the second opens only after the first created the folder.
            string[] siblings=["missing/one","missing/two"];
            var seenBefore=new List<bool>();
            await db.Observed.ApplyRemoteAsync(pair.Id,siblings.Select(p=>new RemoteSeen(p,version with {Id=p})).ToArray(),null,default);
            provider.Open=async (_,_)=>
            {
                lock(seenBefore) seenBefore.Add(siblings.Any(p=>File.Exists(Path.Combine(pair.LocalRoot,p))));
                await Task.Yield();
                return new MemoryStream(bytes);
            };
            await actor.RunAsync(siblings.Select(p=>new Step(Op.Download,Row(p))).ToArray(),true,watch);
            Check.Require(seenBefore.SequenceEqual([false,true]) && siblings.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Base!=null && File.ReadAllBytes(Full(p)).SequenceEqual(bytes)),
                "Siblings raced to create their missing folder or one was not installed");
            await PlannedDownloads();

            async Task PlannedDownloads()
            {
                string[] parents=["tree","tree/nested","blocked"];
                string[] eligible=["tree/first","tree/nested/second","tree/nested/third"];
                string[] waiting=["blocked/child","tree/nested/excluded"];
                var children=eligible.Concat(waiting).ToArray();
                var folders=parents.Select(p=>new RemoteSeen(p,new(true,p,null,null,0,1)));
                await db.Observed.ApplyRemoteAsync(pair.Id,folders.Concat(children.Select(p=>new RemoteSeen(p,version with {Id=p}))).ToArray(),null,watch);
                File.WriteAllBytes(Full("blocked"),bytes);
                scope=new(pair with {Rules=new([new(waiting[1])],[])},DriveType.Fixed);
                var admit=Signal();
                var body=Signal();
                var opens=new System.Collections.Concurrent.ConcurrentQueue<string>();
                provider.Admit=(path,ct)=>path=="/"+eligible[0] ? admit.Task.WaitAsync(ct) : Task.CompletedTask;
                provider.Open=async (path,_)=>{
                    Check.Require(parents.Take(2).All(p=>Directory.Exists(Full(p)) && Row(p).Base?.IsFolder==true),"Child opened before parent commit");
                    opens.Enqueue(path);
                    await body.Task.WaitAsync(watch);
                    return new MemoryStream(bytes);
                };
                var steps=parents.Select(p=>new Step(Op.CreateLocalFolder,Row(p))).Concat(children.Select(p=>new Step(Op.Download,Row(p))));
                var before=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var batch=actor.RunAsync(steps.ToArray(),true,watch);
                try {
                    await Until(()=>opens.Count==eligible.Length-1,watch);
                    Check.Require(!opens.Contains("/"+eligible[0]),"A queued download bypassed admission");
                    admit.TrySetResult();
                    await Until(()=>opens.Count==eligible.Length,watch);
                    Check.Require(children.All(p=>Row(p).Base==null),"Child recorded before replies");
                }
                finally {
                    admit.TrySetResult();
                    body.TrySetResult();
                    await batch;
                }
                Check.Require(opens.Order().SequenceEqual(eligible.Select(p=>"/"+p).Order()) && eligible.All(p=>Row(p).Base?.RemoteId==p && File.ReadAllBytes(Full(p)).SequenceEqual(bytes)),"Planned siblings did not install exactly once");
                var due=DueBatch.Read(db,pair.Id,before,int.MaxValue,watch).Batch.Rows;
                Check.Require(waiting.All(p=>Row(p) is {Base:null,Tries:0,LastError:null} row && !due.Contains(row) && !File.Exists(Full(p))),"Failed or excluded child did not wait");
            }
        });
}
