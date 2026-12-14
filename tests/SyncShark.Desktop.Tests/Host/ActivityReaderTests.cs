using System.IO.Pipes;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>Independent append-order fixtures served over the Desktop connection; one synthetic byte per record.</summary>
public sealed class ActivityReaderTests
{
    private static readonly DateTime Today=DateTime.Today;
    private static ActivityQuery Query(string search="")=>new(Today.AddDays(-6),Today.AddDays(1),ActivityFilter.AllActivity,search,new HashSet<string>(),new HashSet<FileGroup>());
    private static LogLineInfo File(int hour,string text="same")=>new(Today.AddHours(hour),new(RunEventKind.Effect,"Upload",text,"","Remote"));
    private static LogLineInfo Marker(RunHistory run,int hour,bool open=false)=>new(Today.AddHours(hour),RunEvent.Parse(run.Line()),Open:open);
    private sealed class Wire(int limit=2):IAsyncDisposable {
        private readonly string name=Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource stop=new(TimeSpan.FromSeconds(30));
        private NamedPipeClientStream? client;private NamedPipeServerStream? server;
        internal readonly Dictionary<string,List<LogLineInfo>> Logs=[];
        internal readonly List<RunLines> Reads=[];
        internal Func<RunLines,Task>? Before;internal string? Denied;
        internal ActivityReader Reader(ActivityQuery q,int size)=>new(q,size,"PC","bin",Read);
        private async Task<ApiResult> Read(RunLines q,CancellationToken ct){
            if(client==null){server=new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);client=new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);await Task.WhenAll(server.WaitForConnectionAsync(stop.Token),client.ConnectAsync(stop.Token));}
            async Task Serve(){var frame=await PipeFrame.ReadAsync(server!,stop.Token);var call=JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1),ApiWire.Json)!;
                var request=ApiWire.Input<RunLines>(call.Params);Reads.Add(request);if(Before!=null)await Before(request);
                ApiResult reply;
                if(Denied==q.Log)reply=new(ApiResult.Unreadable);else {
                    var log=Logs[request.Log];var end=request.End??log.Count;var before=request.Older?.Before??end;
                    int from = (int)before;
                    DateTimeOffset? previous = null;
                    var rows = new List<LogLineInfo>();
                    while (from > 0 && rows.Count < limit) {
                        var row = log[--from];
                        if (request.Scope?.Matches(row.Event.Path) == false) continue;
                        if (row.At < request.Since && (previous == null || row.At > previous)) previous = row.At;
                        if (row.Event.Kind != RunEventKind.Stage && (row.At < request.Since || row.At >= request.Until)) continue;
                        rows.Add(row with { RecordEnd = from + 1, RecordStart = from });
                    }
                    reply = new(ApiResult.Ok, new LinePage(rows, end, null, previous, end, new(from == 0 ? null : from)));
                }
                await PipeFrame.WriteAsync(server!,ApiWire.ResultFrame(reply),stop.Token);
            }
            var serving=Serve();var r=await LiveHost.ReadLines(client,"instance",q,ct,_=>throw new InvalidOperationException());try{await serving;}catch(System.IO.IOException) when(ct.IsCancellationRequested){}ct.ThrowIfCancellationRequested();return r;
        }
        public async ValueTask DisposeAsync(){if(client!=null)await client.DisposeAsync();if(server!=null)await server.DisposeAsync();stop.Dispose();}
    }
    private static string[] Keys(ActivityReader r)=>r.Rows.Select(x=>$"{x.Line.Log}/{x.Line.RecordEnd}").ToArray();
    /// <summary>A rotation keeps the still-in-flight range and does not reread the other source.</summary>
    [Fact] public async Task T1_Rotation_preserves_inflight_range_and_other_source(){
        await using var w=new Wire(1);w.Logs["A"]=[..Enumerable.Repeat(File(2),6)];w.Logs["Z"]=[File(1)];w.Logs["B"]=[];
        var r=w.Reader(Query(),1);r.Select("p","A","one",true);r.Select("q","Z","two",true);await r.Page(false,default);await r.Page(true,default);
        var entered=new TaskCompletionSource();var release=new TaskCompletionSource();w.Before=q=>{if(q.Log=="A"){entered.TrySetResult();return release.Task;}return Task.CompletedTask;};
        var more=r.Page(true,default);await entered.Task;r.Select("p","A","one",false);r.Select("p","B","one",true);release.SetResult();await more;
        Assert.Equal(new[]{"A/4"},Keys(r));Assert.Equal(new long?[]{null,5,4,3},w.Reads.Where(x=>x.Log=="A").Select(x=>x.Older!.Before));Assert.Single(w.Reads,x=>x.Log=="Z");
    }
    /// <summary>A time period never proves a seek, and detail order follows physical record order.</summary>
    [Fact] public async Task T2_Period_is_not_a_seek_proof_and_detail_is_physical(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today.AddMinutes(2),RunHistory.Running);
        w.Logs["A"]=[File(0,"before"),Marker(run,0),File(-1,"inside"),Marker(run with {Outcome=RunHistory.Completed},0),File(0,"after")];w.Logs["B"]=[File(1)];
        var r=w.Reader(Query() with {Since=Today},8);r.Select("p","A","one",false);r.Select("q","B","two",false);await r.Page(false,default);
        Assert.Equal(new[]{"B/1","A/5","A/4","A/1"},Keys(r));Assert.Equal(Today.AddDays(-1),r.PreviousDay);
        Assert.All(w.Reads, q => Assert.Equal(Today.ToUniversalTime(), q.Since));
        w.Reads.Clear();
        var detail=w.Reader(Query() with {Span=run,SpanEnd=4},8);detail.Select("p","A","one",false);await detail.Page(false,default);Assert.Equal(new[]{"A/3"},Keys(detail));
        Assert.All(w.Reads, q => Assert.True(q.Since == null && q.Until == null && q.End == 4));
    }
    /// <summary>The previous day is offered before the read reaches byte zero.</summary>
    [Fact] public async Task T2_Previous_day_is_offered_before_the_prefix_is_exhausted(){
        LogLineInfo At(int minutes)=>new(Today.AddMinutes(minutes),new(RunEventKind.Effect,"Upload","same","","Remote"));
        await using var w=new Wire(2);w.Logs["A"]=[..Enumerable.Repeat(File(-30),20),At(1),At(-1),At(2)];w.Logs["B"]=[File(1)];
        var r=w.Reader(Query() with {Since=Today},8);r.Select("p","A","one",false);r.Select("q","B","two",false);
        bool offered=false;var offeredAtRead=new List<bool>();w.Before=q=>{if(q.Log=="A")offeredAtRead.Add(offered);return Task.CompletedTask;};
        await r.Page(false,default,()=>offered|=r.PreviousDay==Today.AddDays(-1));
        Assert.Equal(new[]{"B/1","A/23","A/21"},Keys(r));Assert.False(r.OlderAvailable);Assert.True(offeredAtRead.Last(),"Yesterday was not offered before the read that reaches byte zero");
        Assert.Equal(new long?[] { null, 20 }, w.Reads.Where(q => q.Log == "A").Select(q => q.Older!.Before));
        var yesterday=w.Reader(Query() with {Since=Today.AddDays(-1),Until=Today},8);yesterday.Select("p","A","one",false);await yesterday.Page(false,default);Assert.Equal(new[]{"A/22"},Keys(yesterday));
    }
    /// <summary>Even an out-of-period End settles its in-period Start in a retired log.</summary>
    [Fact] public async Task Rollback_across_midnight_does_not_invent_an_unexpected_run()
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["A"] = [Marker(run, 0), Marker(run with { Outcome = RunHistory.Completed }, -1)];
        var reader = w.Reader(Query() with { Since = Today }, 1);
        reader.Select("p", "A", "one", false);
        await reader.Page(false, default);
        Assert.True(reader.NoMatch);
        Assert.Equal(Today.AddDays(-1), reader.PreviousDay);
        Assert.All(w.Reads, q => Assert.Equal(Today.ToUniversalTime(), q.Since));
    }

    /// <summary>The local calendar includes both sides of a clock change but excludes the next midnight.</summary>
    [Fact] public async Task Period_sends_each_local_midnight_and_preserves_scoped_previous_day()
    {
        var day = new DateTime(2025, 10, 26, 0, 0, 0, DateTimeKind.Local);
        DateTimeOffset first = day, until = day.AddDays(1);
        LogLineInfo At(DateTimeOffset at, string path = "Folder/hit.pdf") => File(0, path) with { At = at };
        await using var w = new Wire();
        w.Logs["A"] = [At(first.AddDays(-2)), At(first.AddTicks(-1), "Other/hit.pdf"), At(first),
            At(first.AddMinutes(90)), At(first.AddMinutes(150)), At(until.AddTicks(-1)), At(until)];
        var query = Query() with { Since = day, Until = day.AddDays(1), Path = new("Folder", true),
            Operations = new HashSet<string> { "FilterUpload" }, Types = new HashSet<FileGroup> { FileGroup.Pdf } };
        var reader = w.Reader(query, 4);
        reader.Select("p", "A", "one", false);
        await reader.Page(false, default);
        Assert.Equal(new[] { "A/6", "A/5", "A/4", "A/3" }, Keys(reader));
        Assert.Equal(day.AddDays(-2), reader.PreviousDay);
        Assert.All(w.Reads, q => {
            Assert.Equal(first.ToUniversalTime(), q.Since);
            Assert.Equal(until.ToUniversalTime(), q.Until);
            Assert.Equal(query.Path, q.Scope);
        });
    }

    /// <summary>A restored live spill may contain older history below its fence; only history sends the period.</summary>
    [Fact] public async Task Live_spill_cannot_supply_previous_day_from_below_the_history_cursor()
    {
        await using var w = new Wire(4);
        w.Logs["A"] = [File(-48), File(1), File(-1), File(2)];
        var reader = w.Reader(Query() with { Since = Today }, 2);
        reader.Select("p", "A", "one", true, new("p", "A", 3, 2, 4, LiveBefore: 4));
        await reader.Page(false, default);
        Assert.Equal(new[] { "A/4", "A/2" }, Keys(reader));
        Assert.Equal(Today.AddDays(-2), reader.PreviousDay);
        Assert.Collection(w.Reads,
            q => Assert.True(q.End == 4 && q.Since == null && q.Until == null),
            q => Assert.True(q.End == 3 && q.Older?.Before == 2 && q.Since == Today.ToUniversalTime()));
    }

    /// <summary>A query change disconnects the outstanding Desktop read and cannot publish its stale rows.</summary>
    [Fact] public async Task Cancelling_history_disconnects_the_pipe_without_late_rows()
    {
        await using var w = new Wire();
        using var cancel = new CancellationTokenSource();
        w.Logs["A"] = [File(1)];
        w.Before = _ => { cancel.Cancel(); return Task.CompletedTask; };
        var reader = w.Reader(Query(), 1);
        reader.Select("p", "A", "one", false);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.Page(false, cancel.Token));
        Assert.Empty(reader.Rows);
        Assert.Empty(reader.Saved);
        Assert.False(reader.Searching);
        Assert.Null(reader.Fault);
        Assert.Equal(Query().Since.ToUniversalTime(), Assert.Single(w.Reads).Since);
    }

    /// <summary>A deep start stays replaced after a later repair.</summary>
    [Fact] public async Task T3_Deep_start_stays_replaced_after_another_repair(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);w.Logs["A"]=[Marker(run,0,true),File(1),File(2),File(3)];
        var r=w.Reader(Query(),1);r.Select("p","A","one",true);await r.Page(false,default);
        RunLine Line(int id,RunHistory value)=>new(id,"p","A",Today,RunEvent.Parse(value.Line())){RecordEnd=id,RecordStart=id-1};
        r.Append("p","A",[Line(5,run with{Outcome=RunHistory.Completed}),Line(6,run with{Start=Today.AddHours(1)})],6);
        Assert.Equal(new[]{"A/6"},Keys(r));Assert.Equal(RunHistory.Running,r.Rows[0].Run!.Outcome);
        var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}Assert.DoesNotContain("A/1",keys);Assert.Contains("A/5",keys);
    }
    /// <summary>A non-matching end marker does not displace real hits.</summary>
    [Fact] public async Task T4_Nonmatching_end_does_not_steal_real_hits(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);
        w.Logs["A"]=[File(1,"Running one"),File(2,"Running two"),Marker(run,3,true)];var r=w.Reader(Query("Running"),2);r.Select("p","A","one",true);await r.Page(false,default);
        r.Append("p","A",[new RunLine(4,"p","A",Today,RunEvent.Parse((run with{Outcome=RunHistory.Completed}).Line())){RecordEnd=4,RecordStart=3}],4);await r.Page(false,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(r));Assert.False(r.OlderAvailable);
    }
    /// <summary>Merge compares only heads and never drops equal text.</summary>
    [Fact] public async Task T5_T10_Merge_compares_only_heads_and_never_loses_equal_text(){
        await using var w=new Wire(1);w.Logs["A"]=[File(12),File(10),File(11)];w.Logs["B"]=[File(10),File(11)];
        var r=w.Reader(Query(),2);r.Select("a","A","one",true);r.Select("b","B","two",false);await r.Page(false,default);
        var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}Assert.Equal(new[]{"A/3","B/2","A/2","A/1","B/1"},keys);
        Assert.All(w.Reads, q => Assert.Equal(Query().Until.ToUniversalTime(), q.Until));
    }
    /// <summary>An append needs neither an older cursor nor a later other-feed head.</summary>
    [Fact] public async Task T6_Append_does_not_require_older_or_precede_a_later_other_head(){
        await using var w=new Wire(1);w.Logs["A"]=[File(0),File(1)];w.Logs["B"]=[File(3)];var r=w.Reader(Query(),2);r.Select("p","A","one",true);r.Select("q","B","two",false);await r.Page(false,default);Assert.True(r.OlderAvailable);
        var pos=r.Positions.Single(p=>p.Log=="A");r.Append("p","A",[new RunLine(3,"p","A",Today.AddHours(2),File(2).Event){RecordEnd=3,RecordStart=2}],3);
        Assert.Equal(new[]{"B/1","A/3"},Keys(r));Assert.Equal(pos.End,r.Positions.Single(p=>p.Log=="A").End);
    }
    /// <summary>A fault survives other sources and a failed retry.</summary>
    [Fact] public async Task T7_Fault_survives_other_sources_and_failed_retry(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1)];w.Logs["B"]=[File(1),File(2)];w.Denied="A";var r=w.Reader(Query(),1);r.Select("a","A","one",false);r.Select("b","B","two",false);
        await r.Page(false,default);await r.Page(true,default);Assert.Equal(ApiResult.Unreadable,r.Fault);r.Retry();await r.Page(false,default);Assert.Equal(ApiResult.Unreadable,r.Fault);
        w.Denied=null;r.Retry();await r.Page(false,default);Assert.Null(r.Fault);Assert.True(r.OlderAvailable);
    }
    /// <summary>A search crosses empty pages once and resumes settled matches.</summary>
    [Fact] public async Task T9_T11_Search_crosses_empty_pages_once_and_resumes_settled_matches(){
        await using var w=new Wire(2);w.Logs["A"]=[..Enumerable.Range(0,30).Select(i=>i%3==0?File(-1,"needle"):File(1))];var r=w.Reader(Query("needle"),2);r.Select("a","A","one",false);
        await r.Page(false,default);var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}
        Assert.Equal(new[]{"A/28","A/25","A/22","A/19","A/16","A/13","A/10","A/7","A/4","A/1"},keys);Assert.Equal(15,w.Reads.Count);Assert.Equal(15,w.Reads.DistinctBy(x=>x.Older!.Before).Count());
        Assert.All(w.Reads, q => Assert.True(q.Older!.Search && q.Since == Query().Since.ToUniversalTime()));
    }
    /// <summary>A resume uses the delivered anchor, not an in-flight older cursor.</summary>
    [Fact] public async Task T13_Resume_uses_the_delivered_anchor_not_an_inflight_older(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);
        var saved=reader.AfterAnchor(1).Single();var committed=reader.Saved.Single();var entered=new TaskCompletionSource();var release=new TaskCompletionSource();
        w.Before=_=>{entered.SetResult();return release.Task;};using var stop=new CancellationTokenSource();var older=reader.Page(true,stop.Token);await entered.Task;
        Assert.Equal(committed.Before,reader.Saved.Single().Before);stop.Cancel();release.SetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>older);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);Assert.Equal(new[]{"A/4","A/3"},Keys(restored));
    }
    /// <summary>Resuming from a live anchor keeps the history rows on screen.</summary>
    [Fact] public async Task T13_Resume_from_a_live_anchor_keeps_the_history_rows_on_screen(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),3);reader.Select("p","A","one",true);await reader.Page(false,default);
        w.Logs["A"].AddRange([File(6),File(7)]);reader.Append("p","A",[..new[]{6,7}.Select(n=>new RunLine(n,"p","A",Today.AddHours(n),File(n).Event){RecordEnd=n,RecordStart=n-1})],7);
        Assert.Equal(new[]{"A/7","A/6","A/5"},Keys(reader));var saved=reader.AfterAnchor(0).Single();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),3);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        Assert.Equal(new[]{"A/7","A/6","A/5"},Keys(restored));
    }
    /// <summary>Restoring at the top visible row shows that row again, as after Back from a run detail.</summary>
    [Fact] public async Task T13_Restore_at_the_top_row_keeps_that_row_on_screen(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);
        var saved=reader.AfterAnchor(0).Single();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        Assert.Equal(new[]{"A/1"},Keys(restored));
    }
    /// <summary>Restoring after a burst larger than the page reopens without skipping rows.</summary>
    [Fact] public async Task T13_Restore_after_a_live_burst_larger_than_the_page_reopens_without_skipping(){
        // More first, so the history cursor saved behind the live rows (A/3) lies below the newest history rows (A/5, A/4).
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);await reader.Page(true,default);
        w.Logs["A"].AddRange([File(6),File(7),File(8),File(9)]);reader.Append("p","A",[..new[]{6,7,8,9}.Select(n=>new RunLine(n,"p","A",Today.AddHours(n),File(n).Event){RecordEnd=n,RecordStart=n-1})],9);
        Assert.Equal(new[]{"A/9","A/8"},Keys(reader));var saved=reader.AfterAnchor(0).SingleOrDefault();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        var keys=Keys(restored).ToList();while(restored.OlderAvailable){await restored.Page(true,default);keys.AddRange(Keys(restored));}
        Assert.Equal(Enumerable.Range(1,9).Reverse().Select(n=>"A/"+n),keys);
    }
    /// <summary>Restoring after a burst larger than the page resumes at the anchor without replaying rows.</summary>
    [Theory] [InlineData(0,7)] [InlineData(1,6)]
    public async Task T13_Restore_after_a_live_burst_larger_than_the_page_resumes_at_the_anchor_without_replay(int anchor,int first){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);
        w.Logs["A"].AddRange([File(4),File(5),File(6),File(7)]);reader.Append("p","A",[..new[]{4,5,6,7}.Select(n=>new RunLine(n,"p","A",Today.AddHours(n),File(n).Event){RecordEnd=n,RecordStart=n-1})],7);
        Assert.Equal(new[]{"A/7","A/6"},Keys(reader));var saved=reader.AfterAnchor(anchor).Single();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        var keys=Keys(restored).ToList();while(restored.OlderAvailable){await restored.Page(true,default);keys.AddRange(Keys(restored));}
        Assert.Equal(Enumerable.Range(1,first).Reverse().Select(n=>"A/"+n),keys);
    }
    /// <summary>Recreating the view keeps the first visible row, and an unreadable source does not reset the others.</summary>
    [Fact] public async Task T13_Recreation_keeps_the_first_visible_row_and_an_unreadable_source_does_not_reset_the_others(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4)];w.Logs["B"]=[File(0)];var reader=w.Reader(Query(),2);
        reader.Select("p","A","one",true);reader.Select("q","B","two",false);await reader.Page(false,default);await reader.Page(true,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(reader));var saved=reader.AfterAnchor(0);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];reopened.Logs["B"]=w.Logs["B"];reopened.Denied="B";var restored=reopened.Reader(Query(),2);
        await restored.Discover([Pair("p"),Pair("q")],null,Listed(_=>true),saved,default);await restored.Page(false,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(restored));Assert.Equal(ApiResult.Unreadable,restored.Fault);
    }
    private static PairInfo Pair(string id)=>new(new(id,id,"C:/Pair","/Pair","dropbox","acct",new([],[]),null,null),false,"Idle",0,null,HistoryReadable:true);
    // Pair p holds log A and pair q holds log B; a listing that is not up fails as unreadable.
    private static Func<RunList,CancellationToken,Task<ApiResult>> Listed(Func<string,bool> up)=>(q,_)=>Task.FromResult(!up(q.Pair)?new ApiResult(ApiResult.Unreadable):
        new ApiResult(ApiResult.Ok,new global::SyncShark.Cli.Shared.Api.Page<RunInfo>([new(q.Pair=="p"?"A":"B",Today,true)],null)));
    /// <summary>A followed running detail ends at its own terminal marker.</summary>
    [Fact] public async Task C6_1_A_followed_running_detail_ends_at_its_own_terminal_marker(){
        var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);var log=new List<LogLineInfo>{File(0,"before"),Marker(run,0,true),File(1,"inside")};
        var r=new ActivityReader(Query() with {Span=run},8,"PC","bin",(q,_)=>{var end=q.End??log.Count;var from=q.Older==null?q.After:0;var to=q.Older?.Before??end;
            var items=Enumerable.Range((int)from,(int)(to-from)).Select(i=>log[i] with {RecordEnd=i+1,RecordStart=i});
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([..q.Older==null?items:items.Reverse()],end,null,End:end,Older:new(null))));});
        r.Select("p","A","one",true);await r.Page(false,default);Assert.Equal(new[]{"A/3"},Keys(r));
        log.AddRange([File(2,"inside too"),Marker(run with {Outcome=RunHistory.Completed},3),File(4,"next run")]);var watched=0;
        await r.Follow("p","A",1,(_,_)=>++watched==1?Task.FromResult(new Wake(1,log.Count,true)):throw new InvalidOperationException("watched past the terminal marker"),()=>{},default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(r));Assert.True(r.Closed("p","A"));
    }
    /// <summary>A followed log whose writer is temporarily unavailable keeps being watched with no position and resumes from its read cursor when the writer returns.</summary>
    [Fact] public async Task Follow_keeps_watching_a_log_whose_writer_is_temporarily_unavailable(){
        var log=new List<LogLineInfo>{File(1)};var watches=new List<Watch>();
        var r=new ActivityReader(Query(),8,"PC","bin",(q,_)=>{var end=q.End??log.Count;var from=q.Older==null?q.After:0;var to=q.Older?.Before??end;
            var items=Enumerable.Range((int)from,(int)(to-from)).Select(i=>log[i] with {RecordEnd=i+1,RecordStart=i});
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([..q.Older==null?items:items.Reverse()],end,null,End:end,Older:new(null))));});
        r.Select("p","A","one",true);await r.Page(false,default);Assert.Equal(new[]{"A/1"},Keys(r));
        // The first watch loses the writer; on the next the writer is back with one appended line and the log then ends.
        await r.Follow("p","A",1,(w,_)=>{watches.Add(w);if(watches.Count==1)return Task.FromResult(new Wake(w.Generation+1,null,false));
            log.Add(File(2));return Task.FromResult(new Wake(w.Generation+1,log.Count,true){Closed=true});},()=>{},default);
        Assert.Null(r.Fault);Assert.Equal(new[]{"A/2","A/1"},Keys(r));
        Assert.Equal(new long?[]{1,null},watches.Select(w=>w.Position));Assert.Equal(new long[]{1,2},watches.Select(w=>w.Generation));
    }
    /// <summary>A running detail that ended before capture shows only its own rows.</summary>
    [Fact] public async Task C6_1_A_running_detail_that_ended_before_capture_shows_only_its_own_rows(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);
        w.Logs["A"]=[File(0,"before"),Marker(run,0,true),File(1,"inside"),Marker(run with {Outcome=RunHistory.Completed},2),File(3,"next run")];
        var r=w.Reader(Query() with {Span=run},8);r.Select("p","A","one",true);await r.Page(false,default);
        Assert.Equal(new[]{"A/3"},Keys(r));Assert.True(r.Closed("p","A"));
    }
    /// <summary>A rename relabels the shown pending and unread rows of every log in the pair.</summary>
    [Fact] public async Task C6_2_A_rename_relabels_shown_pending_and_unread_rows_of_every_log_of_the_pair(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3)];w.Logs["B"]=[File(0)];var r=w.Reader(Query(),1);
        r.Select("p","A","one",true);r.Select("p","B","one",false);await r.Page(false,default);Assert.Equal("one",r.Rows.Single().PairName);
        r.Select("p","A","renamed",true);var names=r.Rows.Select(x=>x.PairName).ToList();while(r.OlderAvailable){await r.Page(true,default);names.AddRange(r.Rows.Select(x=>x.PairName));}
        Assert.Equal(Enumerable.Repeat("renamed",4),names);
    }
    /// <summary>A listing retry lists only the failed pair and keeps the shown rows.</summary>
    [Fact] public async Task C_A_listing_retry_lists_only_the_failed_pair_and_keeps_the_shown_rows(){
        await using var w=new Wire(2);w.Logs["A"]=[File(1),File(2)];w.Logs["B"]=[File(3)];var r=w.Reader(Query(),4);var listings=new List<string>();var down=true;
        var list=Listed(pair=>{listings.Add(pair);return pair!="q" || !down;});
        await r.Discover([Pair("p"),Pair("q")],null,list,null,default);await r.Page(false,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(r));Assert.Equal(new[]{"q"},r.FailedListings);var reads=w.Reads.Count;
        down=false;await r.Discover([..new[]{Pair("p"),Pair("q")}.Where(p=>r.FailedListings.Contains(p.Definition.Id))],null,list,null,default);await r.Page(false,default);
        Assert.False(r.ListingFailed);Assert.Null(r.Fault);Assert.Equal(new[]{"p","q","q"},listings);
        Assert.Equal(new[]{"B/1","A/2","A/1"},Keys(r));Assert.All(w.Reads.Skip(reads),q=>Assert.Equal("B",q.Log));
    }
    /// <summary>A live burst exceeding capacity still delivers every row once.</summary>
    [Fact] public async Task T10_Live_burst_exceeding_capacity_still_delivers_every_row_once(){
        await using var w=new Wire(2);w.Logs["A"]=[File(2),File(1),File(0)];var r=w.Reader(Query(),2);r.Select("p","A","one",true);await r.Page(false,default);
        for(int n=4;n<=13;n++){w.Logs["A"].Add(File(0));r.Append("p","A",[new RunLine(n,"p","A",Today,File(0).Event){RecordEnd=n,RecordStart=n-1}],n);}
        var keys=Keys(r).ToList();while(r.OlderAvailable && keys.Count<20){await r.Page(true,default);keys.AddRange(Keys(r));}
        Assert.Equal(Enumerable.Range(1,13).Reverse().Select(n=>"A/"+n),keys);
    }

    /// <summary>A new current log competes with a full page without rereading old sources.</summary>
    [Fact] public async Task T1_New_current_log_competes_with_a_full_page_without_rereading_old_sources(){
        await using var w=new Wire(1);w.Logs["A"]=[File(8),File(9)];w.Logs["B"]=[File(11),File(12)];
        var r=w.Reader(Query(),2);r.Select("p","A","one",true);await r.Page(false,default);var reads=w.Reads.Count;
        r.Select("p","A","one",false);r.Select("p","B","one",true);await r.Page(false,default);
        Assert.Equal(new[]{"B/2","B/1"},Keys(r));Assert.All(w.Reads.Skip(reads),q=>Assert.Equal("B",q.Log));await r.Page(true,default);Assert.Equal(new[]{"A/2","A/1"},Keys(r));
    }
    /// <summary>A follower whose writer went unavailable closes at the proved final boundary from its consumed cursor, delivering the lines written meanwhile; a boundary behind that cursor, or a retired log without a proof, is a fault.</summary>
    [Fact] public async Task Follow_closes_after_an_unavailable_writer_from_the_consumed_cursor(){
        async Task<ActivityReader> Follow(long final,Wake? retired=null){
            await using var w=new Wire(2);w.Logs["A"]=[File(1),File(2)];var r=w.Reader(Query(),8);r.Select("p","A","one",true);await r.Page(false,default);
            var asked=new List<long?>();
            Task<Wake> Watch(Watch q,CancellationToken _){
                asked.Add(q.Position);
                if(asked.Count==1){w.Logs["A"].Add(File(3));return Task.FromResult(new Wake(1,null,false));} // the writer's last line lands while it is unavailable
                return Task.FromResult(retired??new Wake(2,final,true){Closed=true});
            }
            await r.Follow("p","A",0,Watch,()=>{},default);
            Assert.Equal(new long?[]{2,null},asked);return r;
        }
        var closed=await Follow(3);Assert.True(closed.Closed("p","A"));Assert.Null(closed.Fault);Assert.Contains("A/3",Keys(closed));
        var behind=await Follow(1);Assert.False(behind.Closed("p","A"));Assert.Equal(ApiResult.Faults.Malformed,behind.Fault);
        // A retired log without a proved close ends the follower on the host's read fault instead of watching forever.
        var unproved=await Follow(0,new Wake(2,null,true){Fault=ApiResult.Faults.Missing});Assert.False(unproved.Closed("p","A"));Assert.Equal(ApiResult.Faults.Missing,unproved.Fault);
    }

}
