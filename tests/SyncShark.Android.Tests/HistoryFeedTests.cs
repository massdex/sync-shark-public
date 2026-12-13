using System.Text.Json;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Follows a current log over scripted host replies while it loses its writer.</summary>
internal static class HistoryFeedTests
{
    /// <summary>What happens after the watch first reports the log unavailable.</summary>
    internal enum Outage { WriterReturns, LogEnds }

    private const long Read=1, Appended=2;

    internal static async Task Run(Outage outage)
    {
        using var stop=new CancellationTokenSource();
        var watches=new List<Watch>(); var reads=new List<RunLines>(); var accepted=new List<RunLine>(); int published=0;
        Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task> progress)
        {
            if(input is RunLines read) {
                Check.Require(method==ScreenHost.Method(nameof(RunLines)),method); reads.Add(read);
                var at=read.After+1;
                return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([new(DateTimeOffset.UnixEpoch,new(RunEventKind.Stage,"line"+at,"","",""))],at,null)));
            }
            var watch=(Watch)input; watches.Add(watch);
            Check.Require(method==ScreenHost.Method(CommandKeys.HostWatch),method);
            // The first watch loses the writer; the writer then returns with one appended line, or the log is never current again.
            if(watches.Count==1) return Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(watch.Generation+1,null,false)));
            if(watches.Count==2 && outage==Outage.WriterReturns) return Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(watch.Generation+1,Appended,true)));
            stop.Cancel(); return Task.FromCanceled<ApiResult>(stop.Token);
        }
        var feed=new HistoryFeed(new ScreenHost(stop.Token,Reply),new RunLines("pair","log"),true,accepted.Add,stop.Token);
        await feed.Page();
        var cancelled=await StageLimit.Run("history follow across an unavailable log",async token=>{
            try { await feed.Follow(1,()=>published++).WaitAsync(token); return false; }
            catch(OperationCanceledException) when(stop.IsCancellationRequested && !token.IsCancellationRequested) { return true; }
        });
        // Failed is what makes the Activity screen say some history could not be read.
        Check.Require(!feed.Failed,"Unavailable log reported unreadable");
        Check.Require(cancelled,"Follow ended before the screen cancelled it");
        Check.Require(watches[0].Position==Read && watches[1].Position==null,"Watch positions across the outage");
        if(outage==Outage.WriterReturns)
            Check.Require(published==1 && reads.Count==2 && reads[1].After==Read && accepted.Count==2 && accepted[1].Event.What=="line"+Appended && watches.Count==3 && watches[2].Position==Appended,"Follow did not resume from the read cursor");
        else
            Check.Require(published==0 && reads.Count==1 && accepted.Count==1 && watches.Count==2,"Finished log changed the screen");
    }
}
