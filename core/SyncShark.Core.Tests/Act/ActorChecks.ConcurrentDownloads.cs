using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // Every open waits on one shared reply: independent downloads in one batch must all be open together, not one per reply.
    internal static async Task ConcurrentDownloads()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(root.FullName); var scope=new PathScope(pair,DriveType.Fixed);
            await using var db=await Db.OpenAsync(Path.Combine(root.FullName,"fixture.db"),default);
            await db.Pairs.AddAsync(pair,default);
            var provider=new Provider(); byte[] bytes=[7]; using var hash=provider.NewHash(); hash.Append(bytes);
            var version=new RemoteFacts(false,"id","rev",hash.Finish(),bytes.Length,1);
            string[] paths=["a","b","c","d"];
            await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,version with {Id=p})).ToArray(),null,default);
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),provider,provider,SettingsParser.Load(),new Sink(),TimeProvider.System,()=>{});
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var watch=timeout.Token;
            var reply=Signal(); int opened=0;
            provider.Open=async (_,_)=>{ Interlocked.Increment(ref opened); await reply.Task.WaitAsync(watch); return new MemoryStream(bytes); };
            var run=actor.RunAsync(paths.Select(p=>new Step(Op.Download,db.Pairs.Find(pair.Id,PathNames.Key(p))!)).ToArray(),true,watch);
            try { await Until(()=>Volatile.Read(ref opened)==paths.Length,watch); }
            finally { reply.TrySetResult(); await run; }
            Check.Require(provider.Downloads==paths.Length && paths.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Base!=null && File.ReadAllBytes(Path.Combine(pair.LocalRoot,p)).SequenceEqual(bytes)),
                "Expected one open per independent download and every download installed");
            // A missing fresh version refuses every release, but their independent reads must overlap.
            var together=Signal(); int reads=0;
            provider.BeforeFresh=()=>{ if(Interlocked.Increment(ref reads)==paths.Length) together.SetResult(); return together.Task.WaitAsync(watch); };
            await actor.RunAsync(paths.Select(p=>new Step(Op.Release,db.Pairs.Find(pair.Id,PathNames.Key(p))!)).ToArray(),true,watch);
            Check.Require(together.Task.IsCompletedSuccessfully && paths.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Tries>0 && File.ReadAllBytes(Path.Combine(pair.LocalRoot,p)).SequenceEqual(bytes)),
                "Independent releases did not read together or changed a refused file");
            // Two files whose folder is missing and not in the batch: the second opens only after the first created the folder.
            string[] siblings=["missing/one","missing/two"]; var seenBefore=new List<bool>();
            await db.Observed.ApplyRemoteAsync(pair.Id,siblings.Select(p=>new RemoteSeen(p,version with {Id=p})).ToArray(),null,default);
            provider.Open=async (_,_)=>{ lock(seenBefore) seenBefore.Add(siblings.Any(p=>File.Exists(Path.Combine(pair.LocalRoot,p)))); await Task.Yield(); return new MemoryStream(bytes); };
            await actor.RunAsync(siblings.Select(p=>new Step(Op.Download,db.Pairs.Find(pair.Id,PathNames.Key(p))!)).ToArray(),true,watch);
            Check.Require(seenBefore.SequenceEqual([false,true]) && siblings.All(p=>db.Pairs.Find(pair.Id,PathNames.Key(p))!.Base!=null && File.ReadAllBytes(Path.Combine(pair.LocalRoot,p)).SequenceEqual(bytes)),
                "Siblings raced to create their missing folder or one was not installed");
        }
        finally {root.Delete(true);}
    }
}
