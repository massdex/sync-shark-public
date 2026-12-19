using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // An uncounted Apply phase must not wake once per row while settling files.
    internal static async Task SettleWakes()
    {
        int small=await SettleWakes(2), large=await SettleWakes(20);
        Check.Require(large==small,$"Settling 20 files woke {large} times, 2 files {small}: a per-file publisher is back");
    }

    private static async Task<int> SettleWakes(int count)
    {
        int woke=0;
        await WithPair(async (pair,scope,db,provider,bytes,digest) =>
        {
            var paths=Enumerable.Range(0,count).Select(i=>"file"+i).ToArray();
            foreach(var p in paths) File.WriteAllBytes(Path.Combine(pair.LocalRoot,p),bytes);
            await db.Observed.ApplyLocalAsync(pair.Id,paths.Select(p=>new LocalSeen(p,LocalStat.Read(Path.Combine(pair.LocalRoot,p)))).ToArray(),null,default);
            await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,new RemoteFacts(false,p,"rev",digest,bytes.Length,1))).ToArray(),null,default);
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,Convergence.PcUser.Device(),provider,provider,SettingsParser.Load(),new Sink(),TimeProvider.System,()=>{});
            int wakes=0; PairActivitySlot.Current.Value=new(()=>Interlocked.Increment(ref wakes)) {Phase=new(PairActivityKind.Apply)};
            var start=Volatile.Read(ref wakes);
            await actor.RunAsync(paths.Select(p=>new Step(Op.Record,db.Pairs.Find(pair.Id,PathNames.Key(p))!)).ToArray(),true,default,ownedRoot:true);
            Check.Require(PairActivitySlot.Current.Value.Read() is {Kind:PairActivityKind.Apply,Reason:null,ReadPath:null,WritePath:null},"Settling leaked an operation or a reason");
            PairActivitySlot.Current.Value=null;
            woke=Volatile.Read(ref wakes)-start;
        });
        return woke;
    }
}
