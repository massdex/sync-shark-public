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

namespace SyncShark.Android.Screens;

/// <summary>Reads bounded pages from each log and appends only the active feed while visible.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token)
{
    private string Label(ActivityEntry row) {
        var (line,run,pair) = row;
        return string.Join(separator,new[]{RunLineText.Title(line,run),RunLineText.Subtitle(line,run,device,bin),pair,RunLineText.Size(line),RunLineText.LocalTime(line.At)}.Where(s=>!string.IsNullOrEmpty(s)));
    }
    private sealed class Feed(RunLines query, string name, bool current, ActivityHistory<ActivityEntry> history) {
        internal RunLines Query = query; internal readonly string Name = name; internal readonly bool Current = current;
        internal readonly ActivityHistory<ActivityEntry> History = history; internal long Sequence, Position; internal bool More;
    }
    private readonly ScreenHost host = new(token);
    private readonly string separator = ui.GetString(Resource.String.row_separator);
    private readonly string device = ui.GetString(Resource.String.editor_phone), bin = ui.GetString(Resource.String.editor_bin);
    private readonly List<Feed> feeds = []; private readonly List<ActivityEntry> rows = [];
    private long generation; private bool following, usesShellWatch;
    private ActivityRows adapter; private ListView list; private Button more; private TextView status; private bool failed;
    private string Log => queryState.Run?.GetString(nameof(RunLines.Log));
    internal int Position => list?.FirstVisiblePosition ?? 0;
    internal void BuildView(int? searchCursor) {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        var search=EditorInput.Add(ui,ui.Page,ClientText.Get(ClientKey.ActivitySearch),queryState.Search);
        if(searchCursor is {} cursor){search.RequestFocus(); search.SetSelection(Math.Clamp(cursor,Index.Start.Value,search.Text.Length));}
        if (Log == null) queryState.AddControls();
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading));
        list=new ListView(ui); ui.Page.AddView(list);
        more=new Google.Android.Material.Button.MaterialButton(ui){Text=ui.GetString(Resource.String.more)};
        var footer=new FrameLayout(ui); footer.AddView(more); list.AddFooterView(footer,null,false);
        more.Visibility=ViewStates.Gone; more.Click+=(_,_)=>ui.Run(More,token);
        adapter=new ActivityRows(ui,rows,separator,device,bin); list.Adapter=adapter;
        list.ItemClick+=(_,e)=>{if(e.Position<rows.Count)Detail(rows[e.Position]);};
        search.TextChanged+=(_,_)=>queryState.SearchFor(search.Text ?? string.Empty,search.SelectionStart);
    }
    internal async Task Open(int position,int? searchCursor) {
        BuildView(searchCursor);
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
            // The selected log is already known; its file time is not the timestamp of its events.
            if (selectedLog!=null) await ReadLog(selectedLog,pair.CurrentLog==selectedLog);
            else {
                var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair.Definition.Id,after,window.Since));
                token.ThrowIfCancellationRequested();
                foreach(var log in logs.Where(l=>l.PreviousUtc==null)) await ReadLog(log.Log,log.Current);
            }

            Task ReadLog(string id,bool current) {
                var query=new RunLines(pair.Definition.Id,id,ShowFiles:selectedLog!=null || queryState.Show!=ActivityFilter.Runs,Since:window.Since,Until:window.Until,RunWindow:selectedLog==null && queryState.Show!=ActivityFilter.DefaultShow,Scope:queryState.Scope);
                var feed=new Feed(query,pair.Definition.Name,current,new(current,e=>selectedLog!=null || ActivityMatch.Matches(e,queryState.Operations,queryState.Types)));
                feeds.Add(feed); return Page(feed);
            }
        }
        for(int n=0;(n<queryState.Reading.Pages || queryState.Scope==null && queryState.Search.Length!=0) && feeds.Any(f=>f.More);n++) await NextPages();
        Paint(); list.SetSelection(position);
        await StartFollowing();
    }
    // With no live log there is no offset to watch: the shell already observes this host generation.
    internal void HostChanged(long value)
    {
        if (usesShellWatch && value != generation && !token.IsCancellationRequested) queryState.Open();
    }
    private async Task StartFollowing() {
        var active=feeds.FirstOrDefault(f=>f.Current);
        if(following || failed || active?.More==true || Log!=null && active==null) return;
        if (active == null) {
            usesShellWatch = true;
            if (ui.Snapshot.Generation is {} current && current > generation) HostChanged(current);
            return;
        }
        following=true;
        while(!token.IsCancellationRequested) {
            var next=await Follow(active,generation); if(next==null || failed) return; generation=next.Value;
        }
    }
    private async Task<long?> Follow(Feed feed,long generation) {
        var wake=ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch),new Watch(generation,feed?.Query.Pair,feed?.Query.Log,feed?.Position)));
        token.ThrowIfCancellationRequested();
        if(feed==null || !wake.Available || wake.Generation!=generation) { queryState.Open(); return null; }
        if(wake.Position is {} end && end!=feed.Position) {
            feed.Query=feed.Query with {After=feed.Position,End=end}; do { await Page(feed); } while(feed.More); Paint();
        }
        return wake.Generation;
    }
    private async Task NextPages() { foreach(var f in feeds.Where(f=>f.More).ToArray()) await Page(f); }
    private async Task More() { more.Enabled=false; try { await NextPages(); queryState.Reading.Pages++; Paint(); } finally { more.Enabled=true; } await StartFollowing(); }
    private async Task Page(Feed f) {
        var reply=await host.Request(ScreenHost.Method(nameof(RunLines)),f.Query); token.ThrowIfCancellationRequested();
        if(!reply.IsOk()) { failed=true; f.More=false; return; }
        var page=ScreenHost.Value<LinePage>(reply.Value);
        foreach(var item in page.Items) {
            var line=new RunLine(++f.Sequence,f.Query.Pair,f.Query.Log,item.At,item.Event);
            if(Log!=null && item.Event.Kind==RunEventKind.Stage) continue;
            var row=f.History.Project(line,Log==null?queryState.Show:nameof(ClientKey.AllActivity),(l,r)=>new(l,r,f.Name),prior=>rows.Remove(prior));
            if(row==null || queryState.Scope==null && queryState.Search.Length!=0 && !line.Text.Contains(queryState.Search,StringComparison.CurrentCultureIgnoreCase) && !Label(row).Contains(queryState.Search,StringComparison.CurrentCultureIgnoreCase)) continue;
            line.InsertInto(rows,other=>RunLine.Order(other.Line,line),()=>row);
        }
        f.Position=page.Position; f.More=page.Next!=null; f.Query=f.Query with {After=page.Next??page.Position,End=page.End??f.Query.End};
    }
    private void Paint() {
        var pos=Position; var top=list.GetChildAt(0)?.Top??0;
        adapter.NotifyDataSetChanged(); list.SetSelectionFromTop(pos,top);
        status.Text=failed?ClientText.Get(ClientKey.ActivityUnreadable):rows.Count!=0?string.Empty:ActivityFilter.IsActive(queryState.Show,queryState.Period,queryState.PairId)||queryState.Search.Length!=0||queryState.Operations.Count!=0||queryState.Types.Count!=0?ClientText.Get(ClientKey.ActivityNoMatch):ui.GetString(Resource.String.no_recorded_activity);
        more.Visibility=feeds.Any(f=>f.More)?ViewStates.Visible:ViewStates.Gone;
    }
    private static string Stamp(DateTimeOffset? at) => at is {} value ? System.Xml.XmlConvert.ToString(value.ToLocalTime()) : null;
    private void Detail(ActivityEntry row) {
        var line=row.Line; var run=row.Run;
        var dialog = new Google.Android.Material.BottomSheet.BottomSheetDialog(ui);
        var scroll = new ScrollView(ui); var body = new LinearLayout(ui) { Orientation = Orientation.Vertical };
        int gap = ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter); body.SetPadding(gap,gap,gap,gap); scroll.AddView(body);
        ui.Label(RunLineText.Title(line,run),body).SetTextAppearance(Resource.Style.SectionTitle);
        foreach (var word in new[]{row.Pair,line.Event.Path,RunLineText.Subtitle(line,run,device,bin),RunLineText.Detail(line,run),Stamp(run?.Start),Stamp(line.At),RunLineText.Size(line)}.Where(s=>!string.IsNullOrEmpty(s))) ui.Label(word,body);
        if (run != null) { var events = new Google.Android.Material.Button.MaterialButton(ui) {Text=ui.GetString(Resource.String.run_events)};
            body.AddView(events); events.Click+=(_,_)=>{dialog.Dismiss();queryState.DrillDown(line,run);}; }
        dialog.SetContentView(scroll); dialog.Show();
    }
}
