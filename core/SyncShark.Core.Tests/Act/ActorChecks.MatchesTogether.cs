using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // Matching files settle side by side. Each step has a note, whose log line stands inside the work of its file.
    internal static Task MatchesTogether() => WithPair(async (pair,scope,db,provider,bytes,digest) =>
    {
        // More files than can run at once, so that a cancelled batch has files left that never start.
        var paths=Enumerable.Range(0,4*Environment.ProcessorCount).Select(i=>"file"+i).ToArray();
        foreach(var p in paths) File.WriteAllBytes(Path.Combine(pair.LocalRoot,p),bytes);
        await db.Observed.ApplyLocalAsync(pair.Id,paths.Select(p=>new LocalSeen(p,LocalStat.Read(Path.Combine(pair.LocalRoot,p)))).ToArray(),null,default);
        await db.Observed.ApplyRemoteAsync(pair.Id,paths.Select(p=>new RemoteSeen(p,new RemoteFacts(false,p,"rev",digest,bytes.Length,1))).ToArray(),null,default);
        ItemRow Row(string p)=>db.Pairs.Find(pair.Id,PathNames.Key(p))!;
        var app=new System.Collections.Concurrent.ConcurrentQueue<string>();
        Task Settle(Action work,CancellationToken ct) => new Actor(pair,()=>scope,db.Observed,db.Base,Convergence.PcUser.Device(),provider,provider,SettingsParser.Load(),
                new Loop.RepairChecks.Log(line=>{ if(line.StartsWith("Issue\tRecord\t",StringComparison.Ordinal)) work(); }),TimeProvider.System,()=>{},new Loop.RepairChecks.Log(app.Enqueue))
            .RunAsync(paths.Select(p=>new Step(Op.Record,Row(p),Note:nameof(TextKey.InfoCapitalsDiffer))).ToArray(),true,ct);

        using var stop=new CancellationTokenSource();
        int started=0; bool cancelled=false;
        try { await Settle(()=>{ Interlocked.Increment(ref started); lock(stop) stop.Cancel(); },stop.Token); }
        catch(OperationCanceledException) when(stop.IsCancellationRequested) { cancelled=true; }
        Check.Require(cancelled && started>0 && started<=Environment.ProcessorCount,$"Pause let {started} of {paths.Length} files settle");
        Check.Require(paths.All(p=>Row(p).Base==null),"A paused batch was recorded");

        // The first file waits in its work until a second one is in its own; a PC with one processor has no second.
        using var together=new CountdownEvent(Math.Min(2,Environment.ProcessorCount));
        bool met=true; int settled=0;
        await Settle(()=>{ Interlocked.Increment(ref settled); lock(together) if(!together.IsSet) together.Signal(); if(!together.Wait(Check.HangLimit)) Volatile.Write(ref met,false); },default);
        Check.Require(met,"Matching files settled one after the other");
        Check.Require(settled==paths.Length && paths.All(p=>Row(p) is {Base:not null,Tries:0}),"A matching file was not recorded");
        Check.Require(app.IsEmpty && paths.All(p=>!LocalStat.Read(Path.Combine(pair.LocalRoot,p))!.Cloud.HasFlag(FileAttributes.ReparsePoint)),"A root that is not owned was ticked");
    });
}
