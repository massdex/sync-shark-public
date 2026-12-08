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
        }
        finally {root.Delete(true);}
    }
}
