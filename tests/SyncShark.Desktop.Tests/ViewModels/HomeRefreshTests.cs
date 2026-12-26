using System.IO.Pipes;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.ViewModels;

/// <summary>A Home refresh keeps shown values until a complete read replaces them, keeps following live lines, and recovers on the status listener.</summary>
public sealed class HomeRefreshTests
{
    internal static readonly HostInfo Peer = new("peer",ApiWire.Version,[HostMethods.HostWatch],HostInfo.Ready,null,1);

    internal static LogLineInfo[] CompletedLines(DateTimeOffset start) => [
        new(start,new(RunEventKind.Effect,"Upload","Docs/Plan.txt","","Remote")),
        new(start.AddSeconds(1),new(RunEventKind.Effect,"Download","Failed.txt","","Failed")),
        new(start.AddSeconds(2),new(RunEventKind.Effect,"DeleteRemote","Held.txt","","Waiting")),
        new(start.AddSeconds(3),new(RunEventKind.Effect,"CreateLocalFolder","Archive","","Local") {IsFolder=true})];

    /// <summary>Retry on Home follows a wait for the network with the host's signal alone; no notice is read for it.</summary>
    [Fact]
    public void Retry_on_Home_follows_its_pair_without_a_click() {
        var pair=TestHost.Pair("p","Pair A",@"C:\Pair","/Pair","account"); var host=new StatusPairsHost(new ReleasedCommandHost([pair])); host.Set(pair);
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new SynchronousDispatcher(), new RecordingExternalActions());
        var target=new Massdex.SyncShark.Desktop.ViewModels.Notices.NoticeTarget("p","Pair A",new("a","FailLocalInUse",Actions:["retry"]),false);
        Assert.True(home.Notices.Retry.CanExecute(target));
        int asked=0; home.Notices.Retry.CanExecuteChanged+=(_,_)=>asked++;
        host.Set(pair with {Running=false,HoldReason="Waiting for Wi-Fi"}); home.Refresh();
        Assert.True(asked>0); Assert.False(home.Notices.Retry.CanExecute(target));
    }

    /// <summary>Home takes the day from its clock, so the first status read after midnight counts the new day only.</summary>
    [Fact]
    public void The_first_status_read_after_midnight_counts_the_new_day() {
        var host=TestHost.CreateHost(); var midnight=DateTime.Today.AddDays(1); var since=new List<DateTime>();
        var reader=new TestHostProxy(host){ReadPageHook=(q,_)=>{since.Add(q.Since!.Value.LocalDateTime);return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],0,null)));}};
        var clock=new Tray.TrayViewModelTests.StepClock(new DateTimeOffset(midnight.AddMinutes(-1)));
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){Clock=clock};
        home.ShowActivity(true); Assert.NotEmpty(since); Assert.All(since,at=>Assert.Equal(midnight.AddDays(-1),at));
        since.Clear(); home.Refresh(); Assert.Empty(since);
        clock.Now=new DateTimeOffset(midnight.AddMinutes(1)); home.Refresh();
        Assert.NotEmpty(since); Assert.All(since,at=>Assert.Equal(midnight,at)); home.StopHistory();
    }

    /// <summary>The totals cover the whole period, not only the rows shown.</summary>
    [Theory]
    [InlineData("Today",1)]
    [InlineData("SevenDays",7)]
    [InlineData("ThirtyDays",30)]
    public async Task Home_counts_the_whole_period_even_with_no_preview_rows(string period,int days)
    {
        var host=TestHost.CreateHost();var since=DateTime.Today.AddDays(1-days).ToUniversalTime();
        var until=DateTime.Today.AddDays(1).ToUniversalTime();var seen=new List<RunLines>();
        var proxy=new TestHostProxy(host){ReadPageHook=(q,_)=>{
            seen.Add(q);var row=new LogLineInfo(since,new(RunEventKind.Effect,"Upload","sample","","ok"));
            return Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(Enumerable.Repeat(row,101).ToArray(),101,null)));
        }};
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:proxy);
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Progress) && home.Progress==string.Empty)done.TrySetResult();};
        home.Period=period; home.ShowActivity(true);
        await done.Task;Assert.NotEmpty(seen);Assert.All(seen,q=>{Assert.Equal(since,q.Since);Assert.Equal(until,q.Until);});
        Assert.Equal(string.Empty,home.Progress);Assert.Empty(home.Recent);Assert.Equal(101L*seen.Count,home.Counts[0].Count);
    }

    /// <summary>A listing that repeats itself ends the read, and the totals say that they are partial.</summary>
    [Fact]
    public async Task Home_stops_on_a_log_listing_that_does_not_advance_and_reports_partial()
    {
        var host=TestHost.CreateHost();var lists=0;
        var proxy=new TestHostProxy(host){ListLogsHook=(q,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([],++lists<5 ? "same" : null)))};
        var home=new HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:proxy){SelectedPairId=host.Pairs.First().Definition.Id};
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Progress) && home.Progress!=ClientText.Get(ClientKey.HomeCounting))done.TrySetResult();};
        home.ShowActivity(true);await done.Task;
        Assert.Equal(ClientText.Get(ClientKey.HomePartial),home.Progress);Assert.Equal(2,lists);
    }

    /// <summary>One pair (or two) whose logs, pages and watches each test scripts.</summary>
    internal sealed class Rig
    {
        internal readonly DateTimeOffset Start = DateTime.Today.AddHours(1);
        internal PairInfo A = TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="cur"};
        internal PairInfo B;
        internal readonly ReleasedCommandHost Commands;
        internal readonly StatusPairsHost Host;
        internal readonly TestHostProxy Reader = new(TestHost.CreateHost());
        internal List<string> Logs = ["cur","old"];
        internal readonly Dictionary<string,Func<RunLines,Task<ApiResult>>> Pages = [];
        internal readonly List<RunLines> Reads = [];
        internal readonly List<Watch> Watches = [];
        internal readonly Dictionary<string,TaskCompletionSource<ApiResult>> Tails = [];
        internal Func<RunList,Task<ApiResult>>? ListGate;
        internal int Lists;
        internal HomeViewModel Home = null!;

        internal Rig(int capacity = 8, bool twoPairs = false) {
            // A released reply resumes inline, as one UI-dispatcher callback would, so each step is visible when the release returns.
            SynchronizationContext.SetSynchronizationContext(null);
            B = A with {Definition=A.Definition with {Id="b",Name="Pair B"},CurrentLog="bcur"};
            Commands = new(twoPairs ? [A,B] : [A]); Host = new(Commands); Host.Set(twoPairs ? [A,B] : [A]);
            Reader.ListLogsHook = (q,_) => { Lists++; return ListGate?.Invoke(q) ?? Task.FromResult(Listed(q.Pair=="b" ? ["bcur"] : Logs)); };
            Reader.ReadPageHook = (q,_) => { Reads.Add(q); return Pages.TryGetValue(q.Log,out var page) ? page(q) : Task.FromResult(Lines(q,0)); };
            Host.WatchLog = (q,_) => { Watches.Add(q); if(q.Log==null) return new TaskCompletionSource<ApiResult>().Task; var tail=new TaskCompletionSource<ApiResult>(); Tails[q.Log]=tail; return tail.Task; };
            Home = new HomeViewModel(Host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:Reader) {PreviewCapacity=capacity,Clock=new Tray.TrayViewModelTests.StepClock(Start)}; // The rig's day never ends.
            if(twoPairs) Home.SelectedPairId = "a";
        }
        internal void Status(params PairInfo[] rows) { Host.Set(rows); Home.ApplyStatus(new(new(ApiResult.Ok),Peer,rows),false); }
        internal void Show() { Status(Host.Pairs.ToArray()); Home.ShowActivity(true); }
        /// <summary>Wakes one followed log with <paramref name="count"/> new lines, read through LiveHost's own line transport.</summary>
        internal void Append(string log,long from,int count,int second) {
            Pages[log] = q => Task.FromResult(q.After==0 ? Lines(q,0) : Transported(q,Uploads(count,second),from+count).GetAwaiter().GetResult());
            Tails[log].SetResult(new(ApiResult.Ok,new Wake(1,from+count,true)));
        }
        internal ApiResult Listed(IEnumerable<string> logs) => new(ApiResult.Ok,new Page<RunInfo>([..logs.Select(l=>new RunInfo(l,Start.UtcDateTime,true))],null));
        internal LogLineInfo[] Uploads(int count,int second) =>
            [..Enumerable.Range(0,count).Select(n=>new LogLineInfo(Start.AddSeconds(second+n),new(RunEventKind.Effect,"Upload",$"file{second+n}.txt","","ok")))];
        internal ApiResult Lines(RunLines q,int count,int second=0) => new(ApiResult.Ok,new LinePage(Uploads(count,second),count,null));
        internal Func<RunLines,Task<ApiResult>> Log(int count,int second) => q => Task.FromResult(Lines(q,count,second));
        internal int WatchesOf(string log) => Watches.Count(w=>w.Log==log);
    }

    /// <summary>Serves one page over a real pipe to LiveHost's line reader; like the host, it drops file effects unless the request asks for them.</summary>
    internal static async Task<ApiResult> Transported(RunLines q,LogLineInfo[] lines,long position) {
        var name = Guid.NewGuid().ToString("N"); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous);
        using var client = new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(limit.Token),client.ConnectAsync(limit.Token));
        async Task Serve() {
            var request = ApiWire.Input<RunLines>(JsonSerializer.Deserialize<ApiCall>((await PipeFrame.ReadAsync(server,limit.Token)).AsSpan(1),ApiWire.Json)!.Params);
            var page = new LinePage([..lines.Where(l=>request.ShowFiles || l.Event.Kind!=RunEventKind.Effect)],position,null);
            await PipeFrame.WriteAsync(server,ApiWire.ResultFrame(new(ApiResult.Ok,page)),limit.Token);
        }
        var serving = Serve(); var reply = await LogReader.ReadPages(client,"instance",q,limit.Token,_=>Task.FromResult(true)); await serving;
        return reply;
    }
    internal static readonly Func<RunLines,Task<ApiResult>> Unreadable = _ => Task.FromResult(new ApiResult(ApiResult.Unreadable));
    internal static string[] Titles(HomeViewModel home) => [..home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Select(r=>r.Title)];
    /// <summary>Builds the shell and status-listener wiring the live follow tests share, with the two Logs' pages scripted.</summary>
    internal static ShellViewModel Follow(Rig rig, LiveHost live) {
        rig.Reader.StatusHook = _ => Task.FromResult(new StatusRead(new(ApiResult.Ok),Peer,live.ReadPairs(rig.Host.Pairs.ToArray())));
        rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        return new ShellViewModel(rig.Reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),live);
    }

    /// <summary>T1: a same-scope catch-up (capacity grown past a full list) holds counts and rows until it completes, then swaps once and follows.</summary>
    [Fact]
    public void T1_Same_scope_catch_up_holds_counts_and_rows_until_complete() {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Show();
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Equal(8,rig.Home.Recent.Count); Assert.Equal(1,rig.WatchesOf("cur"));
        var held=rig.Home.Recent; var gate=new TaskCompletionSource<ApiResult>(); rig.Pages["old"]=_=>gate.Task;
        rig.Home.PreviewCapacity=12;
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Same(held,rig.Home.Recent); Assert.False(rig.Home.LoadingCounts); Assert.Equal(1,rig.WatchesOf("cur"));
        Assert.True(rig.Home.RefreshingCounts); Assert.Null(rig.Home.PartialStatus); // G4: the header fin loader, not a note, marks held counts being read again.
        gate.SetResult(rig.Lines(new("a","old"),8,0));
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Equal(10,rig.Home.Recent.Count); Assert.Equal(2,rig.WatchesOf("cur"));
        rig.Home.StopHistory();
    }

    /// <summary>T2: with no complete catch-up, the real LiveHost status listener reads again without leaving Home, once per gap, and never shows a lower prefix.</summary>
    [Fact]
    public async Task T2_Failed_catch_up_recovers_on_the_status_listener_without_leaving_Home() {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var rig = new Rig(); using var live = new LiveHost(); var wire = rig.Host;
        using var shell = Follow(rig, live);
        rig.ListGate = _ => Task.FromResult(new ApiResult(ApiResult.Unreadable));
        await shell.RefreshAsync(); shell.WindowShown(true); var home = Assert.IsType<HomeViewModel>(shell.CurrentViewModel);
        // The listener: the live watch wakes on a status change and raises Changed, which the shell turns into a status read.
        long generation = 1;
        async Task Fire() {
            wire.WatchLog = (q,_) => { rig.Watches.Add(q); return q.Log==null ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(generation+1,null,false){LastStatusChange=generation+1}))
                : new TaskCompletionSource<ApiResult>().Task; };
            var changed = await live.Logs.WatchDisplays(wire,rig.Reader,generation,limit.Token).WaitAsync(limit.Token); generation++;
            Assert.NotNull(changed); changed!();
        }
        Assert.NotNull(home.PartialStatus); Assert.Equal(1,rig.Lists);
        await Fire(); Assert.Equal(0,rig.WatchesOf("cur")); Assert.Equal(2,rig.Lists);
        var gate = new TaskCompletionSource<ApiResult>(); rig.ListGate = _ => gate.Task;
        await Fire(); await Fire();
        Assert.Equal(3,rig.Lists); Assert.Null(home.PartialStatus);
        rig.ListGate = null; gate.SetResult(rig.Listed(rig.Logs));
        Assert.Equal(10,home.Counts[0].Count); Assert.Null(home.PartialStatus);
        await Fire(); Assert.Equal(1,rig.WatchesOf("cur")); Assert.Equal(3,rig.Lists);
        // Established counts hold through a new log whose retained history fails, until the listener reads it whole.
        rig.Logs = ["cur2","cur","old"]; rig.Pages["cur2"]=rig.Log(1,200); rig.Pages["old"]=Unreadable;
        rig.A = rig.A with {CurrentLog="cur2"}; rig.Host.Set(rig.A); await shell.RefreshAsync();
        Assert.Equal(10,home.Counts[0].Count); Assert.NotNull(home.PartialStatus);
        rig.Pages["old"]=rig.Log(8,0); await Fire();
        Assert.Equal(11,home.Counts[0].Count); Assert.Null(home.PartialStatus);
        home.StopHistory();
    }

    /// <summary>T3: a faulted tail after a complete catch-up is re-followed by the status read from Home's own registered cursor, with no history read.</summary>
    [Fact]
    public async Task T3_Faulted_tail_refollows_from_its_cursor_on_the_status_read() {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10)); using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var rig = new Rig(); using var live = new LiveHost(); var wire = rig.Host;
        using var shell = Follow(rig, live);
        await shell.RefreshAsync(); var home = Assert.IsType<HomeViewModel>(shell.CurrentViewModel);
        home.PreviewCapacity=rig.Home.PreviewCapacity; shell.WindowShown(true);
        Assert.Equal(10,home.Counts[0].Count); Assert.Null(home.PartialStatus);
        // The running watch: Home's registered display loses its log, and a status change wakes the listener.
        var lost = new TaskCompletionSource<ApiResult>();
        wire.WatchLog = (q,_) => { rig.Watches.Add(q); return q.Log==null ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(2,null,false){LastStatusChange=2}))
            : rig.WatchesOf(q.Log)==1 ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(1,null,false))) : lost.Task; };
        var changed = await live.Logs.WatchDisplays(wire,rig.Reader,1,limit.Token).WaitAsync(limit.Token);
        Assert.Equal(2,rig.Watches.First(w=>w.Log=="cur").Position); Assert.NotNull(home.PartialStatus);
        var (lists,reads) = (rig.Lists,rig.Reads.Count);
        changed!();
        Assert.Equal(lists,rig.Lists); Assert.Equal(reads,rig.Reads.Count); Assert.NotNull(home.PartialStatus);
        // The same status read restarts the watch, which re-follows Home's display from its cursor and reads only the missing range.
        rig.Watches.Clear(); var after = new TaskCompletionSource<ApiResult>();
        wire.WatchLog = (q,_) => { rig.Watches.Add(q); return q.Log=="cur" && rig.Watches.Count(w=>w.Log=="cur")==1 ? Task.FromResult(new ApiResult(ApiResult.Ok,new Wake(2,4,true))) : after.Task; };
        rig.Pages["cur"] = q => Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(rig.Uploads(2,300).Select(l=>l with {Event=l.Event with {Outcome="Remote"}}).ToArray(),4,null)));
        _ = live.Logs.WatchDisplays(wire,rig.Reader,2,stop.Token);
        Assert.Equal(2,rig.Watches.First(w=>w.Log=="cur").Position);
        var range = Assert.Single(rig.Reads.Skip(reads)); Assert.Equal((2L,4L),(range.After,range.End!.Value));
        Assert.Equal(lists,rig.Lists); Assert.Equal(12,home.Counts[0].Count); Assert.Null(home.PartialStatus);
        Assert.Equal(["file301.txt","file300.txt"],home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Where(r=>r.IsCompletedEffect).Select(r=>r.Title));
        stop.Cancel(); home.StopHistory();
    }

    /// <summary>R1: each trigger alone (a new log, a view switch) keeps following live lines into both panels while a retained log fails, without showing a lower prefix.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void R1_Each_trigger_keeps_following_while_a_retained_log_fails(bool newLog) {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Show(); Assert.Equal(10,rig.Home.Counts[0].Count); var held = Titles(rig.Home);
        rig.Pages["old"]=Unreadable;
        if(newLog) { rig.Logs = ["cur2","cur","old"]; rig.Pages["cur2"]=rig.Log(1,200); rig.A = rig.A with {CurrentLog="cur2"}; rig.Status(rig.A); }
        else rig.Home.Show = ActivityFilter.AllActivity;
        string[] shown = newLog ? held : ["file101.txt","file100.txt"];
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Equal(shown,Titles(rig.Home)); Assert.NotNull(rig.Home.PartialStatus);
        if(newLog) rig.Append("cur2",1,1,400); else rig.Append("cur",2,1,400);
        Assert.Equal(11,rig.Home.Counts[0].Count); Assert.Equal(["file400.txt",..shown.Take(rig.Home.PreviewCapacity-1)],Titles(rig.Home));
        Assert.NotNull(rig.Home.PartialStatus);
        rig.Home.StopHistory();
    }

    /// <summary>While a log is damaged its good lines and every other log count, the running log is followed, and each status read tries once more; the note goes with the first whole read, and with it the reading.</summary>
    [Theory, InlineData(ApiResult.Malformed), InlineData(ApiResult.Unrepresentable)]
    public void A_damaged_log_is_read_again_at_the_next_status_read_until_it_is_whole(string damage) {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=Unreadable;
        rig.Show(); Assert.NotNull(rig.Home.PartialStatus);
        rig.Pages["old"]=q=>Task.FromResult(new ApiResult(damage,new LinePage(rig.Uploads(3,0),3,null)));
        rig.Status(rig.A); Assert.Equal(5,rig.Home.Counts[0].Count); Assert.Equal(5,rig.Home.Recent.Count); Assert.NotNull(rig.Home.PartialStatus);
        var (lists,reads) = (rig.Lists,rig.Reads.Count);
        rig.Status(rig.A);
        Assert.Equal((1,2),(rig.Lists-lists,rig.Reads.Count-reads)); Assert.Equal(5,rig.Home.Counts[0].Count); Assert.Equal(5,rig.Home.Recent.Count); Assert.NotNull(rig.Home.PartialStatus);
        rig.Append("cur",2,1,400);
        Assert.Equal(6,rig.Home.Counts[0].Count); Assert.Equal("file400.txt",Titles(rig.Home)[0]); Assert.NotNull(rig.Home.PartialStatus);
        rig.Logs = ["cur2","cur","old"]; rig.Pages["cur"]=rig.Log(3,100); rig.Pages["cur2"]=rig.Log(4,500); rig.A = rig.A with {CurrentLog="cur2"}; rig.Status(rig.A);
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.NotNull(rig.Home.PartialStatus);
        // Damage that the running log meets later leaves the good lines before it on screen too.
        rig.Pages["cur2"]=_=>Task.FromResult(new ApiResult(damage,new LinePage(rig.Uploads(1,600),5,null))); rig.Tails["cur2"].SetResult(new(ApiResult.Ok,new Wake(1,6,true)));
        Assert.Equal(11,rig.Home.Counts[0].Count); Assert.Equal("file600.txt",Titles(rig.Home)[0]);
        // The logs are whole again.
        rig.Pages["old"]=rig.Log(4,0); rig.Pages["cur2"]=rig.Log(5,500); rig.Status(rig.A);
        Assert.Equal(12,rig.Home.Counts[0].Count); Assert.Null(rig.Home.PartialStatus);
        (lists,reads) = (rig.Lists,rig.Reads.Count); rig.Status(rig.A);
        Assert.Equal((0,0),(rig.Lists-lists,rig.Reads.Count-reads));
        rig.Home.StopHistory();
    }

    /// <summary>T4: a Show change empties only Recent; counts hold through a partial read and swap once when the listener's read completes.</summary>
    [Fact]
    public void T4_Show_change_holds_counts_and_streams_rows() {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Show(); Assert.Equal(10,rig.Home.Counts[0].Count);
        var gate = new TaskCompletionSource<ApiResult>(); rig.Pages["old"]=_=>gate.Task;
        rig.Home.Show = ActivityFilter.AllActivity;
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.False(rig.Home.LoadingCounts); Assert.Equal(2,rig.Home.Recent.Count);
        gate.SetResult(new(ApiResult.Unreadable));
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.NotNull(rig.Home.PartialStatus);
        rig.Pages["old"]=rig.Log(8,0); rig.Status(rig.A);
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Equal(8,rig.Home.Recent.Count); Assert.Null(rig.Home.PartialStatus);
        rig.Home.StopHistory();
    }

    /// <summary>T5: with an empty projection and established counts, a new log with a failed retained log holds the counts until a complete read.</summary>
    [Fact]
    public void T5_Empty_projection_holds_counts_through_a_partial_read() {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Home.Show = ActivityFilter.Runs; rig.Show();
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Empty(rig.Home.Recent);
        rig.Logs = ["cur2","cur","old"]; rig.Pages["cur2"]=rig.Log(1,200); rig.Pages["old"]=Unreadable;
        rig.A = rig.A with {CurrentLog="cur2"}; rig.Status(rig.A);
        Assert.Equal(10,rig.Home.Counts[0].Count); Assert.Empty(rig.Home.Recent); Assert.NotNull(rig.Home.PartialStatus);
        rig.Pages["old"]=rig.Log(8,0); rig.Status(rig.A);
        Assert.Equal(11,rig.Home.Counts[0].Count); Assert.Null(rig.Home.PartialStatus);
        rig.Home.StopHistory();
    }

    /// <summary>T6: the Home notices preview keeps its rows through every same-scope refresh, drops only rows of pairs no longer shown, and retries a failed read on status.</summary>
    [Fact]
    public async Task T6_Notice_preview_keeps_rows_until_a_complete_reply() {
        var rig = new Rig(twoPairs:true);
        rig.Commands.Items("a").Add(TestHost.Notice("one","a1.txt",null)); rig.Commands.Items("a").Add(TestHost.Notice("two","a2.txt",null));
        rig.Commands.Items("b").Add(TestHost.Notice("three","b1.txt",null));
        rig.Show(); await rig.Home.Notices.Load;
        var shown = rig.Home.Notices.ActivityRows; Assert.Equal(2,shown.Count);
        // (a) A row command's refresh keeps the same rows while it reads.
        var gate = new TaskCompletionSource(); rig.Host.BeforeItems = (_,_) => gate.Task;
        var retry = rig.Home.Notices.Retry.ExecuteAsync(shown[0].Target);
        Assert.True(rig.Home.Notices.Reading); Assert.Same(shown,rig.Home.Notices.ActivityRows);
        gate.SetResult(); await retry; await rig.Home.Notices.Load; Assert.False(rig.Home.Notices.Reading);
        // (b) All shows both pairs; A keeps its rows and drops B's at once.
        rig.Host.BeforeItems = null; rig.Home.SelectedPairId = string.Empty; await rig.Home.Notices.Load;
        Assert.Equal(3,rig.Home.Notices.ActivityRows.Count);
        gate = new(); rig.Host.BeforeItems = (_,_) => gate.Task; rig.Home.SelectedPairId = "a";
        Assert.Equal(["a","a"],rig.Home.Notices.ActivityRows.Select(r=>r.Target.PairId)); Assert.Null(rig.Home.Notices.Detail);
        gate.SetResult(); await rig.Home.Notices.Load;
        gate = new(); rig.Home.SelectedPairId = "b";
        Assert.Empty(rig.Home.Notices.ActivityRows);
        gate.SetResult(); await rig.Home.Notices.Load; rig.Home.SelectedPairId = "a"; await rig.Home.Notices.Load;
        // (c) A failed same-scope reply keeps the rows and shows the error.
        shown = rig.Home.Notices.ActivityRows; rig.Host.BeforeItems = (_,_) => throw new System.IO.IOException("lost");
        rig.Home.Notices.Refresh(); await rig.Home.Notices.Load;
        Assert.Same(shown,rig.Home.Notices.ActivityRows); Assert.NotNull(rig.Home.Notices.ReadError);
        // (d) The status listener reads a failed preview again, once.
        var reads = 0; rig.Host.BeforeItems = (_,_) => { reads++; return Task.CompletedTask; };
        rig.Status(rig.Host.Pairs.ToArray()); await rig.Home.Notices.Load;
        Assert.Equal(1,reads); Assert.Null(rig.Home.Notices.ReadError); Assert.Equal(2,rig.Home.Notices.ActivityRows.Count);
        rig.Home.StopHistory();
    }

    /// <summary>R4: a run's end on the live tail replaces its start after a partial same-scope read kept the shown rows; a later complete read agrees.</summary>
    [Fact]
    public void R4_Tail_end_replaces_the_shown_start_after_a_partial_read() {
        var rig = new Rig(capacity:3); rig.Home.Show = ActivityFilter.AllActivity;
        var run = new RunHistory(RunHistory.Repair,global::SyncShark.Core.Contracts.LogLine.Automatic,rig.Start.AddSeconds(100),RunHistory.Running);
        LogLineInfo Stage(RunHistory r) => new(rig.Start.AddSeconds(100),RunEvent.Parse(r.Line()));
        int Runs() => rig.Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Count(r=>r.Line.Event.Kind==RunEventKind.Stage);
        rig.Pages["cur"]=q=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Stage(run)],1,null))); rig.Pages["old"]=rig.Log(2,0);
        rig.Show(); Assert.Equal(3,rig.Home.Recent.Count); Assert.Equal(1,Runs());
        rig.Pages["old"]=Unreadable; rig.Home.PreviewCapacity = 8; Assert.NotNull(rig.Home.PartialStatus);
        var ended = Stage(run with {Outcome=RunHistory.Completed}) with {At=rig.Start.AddSeconds(150)};
        rig.Pages["cur"]=q=>q.After==0 ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Stage(run)],1,null))) : Task.FromResult(Transported(q,[ended],2).GetAwaiter().GetResult());
        rig.Tails["cur"].SetResult(new(ApiResult.Ok,new Wake(1,2,true)));
        Assert.Equal(1,Runs()); Assert.Equal(3,rig.Home.Recent.Count);
        rig.Pages["cur"]=q=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Stage(run),ended],2,null))); rig.Pages["old"]=rig.Log(2,0); rig.Status(rig.A);
        Assert.Equal(1,Runs()); Assert.Null(rig.Home.PartialStatus);
        Assert.Equal(RunHistory.Completed,rig.Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Single(r=>r.Run!=null).Run!.Outcome);
        rig.Home.StopHistory();
    }

    /// <summary>R6: a run start cropped out of the fresh partial read, but still shown, is replaced by its end on the live tail.</summary>
    [Fact]
    public void R6_Tail_end_replaces_a_shown_start_the_partial_read_cropped() {
        var rig = new Rig(capacity:3); rig.Home.Show = ActivityFilter.AllActivity;
        var run = new RunHistory(RunHistory.Repair,global::SyncShark.Core.Contracts.LogLine.Automatic,rig.Start.AddSeconds(100),RunHistory.Running);
        LogLineInfo Stage(RunHistory r,int second) => new(rig.Start.AddSeconds(second),RunEvent.Parse(r.Line()));
        string[] Outcomes() => [..rig.Home.Recent.OfType<Massdex.SyncShark.Desktop.ViewModels.Runs.RunLineRowViewModel>().Where(r=>r.Run!=null).Select(r=>r.Run!.Outcome)];
        rig.Pages["cur"]=q=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([Stage(run,100)],1,null))); rig.Pages["old"]=rig.Log(2,0);
        rig.Show(); Assert.Equal([RunHistory.Running],Outcomes());
        // The same run records eight newer effects, so the fresh read at the grown capacity crops its start; the older log fails.
        LogLineInfo[] fresh = [Stage(run,100),..rig.Uploads(8,110)]; var ended = Stage(run with {Outcome=RunHistory.Completed},150);
        rig.Pages["cur"]=q=>q.After==0 ? Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(fresh,9,null))) : Task.FromResult(Transported(q,[ended],10).GetAwaiter().GetResult());
        rig.Pages["old"]=Unreadable; rig.Home.PreviewCapacity = 8; Assert.NotNull(rig.Home.PartialStatus);
        Assert.Equal([RunHistory.Running],Outcomes());
        rig.Tails["cur"].SetResult(new(ApiResult.Ok,new Wake(1,10,true)));
        Assert.Equal([RunHistory.Completed],Outcomes());
        rig.Home.StopHistory();
    }

    /// <summary>R5: a renamed pair whose preview read fails keeps its notices under the new name while another pair's read succeeds.</summary>
    [Fact]
    public async Task R5_Failed_preview_read_keeps_rows_under_the_current_pair_name() {
        var rig = new Rig(twoPairs:true);
        rig.Commands.Items("a").Add(TestHost.Notice("one","a1.txt",null)); rig.Commands.Items("b").Add(TestHost.Notice("two","b1.txt",null));
        rig.Show(); rig.Home.SelectedPairId = string.Empty; await rig.Home.Notices.Load;
        Assert.Equal(2,rig.Home.Notices.ActivityRows.Count);
        // An unchanged failure keeps the published rows and the selection.
        var shown = rig.Home.Notices.ActivityRows; rig.Home.Notices.Detail = shown[0];
        rig.Host.BeforeItems = (q,_) => q.Pair=="a" ? throw new System.IO.IOException("lost") : Task.CompletedTask;
        rig.Home.Notices.Refresh(); await rig.Home.Notices.Load;
        Assert.Same(shown,rig.Home.Notices.ActivityRows); Assert.Same(shown[0],rig.Home.Notices.Detail); Assert.NotNull(rig.Home.Notices.ReadError);
        rig.A = rig.A with {Definition=rig.A.Definition with {Name="Pair A2"}}; rig.Status(rig.A,rig.B); await rig.Home.Notices.Load;
        Assert.Equal(["Pair A2","Pair B"],rig.Home.Notices.ActivityRows.Select(r=>r.Target.PairName)); Assert.NotNull(rig.Home.Notices.ReadError);
        rig.Home.StopHistory();
    }

    /// <summary>T7: a resize reads only when the list may have been cut short; a shrink never reads and a fresh read is bounded by the current capacity.</summary>
    [Fact]
    public void T7_Capacity_reads_only_when_the_list_may_have_been_cut_short() {
        var rig = new Rig(twoPairs:true); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0); rig.Pages["bcur"]=rig.Log(6,500);
        rig.Show(); var lists = rig.Lists; var held = rig.Home.Recent; Assert.Equal(8,held.Count);
        rig.Home.PreviewCapacity = 4; Assert.Equal(lists,rig.Lists); Assert.Same(held,rig.Home.Recent);
        rig.Home.PreviewCapacity = 8; Assert.Equal(lists,rig.Lists); Assert.Same(held,rig.Home.Recent);
        rig.Home.PreviewCapacity = 4; rig.Home.SelectedPairId = "b"; Assert.Equal(4,rig.Home.Recent.Count);
        rig.Home.SelectedPairId = "a"; held = rig.Home.Recent; Assert.Equal(4,held.Count);
        var gate = new TaskCompletionSource<ApiResult>(); rig.Pages["old"]=_=>gate.Task;
        rig.Home.PreviewCapacity = 10; Assert.Same(held,rig.Home.Recent);
        gate.SetResult(rig.Lines(new("a","old"),8,0)); Assert.Equal(10,rig.Home.Recent.Count);
        rig.Home.StopHistory();
    }

    /// <summary>R7: a live page during a shrink keeps enough rows to grow back without restarting history.</summary>
    [Fact]
    public void R7_Tail_during_a_shrink_keeps_following_on_regrowth() {
        var rig = new Rig(capacity:8); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Show(); Assert.Equal(8,rig.Home.Recent.Count); Assert.Equal(10,rig.Home.Counts[0].Count);
        var lists = rig.Lists;
        rig.Home.PreviewCapacity = 4;
        rig.Append("cur",2,1,400);
        Assert.Equal(11,rig.Home.Counts[0].Count); Assert.Equal(8,rig.Home.Recent.Count);
        rig.Home.PreviewCapacity = 8;
        Assert.Equal(lists,rig.Lists); Assert.False(rig.Home.RefreshingCounts);
        rig.Append("cur",3,1,401);
        Assert.Equal(12,rig.Home.Counts[0].Count); Assert.Equal("file401.txt",Titles(rig.Home)[0]);
        rig.Home.StopHistory();
    }

    /// <summary>R3: a shrink while a fresh read is pending does not read again, and the completed list fits the current capacity.</summary>
    [Fact]
    public void R3_Resize_during_a_pending_read_publishes_the_current_bound() {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(6,100); var gate = new TaskCompletionSource<ApiResult>(); rig.Pages["old"]=_=>gate.Task;
        rig.Show(); Assert.Equal(6,rig.Home.Recent.Count); var lists = rig.Lists;
        Assert.True(rig.Home.Reading); Assert.False(rig.Home.RefreshingCounts); // A first read's streamed prefix holds nothing earlier.
        rig.Home.PreviewCapacity = 4; Assert.Equal(lists,rig.Lists);
        gate.SetResult(rig.Lines(new("a","old"),0));
        Assert.Equal(lists,rig.Lists); Assert.Equal(4,rig.Home.Recent.Count); Assert.Equal(6,rig.Home.Counts[0].Count);
        Assert.Equal(["file105.txt","file104.txt","file103.txt","file102.txt"],Titles(rig.Home));
        rig.Home.StopHistory();
    }

    /// <summary>H1: a grow while a same-scope read runs reads again, because that read kept only the smaller capacity even though more rows are still shown.</summary>
    [Fact]
    public void H1_Grow_during_a_running_read_reads_again() {
        var rig = new Rig(); rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0);
        rig.Show(); Assert.Equal(8,rig.Home.Recent.Count);
        rig.Home.PreviewCapacity = 4; Assert.Equal(8,rig.Home.Recent.Count);
        var gate = new TaskCompletionSource<ApiResult>(); rig.Pages["old"]=_=>gate.Task;
        rig.Logs = ["cur2","cur","old"]; rig.Pages["cur2"]=rig.Log(8,200); rig.A = rig.A with {CurrentLog="cur2"}; rig.Status(rig.A);
        // The new read gets its own reply: two awaits on one pending page may resume on another thread, after the assertion.
        var lists = rig.Lists; rig.Pages["old"]=rig.Log(0,0); rig.Home.PreviewCapacity = 8;
        Assert.Equal(lists+1,rig.Lists);
        string[] full = ["file207.txt","file206.txt","file205.txt","file204.txt","file203.txt","file202.txt","file201.txt","file200.txt"];
        Assert.Equal(full,Titles(rig.Home));
        gate.SetResult(rig.Lines(new("a","old"),0)); Assert.Equal(full,Titles(rig.Home));
        rig.Home.StopHistory();
    }
}
