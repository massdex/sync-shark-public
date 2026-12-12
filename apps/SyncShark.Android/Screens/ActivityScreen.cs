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

/// <summary>Renders a shared history page and follows each selected current log while visible.</summary>
internal sealed class ActivityScreen(Main ui, HistoryPage queryState, CancellationToken token)
{
    private readonly ScreenHost host=new(token);
    private static readonly int PageSize=global::SyncShark.Core.Contracts.SettingsParser.Load().StoragePageSize;
    private ActivityRows adapter; private ListView list; private Button more,previous; private TextView status;
    private ActivityReader reader; private long generation; private bool reading;
    internal ActivityReader Reader=>reader;

    private readonly HashSet<(string,string)> watches=[];
    private HistoryPosition[] stable;
    // The first visible row is the scroll anchor: a recreated view starts at it and delivers the rows after it once.
    internal HistoryPosition[] Saved=>reading?stable:reader?.AfterAnchor((list?.FirstVisiblePosition??0)-1)??queryState.Reading;
    internal void BuildView() {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading));
        list=new ListView(ui); ui.Page.AddView(list);
        more=new Google.Android.Material.Button.MaterialButton(ui){Text=ui.GetString(Resource.String.more)};
        var footer=new LinearLayout(ui);footer.AddView(more);previous=new Google.Android.Material.Button.MaterialButton(ui);footer.AddView(previous);list.AddFooterView(footer,null,false);
        previous.Visibility=ViewStates.Gone;previous.Click+=(_,_)=>{if(reader.PreviousDay is {} day){queryState.LastDay=day;queryState.Changed();}};
        more.Visibility=ViewStates.Gone;more.Click+=(_,_)=>ui.Run(()=>ReadPage(reader.Fault==null,true),token);
        adapter=new ActivityRows(ui,queryState,Detail);list.Adapter=adapter;

    }
    internal async Task Open() {
        BuildView();var info=ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status),new Empty()));generation=info.Generation;
        var (since,until)=ActivityFilter.Bounds(queryState.LastDay??DateTime.Today,queryState.Days);var span=queryState.Run;
        var run=span==null?null:System.Text.Json.JsonSerializer.Deserialize<RunHistory>(span.GetString(nameof(RunHistory)));
        long? end=span!=null && span.ContainsKey(nameof(RunLines.End))?span.GetLong(nameof(RunLines.End)):null;
        reader=new(new(since,until,queryState.Show,queryState.Search,queryState.Operations,queryState.Types,queryState.Scope,Span:run,SpanEnd:end),
            PageSize,DeviceWords.Device,DeviceWords.Bin,(q,ct)=>new ScreenHost(ct).Request(ScreenHost.Method(nameof(RunLines)),q));
        var pairs=await host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList),a=>new PageFrom(a));token.ThrowIfCancellationRequested();queryState.Pairs=pairs;
        var selected=span?.GetString(nameof(RunLines.Pair))??queryState.PairId;
        await reader.Discover(pairs.Where(p=>selected==null || selected==p.Definition.Id),span?.GetString(nameof(RunLines.Log)),ListLogs,queryState.Reading,token);
        await ReadPage(false);
        foreach(var (pair,log) in Live())Watch(pair,log);
    }
    private void Watch(string pair,string log){
        if(!reader.Positions.Any(p=>p.Pair==pair && p.Log==log) || reader.Closed(pair,log) || !watches.Add((pair,log)))return;Paint();
        ui.Run(async()=>{try{await reader.Follow(pair,log,generation,async(w,ct)=>ScreenHost.Value<Wake>(await new ScreenHost(ct).Call(ScreenHost.Method(CommandKeys.HostWatch),w)),Paint,token);}
            finally{watches.Remove((pair,log));if(!token.IsCancellationRequested)Paint();}},token);
    }
    private static Task<ApiResult> ListLogs(RunList query,CancellationToken ct)=>new ScreenHost(ct).Request(ScreenHost.Method(nameof(RunList)),query);
    /// <summary>Every view takes the pairs' current names and log roles; only the latest view also starts a rotated pair's new current log.</summary>
    internal void HostChanged(long value){
        if(value==generation || reader==null || ui.Snapshot.Items==null)return;
        generation=value;queryState.Pairs=ui.Snapshot.Items;var latest=queryState.Run==null && queryState.LastDay==null;ui.Run(async()=>{
            foreach(var p in queryState.Pairs)foreach(var pos in reader.Positions.Where(x=>x.Pair==p.Definition.Id).ToArray())reader.Select(pos.Pair,pos.Log,p.Definition.Name,pos.Log==p.CurrentLog);
            if(!latest){Paint();return;}
            var fresh=Followed().ToArray();
            foreach(var p in fresh)reader.Select(p.Definition.Id,p.CurrentLog,p.Definition.Name,true);
            await ReadPage(false);foreach(var p in fresh)Watch(p.Definition.Id,p.CurrentLog);
        },token);
    }
    /// <summary>The logs this view follows, the same on open and on Retry: the latest view follows each selected pair's current log;
    /// a run detail follows its own log while that log is current, until its own end marker closes it (Watch skips a closed source).</summary>
    private IEnumerable<(string Pair,string Log)> Live()=>queryState.Run is {} span
        ? queryState.Pairs.Where(p=>p.Definition.Id==span.GetString(nameof(RunLines.Pair)) && p.CurrentLog==span.GetString(nameof(RunLines.Log))).Select(p=>(p.Definition.Id,p.CurrentLog!))
        : queryState.LastDay==null ? Followed().Select(p=>(p.Definition.Id,p.CurrentLog!)) : [];
    private IEnumerable<PairInfo> Followed()=>queryState.Pairs.Where(p=>p.CurrentLog!=null && (queryState.PairId==null || queryState.PairId==p.Definition.Id));
    private async Task ReadPage(bool older,bool explicitRetry=false){if(reading)return;stable=Saved;reading=true;more.Enabled=false;
        try{if(explicitRetry){
                // A listing retry lists only the failed pairs again; rows already shown stay.
                if(reader.ListingFailed)await reader.Discover(queryState.Pairs.Where(p=>reader.FailedListings.Contains(p.Definition.Id)).ToArray(),null,ListLogs,null,token);
                if(reader.Fault!=null)reader.Retry();}
            await reader.Page(older,token,Paint);token.ThrowIfCancellationRequested();Paint();
            if(explicitRetry)foreach(var (pair,log) in Live())Watch(pair,log);}finally{reading=false;more.Enabled=true;}}
    private void Paint(){token.ThrowIfCancellationRequested();adapter.Update(list,reader.Rows.ToArray());
        status.Text=reader.Fault!=null?ClientText.Get(ClientKey.ActivityUnreadable):reader.Searching?ClientText.Get(ClientKey.ActivityReading):reader.NoMatch?ClientText.Get(ClientKey.ActivityNoMatch):watches.Count==0?ClientText.Get(ClientKey.ActivitySnapshot):ClientText.Format("ActivityFollowing",string.Join(", ",queryState.Pairs.Where(p=>watches.Any(f=>f.Item1==p.Definition.Id)).Select(p=>p.Definition.Name)));
        status.Visibility=status.Text.Length==0?ViewStates.Gone:ViewStates.Visible;
        more.Text=reader.Fault!=null?ClientText.Get(ClientKey.CheckAgain):ui.GetString(Resource.String.more);
        previous.Text=reader.PreviousDay?.ToShortDateString();previous.Visibility=reader.PreviousDay!=null?ViewStates.Visible:ViewStates.Gone;
        more.Visibility=reader.OlderAvailable || reader.Fault!=null?ViewStates.Visible:ViewStates.Gone;
    }
    private void Detail(HistoryRow row) {
        var line=row.Line; var run=row.Run;
        var dialog=DetailSheet.Create(ui,RunLineText.Title(line,run),out var body,out var actions);
        int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Field(ClientKey.ActivityOutcome,RunLineText.Subtitle(line,run,DeviceWords.Device,DeviceWords.Bin));
        Field(ClientKey.Pair,row.PairName);
        if(run!=null) Field(ClientKey.RunStarted,RunLineText.LocalTime(run.Start));
        Field(ClientKey.ActivityTime,RunLineText.LocalTime(line.At)); Field(ClientKey.ActivitySize,RunLineText.Size(line));
        Field(ClientKey.RelativePath,line.Event.Path); Field(ClientKey.ActivityDetails,RunLineText.Detail(line,run));
        void Field(ClientKey key,string value) {
            if(string.IsNullOrEmpty(value))return;
            var label=ui.Label(ClientText.Get(key),body); label.SetPadding(0,gap,0,0);
            label.SetTextAppearance(Resource.Style.ActivityMetadata);
            var primary=ui.Label(value,body); primary.SetTextAppearance(Resource.Style.TextAppearance_Material3_BodyMedium); primary.SetTextIsSelectable(true);
        }
        if (run != null) { var events = new Google.Android.Material.Button.MaterialButton(ui) {Text=ui.GetString(Resource.String.run_events)};
            actions.AddView(events); events.Click+=(_,_)=>{dialog.Dismiss();queryState.DrillDown(line,run);}; }
        dialog.Show();
    }
}
