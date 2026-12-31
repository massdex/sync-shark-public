using System.Text.Json;
using Android.App;
using Android.Views;
using Android.Widget;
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
            Check.Require(ActivityClient.AcceptScroll(input, page.Next, above), "Healthy activity window rejected");
            return page;
        }
        var first = await ReadWindow(open, names[..^1]);
        Check.Require(first.OlderAvailable, "older hit not advertised");
        var projected=first.Rows[0] with {Line=first.Rows[0].Line with {RecordStart=null,RecordEnd=null,At=null,
            Event=first.Rows[0].Line.Event with {Outcome=LogLine.InProgressOutcome}}};
        var mixed=ActivityReader.Display([projected],first.Rows,first.Rows.Length,false);
        Check.Require(mixed[0].Line.IsWorking && mixed[1]==first.Rows[0] && mixed[0].Line.DisplayKey!=mixed[1].Line.DisplayKey,"Working key hid an equal-sequence effect");
        var seam=ActivityClient.ScrollRequest(first.Next,ActivityRead.Older,1,above,mixed);
        Check.Require(seam.Action==ActivityRead.Progress && seam.Before==projected.Line.Sequence && seam.Anchor==null && above.Count==0,"Working movement consumed history");
        var down = ActivityClient.ScrollRequest(first.Next, ActivityRead.Older, first.Rows.Length - 1, above);
        var last = await ReadWindow(down, names[1..]);
        Check.Require(!last.OlderAvailable && above.Single() == first.Next.Anchor![0], "short final move");
        var up = ActivityClient.ScrollRequest(last.Next, ActivityRead.Newer, last.Rows.Length, above);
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
        await ReadWindow(ActivityClient.ScrollRequest(returned.Next, ActivityRead.Older, 1, above), names[1..]);
    }

    /// <summary>The shared list binds a reused row in place, and keeps the next surviving row still when the first one on screen goes. New bytes of a running file
    /// are shown in its row, and the list is not filled again, which would end a scroll.</summary>
    internal static async Task Rows(Instrumentation runner,Main main)
    {
        const int above=3;
        HistoryRow Row(int i)=>new(new RunLine(i,"pair","log",DateTimeOffset.UnixEpoch.AddSeconds(i),
            new(RunEventKind.Effect,nameof(Op.Upload),i+".txt","",nameof(Side.Remote))),null,"Pair A");
        var items=Enumerable.Range(1,ScreenHost.PageSize).Select(Row).ToArray();
        // Any request but the opening one keeps the place of a list that was scrolled.
        var later=new ActivityRequest(ActivityRead.Newer,new(DateTime.Today,DateTime.Today.AddDays(1),ActivityFilter.FileChanges,"",[],[]));
        FrameLayout host=null!; ListView list=null!; CountedRows rows=null!;
        runner.RunOnMainSync(()=>{
            host=main.FindViewById<FrameLayout>(global::Android.Resource.Id.Content)!;
            list=new ListView(main);
            rows=new CountedRows(main);
            rows.Update(list,items);
            var view=(ViewGroup)rows.GetView(0,null!,list);
            int moved=0;
            view.ChildViewRemoved+=(_,_)=>moved++;
            rows.GetView(1,view,list);
            Check.Require(moved==0 && view.ChildCount==1 && view.FindViewById<TextView>(Resource.Id.row_title)!.Text=="2.txt","A reused row left its place to be bound");
            list.Adapter=rows;
            host.AddView(list,host.Width,host.Height/2);
        });
        try {
            await Drawn(()=>list.ChildCount>1);
            runner.RunOnMainSync(()=>list.SetSelectionFromTop(above,-list.GetChildAt(0)!.Height/2));
            await Drawn(()=>list.FirstVisiblePosition==above && list.GetChildAt(0)!.Top<0);
            int top=0;
            runner.RunOnMainSync(()=>{
                top=list.GetChildAt(1)!.Top;
                items=items.Where((_,i)=>i!=above).ToArray();
                rows.Update(list,items,later);
            });
            await Drawn(()=>!list.IsLayoutRequested);
            runner.RunOnMainSync(()=>{
                var next=list.GetChildAt(above-list.FirstVisiblePosition)!;
                Check.Require(next.FindViewById<TextView>(Resource.Id.row_title)!.Text==above+2+".txt" && next.Top==top,"The surviving row moved");
            });
            const long size=1000;
            HistoryRow Running(long done)=>items[0] with {Line=new RunLine(ScreenHost.PageSize+1,"pair","log",null,
                new RunEvent(RunEventKind.Effect,nameof(Op.Upload),"running.txt","",LogLine.InProgressOutcome) {Size=size}) {BytesDone=done}};
            HistoryRow[] history=items;
            runner.RunOnMainSync(()=>rows.Update(list,[Running(0),..history],later));
            await Drawn(()=>rows.Count==history.Length+1);
            runner.RunOnMainSync(()=>list.SetSelectionFromTop(0,-list.GetChildAt(0)!.Height/2));
            await Drawn(()=>list.FirstVisiblePosition==0 && list.GetChildAt(0)!.Top<0);
            runner.RunOnMainSync(()=>{
                top=list.GetChildAt(0)!.Top;
                int filled=rows.Filled;
                rows.Update(list,[Running(size/2),..history],later);
                var bar=list.GetChildAt(0)!.FindViewById<ProgressBar>(Resource.Id.row_progress)!;
                Check.Require(rows.Filled==filled && bar.Progress==bar.Max/2,$"New bytes filled the list {rows.Filled-filled} times and show {bar.Progress} of {bar.Max}");
            });
            await Drawn(()=>true);
            runner.RunOnMainSync(()=>Check.Require(list.FirstVisiblePosition==0 && list.GetChildAt(0)!.Top==top,"New bytes moved the list"));
        } finally { runner.RunOnMainSync(()=>host.RemoveView(list)); }

        Task Drawn(Func<bool> ready)=>UiWait.Rendered(runner,main,()=>!list.IsLayoutRequested && ready(),nameof(Rows));
    }

    /// <summary>Equal waits of one pair and day that follow each other stand in one row; a new day has its heading below the last row before it; a failed row says why in red.</summary>
    internal static void Days(Main main)
    {
        DateTimeOffset noon=new(DateTime.Today.AddHours(12)); string list_folder=global::SyncShark.Dropbox.DropboxProtocol.ListFolder;
        HistoryRow Wait(int i,DateTimeOffset at,string what,string pair="a")=>new(new RunLine(i,pair,"log",at,new(RunEventKind.Wait,what,"","","Transient")),null,pair);
        HistoryRow[] rows=[Wait(9,noon,list_folder),Wait(8,noon.AddMinutes(-1),list_folder),Wait(7,noon.AddMinutes(-2),list_folder),
            Wait(6,noon.AddMinutes(-3),""),Wait(5,noon.AddMinutes(-4),list_folder),Wait(4,noon.AddMinutes(-5),list_folder,"b"),Wait(3,noon.AddDays(-1),list_folder,"b"),
            new(new RunLine(2,"a","log",noon.AddDays(-1).AddMinutes(-1),new(RunEventKind.Failed,nameof(Op.Upload),"folder/a.txt","FailDropboxNoPermission; HttpRequestException: 403","Failed")),null,"a")];
        var list=new ListView(main); var table=new ActivityRows(main,null!,_=>{});
        table.Update(list,rows);
        Check.Require(table.Count==6 && table[0]==rows[0] && table[1]==rows[3],"Joined "+table.Count);
        var first=table.GetView(0,null!,list)!;
        TextView Part(View row,int id)=>row.FindViewById<TextView>(id)!;
        Check.Require(Part(first,Resource.Id.row_title).Text==ClientText.Get(ClientKey.ActivityListingWait) &&
            Part(first,Resource.Id.row_detail).Text==ClientText.Format(ClientKey.WaitBegan,3,noon.AddMinutes(-2).LocalDateTime.ToShortTimeString()) &&
            Part(first,Resource.Id.row_time).Text!.StartsWith(ClientText.Get(ClientKey.LastStart),StringComparison.Ordinal),"The joined wait says: "+Part(first,Resource.Id.row_detail).Text);
        // One older wait joins while the newest stays: the row it was drawn in must count again.
        HistoryRow[] more=[..rows[..3],Wait(1,noon.AddMinutes(-2).AddSeconds(-1),list_folder),..rows[3..]];
        table.Update(list,more);
        Check.Require(Part(table.GetView(0,first,list)!,Resource.Id.row_detail).Text!.Contains("4") && table.Reads(1,true)==4 && table.Reads(1,false)==1 && table.Reads(table.Count,true)==more.Length,"The count of a joined wait is old");
        Check.Require(((ViewGroup)table.GetView(2,null!,list)!).ChildCount==1 && ((ViewGroup)table.GetView(3,null!,list)!).GetChildAt(1) is TextView {Visibility:ViewStates.Visible} heading &&
            heading.Text==ClientText.Get(ClientKey.Yesterday),"The heading of a day");
        var failed=table.GetView(5,null!,list)!; var reason=Part(failed,Resource.Id.row_detail);
        int red=Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorError,nameof(Days));
        Check.Require(Part(failed,Resource.Id.row_title).Text=="a.txt" && reason.Text==ClientText.Get("NoticeShortFailDropboxNoPermission") &&
            reason.CurrentTextColor==red,"The failed row says: "+reason.Text);
        Check.Require(Part(table.GetView(1,failed,list)!,Resource.Id.row_detail).CurrentTextColor!=red,"A reused row kept its red words");
        Bindings(main);
    }

    // Every row is bound once, at the place the list already knows: no row is looked for among the others.
    private static void Bindings(Main main)
    {
        var noon=new DateTimeOffset(DateTime.Today.AddHours(12));
        foreach(var (kind,what) in new[]{(RunEventKind.Effect,nameof(Op.Upload)),(RunEventKind.Wait,global::SyncShark.Dropbox.DropboxProtocol.ListFolder)}) {
            var list=new ListView(main); var table=new CountedRows(main);
            // A wait of another pair joins no other wait.
            table.Update(list,Enumerable.Range(1,ScreenHost.PageSize).Select(i=>new HistoryRow(new RunLine(i,"pair"+i,"log",noon,new(kind,what,i+".txt","","")),null,"pair"+i)).ToArray());
            var view=table.GetView(0,null!,list)!; int bound=0;
            view.FindViewById<TextView>(Resource.Id.row_detail)!.AfterTextChanged+=(_,_)=>bound++;
            table.Keys=0;
            for(int i=1;i<table.Count;i++) table.GetView(i,view,list);
            Check.Require(table.Count==ScreenHost.PageSize && table.Keys==0 && bound==table.Count-1,$"{kind}: {table.Count} rows, {table.Keys} keys compared, {bound} bindings");
        }
    }
    private sealed class CountedRows(Main main) : ActivityRows(main,null!,_=>{})
    {
        internal int Keys, Filled;
        public override void NotifyDataSetChanged() { Filled++; base.NotifyDataSetChanged(); }
        protected override (bool,string?,string?,long) Key(HistoryRow r) { Keys++; return base.Key(r); }
    }

    internal static async Task Run(Outage outage)
    {
        using var stop=new CancellationTokenSource();
        var watches=new List<Watch>(); var reads=new List<RunLines>(); var accepted=new List<RunLine>(); int published=0;
        Task<ApiResult> Reply(string method,object input,CancellationToken token,Func<JsonElement,Task>? progress)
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
            try { await feed.Follow(()=>published++).WaitAsync(token); return false; }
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
