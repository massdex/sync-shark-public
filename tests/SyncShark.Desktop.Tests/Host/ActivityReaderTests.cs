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
    private sealed class Wire(int raw=2):IAsyncDisposable {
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
                    int from=(int)Math.Max(0,before-raw);
                    var rows=Enumerable.Range(from,(int)before-from).Reverse().Select(i=>log[i] with {RecordEnd=i+1,RecordStart=i}).ToArray();
                    reply=new(ApiResult.Ok,new LinePage(rows,end,null,End:end,Older:new(from==0?null:from)));
                }
                await PipeFrame.WriteAsync(server!,ApiWire.ResultFrame(reply),stop.Token);
            }
            var serving=Serve();var r=await LiveHost.ReadLines(client,"instance",q,ct,_=>throw new InvalidOperationException());try{await serving;}catch(System.IO.IOException) when(ct.IsCancellationRequested){}ct.ThrowIfCancellationRequested();return r;
        }
        public async ValueTask DisposeAsync(){if(client!=null)await client.DisposeAsync();if(server!=null)await server.DisposeAsync();stop.Dispose();}
    }
    private static string[] Keys(ActivityReader r)=>r.Rows.Select(x=>$"{x.Line.Log}/{x.Line.RecordEnd}").ToArray();
    [Fact] public async Task T1_Rotation_preserves_inflight_range_and_other_source(){
        await using var w=new Wire(1);w.Logs["A"]=[..Enumerable.Repeat(File(2),6)];w.Logs["Z"]=[File(1)];w.Logs["B"]=[];
        var r=w.Reader(Query(),1);r.Select("p","A","one",true);r.Select("q","Z","two",true);await r.Page(false,default);await r.Page(true,default);
        var entered=new TaskCompletionSource();var release=new TaskCompletionSource();w.Before=q=>{if(q.Log=="A"){entered.TrySetResult();return release.Task;}return Task.CompletedTask;};
        var more=r.Page(true,default);await entered.Task;r.Select("p","A","one",false);r.Select("p","B","one",true);release.SetResult();await more;
        Assert.Equal(new[]{"A/4"},Keys(r));Assert.Equal(new long?[]{null,5,4,3},w.Reads.Where(x=>x.Log=="A").Select(x=>x.Older!.Before));Assert.Single(w.Reads,x=>x.Log=="Z");
    }
    [Fact] public async Task T2_Period_is_not_a_seek_proof_and_detail_is_physical(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today.AddMinutes(2),RunHistory.Running);
        w.Logs["A"]=[File(0,"before"),Marker(run,0),File(-1,"inside"),Marker(run with {Outcome=RunHistory.Completed},0),File(0,"after")];w.Logs["B"]=[File(1)];
        var r=w.Reader(Query() with {Since=Today},8);r.Select("p","A","one",false);r.Select("q","B","two",false);await r.Page(false,default);
        Assert.Equal(new[]{"B/1","A/5","A/4","A/1"},Keys(r));Assert.Equal(Today.AddDays(-1),r.PreviousDay);
        var detail=w.Reader(Query() with {Span=run,SpanEnd=4},8);detail.Select("p","A","one",false);await detail.Page(false,default);Assert.Equal(new[]{"A/3"},Keys(detail));
    }
    [Fact] public async Task T2_Previous_day_is_offered_before_the_prefix_is_exhausted(){
        LogLineInfo At(int minutes)=>new(Today.AddMinutes(minutes),new(RunEventKind.Effect,"Upload","same","","Remote"));
        await using var w=new Wire(4);w.Logs["A"]=[..Enumerable.Repeat(File(-30),20),At(1),At(-1),At(2)];w.Logs["B"]=[File(1)];
        var r=w.Reader(Query() with {Since=Today},8);r.Select("p","A","one",false);r.Select("q","B","two",false);
        bool offered=false;var offeredAtRead=new List<bool>();w.Before=q=>{if(q.Log=="A")offeredAtRead.Add(offered);return Task.CompletedTask;};
        await r.Page(false,default,()=>offered|=r.PreviousDay==Today.AddDays(-1));
        Assert.Equal(new[]{"B/1","A/23","A/21"},Keys(r));Assert.False(r.OlderAvailable);Assert.True(offeredAtRead.Last(),"Yesterday was not offered before the read that reaches byte zero");
        var yesterday=w.Reader(Query() with {Since=Today.AddDays(-1),Until=Today},8);yesterday.Select("p","A","one",false);await yesterday.Page(false,default);Assert.Equal(new[]{"A/22"},Keys(yesterday));
    }
    [Fact] public async Task T3_Deep_start_stays_replaced_after_another_repair(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);w.Logs["A"]=[Marker(run,0,true),File(1),File(2),File(3)];
        var r=w.Reader(Query(),1);r.Select("p","A","one",true);await r.Page(false,default);
        RunLine Line(int id,RunHistory value)=>new(id,"p","A",Today,RunEvent.Parse(value.Line())){RecordEnd=id,RecordStart=id-1};
        r.Append("p","A",[Line(5,run with{Outcome=RunHistory.Completed}),Line(6,run with{Start=Today.AddHours(1)})],6);
        Assert.Equal(new[]{"A/6"},Keys(r));Assert.Equal(RunHistory.Running,r.Rows[0].Run!.Outcome);
        var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}Assert.DoesNotContain("A/1",keys);Assert.Contains("A/5",keys);
    }
    [Fact] public async Task T4_Nonmatching_end_does_not_steal_real_hits(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);
        w.Logs["A"]=[File(1,"Running one"),File(2,"Running two"),Marker(run,3,true)];var r=w.Reader(Query("Running"),2);r.Select("p","A","one",true);await r.Page(false,default);
        r.Append("p","A",[new RunLine(4,"p","A",Today,RunEvent.Parse((run with{Outcome=RunHistory.Completed}).Line())){RecordEnd=4,RecordStart=3}],4);await r.Page(false,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(r));Assert.False(r.OlderAvailable);
    }
    [Fact] public async Task T5_T10_Merge_compares_only_heads_and_never_loses_equal_text(){
        await using var w=new Wire(1);w.Logs["A"]=[File(12),File(10),File(11)];w.Logs["B"]=[File(10),File(11)];
        var r=w.Reader(Query(),2);r.Select("a","A","one",true);r.Select("b","B","two",false);await r.Page(false,default);
        var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}Assert.Equal(new[]{"A/3","B/2","A/2","A/1","B/1"},keys);
    }
    [Fact] public async Task T6_Append_does_not_require_older_or_precede_a_later_other_head(){
        await using var w=new Wire(1);w.Logs["A"]=[File(0),File(1)];w.Logs["B"]=[File(3)];var r=w.Reader(Query(),2);r.Select("p","A","one",true);r.Select("q","B","two",false);await r.Page(false,default);Assert.True(r.OlderAvailable);
        var pos=r.Positions.Single(p=>p.Log=="A");r.Append("p","A",[new RunLine(3,"p","A",Today.AddHours(2),File(2).Event){RecordEnd=3,RecordStart=2}],3);
        Assert.Equal(new[]{"B/1","A/3"},Keys(r));Assert.Equal(pos.End,r.Positions.Single(p=>p.Log=="A").End);
    }
    [Fact] public async Task T7_Fault_survives_other_sources_and_failed_retry(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1)];w.Logs["B"]=[File(1),File(2)];w.Denied="A";var r=w.Reader(Query(),1);r.Select("a","A","one",false);r.Select("b","B","two",false);
        await r.Page(false,default);await r.Page(true,default);Assert.Equal(ApiResult.Unreadable,r.Fault);r.Retry();await r.Page(false,default);Assert.Equal(ApiResult.Unreadable,r.Fault);
        w.Denied=null;r.Retry();await r.Page(false,default);Assert.Null(r.Fault);Assert.True(r.OlderAvailable);
    }
    [Fact] public async Task T9_T11_Search_crosses_empty_pages_once_and_resumes_settled_matches(){
        await using var w=new Wire(2);w.Logs["A"]=[..Enumerable.Range(0,30).Select(i=>i%3==0?File(-1,"needle"):File(1))];var r=w.Reader(Query("needle"),2);r.Select("a","A","one",false);
        await r.Page(false,default);var keys=Keys(r).ToList();while(r.OlderAvailable){await r.Page(true,default);keys.AddRange(Keys(r));}
        Assert.Equal(new[]{"A/28","A/25","A/22","A/19","A/16","A/13","A/10","A/7","A/4","A/1"},keys);Assert.Equal(15,w.Reads.Count);Assert.Equal(15,w.Reads.DistinctBy(x=>x.Older!.Before).Count());
    }
    [Fact] public async Task T13_Resume_uses_the_delivered_anchor_not_an_inflight_older(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);
        var saved=reader.AfterAnchor(1).Single();var committed=reader.Saved.Single();var entered=new TaskCompletionSource();var release=new TaskCompletionSource();
        w.Before=_=>{entered.SetResult();return release.Task;};using var stop=new CancellationTokenSource();var older=reader.Page(true,stop.Token);await entered.Task;
        Assert.Equal(committed.Before,reader.Saved.Single().Before);stop.Cancel();release.SetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>older);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);Assert.Equal(new[]{"A/3","A/2"},Keys(restored));
    }
    [Fact] public async Task T13_Resume_from_a_live_anchor_keeps_the_history_rows_on_screen(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),3);reader.Select("p","A","one",true);await reader.Page(false,default);
        w.Logs["A"].AddRange([File(6),File(7)]);reader.Append("p","A",[..new[]{6,7}.Select(n=>new RunLine(n,"p","A",Today.AddHours(n),File(n).Event){RecordEnd=n,RecordStart=n-1})],7);
        Assert.Equal(new[]{"A/7","A/6","A/5"},Keys(reader));var saved=reader.AfterAnchor(0).Single();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),3);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        Assert.Equal(new[]{"A/6","A/5","A/4"},Keys(restored));
    }
    [Theory] [InlineData(-1,7)] [InlineData(0,6)]
    public async Task T13_Restore_after_a_live_burst_larger_than_the_page_resumes_at_the_anchor_without_replay(int anchor,int first){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);await reader.Page(false,default);
        w.Logs["A"].AddRange([File(4),File(5),File(6),File(7)]);reader.Append("p","A",[..new[]{4,5,6,7}.Select(n=>new RunLine(n,"p","A",Today.AddHours(n),File(n).Event){RecordEnd=n,RecordStart=n-1})],7);
        Assert.Equal(new[]{"A/7","A/6"},Keys(reader));var saved=reader.AfterAnchor(anchor).Single();
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);restored.Select("p","A","one",false,saved);await restored.Page(false,default);
        var keys=Keys(restored).ToList();while(restored.OlderAvailable){await restored.Page(true,default);keys.AddRange(Keys(restored));}
        Assert.Equal(Enumerable.Range(1,first).Reverse().Select(n=>"A/"+n),keys);
    }
    [Fact] public async Task T13_Recreation_keeps_the_first_visible_row_and_an_unreadable_source_does_not_reset_the_others(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4)];w.Logs["B"]=[File(0)];var reader=w.Reader(Query(),2);
        reader.Select("p","A","one",true);reader.Select("q","B","two",false);await reader.Page(false,default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(reader));var saved=reader.AfterAnchor(-1);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];reopened.Logs["B"]=w.Logs["B"];reopened.Denied="B";var restored=reopened.Reader(Query(),2);
        await restored.Discover([Pair("p"),Pair("q")],null,Listed(_=>true),saved,default);await restored.Page(false,default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(restored));Assert.Equal(ApiResult.Unreadable,restored.Fault);
        // A reset would reopen A from its newest byte; the restore reads A only from its saved position down.
        Assert.All(reopened.Reads.Where(q=>q.Log=="A"),q=>Assert.NotNull(q.Older!.Before));
    }
    [Fact] public async Task T13_Recreation_past_page_one_opens_newest_from_top(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);
        await reader.Page(false,default);await reader.Page(true,default);Assert.Equal(new[]{"A/3","A/2"},Keys(reader));
        var saved=reader.AfterAnchor(0);Assert.Empty(saved);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);
        await restored.Discover([Pair("p")],null,Listed(_=>true),saved,default);await restored.Page(false,default);
        Assert.Equal(new[]{"A/5","A/4"},Keys(restored));
    }
    [Fact] public async Task T13_Recreation_before_the_first_page_settles_keeps_the_incoming_continuation(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3),File(4),File(5)];var reader=w.Reader(Query(),2);reader.Select("p","A","one",true);
        await reader.Page(false,default);var saved=reader.AfterAnchor(0);
        await using var reopened=new Wire(1);reopened.Logs["A"]=w.Logs["A"];var restored=reopened.Reader(Query(),2);
        await restored.Discover([Pair("p")],null,Listed(_=>true),saved,default);
        Assert.Equal(saved.Select(p=>(p.Log,p.End,p.Before,p.Forward)),restored.AfterAnchor(-1).Select(p=>(p.Log,p.End,p.Before,p.Forward)));
    }
    private static PairInfo Pair(string id)=>new(new(id,id,"C:/Pair","/Pair","dropbox","acct",new([],[]),null,null),false,"Idle",0,null,HistoryReadable:true);
    // Pair p holds log A and pair q holds log B; a listing that is not up fails as unreadable.
    private static Func<RunList,CancellationToken,Task<ApiResult>> Listed(Func<string,bool> up)=>(q,_)=>Task.FromResult(!up(q.Pair)?new ApiResult(ApiResult.Unreadable):
        new ApiResult(ApiResult.Ok,new global::SyncShark.Cli.Shared.Api.Page<RunInfo>([new(q.Pair=="p"?"A":"B",Today,true)],null)));
    // One synthetic byte per record. A backward read returns everything below Before; a forward read returns at most step records, and any read from faultFrom on is unreadable.
    private static Func<RunLines,CancellationToken,Task<ApiResult>> Served(List<LogLineInfo> log,int step=int.MaxValue,long faultFrom=long.MaxValue)=>(q,_)=>{
        if(q.Older==null && q.After>=faultFrom)return Task.FromResult(new ApiResult(ApiResult.Unreadable));
        var end=q.End??log.Count;var from=q.Older==null?q.After:0;var to=q.Older?.Before??(q.Older==null?Math.Min(end,q.After+step):end);
        var items=Enumerable.Range((int)from,(int)(to-from)).Select(i=>log[i] with {RecordEnd=i+1,RecordStart=i});
        return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([..q.Older==null?items:items.Reverse()],q.Older==null?to:end,null,End:end,Older:new(null))));};
    private static Func<Watch,CancellationToken,Task<Wake>> WakeOnce(long position){var watched=0;
        return (_,_)=>++watched==1?Task.FromResult(new Wake(1,position,true)):throw new InvalidOperationException("watched past the terminal marker");}
    [Fact] public async Task C6_1_A_followed_running_detail_ends_at_its_own_terminal_marker(){
        var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);var log=new List<LogLineInfo>{File(0,"before"),Marker(run,0,true),File(1,"inside")};
        var r=new ActivityReader(Query() with {Span=run},8,"PC","bin",Served(log));
        r.Select("p","A","one",true);await r.Page(false,default);Assert.Equal(new[]{"A/3"},Keys(r));
        log.AddRange([File(2,"inside too"),Marker(run with {Outcome=RunHistory.Completed},3),File(4,"next run")]);
        await r.Follow("p","A",1,WakeOnce(log.Count),()=>{},default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(r));Assert.True(r.Closed("p","A"));
    }
    [Fact] public async Task C6_1_A_followed_detail_reads_nothing_past_its_terminal_marker_so_a_later_fault_cannot_mark_it_partial(){
        var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);var log=new List<LogLineInfo>{File(0,"before"),Marker(run,0,true),File(1,"inside")};
        var r=new ActivityReader(Query() with {Span=run},8,"PC","bin",Served(log,step:1,faultFrom:5));
        r.Select("p","A","one",true);await r.Page(false,default);
        log.AddRange([File(2,"inside too"),Marker(run with {Outcome=RunHistory.Completed},3),File(4,"next run")]);
        await r.Follow("p","A",1,WakeOnce(log.Count),()=>{},default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(r));Assert.True(r.Closed("p","A"));Assert.Null(r.Fault);
    }
    [Fact] public async Task C6_1_A_detail_opened_from_a_stale_running_row_holds_only_its_own_run(){
        var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);var log=new List<LogLineInfo>{File(0,"before"),Marker(run,0,true),File(1,"inside")};
        var view=new ActivityReader(Query(),8,"PC","bin",Served(log));view.Select("p","A","one",true);await view.Page(false,default);
        var row=view.Rows.Single(x=>x.Run!=null);Assert.Equal(RunHistory.Running,row.Run!.Outcome);
        // The run ends and more than a page of later rows follows before the stale row is opened.
        log.AddRange([File(2,"inside too"),Marker(run with {Outcome=RunHistory.Completed},3),..Enumerable.Range(0,9).Select(_=>File(4,"next run"))]);
        var detail=new ActivityReader(Query() with {Span=row.Run,SpanEnd=view.SpanEnd(row.Line,row.Run!)},8,"PC","bin",Served(log));
        detail.Select("p","A","one",true);await detail.Page(false,default);Assert.Equal(new[]{"A/3"},Keys(detail));
        await detail.Follow("p","A",1,WakeOnce(log.Count),()=>{},default);
        Assert.Equal(new[]{"A/4","A/3"},Keys(detail));Assert.True(detail.Closed("p","A"));
    }
    [Fact] public async Task C6_1_A_running_detail_that_ended_before_capture_shows_only_its_own_rows(){
        await using var w=new Wire(1);var run=new RunHistory(RunHistory.Repair,"trigger",Today,RunHistory.Running);
        w.Logs["A"]=[File(0,"before"),Marker(run,0,true),File(1,"inside"),Marker(run with {Outcome=RunHistory.Completed},2),File(3,"next run")];
        var r=w.Reader(Query() with {Span=run},8);r.Select("p","A","one",true);await r.Page(false,default);
        Assert.Equal(new[]{"A/3"},Keys(r));Assert.True(r.Closed("p","A"));
    }
    [Fact] public async Task C6_2_A_rename_relabels_shown_pending_and_unread_rows_of_every_log_of_the_pair(){
        await using var w=new Wire(1);w.Logs["A"]=[File(1),File(2),File(3)];w.Logs["B"]=[File(0)];var r=w.Reader(Query(),1);
        r.Select("p","A","one",true);r.Select("p","B","one",false);await r.Page(false,default);Assert.Equal("one",r.Rows.Single().PairName);
        r.Select("p","A","renamed",true);var names=r.Rows.Select(x=>x.PairName).ToList();while(r.OlderAvailable){await r.Page(true,default);names.AddRange(r.Rows.Select(x=>x.PairName));}
        Assert.Equal(Enumerable.Repeat("renamed",4),names);
    }
    [Fact] public async Task C_A_listing_retry_lists_only_the_failed_pair_and_keeps_the_shown_rows(){
        await using var w=new Wire(2);w.Logs["A"]=[File(1),File(2)];w.Logs["B"]=[File(3)];var r=w.Reader(Query(),4);var listings=new List<string>();var down=true;
        var list=Listed(pair=>{listings.Add(pair);return pair!="q" || !down;});
        await r.Discover([Pair("p"),Pair("q")],null,list,null,default);await r.Page(false,default);
        Assert.Equal(new[]{"A/2","A/1"},Keys(r));Assert.Equal(new[]{"q"},r.FailedListings);var reads=w.Reads.Count;
        down=false;await r.Discover([..new[]{Pair("p"),Pair("q")}.Where(p=>r.FailedListings.Contains(p.Definition.Id))],null,list,null,default);await r.Page(false,default);
        Assert.False(r.ListingFailed);Assert.Null(r.Fault);Assert.Equal(new[]{"p","q","q"},listings);
        Assert.Equal(new[]{"B/1","A/2","A/1"},Keys(r));Assert.All(w.Reads.Skip(reads),q=>Assert.Equal("B",q.Log));
    }
    [Fact] public async Task T10_Live_burst_exceeding_capacity_still_delivers_every_row_once(){
        await using var w=new Wire(2);w.Logs["A"]=[File(2),File(1),File(0)];var r=w.Reader(Query(),2);r.Select("p","A","one",true);await r.Page(false,default);
        for(int n=4;n<=13;n++){w.Logs["A"].Add(File(0));r.Append("p","A",[new RunLine(n,"p","A",Today,File(0).Event){RecordEnd=n,RecordStart=n-1}],n);}
        var keys=Keys(r).ToList();while(r.OlderAvailable && keys.Count<20){await r.Page(true,default);keys.AddRange(Keys(r));}
        Assert.Equal(Enumerable.Range(1,13).Reverse().Select(n=>"A/"+n),keys);
    }

    [Fact] public async Task T1_New_current_log_competes_with_a_full_page_without_rereading_old_sources(){
        await using var w=new Wire(1);w.Logs["A"]=[File(8),File(9)];w.Logs["B"]=[File(11),File(12)];
        var r=w.Reader(Query(),2);r.Select("p","A","one",true);await r.Page(false,default);var reads=w.Reads.Count;
        r.Select("p","A","one",false);r.Select("p","B","one",true);await r.Page(false,default);
        Assert.Equal(new[]{"B/2","B/1"},Keys(r));Assert.All(w.Reads.Skip(reads),q=>Assert.Equal("B",q.Log));await r.Page(true,default);Assert.Equal(new[]{"A/2","A/1"},Keys(r));
    }

}
