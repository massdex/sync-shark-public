using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // Each wake advances the host generation that Home and the tray re-read: settling files must not wake once per file.
    internal static async Task SettleWakes()
    {
        int small=await SettleWakes(2), large=await SettleWakes(20);
        Check.Require(large==small,$"Settling 20 files woke {large} times, 2 files {small}: a per-file publisher is back");
    }

    private static async Task<int> SettleWakes(int count)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var pair=LocalWalkChecks.Pair(root.FullName); var scope=new PathScope(pair,DriveType.Fixed);
            await using var db=await Db.OpenAsync(Path.Combine(root.FullName,"fixture.db"),default);
            await db.Pairs.AddAsync(pair,default);
            var provider=new Provider(); byte[] bytes=[7]; using var hash=provider.NewHash(); hash.Append(bytes); var digest=hash.Finish();
            var paths=Enumerable.Range(0,count).Select(i=>"file"+i).ToArray();
            foreach(var p in paths) File.WriteAllBytes(Path.Combine(pair.LocalRoot,p),bytes);
            await db.Observed.ApplyLocalAsync(pair.Id,paths.Select(p=>new LocalSeen(p,LocalStat.Read(Path.Combine(pair.LocalRoot,p)))).ToArray(),null,default);
            await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,new RemoteFacts(false,p,"rev",digest,bytes.Length,1))).ToArray(),null,default);
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),provider,provider,SettingsParser.Load(),new Sink(),TimeProvider.System,()=>{});
            int wakes=0; PairActivitySlot.Current.Value=new(()=>Interlocked.Increment(ref wakes)) {Phase=new(PairActivityKind.Apply)};
            var start=Volatile.Read(ref wakes);
            await actor.RunAsync(paths.Select(p=>new Step(Op.Record,db.Pairs.Find(pair.Id,PathNames.Key(p))!)).ToArray(),true,default,ownedRoot:true);
            PairActivitySlot.Current.Value=null;
            return Volatile.Read(ref wakes)-start;
        }
        finally {root.Delete(true);}
    }
}
