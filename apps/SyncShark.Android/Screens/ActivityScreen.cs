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

    private readonly HashSet<(string,string)> watches=[];
    private HistoryPosition[] stable;
    internal HistoryPosition[] Saved=>reading?stable:reader?.AfterAnchor(Position)??queryState.Reading;
    internal int Position=>list?.FirstVisiblePosition??0;
    internal void BuildView() {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading));
        list=new ListView(ui); ui.Page.AddView(list);
        more=new Google.Android.Material.Button.MaterialButton(ui){Text=ui.GetString(Resource.String.more)};
        var footer=new LinearLayout(ui);footer.AddView(more);previous=new Google.Android.Material.Button.MaterialButton(ui);footer.AddView(previous);list.AddFooterView(footer,null,false);
        previous.Visibility=ViewStates.Gone;previous.Click+=(_,_)=>{if(reader.PreviousDay is {} day){queryState.LastDay=day;queryState.Changed();}};
        more.Visibility=ViewStates.Gone;more.Click+=(_,_)=>{
            if(reader.ListingFailed)queryState.Changed();else ui.Run(()=>ReadPage(reader.Fault==null,true),token);
        };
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
        await reader.Discover(pairs.Where(p=>selected==null || selected==p.Definition.Id),span?.GetString(nameof(RunLines.Log)),
            (q,ct)=>new ScreenHost(ct).Request(ScreenHost.Method(nameof(RunList)),q),queryState.Reading,token);
        await ReadPage(false);
        // A running run's detail has no End; on its pair's current log it stays followable until its own terminal marker.
        if(span!=null && end==null && pairs.FirstOrDefault(p=>p.Definition.Id==selected) is {} owner && owner.CurrentLog==span.GetString(nameof(RunLines.Log))){
            reader.Select(owner.Definition.Id,owner.CurrentLog,owner.Definition.Name,true);Watch(owner.Definition.Id,owner.CurrentLog);}
        if(span==null && queryState.LastDay==null)foreach(var p in pairs.Where(p=>p.CurrentLog!=null && (selected==null || selected==p.Definition.Id)))Watch(p.Definition.Id,p.CurrentLog);
    }
    private void Watch(string pair,string log){
        if(!reader.Positions.Any(p=>p.Pair==pair && p.Log==log) || reader.Closed(pair,log) || !watches.Add((pair,log)))return;Paint();
        ui.Run(async()=>{try{await reader.Follow(pair,log,generation,async(w,ct)=>ScreenHost.Value<Wake>(await new ScreenHost(ct).Call(ScreenHost.Method(CommandKeys.HostWatch),w)),Paint,token);}
            finally{watches.Remove((pair,log));if(!token.IsCancellationRequested)Paint();}},token);
    }
    internal void HostChanged(long value){
        if(value==generation || reader==null || queryState.Run!=null || queryState.LastDay!=null || ui.Snapshot.Items==null)return;
        generation=value;queryState.Pairs=ui.Snapshot.Items;ui.Run(async()=>{
            var fresh=ui.Snapshot.Items.Where(p=>p.CurrentLog!=null && (queryState.PairId==null || queryState.PairId==p.Definition.Id)).ToArray();
            foreach(var p in fresh){foreach(var pos in reader.Positions.Where(x=>x.Pair==p.Definition.Id).ToArray()) reader.Select(pos.Pair,pos.Log,p.Definition.Name,pos.Log==p.CurrentLog);
                reader.Select(p.Definition.Id,p.CurrentLog,p.Definition.Name,true);}
            await ReadPage(false);foreach(var p in fresh)Watch(p.Definition.Id,p.CurrentLog);
        },token);
    }
    private async Task ReadPage(bool older,bool explicitRetry=false){if(reading)return;stable=Saved;reading=true;more.Enabled=false;
        try{if(explicitRetry && reader.Fault!=null)reader.Retry();await reader.Page(older,token,Paint);token.ThrowIfCancellationRequested();Paint();
            if(explicitRetry && queryState.Run==null && queryState.LastDay==null)foreach(var p in queryState.Pairs.Where(p=>p.CurrentLog!=null && (queryState.PairId==null || queryState.PairId==p.Definition.Id)))Watch(p.Definition.Id,p.CurrentLog);}finally{reading=false;more.Enabled=true;}}
    private void Paint(){token.ThrowIfCancellationRequested();adapter.Update(list,reader.Rows.ToArray());
        status.Text=reader.Fault!=null?ClientText.Get(ClientKey.ActivityUnreadable):reader.NoMatch?ClientText.Get(ClientKey.ActivityNoMatch):watches.Count==0?ClientText.Get(ClientKey.ActivitySnapshot):ClientText.Format("ActivityFollowing",string.Join(", ",queryState.Pairs.Where(p=>watches.Any(f=>f.Item1==p.Definition.Id)).Select(p=>p.Definition.Name)));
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
