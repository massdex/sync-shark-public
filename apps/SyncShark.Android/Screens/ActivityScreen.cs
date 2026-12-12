using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

/// <summary>Reads bounded pages from each log and follows every active feed while visible.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token)
{
    private string Label(ActivityEntry row) {
        var (line,run,pair) = row;
        return string.Join(separator,new[]{RunLineText.Title(line,run),RunLineText.Subtitle(line,run,device,bin),pair,RunLineText.Size(line),RunLineText.LocalTime(line.At)}.Where(s=>!string.IsNullOrEmpty(s)));
    }
    private readonly ScreenHost host = new(token);
    private readonly string separator = ui.GetString(Resource.String.row_separator);
    private readonly string device = DeviceWords.Device, bin = DeviceWords.Bin;
    private readonly List<HistoryFeed> feeds = []; private readonly List<ActivityEntry> rows = [];
    private long generation; private bool loaded;
    private ActivityRows adapter; private ListView list; private Button more; private TextView status;
    private string Log => queryState.Run?.GetString(nameof(RunLines.Log));
    internal int Position => list?.FirstVisiblePosition ?? 0;
    internal void BuildView() {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading));
        list=new ListView(ui); ui.Page.AddView(list);
        more=new Google.Android.Material.Button.MaterialButton(ui){Text=ui.GetString(Resource.String.more)};
        var footer=new FrameLayout(ui); footer.AddView(more);list.AddFooterView(footer,null,false);
        more.Visibility=ViewStates.Gone;more.Click+=(_,_)=>ui.Run(More,token);
        adapter=new ActivityRows(ui,queryState,Detail);list.Adapter=adapter;

    }
    internal async Task Open(int position) {
        BuildView(); await ReadFeeds();
        if(position!=0) list.SetSelection(position);
        loaded=true;
        if(ui.Snapshot.Generation is {} latest) HostChanged(latest);
        if(!token.IsCancellationRequested) StartFollowing();
    }
    private async Task ReadFeeds() {
        feeds.Clear(); rows.Clear();
        more.Enabled=false;
        var info=ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status),new Empty()));
        generation=info.Generation;
        var pairs=await host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),after=>new PageFrom(after,DefinitionOnly:true)); token.ThrowIfCancellationRequested(); queryState.Pairs=pairs;
        var run=queryState.Run; var selectedLog=Log;
        (DateTimeOffset Since, DateTimeOffset? Until) window = run == null
            ? ActivityFilter.Bounds(DateTime.Today,queryState.Days)
            : (new DateTimeOffset(run.GetLong(nameof(RunLines.Since)),TimeSpan.Zero),
               run.ContainsKey(nameof(RunLines.Until)) ? new DateTimeOffset(run.GetLong(nameof(RunLines.Until)),TimeSpan.Zero) : null);
        var pairId=run?.GetString(nameof(RunLines.Pair)) ?? queryState.PairId;
        foreach(var pair in pairs.Where(p=>pairId==null || p.Definition.Id==pairId)) {
            var logs=await HistoryFeed.Logs(host,pair,selectedLog,window.Since);
            foreach(var log in logs) {
                var query=new RunLines(pair.Definition.Id,log.Log,ShowFiles:selectedLog!=null || queryState.Show!=ActivityFilter.Runs,Since:window.Since,Until:window.Until,RunWindow:selectedLog==null && queryState.Show!=ActivityFilter.DefaultShow,Scope:queryState.Scope);
                var history=new ActivityHistory<ActivityEntry>(log.Current,e=>selectedLog!=null || ActivityMatch.Matches(e,queryState.Operations,queryState.Types));
                var feed=new HistoryFeed(host,query,log.Current,line=>Accept(line,history,pair.Definition.Name),token);
                feeds.Add(feed); await feed.Page();
            }
        }
        for(int n=0;(n<queryState.Reading.Pages || queryState.Search.Length!=0) && feeds.Any(f=>f.More);n++) await NextPages();
        Paint(); more.Enabled=true;
    }
    internal void HostChanged(long value)
    {
        if(!loaded || value<=generation || token.IsCancellationRequested || ui.Snapshot.Items==null) return;
        generation=value;
        // Marker wakes also advance generation. Only different log membership needs a new snapshot.
        var selected=queryState.Run?.GetString(nameof(RunLines.Pair)) ?? queryState.PairId;
        IEnumerable<(string,string,string)> Logs(IEnumerable<PairInfo> pairs) => pairs.Where(p=>selected==null || p.Definition.Id==selected)
            .Select(p=>(p.Definition.Id,p.Definition.Name,p.CurrentLog));
        if(!Logs(queryState.Pairs).SequenceEqual(Logs(ui.Pairs))) queryState.Open();
    }
    private void StartFollowing() {
        foreach(var feed in feeds.Where(f=>f.CanFollow)) ui.Run(()=>feed.Follow(generation,Paint),token);
    }
    private async Task NextPages() { foreach(var f in feeds.Where(f=>f.More).ToArray()) await f.Page(); }
    private async Task More() { more.Enabled=false; try { await NextPages(); queryState.Reading.Pages++; Paint(); } finally { more.Enabled=true; } StartFollowing(); }
    private void Accept(RunLine line,ActivityHistory<ActivityEntry> history,string name) {
        if(Log!=null && line.Event.Kind==RunEventKind.Stage) return;
        var row=history.Project(line,Log==null?queryState.Show:nameof(ClientKey.AllActivity),(l,r)=>new(l,r,name),prior=>rows.Remove(prior));
        if(row==null || queryState.Search.Length!=0 && !line.Text.Contains(queryState.Search,StringComparison.CurrentCultureIgnoreCase) && !Label(row).Contains(queryState.Search,StringComparison.CurrentCultureIgnoreCase)) return;
        line.InsertInto(rows,other=>RunLine.Order(other.Line,line),()=>row);
    }
    private void Paint() {
        adapter.Update(list,rows);
        status.Text=feeds.Any(f=>f.Failed)?ClientText.Get(ClientKey.ActivityUnreadable):rows.Count!=0?string.Empty:queryState.Filtered?ClientText.Get(ClientKey.ActivityNoMatch):ui.GetString(Resource.String.no_recorded_activity);
        status.Visibility=string.IsNullOrEmpty(status.Text)?ViewStates.Gone:ViewStates.Visible;
        more.Visibility=feeds.Any(f=>f.More)?ViewStates.Visible:ViewStates.Gone;
    }
    private void Detail(ActivityEntry row) {
        var line=row.Line; var run=row.Run;
        var dialog=DetailSheet.Create(ui,RunLineText.Title(line,run),out var body,out var actions);
        int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Field(ClientKey.ActivityOutcome,RunLineText.Subtitle(line,run,device,bin));
        Field(ClientKey.Pair,row.Pair);
        if(run!=null) Field(ClientKey.RunStarted,RunLineText.LocalTime(run.Start));
        Field(ClientKey.ActivityTime,RunLineText.LocalTime(line.At)); Field(ClientKey.ActivitySize,RunLineText.Size(line));
        Field(ClientKey.RelativePath,line.Event.Path); Field(ClientKey.ActivityDetails,RunLineText.Detail(line,run));
        void Field(ClientKey key,string value) {
            if(string.IsNullOrEmpty(value))return;
            var label=ui.Label(ClientText.Get(key),body); label.SetPadding(0,gap,0,0);
            label.SetTextAppearance(Resource.Style.ActivityMetadata);
            var primary=ui.Label(value,body); primary.SetTextAppearance(Resource.Style.HomeRowLabel); primary.SetTextIsSelectable(true);
        }
        if (run != null) { var events = new Google.Android.Material.Button.MaterialButton(ui) {Text=ui.GetString(Resource.String.run_events)};
            actions.AddView(events); events.Click+=(_,_)=>{dialog.Dismiss();queryState.DrillDown(line,run);}; }
        dialog.Show();
    }
}
