using System.Text.Json;
using Android.App;
using Android.OS;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

/// <summary>Android Home's recent activity: period counts, the newest file rows that fit, and what a damaged log changes.</summary>
internal static class HomeHistoryReaderTests
{
    internal static async Task Run()
    {
        var day=DateTime.Today; var start=new RunHistory(RunHistory.Repair,LogLine.Automatic,new DateTimeOffset(day.AddHours(12)),RunHistory.Running);
        LogLineInfo Upload(string path,DateTime at)=>new(new DateTimeOffset(at),new(RunEventKind.Effect,"Upload",path,"","Remote"));
        // The run boundaries are newer than every file row, so a reader that admitted them would displace a file row from the two kept.
        LogLineInfo[] lines=[new(start.Start,RunEvent.Parse(start.Line())),Upload("a.txt",day.AddHours(9)),Upload("b.txt",day.AddHours(11)),
            new(start.Start,RunEvent.Parse((start with {Outcome=RunHistory.Completed}).Line())),Upload("c.txt",day.AddHours(10)),Upload("old.txt",day.AddHours(-12))];
        Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task>? progress)=>Task.FromResult(input is RunList
            ? new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",DateTime.UtcNow,true)],null))
            : new ApiResult(ApiResult.Ok,new LinePage(lines,lines.Length,null)));
        var pair=new PairInfo(new("pair","Pair A","/local","/Pair","fixture","account",new([],[]),null,null),false,null,null,null,HistoryReadable:true,CurrentLog:"log");
        HomeChanges counts=null!; List<HistoryRow> preview=null!; int published=0;
        await HomeHistoryReader.Read(new ScreenHost(CancellationToken.None,Reply),pair,day,ActivityFilter.Today,2,false,(c,p,_)=>{published++;counts=c;preview=p;},CancellationToken.None);
        Check.Require(published==1,"Android Home published "+published+" times");
        // Every upload in the period counts, though only the two newest file rows fit and run boundaries show no row.
        Check.Require(counts[RunHistory.Upload]==3,"Android Home counts: "+counts[RunHistory.Upload]);
        Check.Require(string.Join(",",preview.Select(r=>r.Line.Event.Path))=="b.txt,c.txt","Android Home preview: "+string.Join(",",preview.Select(r=>r.Line.Event.Path)));
        await Follow(outage: false,damaged: true);
        await Unanswered();
        await ReadAgain();
    }

    /// <summary>A read that throws is what makes Home read the pair again: it does so without one usable line, also when every log is damaged, and when the host does not answer about a log.</summary>
    private static async Task Unanswered()
    {
        var day=DateTime.Today;
        var pair=new PairInfo(new("pair","Pair A","/local","/Pair","fixture","account",new([],[]),null,null),false,null,null,null,HistoryReadable:true,CurrentLog:"log");
        foreach(var (running,old) in new[]{(ApiResult.Unreadable,ApiResult.Malformed),(ApiResult.Malformed,ApiResult.Malformed),(ApiResult.Ok,ApiResult.NotReady)}) {
            Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task>? progress)=>Task.FromResult(input is RunLines read
                ? new ApiResult(read.Log=="log"?running:old,new LinePage([],0,null))
                : new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",day.ToUniversalTime(),true),new("old",day.ToUniversalTime(),false)],null)));
            int published=0; bool failed=false;
            try { await HomeHistoryReader.Read(new ScreenHost(default,Reply),pair,day,ActivityFilter.Today,1,false,(_,_,_)=>published++,default); }
            catch(Exception error) when(InlineFolderLoad.Expected(error)) { failed=true; }
            Check.Require(failed && published==0,$"Logs answered {running} and {old}: failed={failed}, published={published}");
        }
    }

    /// <summary>A log that is damaged or gives no answer makes the period partial, which is what Home reads again, whether it is an older log or the line that arrives while Home follows.</summary>
    private static async Task ReadAgain()
    {
        var day=DateTime.Today;
        var pair=new PairInfo(new("pair","Pair A","/local","/Pair","fixture","account",new([],[]),null,null),false,null,null,null,HistoryReadable:true,CurrentLog:"log");
        foreach(var status in new[]{ApiResult.Malformed,ApiResult.Unrepresentable,ApiResult.Unreadable,ApiResult.Missing,ApiResult.Invalid})
        foreach(bool append in new[]{false,true}) {
            int watches=0; // A reader that goes on after the failed line would get the same answer for ever.
            Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task>? progress)=>Task.FromResult(input switch {
                RunLines read=>new ApiResult((append ? read.End!=null : read.Log=="old") ? status : ApiResult.Ok,new LinePage([],0,null)),
                Watch when ++watches==1=>new ApiResult(ApiResult.Ok,new Wake(1,1,true)),
                Watch=>throw new InvalidDataException($"{status}: Home went on following the log"),
                _=>new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("log",day.ToUniversalTime(),true),new("old",day.ToUniversalTime(),false)],null)) });
            var said=new List<bool>();
            await HomeHistoryReader.Read(new ScreenHost(default,Reply),pair,day,ActivityFilter.Today,1,append,(_,_,partial)=>said.Add(partial),default);
            Check.Require(said.SequenceEqual(append ? [false,true] : [true]),$"{status}, append={append}: "+string.Join(" | ",said));
        }
    }

    /// <summary>Follows the running log; <paramref name="damaged"/> adds an older log with a damaged end, which counts its good lines and leaves the period partial.</summary>
    internal static async Task Follow(bool outage,bool damaged=false)
    {
        var day=DateTime.Today;
        var pair=new PairInfo(new("pair","Pair A","/local","/Pair","fixture","account",new([],[]),null,null),false,null,null,null,HistoryReadable:true,CurrentLog:"log");
        List<RunInfo> logs=[new("log",day.ToUniversalTime(),true)];
        LogLineInfo Upload(int hour,string path)=>new(day.AddHours(hour),new(RunEventKind.Effect,"Upload",path,"","Remote"));
        var updates=new List<(long Count,string Newest,bool Partial)>();
        var requests=new Queue<(object Request,object Reply)>();
        Watch Asked(long? position)=>new(0,"pair","log",position){FollowActivity=false};
        var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(ActivityFilter.Today));
        var read=ActivityFilter.PeriodRead("pair","log",ActivityFilter.FileChanges,since,until);
        requests.Enqueue((read,new LinePage([Upload(9,"first.txt")],1,null)));
        if(damaged) {
            logs.Add(new("old",day.ToUniversalTime(),false));
            requests.Enqueue((read with {Log="old"},new ApiResult(ApiResult.Malformed,new LinePage([Upload(8,"old.txt")],1,null))));
        }
        if(outage) {
            requests.Enqueue((Asked(1),new Wake(2,null,false)));
            requests.Enqueue((Asked(null),new Wake(3,null,false)));
        }
        requests.Enqueue((Asked(outage?null:1),new Wake(4,3,true){Closed=true}));
        requests.Enqueue((read with {After=1,End=3},new LinePage([],2,2)));
        requests.Enqueue((read with {After=2,End=3},new LinePage([Upload(10,"last.txt")],3,null)));
        Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task>? progress) {
            if(input is RunList)return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>(logs,null)));
            var expected=requests.Dequeue();
            Check.Require(input.Equals(expected.Request),$"Expected {expected.Request}, got {input}");
            return Task.FromResult(expected.Reply as ApiResult ?? new ApiResult(ApiResult.Ok,expected.Reply));
        }
        await HomeHistoryReader.Read(new ScreenHost(default,Reply),pair,day,ActivityFilter.Today,1,true,
            (counts,rows,partial)=>updates.Add((counts[RunHistory.Upload],rows.Single().Line.Event.Path,partial)),default);
        long old=damaged?1:0;
        Check.Require(requests.Count==0 && updates.SequenceEqual([(old+1,"first.txt",damaged),(old+2,"last.txt",damaged)]),"Home must publish once after draining the final append: "+string.Join(" | ",updates));
    }

    // Counts how often the host opens a log. Home reads through a host of its own for each pair, so a stand-in for the page's host sees none of it.
    private sealed class Openings(string log) : FileObserver(new Java.IO.File(log),FileObserverEvents.Open)
    {
        internal volatile int Count;
        public override void OnEvent(FileObserverEvents e,string? path) { if(e.HasFlag(FileObserverEvents.Open)) Count++; }
    }

    /// <summary>Home reads a pair with a damaged older log once for each status update, and an update of the live activity alone reads nothing. The note ends with the first read of the whole log, and no line counts twice. The same holds for a log that cannot be opened for the moment.</summary>
    internal static async Task DamagedLogIsReadOnce(Instrumentation runner,Main main,TestHost fixture)
    {
        const string torn="torn", later="later", other="pair", moved="later again";
        // Activity goes on reading its pairs while Home is on the screen, and the watcher cannot tell who opens a log.
        void HomeWithActivityOf(string? pair)=>runner.RunOnMainSync(()=>{
            main.PairHistory(pair);
            main.Navigation.SelectedItemId=Resource.Id.tab_home;
        });
        HomeWithActivityOf(other);
        string? Uploads()=>main.Page.FindViewById(Resource.Id.home_uploads_row) is {} row ? (ListRow.Trailing(row).GetChildAt(0) as TextView)?.Text : null;
        var total=0L;
        await UiWait.Rendered(runner,main,()=>long.TryParse(Uploads(),out total),"Home counts before the damaged log");
        // A paused pair with as many whole logs as given; its uploads join the expected total.
        async Task Add(string id,params string[] logs) {
            await fixture.Add(id,"/"+id);
            await StageLimit.Run("the store takes the pause",token=>fixture.Store.Pairs.SetPausedAsync([id],true,token));
            foreach(var log in logs) total+=ScreensTests.SeedActivity(fixture,id,logId:log).Length;
            await ScreensTests.RefreshPairs(runner,main);
        }
        Task Expect(bool partial,string step,long missing=0)=>UiWait.Rendered(runner,main,()=>Uploads()==total-missing+(partial?main.GetString(Resource.String.row_separator)+ClientText.Get(ClientKey.HomePartial):""),step);
        async Task Rename(string name) {
            await StageLimit.Run("the store takes the name",token=>fixture.Store.Pairs.SetNameAsync(torn,name,token));
            await ScreensTests.RefreshPairs(runner,main);
        }
        try {
            var old=ResourceNames.NewId(); var before=total;
            await Add(torn,ResourceNames.NewId(),old);
            await Expect(false,"both logs of the pair");
            var each=(total-before)/2;
            await Add(later,ResourceNames.NewId());
            await Expect(false,"the newest rows are those of another pair");
            var path=new LogFiles().Resolve(fixture.Disk.State,torn,old)!;
            var whole=File.ReadAllBytes(path);
            File.AppendAllText(path,"torn\n");
            // Another name makes Home read this pair again.
            await Rename("torn again");
            await Expect(true,"the good lines of the damaged log with the note");
            // Still damaged, now without a good line: only another read can take its lines from the count.
            File.WriteAllText(path,"torn\n");
            await ScreensTests.RefreshPairs(runner,main);
            await Expect(true,"a status update reads the damaged log again",each);
            File.WriteAllBytes(path,whole);
            using var openings=new Openings(path);
            openings.StartWatching();
            // The live activity comes with the definitions of the last status. The new name of the other pair shows that Home has gone on reading since.
            runner.RunOnMainSync(()=>ShellNavigationTests.Serve(main,[..PairStatusUpdates.MergeLive(main.Pairs,new Dictionary<string,PairLiveStatus>())
                .Select(p=>p.Definition.Id==later ? p with {Definition=p.Definition with {Name=moved}} : p)]));
            await UiWait.Rendered(runner,main,()=>UiWait.Tree(main.Page).OfType<TextView>().FirstOrDefault(v=>v.Id==Resource.Id.row_pair)?.Text==moved,"the other pair is read again");
            await Expect(true,"the note without a status update",each);
            Check.Require(openings.Count==0,"Home read the damaged log again without a status update");
            await ScreensTests.RefreshPairs(runner,main);
            await Expect(false,"the note ends with the next status update");
            await UiWait.Rendered(runner,main,()=>openings.Count!=0,"the host opens the log for the next read");
            openings.StopWatching();
            File.SetUnixFileMode(path,UnixFileMode.None);
            try {
                await Rename("closed");
                await Expect(true,"the other log of the pair, with the note",each);
            } finally { File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite); }
            // Nothing about the pair changes but that its log can be read.
            await ScreensTests.RefreshPairs(runner,main);
            await Expect(false,"both logs after a status update");
        }
        finally {
            foreach(var id in new[]{torn,later}.Where(fixture.Accounts.ContainsKey)) {
                await StageLimit.Run("the store removes the pair",token=>fixture.Store.Pairs.RemoveAsync(id,token));
                fixture.Accounts.Remove(id);
            }
            await ScreensTests.RefreshPairs(runner,main);
            HomeWithActivityOf(null);
        }
    }
}
