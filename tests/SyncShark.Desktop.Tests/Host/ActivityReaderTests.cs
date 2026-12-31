using System.IO.Pipes;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using SyncShark.Cli.Shared;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Host;

/// <summary>Independent append-order fixtures served over the Desktop connection; one synthetic byte per record.</summary>
public sealed class ActivityReaderTests
{
    private static readonly DateTime Today=DateTime.Today;
    private static ActivityQuery Query(string search="")=>new(Today.AddDays(-6),Today.AddDays(1),ActivityFilter.AllActivity,search,new HashSet<string>(),new HashSet<FileGroup>());
    private static LogLineInfo File(int hour,string text="same")=>new(Today.AddHours(hour),new(RunEventKind.Effect,"Upload",text,"","Remote"));
    private static LogLineInfo Marker(RunHistory run,int hour,bool open=false)=>new(Today.AddHours(hour),RunEvent.Parse(run.Line()),Open:open);
    /// <summary>Progress seeks by start ordinal, samples only visible bytes and never borrows physical keys.</summary>
    [Theory,InlineData(0),InlineData(3),InlineData(4),InlineData(5),InlineData(97),InlineData(100),InlineData(101),InlineData(500)]
    public void Executing_prefix_is_bounded_and_reversible(int count) {
        var prior=PairActivitySlot.Current.Value;
        int wakes=0;
        var slot=PairActivitySlot.Current.Value=new(()=>wakes++);
        try {
            StartUploads(count);
            var q=new ActivityRequest(ActivityRead.Progress,Query(),Take:100,First:1,Count:2);
            ApiResult Read(ActivityRequest request)=>ActivityLiveRows.ReadProgress(request,[(Pair("p").Definition,"A",slot.Files)],100,"PC","bin",default);
            ActivityPage Page(ActivityRequest request)=>Assert.IsType<ActivityPage>(Read(request).Value);
            var page=Page(q);
            Assert.Equal(Math.Min(count,100),page.Rows.Length);
            Assert.Equal(count>100,page.OlderAvailable);
            Assert.All(page.Rows,(r,i)=>{
                Assert.True(r.Line.IsWorking);
                Assert.Equal(i is 1 or 2,r.Line.BytesDone.HasValue);
                Assert.Equal($"item-{count-1-i}.txt",r.Line.Event.Path);
            });
            var row=new HistoryRow(new(1,"p","A",Today,File(1).Event),null,"p");
            var home=ActivityReader.Display(page.Rows,[row],4,page.OlderAvailable);
            Assert.Equal(Math.Min(count+1,4),home.Length);
            Assert.Equal(count<4,home.Contains(row));
            Assert.Equal(0,wakes);
            Assert.Equal(ApiResult.Invalid,Read(q with {First=int.MaxValue,Count=int.MaxValue}).Status);
            Assert.Equal(ApiResult.Invalid,Read(q with {Positions=[]}).Status);
            Assert.Equal(ApiResult.Invalid,Read(q with {Move=1}).Status);
            Assert.Empty(Page(q with {Query=Query("no-such-file")}).Rows);
            if(count<=100)return;
            var down=Page(q with {Before=page.Rows[89].Line.Sequence,Move=90});
            Assert.Equal(page.Rows.Skip(90).Select(r=>r.Line.DisplayKey),down.Rows.Take(10).Select(r=>r.Line.DisplayKey));
            Assert.Equal(page.Rows,Page(down.Next with {Move=-90}).Rows);
            slot.Files.Single(f=>f.Sequence==down.Next.Before).Dispose();
            using var arrival=new PairActivitySlot.WorkingFile();
            arrival.Start(Op.Download,"new");
            Assert.Equal(down.Rows,Page(down.Next).Rows);
            Assert.Equal("new",Page(down.Next with {Move=-100}).Rows[0].Line.Event.Path);
        } finally {PairActivitySlot.Current.Value=prior;}
    }
    private static void StartUploads(int count) {
        for(int i=0;i<count;i++) {
            var file=new PairActivitySlot.WorkingFile();
            file.Start(Op.Upload,$"item-{i}.txt",total:10);
            file.Update(i%10);
        }
    }
    /// <summary>Escape-heavy paths split the page without jumping across the upward seam.</summary>
    [Fact]
    public void Working_frames_pack_from_the_nearest_displaced_file() {
        var previous=PairActivitySlot.Current.Value;
        var slot=PairActivitySlot.Current.Value=new();
        try {
            var path=new string('界',PipeFrame.MaximumPayload/8);
            for(int i=0;i<3;i++) new PairActivitySlot.WorkingFile().Start(Op.DeleteLocal,path+i);
            var q=new ActivityRequest(ActivityRead.Progress,Query(),Take:3,First:0,Count:1);
            ActivityPage Read(ActivityRequest r)=>Assert.IsType<ActivityPage>(ActivityLiveRows.ReadProgress(r,[(Pair("p").Definition,"A",slot.Files)],3,"PC","bin",default).Value);
            var first=Read(q);
            Assert.True(first.OlderAvailable);
            var second=Read(q with {Before=Assert.Single(first.Rows).Line.Sequence,Move=1});
            var last=Read(q with {Before=Assert.Single(second.Rows).Line.Sequence,Move=1});
            Assert.Equal(second.Rows,Read(last.Next with {Move=-2}).Rows);
            Assert.Equal(first.Rows,Read(second.Next with {Move=-1}).Rows);
        } finally {PairActivitySlot.Current.Value=previous;}
    }
    /// <summary>A pending exchange cannot repaint a retired log, an idle pair or a hidden screen.</summary>
    [Fact]
    public async Task Progress_uses_one_visible_lifetime() {
        var pair=Pair("p") with {Running=true,CurrentLog="A",Activity=new(PairActivityKind.Upload)};
        var pending=new TaskCompletionSource<ApiResult>();
        using var owner=new CancellationTokenSource();
        ActivityRequest q=new(ActivityRead.Open,Query());
        HistoryRow[] display=[];
        CancellationTokenSource? life=null;
        int calls=0,failures=0,paints=0;
        Task<bool> Start()=>ActivityProgress.FollowProgress(ref life,owner.Token,()=>(q,[pair],4,1,2,display,null,false),(_,request,ct)=>{
            Assert.Equal((ActivityRead.Progress,4,1,2),(request.Action,request.Take!.Value,request.First!.Value,request.Count!.Value));
            calls++;
            return pending.Task.WaitAsync(ct);
        },(_,_,_)=>paints++,()=>failures++);
        var read=Start();
        Assert.False(await Start());
        Assert.Equal(1,calls);
        pair=pair with {CurrentLog="B"};
        pending.SetResult(new(ApiResult.Unreadable));
        Assert.False(await read);
        pair=pair with {Activity=new(PairActivityKind.Idle)};
        Assert.False(await Start());
        Assert.Equal(1,calls);
        pair=pair with {Activity=new(PairActivityKind.Upload)};
        pending=new();
        read=Start();
        owner.Cancel();
        Assert.False(await read);
        Assert.Equal((2,0,0),(calls,paints,failures));
    }
    /// <summary>A sample that keeps failing is told and logged once, with its cause, until one succeeds.</summary>
    [Fact]
    public async Task A_failing_progress_read_is_logged_once() {
        using var log=new FailureLog();
        var pair=Pair("p") with {Running=true,CurrentLog="A",Activity=new(PairActivityKind.Upload)};
        using var owner=new CancellationTokenSource();
        ActivityRequest q=new(ActivityRead.Open,Query());
        HistoryRow[] display=[];
        CancellationTokenSource? life=null;
        int calls=0,failures=0;
        var third=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await ActivityProgress.FollowProgress(ref life,owner.Token,()=>(q,[pair],4,1,2,display,null,false),(_,_,_)=>{
            if(++calls==3) {owner.Cancel();third.SetResult();}
            throw new System.IO.IOException("pipe refused");
        },(_,_,_)=>{},()=>failures++);
        await third.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(1,failures);
        Assert.Contains("pipe refused",Assert.Single(log.Lines()));
    }
    private sealed class Wire(int limit=2):IAsyncDisposable {
        private readonly string name=Guid.NewGuid().ToString("N");
        private readonly CancellationTokenSource stop=new(TimeSpan.FromSeconds(30));
        private NamedPipeClientStream? client;private NamedPipeServerStream? server;
        internal readonly Dictionary<string,List<LogLineInfo>> Logs=[];
        internal readonly List<RunLines> Reads=[];
        internal Func<RunLines,Task>? Before;internal string? Denied;
        internal async Task<ActivityPage> Reader(ActivityRequest request, int size, CancellationToken ct = default,
            Func<object?,Task>? progress = null, Func<string,bool>? available = null, string name = "one", bool paused = false)
        {
            async IAsyncEnumerable<(string,RunInfo)> List(RunList query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
            {
                await Task.CompletedTask;
                token.ThrowIfCancellationRequested();
                if (available?.Invoke(query.Pair) == false) throw new System.IO.IOException();
                foreach (var id in Logs.Keys.Where(id => (id == "B" ? "q" : "p") == query.Pair))
                    yield return (id, new(id, Today, id == "A" && !paused));
            }
            var pairs = new[] { Pair("p"), Pair("q") }
                .Where(p => request.Pair == null || p.Definition.Id == request.Pair)
                .Select(p => p with {
                Definition = p.Definition with { Name = name }, CurrentLog = paused ? null : p.Definition.Id == "p" ? "A" : "B" }).ToArray();
            var result = await ActivityReader.ReadPage(request, pairs, List, Read,
                size, "PC", "bin", progress ?? (_ => Task.CompletedTask), ct);
            Assert.True(result.IsOk() || result.Status == ApiResult.Partial, result.Status);
            return Assert.IsType<ActivityPage>(result.Value);
        }
        private async Task<ApiResult> Read(RunLines q, CancellationToken ct, Func<DateTime,Task>? earlier) {
            if(client==null){server=new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);client=new(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);await Task.WhenAll(server.WaitForConnectionAsync(stop.Token),client.ConnectAsync(stop.Token));}
            async Task Serve(){var frame=await PipeFrame.ReadAsync(server!,stop.Token);var call=JsonSerializer.Deserialize<ApiCall>(frame.AsSpan(1),ApiWire.Json)!;
                var request=ApiWire.Input<RunLines>(call.Params);Reads.Add(request);if(Before!=null)await Before(request);
                ApiResult reply;
                if(Denied==q.Log)reply=new(ApiResult.Unreadable);else {
                    var log=Logs[request.Log];var end=request.End??log.Count;var before=request.Older?.Before??end;
                    if (request.Older == null) {
                        var items = Enumerable.Range((int)request.After, (int)(end - request.After))
                            .Select(i => log[i] with { RecordStart = i, RecordEnd = i + 1 }).ToArray();
                        reply = new(ApiResult.Ok, new LinePage(items, end, null));
                    } else {
                        int from = (int)before;
                        DateTimeOffset? previous = null;
                        var rows = new List<LogLineInfo>();
                        while (from > 0 && rows.Count < limit) {
                            var row = log[--from];
                            if (request.Scope?.Matches(row.Event.Path) == false) continue;
                            if (row.At < request.Since && (previous == null || row.At > previous)) {
                                previous = row.At;
                                if (earlier != null) await earlier(row.At.LocalDateTime.Date);
                            }
                            if (row.Event.Kind != RunEventKind.Stage && (row.At < request.Since || row.At >= request.Until)) continue;
                            rows.Add(row with { RecordEnd = from + 1, RecordStart = from });
                        }
                        reply = new(ApiResult.Ok, new LinePage(rows, end, null, previous, end, new(from == 0 ? null : from)));
                    }
                }
                await PipeFrame.WriteAsync(server!,ApiWire.ResultFrame(reply),stop.Token);
            }
            var serving=Serve();var r=await LogReader.ReadPages(client,"instance",q,ct,_=>throw new InvalidOperationException());try{await serving;}catch(System.IO.IOException) when(ct.IsCancellationRequested){}ct.ThrowIfCancellationRequested();return r;
        }
        public async ValueTask DisposeAsync(){if(client!=null)await client.DisposeAsync();if(server!=null)await server.DisposeAsync();stop.Dispose();}
    }
    private static string[] Keys(ActivityPage page) => page.Rows.Select(x => $"{x.Line.Log}/{x.Line.RecordEnd}").ToArray();
    private static PairInfo Pair(string id)=>new(new(id,id,"C:/Pair","/Pair","dropbox","acct",new([],[]),null,null),false,"Idle",0,null,HistoryReadable:true);

    /// <summary>A new current log joins the accepted page without discovery or consuming the in-flight range.</summary>
    [Fact]
    public async Task T1_Rotation_preserves_inflight_range_and_other_source()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [..Enumerable.Repeat(File(2),6)];
        w.Logs["Z"] = [File(1)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 1);
        page = await w.Reader(page.Next, 1);
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Before = q => {
            if (q.Log != "A") return Task.CompletedTask;
            entered.TrySetResult();
            return release.Task;
        };
        var more = w.Reader(page.Next, 1);
        await entered.Task;
        w.Logs["B"] = [File(4)];
        release.SetResult();
        page = await more;
        Assert.Equal(["A/4"], Keys(page));
        Assert.Equal(new long?[] { null, 5, 4, 3 }, w.Reads.Where(x => x.Log == "A" && x.Older != null).Select(x => x.Older!.Before));
        Assert.Single(w.Reads, x => x.Log == "Z");
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("q", "B", null) }, 1);
        Assert.Equal(["B/1"], Keys(page));
        Assert.Equal(["A/4"], Keys(await w.Reader(page.Next, 1)));
    }

    /// <summary>Period bounds never justify a seek; pinned detail uses physical boundaries.</summary>
    [Fact]
    public async Task T2_Period_is_not_a_seek_proof_and_detail_is_physical()
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today.AddMinutes(2), RunHistory.Running);
        w.Logs["A"] = [File(0,"before"),Marker(run,0),File(-1,"inside"),Marker(run with {Outcome=RunHistory.Completed},0),File(0,"after")];
        w.Logs["B"] = [File(1)];
        var page = await w.Reader(new(ActivityRead.Open, Query() with { Since = Today }), 8);
        Assert.Equal(["B/1","A/5","A/4","A/1"], Keys(page));
        Assert.Equal(Today.AddDays(-1), page.Next.PreviousDay);
        Assert.All(w.Reads, q => Assert.Equal(Today.ToUniversalTime(), q.Since));
        w.Reads.Clear();
        var detail = await w.Reader(new(ActivityRead.Open, Query() with { Span = run, SpanEnd = 4 }, Pair: "p", DetailLog: "A"), 8);
        Assert.Equal(["A/3"], Keys(detail));
        Assert.All(w.Reads, q => Assert.True(q.Since == null && q.Until == null && q.End == 4));
    }

    /// <summary>The previous day is offered even before the read reaches byte zero.</summary>
    [Fact]
    public async Task T2_Previous_day_is_offered_before_the_prefix_is_exhausted()
    {
        await using var w = new Wire(2);
        w.Logs["A"] = [..Enumerable.Repeat(File(-30),20), File(0), File(-1), File(0)];
        w.Logs["B"] = [File(1)];
        DateTime? offered = null;
        var observed = new List<DateTime?>();
        w.Before = q => { if (q.Log == "A") observed.Add(offered); return Task.CompletedTask; };
        var page = await w.Reader(new(ActivityRead.Open, Query() with { Since = Today }), 8,
            progress: day => { offered = Assert.IsType<DateTime>(day); return Task.CompletedTask; });
        Assert.Equal(["B/1","A/23","A/21"], Keys(page));
        Assert.False(page.OlderAvailable);
        Assert.Equal(Today.AddDays(-1), observed.Last());
        Assert.Equal(new long?[] { null, 20 }, w.Reads.Where(q => q.Log == "A").Select(q => q.Older!.Before));
        var yesterday = await w.Reader(new(ActivityRead.Open, Query() with { Since = Today.AddDays(-1), Until = Today }), 8);
        Assert.Equal(["A/22"], Keys(yesterday));
    }

    /// <summary>An out-of-period terminal settles its start in a retired log.</summary>
    [Fact]
    public async Task Rollback_across_midnight_does_not_invent_an_unexpected_run()
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["Z"] = [Marker(run, 0), Marker(run with { Outcome = RunHistory.Completed }, -1)];
        var page = await w.Reader(new(ActivityRead.Open, Query() with { Since = Today }), 1);
        Assert.Empty(page.Rows);
        Assert.Null(Assert.Single(page.Next.Positions!).Fault);
        Assert.Equal(Today.AddDays(-1), page.Next.PreviousDay);
        Assert.All(w.Reads, q => Assert.Equal(Today.ToUniversalTime(), q.Since));
    }

    /// <summary>The scoped calendar includes both sides of a clock change but excludes the next midnight.</summary>
    [Fact]
    public async Task Period_sends_each_local_midnight_and_preserves_scoped_previous_day()
    {
        var day = new DateTime(2025, 10, 26, 0, 0, 0, DateTimeKind.Local);
        DateTimeOffset first = day, until = day.AddDays(1);
        LogLineInfo At(DateTimeOffset at, string path = "Folder/hit.pdf") => File(0, path) with { At = at };
        await using var w = new Wire();
        w.Logs["A"] = [At(first.AddDays(-2)), At(first.AddTicks(-1), "Other/hit.pdf"), At(first),
            At(first.AddMinutes(90)), At(first.AddMinutes(150)), At(until.AddTicks(-1)), At(until)];
        var query = Query() with { Since = day, Until = day.AddDays(1), Path = new("Folder", true),
            Operations = ["FilterUpload"], Types = [FileGroup.Pdf] };
        var page = await w.Reader(new(ActivityRead.Open, query), 4);
        Assert.Equal(["A/6", "A/5", "A/4", "A/3"], Keys(page));
        Assert.Equal(day.AddDays(-2), page.Next.PreviousDay);
        Assert.All(w.Reads, q => {
            Assert.Equal(first.ToUniversalTime(), q.Since);
            Assert.Equal(until.ToUniversalTime(), q.Until);
            Assert.Equal(query.Path, q.Scope);
        });
    }

    /// <summary>A keyed revisit cannot supply an unseen previous day. Newly examined growth can improve it.</summary>
    [Fact]
    public async Task Only_examined_in_scope_growth_improves_the_saved_previous_day()
    {
        await using var w = new Wire();
        w.Logs["A"] = [File(-48), File(1)];
        var page = await w.Reader(new(ActivityRead.Open, Query() with { Since = Today, Path = new("same", false) }), 2);
        Assert.Equal(Today.AddDays(-2), page.Next.PreviousDay);
        w.Logs["A"].AddRange([File(-1, "other"), File(2)]);
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 4) }, 2);
        Assert.Equal(["A/4", "A/2"], Keys(page));
        Assert.Equal(Today.AddDays(-2), page.Next.PreviousDay);
        Assert.Contains(w.Reads, q => q.End == 4 && q.After == 2 && q.Since == null && q.Until == null);
        Assert.Contains(w.Reads, q => q.Older != null && q.Since == Today.ToUniversalTime());
        w.Logs["A"].Add(File(-1));
        w.Reads.Clear();
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer }, 2);
        Assert.Equal(Today.AddDays(-2), page.Next.PreviousDay);
        Assert.All(w.Reads, q => Assert.True(q.After + 1 == q.End && q.End <= 4));
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 5) }, 2);
        Assert.Equal(Today.AddDays(-1), page.Next.PreviousDay);
        Assert.Equal(["A/4", "A/2"], Keys(page));
    }

    /// <summary>Cancellation cannot return a bookmark or commit a speculative scroll.</summary>
    [Fact]
    public async Task Cancelling_history_disconnects_the_pipe_without_late_rows()
    {
        await using var w = new Wire();
        using var cancel = new CancellationTokenSource();
        w.Logs["A"] = [File(1)];
        w.Before = _ => { cancel.Cancel(); return Task.CompletedTask; };
        var open = new ActivityRequest(ActivityRead.Open, Query());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.Reader(open, 1, cancel.Token));
        Assert.Null(open.Anchor);
        Assert.Null(open.Positions);
        Assert.Equal(Query().Since.ToUniversalTime(), Assert.Single(w.Reads).Since);
    }

    /// <summary>A deep start stays replaced after a later repair.</summary>
    [Fact]
    public async Task T3_Deep_start_stays_replaced_after_another_repair()
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["A"] = [Marker(run,0,true), File(1), File(2), File(3)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 1);
        w.Logs["A"].AddRange([Marker(run with { Outcome = RunHistory.Completed }, 4), Marker(run with { Start = Today.AddHours(1) }, 5, true)]);
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 6) }, 1);
        Assert.Equal(["A/6"], Keys(page));
        Assert.Equal(RunHistory.Running, page.Rows[0].Run!.Outcome);
        var keys = Keys(page).ToList();
        while (page.OlderAvailable) { page = await w.Reader(page.Next, 1); keys.AddRange(Keys(page)); }
        Assert.DoesNotContain("A/1", keys);
        Assert.Contains("A/5", keys);
    }

    /// <summary>A non-matching end frees its slot for the next real hit.</summary>
    [Fact]
    public async Task T4_Nonmatching_end_does_not_steal_real_hits()
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["A"] = [File(1,"Running one"), File(2,"Running two"), Marker(run,3,true)];
        var page = await w.Reader(new(ActivityRead.Open, Query("Running")), 2);
        w.Logs["A"].Add(Marker(run with { Outcome = RunHistory.Completed }, 4));
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 4) }, 2);
        Assert.Equal(["A/2","A/1"], Keys(page));
        Assert.False(page.OlderAvailable);
    }

    /// <summary>Equal text and reversed labels survive every overlapping direction change.</summary>
    [Fact]
    public async Task T5_T10_Merge_compares_only_heads_and_never_loses_equal_text()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(12), File(10), File(11)];
        w.Logs["B"] = [File(10), File(11)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 3);
        var above = new List<HistoryKey>();
        string[] ordered = ["A/3", "B/2", "A/2", "A/1", "B/1"];
        Assert.Equal(ordered[..3], Keys(page));
        foreach (int step in new[] { 1, 2, -2, 2, -1, -1 }) {
            int depth = Math.Clamp(above.Count + step, 0, ordered.Length - 3);
            var sent = ActivityClient.ScrollRequest(page.Next, step > 0 ? ActivityRead.Older : ActivityRead.Newer, Math.Abs(step), above);
            page = await w.Reader(sent, 3);
            Assert.True(ActivityClient.AcceptScroll(sent, page.Next, above));
            Assert.Equal(ordered[depth..(depth + 3)], Keys(page));
            Assert.Equal(ordered[..depth], above.Select(k => $"{k.Log}/{k.RecordEnd}"));
            Assert.Equal(depth < ordered.Length - 3, page.OlderAvailable);
        }
        Assert.All(w.Reads.Where(q => q.Older != null), q => Assert.Equal(Query().Until.ToUniversalTime(), q.Until));
    }

    /// <summary>Live growth uses a stable capture fence and does not outrank another log's later head.</summary>
    [Fact]
    public async Task T6_Append_does_not_require_older_or_precede_a_later_other_head()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(0), File(1)];
        w.Logs["B"] = [File(3)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 2);
        Assert.True(page.OlderAvailable);
        var pos = page.Next.Positions!.Single(p => p.Log == "A");
        w.Logs["A"].Add(File(2));
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 3) }, 2);
        Assert.Equal(["B/1","A/3"], Keys(page));
        Assert.Equal(pos.End, page.Next.Positions!.Single(p => p.Log == "A").End);
    }

    /// <summary>A source fault survives healthy exhaustion and a failed retry.</summary>
    [Fact]
    public async Task T7_Fault_survives_other_sources_and_failed_retry()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(1)];
        w.Logs["B"] = [File(1),File(2)];
        w.Denied = "A";
        var page = await w.Reader(new(ActivityRead.Open, Query()), 1);
        page = await w.Reader(page.Next, 1);
        Assert.Equal(ApiResult.Unreadable, page.Next.Positions!.Single(p => p.Log == "A").Fault);
        page = await w.Reader(page.Next with { Action = ActivityRead.Retry }, 1);
        Assert.Equal(ApiResult.Unreadable, page.Next.Positions!.Single(p => p.Log == "A").Fault);
        w.Denied = null;
        page = await w.Reader(page.Next with { Action = ActivityRead.Retry }, 1);
        Assert.All(page.Next.Positions!, p => Assert.Null(p.Fault));
        Assert.True(page.OlderAvailable);
    }

    /// <summary>A wait that failed marks its log with an empty range: Retry takes the mark away and reads no line of it again.</summary>
    [Fact]
    public async Task Retry_clears_a_failed_wait_and_captures_a_log_that_was_never_read()
    {
        await using var w = new Wire();
        w.Logs["A"] = [File(1),File(2)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 4);
        Assert.Equal(["A/2","A/1"], Keys(page));
        w.Logs["B"] = [File(3)];
        var marked = page.Next.Positions!.Single();
        marked = marked with { Fault = ApiResult.Unavailable, FailedRead = new("p", "A", marked.Forward, true, marked.Forward) };
        var unread = new HistoryPosition("q", "B", null, 0, 0, Current: true, Fault: ApiResult.Unavailable, FailedRead: new("q", "B", Older: new()));
        w.Reads.Clear();
        page = await w.Reader(page.Next with { Action = ActivityRead.Retry, Positions = [marked, unread] }, 4);
        Assert.Equal(["B/1","A/2","A/1"], Keys(page));
        Assert.All(page.Next.Positions!, p => Assert.Null(p.Fault));
        Assert.Equal(marked.Forward, page.Next.Positions!.Single(p => p.Log == "A").Forward);
        Assert.DoesNotContain(w.Reads, q => q.Older == null && q.After == q.End);
    }

    /// <summary>The shared reader preserves physical order and spelling across cultures and a request round trip.</summary>
    [Theory]
    [InlineData("cafe\u0301", "CAFÉ", "cafe\u0301", "ca\u00adfé")]
    [InlineData("strasse", "STRASSE", "Strasse", "Straße")]
    [InlineData("upload folder/", "folder/a", "FOLDER/b", "other/folder/")]
    [InlineData("office", "OFFICE", "Office", "o\ufb03ce")]
    [InlineData("file", "FILE", "File", "F\u0130LE")]
    [InlineData("FILE", "file", "File", "f\u0131le")]
    public async Task Search_matches_composed_ordinal_words_in_physical_order(string search, string first, string last, string excluded)
    {
        await using var wire = new Wire();
        wire.Logs["A"] = [File(3, first), File(2, excluded), File(1, last)];
        var request = new ActivityRequest(ActivityRead.Open, Query(search));
        var page = await wire.Reader(request, 3);
        Assert.Equal(["A/3", "A/1"], Keys(page));
        Assert.Equal([last, first], page.Rows.Select(row => row.Line.Event.Path));
        Assert.False(page.OlderAvailable);
        Assert.Equal(search, page.Next.Query.Search);
        var decoded = JsonSerializer.Deserialize<ActivityRequest>(JsonSerializer.SerializeToUtf8Bytes(request, ApiWire.Json), ApiWire.Json)!;
        var prior = System.Globalization.CultureInfo.CurrentCulture;
        try {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            Assert.Equal(JsonSerializer.Serialize(page, ApiWire.Json), JsonSerializer.Serialize(await wire.Reader(decoded, 3), ApiWire.Json));
        } finally { System.Globalization.CultureInfo.CurrentCulture = prior; }
    }

    /// <summary>One search crosses all gaps; a reverse move only reopens exact keys.</summary>
    [Fact]
    public async Task T9_T11_Search_crosses_empty_pages_once_and_resumes_settled_matches()
    {
        await using var w = new Wire(2);
        w.Logs["A"] = [..Enumerable.Range(0,30).Select(i => i % 3 == 0 ? File(-1,"needle") : File(1))];
        var page = await w.Reader(new(ActivityRead.Open, Query("needle")), 2);
        var above = new List<HistoryKey>();
        var keys = Keys(page).ToList();
        while (page.OlderAvailable) {
            var sent = ActivityClient.ScrollRequest(page.Next, ActivityRead.Older, 2, above);
            page = await w.Reader(sent, 2);
            Assert.True(ActivityClient.AcceptScroll(sent, page.Next, above));
            keys.AddRange(Keys(page));
        }
        Assert.Equal(["A/28","A/25","A/22","A/19","A/16","A/13","A/10","A/7","A/4","A/1"], keys);
        var slices = w.Reads.Where(q => q.Older != null).ToArray();
        Assert.Equal(slices.Length, slices.DistinctBy(q => q.Older!.Before).Count());
        Assert.All(slices, q => Assert.True(!q.Older!.Search && q.Since == Query().Since.ToUniversalTime()));
        w.Reads.Clear();
        var up = ActivityClient.ScrollRequest(page.Next, ActivityRead.Newer, 2, above);
        page = await w.Reader(up, 2);
        Assert.True(ActivityClient.AcceptScroll(up, page.Next, above));
        Assert.Equal(["A/10", "A/7"], Keys(page));
        Assert.All(w.Reads, q => Assert.Equal(q.After + 1, q.End));
        Assert.Equal(4, w.Reads.Count);
    }

    /// <summary>Resume the accepted keys after a cancelled scroll, including an anchor within the window.</summary>
    [Fact]
    public async Task T13_Resume_uses_the_delivered_anchor_not_an_inflight_older()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(1), File(2), File(3), File(4), File(5)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 2);
        var saved = page.Next;
        var above = new List<HistoryKey>();
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        w.Before = _ => { entered.TrySetResult(); return release.Task; };
        using var stop = new CancellationTokenSource();
        var older = w.Reader(ActivityClient.ScrollRequest(saved, ActivityRead.Older, 1, above), 2, stop.Token);
        await entered.Task;
        stop.Cancel();
        release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => older);
        Assert.Empty(above);
        await using var reopened = new Wire(1);
        reopened.Logs["A"] = w.Logs["A"];
        var restored = await reopened.Reader(saved with { Action = ActivityRead.Newer }, 2);
        Assert.Equal(["A/5","A/4"], Keys(restored));
        Assert.Equal(saved.Positions!.Single().Before, restored.Next.Positions!.Single().Before);
        Assert.Equal(saved.Anchor![1], restored.Next.Anchor![1]);
    }

    /// <summary>Restoring after a live burst preserves every row from the first visible anchor, including the pre-burst seam.</summary>
    [Theory, InlineData(0,7), InlineData(1,6), InlineData(0,9), InlineData(0,13)]
    public async Task T13_Restore_after_a_live_burst_larger_than_the_page_resumes_at_the_anchor_without_replay(int anchor,int first)
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(2), File(1), File(0)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 2);
        var above = new List<HistoryKey>();
        foreach (var direction in new[] { ActivityRead.Older, ActivityRead.Newer }) {
            var sent = ActivityClient.ScrollRequest(page.Next, direction, 1, above);
            page = await w.Reader(sent, 2);
            Assert.True(ActivityClient.AcceptScroll(sent, page.Next, above));
        }
        Assert.Empty(above);
        int end = first + anchor;
        w.Logs["A"].AddRange(Enumerable.Repeat(File(0), end - 3));
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", end) }, 2);
        Assert.Equal(new[] { $"A/{end}", $"A/{end-1}" }, Keys(page));
        await using var reopened = new Wire(1);
        reopened.Logs["A"] = w.Logs["A"];
        var restored = await reopened.Reader(page.Next with { Action = ActivityRead.Newer }, 2);
        Assert.Equal(Keys(page), Keys(restored));
        var keys = Keys(restored).Skip(anchor).ToList();
        while (restored.OlderAvailable && keys.Count <= first) {
            restored = await reopened.Reader(restored.Next, 2);
            keys.AddRange(Keys(restored));
        }
        Assert.Equal(Enumerable.Range(1, first).Reverse().Select(n => "A/" + n), keys);
    }

    /// <summary>A detail never crosses its own End, before or after capture.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task C6_1_A_followed_running_detail_ends_at_its_own_terminal_marker(bool endedBeforeCapture)
    {
        await using var w = new Wire(1);
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["A"] = [File(0,"before"), Marker(run,0,true), File(1,"inside")];
        LogLineInfo[] tail = [File(2,"inside too"), Marker(run with {Outcome=RunHistory.Completed},3), File(4,"next run")];
        if (endedBeforeCapture) w.Logs["A"].AddRange(tail);
        var page = await w.Reader(new(ActivityRead.Open, Query() with { Span = run }, Pair:"p", DetailLog:"A"), 8);
        if (!endedBeforeCapture) {
            Assert.Equal(["A/3"], Keys(page));
            w.Logs["A"].AddRange(tail);
            page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", 6) }, 8);
        }
        Assert.Equal(["A/4", "A/3"], Keys(page));
        Assert.True(page.Next.Positions!.Single().Closed);
    }

    /// <summary>The refreshed pair label is used on both visible and pending history.</summary>
    [Fact]
    public async Task C6_2_A_rename_relabels_shown_pending_and_unread_rows_of_every_log_of_the_pair()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(1), File(2), File(3)];
        w.Logs["Z"] = [File(0)];
        var page = await w.Reader(new(ActivityRead.Open, Query()), 1);
        Assert.Equal("one", page.Rows.Single().PairName);
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer }, 1, name: "renamed");
        var names = page.Rows.Select(x => x.PairName).ToList();
        while (page.OlderAvailable) {
            page = await w.Reader(page.Next, 1, name: "renamed");
            names.Add(page.Rows.Single().PairName);
        }
        Assert.Equal(Enumerable.Repeat("renamed", 4), names);
    }

    /// <summary>A listing failure preserves the healthy windows; its retry reopens the whole selection.</summary>
    [Fact]
    public async Task C_A_listing_retry_reopens_the_selection_and_keeps_the_shown_rows()
    {
        await using var w = new Wire(2);
        w.Logs["A"] = [File(1), File(2)];
        w.Logs["B"] = [File(3)];
        var listings = new List<string>();
        var down = true;
        bool List(string pair) { listings.Add(pair); return pair != "q" || !down; }
        var open = new ActivityRequest(ActivityRead.Open, Query());
        var page = await w.Reader(open, 4, available: List);
        Assert.Equal(["A/2","A/1"], Keys(page));
        down = false;
        page = await w.Reader(open, 4, available: List);
        Assert.Equal(["p","q","p","q"], listings);
        Assert.Equal(["B/1","A/2","A/1"], Keys(page));
    }

    /// <summary>A log that began and ended while older rows were shown joins on the way back and is read like growth. A pair whose running log is known is not listed.</summary>
    [Fact]
    public async Task A_log_that_came_and_went_below_the_newest_rows_joins_on_the_way_back()
    {
        await using var w = new Wire(1);
        w.Logs["A"] = [File(1), File(2), File(3)];
        var listings = new List<string>();
        bool List(string pair) { listings.Add(pair); return true; }
        var above = new List<HistoryKey>();
        var page = await w.Reader(new(ActivityRead.Open, Query(), Pair: "p"), 2, available: List);
        async Task Move(ActivityRead direction, bool paused) {
            var sent = ActivityClient.ScrollRequest(page.Next, direction, 1, above);
            page = await w.Reader(sent, 2, available: List, paused: paused);
            Assert.True(ActivityClient.AcceptScroll(sent, page.Next, above));
        }
        await Move(ActivityRead.Older, false);
        await Move(ActivityRead.Newer, false);
        Assert.Equal(["p"], listings);
        await Move(ActivityRead.Older, true);
        await Move(ActivityRead.Newer, true);
        Assert.Equal(["p","p"], listings);
        Assert.Equal("A", Assert.Single(page.Next.Positions!).Log);
        await Move(ActivityRead.Older, true);
        w.Logs["Z"] = [File(4), File(5), File(6), File(7)];
        await Move(ActivityRead.Newer, true);
        Assert.Equal(["p","p","p"], listings);
        Assert.Equal(["A/3","A/2"], Keys(page));
        Assert.Equal((true, false, 0L), page.Next.Positions!.Where(p => p.Log == "Z").Select(p => (p.Current, p.Closed, p.Forward)).Single());
        page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "Z", 4) }, 2, available: List, paused: true);
        var keys = Keys(page).ToList();
        while (page.OlderAvailable) {
            page = await w.Reader(page.Next, 2, available: List, paused: true);
            keys.AddRange(Keys(page));
        }
        Assert.Equal(["Z/4","Z/3","Z/2","Z/1","A/3","A/2","A/1"], keys);
        Assert.Equal(["p","p","p"], listings);
    }

    /// <summary>A run of another device joins the page when its end arrives, its finished files before that. The device is part of the selection.</summary>
    [Fact]
    public async Task Another_devices_run_shows_once_its_end_arrives()
    {
        await using var w = new Wire();
        var run = new RunHistory(RunHistory.Repair, "trigger", Today, RunHistory.Running);
        w.Logs["A"] = [File(1)];
        var open = new ActivityRequest(ActivityRead.Open, Query(), Pair: "p", Device: "other");
        var page = await w.Reader(open, 4, paused: true);
        async Task Grow(params LogLineInfo[] lines) {
            w.Logs["A"].AddRange(lines);
            page = await w.Reader(page.Next with { Action = ActivityRead.Newer, Growth = new("p", "A", w.Logs["A"].Count) }, 4, paused: true);
        }
        await Grow(Marker(run, 2), File(3));
        Assert.Equal(["A/3","A/1"], Keys(page));
        await Grow(Marker(run with { Outcome = RunHistory.Completed }, 4));
        Assert.Equal(["A/4","A/3","A/1"], Keys(page));
        Assert.False(ActivityReader.SameSelection(open, open with { Device = null }));
        Assert.Equal("other", ActivityClient.Reopened(page.Next, new(ApiResult.Missing))?.Device);
    }

    /// <summary>No writer parks the cursor; an unproved retirement or regressed boundary is not a close.</summary>
    [Theory, InlineData(3L, null), InlineData(1L, ApiResult.Malformed), InlineData(null, ApiResult.Missing)]
    public async Task Follow_closes_after_an_unavailable_writer_from_the_consumed_cursor(long? final, string? fault)
    {
        var asked = new List<Watch>();
        string? failed = null;
        var position = 2L;
        var closed = false;
        await ActivityClient.FollowLog("p", "A", (input, _) => {
            asked.Add(input);
            return Task.FromResult(asked.Count == 1 ? new Wake(2, null, false) : new Wake(3, final, true) { Closed = final != null, Fault = fault });
        }, () => position, (end, done) => {
            position = end;
            closed = done;
            return Task.FromResult(!done);
        }, error => failed = error, default);
        Assert.Equal(new long?[] { 2, null }, asked.Select(w => w.Position));
        Assert.All(asked, w => Assert.False(w.FollowActivity));
        Assert.Equal(fault == null, closed);
        Assert.Equal(fault, failed);
        Assert.Equal(fault == null ? 3 : 2, position);
    }
}
