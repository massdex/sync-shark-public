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

    internal static async Task Windows(TestHost host, string pair, string[] names)
    {
        var method = ScreenHost.Method(nameof(ActivityRequest));
        var (since, until) = ActivityFilter.Bounds(DateTime.Today, ActivityFilter.Days(ActivityFilter.SevenDays));
        var open = new ActivityRequest(ActivityRead.Open, new(since, until, ActivityFilter.FileChanges, "sample-", [], []), Pair: pair);
        var api = host.ServiceEndpoint.Api;
        var above = new List<HistoryKey>();
        async Task<ActivityPage> ReadWindow(ActivityRequest input, IEnumerable<string> expected)
        {
            var result = await api.Call(method, input, default, _ => Task.CompletedTask);
            var page = ApiExchange.Required<ActivityPage>(result);
            Check.Require(page.Rows.Select(row => row.Line.Event.Path).SequenceEqual(expected), input.Action.ToString());
            Check.Require(ActivityReader.AcceptScroll(input, page.Next, above), "Healthy activity window rejected");
            return page;
        }
        var first = await ReadWindow(open, names[..^1]);
        Check.Require(first.OlderAvailable, "older hit not advertised");
        var projected=first.Rows[0] with {Line=first.Rows[0].Line with {RecordStart=null,RecordEnd=null,At=null,
            Event=first.Rows[0].Line.Event with {Outcome=LogLine.InProgressOutcome}}};
        var mixed=ActivityReader.Display([projected],first.Rows,first.Rows.Length,false);
        Check.Require(mixed[0].Line.IsWorking && mixed[1]==first.Rows[0] && mixed[0].Line.DisplayKey!=mixed[1].Line.DisplayKey,"Working key hid an equal-sequence effect");
        var seam=ActivityReader.ScrollRequest(first.Next,ActivityRead.Older,1,above,mixed);
        Check.Require(seam.Action==ActivityRead.Progress && seam.Before==projected.Line.Sequence && seam.Anchor==null && above.Count==0,"Working movement consumed history");
        var down = ActivityReader.ScrollRequest(first.Next, ActivityRead.Older, first.Rows.Length - 1, above);
        var last = await ReadWindow(down, names[1..]);
        Check.Require(!last.OlderAvailable && above.Single() == first.Next.Anchor![0], "short final move");
        var up = ActivityReader.ScrollRequest(last.Next, ActivityRead.Newer, last.Rows.Length, above);
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try {
            await api.Call(method, up, stop.Token, _ => Task.CompletedTask);
            throw new InvalidOperationException("Cancelled move was not cancelled");
        } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Check.Require(above.Single() == first.Next.Anchor![0], "cancelled move consumed a key");
        var restored = await ReadWindow(last.Next with { Action = ActivityRead.Newer }, names[1..]);
        Check.Require(restored.Next.Anchor!.SequenceEqual(last.Next.Anchor!), "restore moved a physical key");
        var returned = await ReadWindow(up, names[..^1]);
        Check.Require(above.Count == 0 && returned.Next.Anchor!.SequenceEqual(first.Next.Anchor!), "scroll up lost physical order");
        await ReadWindow(ActivityReader.ScrollRequest(returned.Next, ActivityRead.Older, 1, above), names[1..]);
    }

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
        var feed=new HistoryFeed(new ScreenHost(stop.Token,Reply),new RunLines("pair","log"),accepted.Add,stop.Token);
        await feed.Drain();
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
