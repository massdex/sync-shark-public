using System.Collections.Concurrent;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.LocalFeed;

namespace SyncShark.Core.Tests.Act;

internal static partial class ActorChecks
{
    // One temporary pair with an open store and a one-byte content digest, shared by the actor timing checks.
    private static async Task WithPair(Func<PairDef,PathScope,Db,Provider,byte[],string,Task> body)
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
            var log=new Loop.RepairChecks.Log(line=>{ if(line.StartsWith("Effect\t",StringComparison.Ordinal)) rows.Enqueue(line); if(line==Line(Op.Download,paths[0])) firstDone.TrySetResult(); });
            var attempts = new ConcurrentQueue<string>();
            var actor=new Actor(pair,()=>scope,db.Observed,db.Base,new LocalWrites(),provider,provider,SettingsParser.Load(),new Loop.RepairChecks.Log(line=>{log.Line(line);if(line.StartsWith("Issue\t",StringComparison.Ordinal))attempts.Enqueue(line);}),TimeProvider.System,()=>{});
            ItemRow Row(string path)=>db.Pairs.Find(pair.Id,PathNames.Key(path))!;
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30)); var watch=timeout.Token;
            provider.Open=(_,_)=>throw new HttpRequestException();
            await actor.RunAsync([new(Op.Download,Row("first"))],true,watch);
            provider.Open=(_,_)=>throw new HttpRequestException(null,null,System.Net.HttpStatusCode.TooManyRequests);
            await actor.RunAsync([new(Op.Download,Row("first"))],true,watch);
            Check.Require(attempts.SequenceEqual([LogLine.Of("Issue","Download","first","","Waiting")]),"Transient lost or shared pause echoed");
            attempts.Clear();
            var held=Signal(); var release=Signal();
            provider.Open=(path,_)=>Task.FromResult<Stream>(path=="/second"?new HeldBody(bytes,held,release.Task):new MemoryStream(bytes));
            var run=actor.RunAsync(paths.Select(p=>new Step(Op.Download,Row(p))).ToArray(),true,watch);
            try { await Task.WhenAll(held.Task,firstDone.Task).WaitAsync(watch);
                Check.Require(!run.IsCompleted && rows.SequenceEqual([Line(Op.Download,paths[0])]) && paths.All(p=>Row(p).Base==null),"First placement must be visible before its batch records; pending placement must not be visible"); }
            finally {release.TrySetResult(); await run;}
            Check.Require(rows.SequenceEqual(paths.Select(p=>Line(Op.Download,p))) && paths.All(p=>Row(p).Base!=null),"Expected one effect per installed download");
            rows.Clear(); var pending=Signal(); var commit=Signal();
            provider.Upload=async item=>{ if(item.RemotePath=="/second") {pending.TrySetResult();await commit.Task.WaitAsync(watch);} return new(Outcome.Done,version with {Id=item.RemotePath},null,null); };
            run=actor.RunAsync(paths.Select(p=>new Step(Op.Upload,Row(p))).ToArray(),true,watch);
            try {await pending.Task.WaitAsync(watch); Check.Require(rows.IsEmpty,"Uncommitted upload produced an effect");}
            finally {commit.TrySetResult(); await run;}
            Check.Require(rows.SequenceEqual(paths.Select(p=>Line(Op.Upload,p))),"Expected one effect per confirmed upload");
            provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Changed,null,null,null));
            for(int i=0;i<2;i++) await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
            provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Transient,null,nameof(TextKey.WaitTooManyWrites),null));
            await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
            provider.Upload=_=>Task.FromResult(new WriteResult(Outcome.Transient,null,nameof(TextKey.WaitTooManyWrites),TimeSpan.FromSeconds(1)));
            await actor.RunAsync([new(Op.Upload,Row("first"))],true,watch);
            var refused = LogLine.Of("Issue","Upload","first","","Refused");
            Check.Require(attempts.SequenceEqual([refused,refused,LogLine.Of("Issue","Upload","first","","Waiting")]),"Missed repeated refusals or conflated a member busy reply with a shared pause");
        });
}
