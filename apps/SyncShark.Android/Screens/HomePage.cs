using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using SyncShark.Cli.Shared.Api;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Visible Home scope, its current facts, and completed changes for the selected period.</summary>
internal sealed class HomePage(Main ui,Bundle state)
{
    private string selected=state?.GetString(nameof(selected)),period=state?.GetString(nameof(period)) ?? ActivityFilter.Today;
    private int top=state?.GetInt(nameof(top)) ?? 0;
    private CancellationTokenSource reads;
    private IReadOnlyList<PairInfo> shown;
    private TextView status, heading;
    private Spinner picker;
    private LinearLayout actions;
    private View banner;
    private Button pause;
    private StableRows<int,(int Key,string Label,string Value)> totals;
    private DateTime day;
    private static readonly (string Value,ClientKey Label)[] Periods=[(ActivityFilter.Today,ClientKey.Today),(ActivityFilter.SevenDays,ClientKey.ActivityWeek),(ActivityFilter.ThirtyDays,ClientKey.ActivityMonth)];
    private static string T(ClientKey key)=>ClientText.Get(key);
    private PairInfo Pair=>selected==null?null:shown.FirstOrDefault(p=>p.Definition.Id==selected);
    private IEnumerable<PairInfo> Scope(IEnumerable<PairInfo> pairs)=>pairs.Where(p=>selected==null || p.Definition.Id==selected);
    internal Bundle Store(){var b=new Bundle();b.PutString(nameof(selected),selected);b.PutString(nameof(period),period);b.PutInt(nameof(top),Position);return b;}
    private int Position=>shown!=null && ui.Page?.Parent is ScrollView scroll?scroll.ScrollY:top;
    internal void Stop(){top=Position; Cancel();shown=null;}
    private void Cancel(){reads?.Cancel();reads?.Dispose();reads=null;}
    internal void Open(){Stop();Update();}
    internal void Update()
    {
        var before=shown; var pairs=ui.Snapshot.Items;
        if(pairs==null){
            Stop();ui.StartPage(ui.GetString(Resource.String.home_tab)); HealthBanner();
            ui.Label(ui.Snapshot.Failed?T(ClientKey.Unavailable):ui.GetString(Resource.String.loading_pairs));
            if(ui.Snapshot.Failed)ui.Button(ui.GetString(Resource.String.refresh),ui.Snapshot.Refresh);return;
        }
        var previous=selected; shown=pairs; if(Pair==null) selected=null;
        if(before==null) Build();
        else {
            if(!before.Select(p=>(p.Definition.Id,p.Definition.Name)).SequenceEqual(pairs.Select(p=>(p.Definition.Id,p.Definition.Name)))) UpdatePicker();
            if(previous!=selected || day!=DateTime.Today || !Scope(before).Select(p=>(p.Definition.Id,p.CurrentLog,p.HistoryReadable)).SequenceEqual(Scope(pairs).Select(p=>(p.Definition.Id,p.CurrentLog,p.HistoryReadable)))) Reload();
        }
        PaintStatus(); PaintBanner();
    }
    private void HealthBanner(){banner=ui.Button(ui.GetString(Resource.String.health_badge),()=>HealthActivity.Open(ui)); PaintBanner();}
    private void PaintBanner()=>banner.Visibility=HealthChecks.Read(ui).Any(r=>r.Level==Resource.String.health_problem)?ViewStates.Visible:ViewStates.Gone;
    private LinearLayout Card(string title)
    {
        var card=new Google.Android.Material.Card.MaterialCardView(ui);int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        ui.Page.AddView(card,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent){BottomMargin=gap});
        var body=new LinearLayout(ui){Orientation=Orientation.Vertical};body.SetPadding(gap,gap,gap,gap);card.AddView(body);
        ui.Label(title,body).SetTextAppearance(Resource.Style.SectionTitle);return body;
    }
    private void Build()
    {
        ui.StartPage(ui.GetString(Resource.String.home_tab));
        int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);ui.Page.SetPadding(gap,0,gap,gap);
        picker=new Spinner(ui){Id=Resource.Id.home_pair_picker,ContentDescription=T(ClientKey.SelectedPairLabel)};ui.Page.AddView(picker);UpdatePicker();
        picker.ItemSelected+=(_,e)=>{
            if(!picker.IsAttachedToWindow || e.Parent!=picker || e.Position!=picker.SelectedItemPosition || shown==null) return;
            var id=e.Position>0 ? shown[e.Position-1].Definition.Id : null;
            if(id!=selected){selected=id;Reload();PaintStatus();}
        };
        var overview=Card(ui.GetString(Resource.String.pair_overview));heading=(TextView)overview.GetChildAt(0);
        status=ui.Label(string.Empty,overview);actions=new LinearLayout(ui);overview.AddView(actions);
        void Add(string text,bool sync){var b=new MaterialButton(ui){Text=text};actions.AddView(b);b.Click+=(_,_)=>{if(Pair is {} p)ui.Command(p,sync);};if(!sync)pause=b;}
        Add(ui.GetString(Resource.String.sync_now),true);Add(string.Empty,false);
        var changes=Card(T(ClientKey.HomeChanges));
        Choice(changes,T(ClientKey.ActivityPeriod),Periods.Select(p=>T(p.Label)).ToArray(),Array.FindIndex(Periods,p=>p.Value==period),i=>{if(period!=Periods[i].Value){period=Periods[i].Value;Reload();}});
        var column=new LinearLayout(ui){Orientation=Orientation.Vertical};changes.AddView(column);HealthBanner();
        totals=new(column,x=>x.Key,x=>{
            var row=ListRow.Create(column);row.FindViewById(Resource.Id.row_detail).Visibility=ViewStates.Gone;
            if(x.Key==SyncShark.Cli.Shared.RunHistory.Upload)row.Id=Resource.Id.home_uploads_row;
            ListRow.Trailing(row).AddView(new TextView(ui));row.Focusable=true;row.Click+=(_,_)=>ui.ShowChanges(selected,period,x.Key);return row;
        },(row,x)=>{ListRow.Bind(row,Resource.Drawable.ic_activity,x.Label,x.Value);((TextView)ListRow.Trailing(row).GetChildAt(0)).Text=x.Value;});
        Reload();if(ui.Page.Parent is ScrollView scroll)scroll.Post(()=>scroll.ScrollTo(0,top));
    }
    private void UpdatePicker()
    {
        var values=shown.Select(p=>p.Definition.Name).Prepend(T(ClientKey.TrayAllPairs)).ToArray();
        BindOptions(picker,values,Array.FindIndex(shown.ToArray(),p=>p.Definition.Id==selected)+1);
    }
    private void PaintStatus()
    {
        heading.Text=Pair?.Definition.Name??ui.GetString(Resource.String.pair_overview);
        actions.Visibility=Pair==null?ViewStates.Gone:ViewStates.Visible;
        if(Pair is not {} p){status.Text=shown.Count==0?ui.GetString(Resource.String.empty_pairs):string.Join(System.Environment.NewLine,shown.GroupBy(p=>PairStateMapper.StateText(PairStateMapper.Map([p]),p)).Select(g=>string.Format(ui.GetString(Resource.String.home_count),g.Key,g.Count())));return;}
        var card=PairStateMapper.ShowsActivity(p) && p.Activity is {} a?HomeActivityCard.From(a,p,DateTimeOffset.UtcNow,ui.GetString(Resource.String.this_phone),DeviceWords.Device):null;
        status.Text=string.Join(System.Environment.NewLine,new[]{card?.Headline??PairStateMapper.StateText(PairStateMapper.Map([p]),p),card?.Read,card?.Write,card?.Note,card?.Batch,card?.Bytes,Root(Resource.String.editor_phone_folder,p.Definition.LocalRoot),Root(Resource.String.editor_dropbox_folder,p.Definition.RemoteRoot),string.Format(ui.GetString(Resource.String.home_count),ui.GetString(Resource.String.home_last_sync),p.LastSuccessfulFullEnd?.ToLocalTime().ToString("g")??ui.GetString(Resource.String.health_no_sync))}.Where(s=>!string.IsNullOrEmpty(s)));
        string Root(int label,string path)=>string.Format(ui.GetString(Resource.String.editor_caption),ui.GetString(label),path);
        pause.SetText(p.Definition.Rules.Paused?Resource.String.resume:Resource.String.home_pause);
    }
    private void Choice(LinearLayout parent,string label,string[] options,int position,Action<int> choose)
    {
        var spinner=new Spinner(ui){ContentDescription=label};parent.AddView(spinner);BindOptions(spinner,options,position);
        spinner.ItemSelected+=(_,e)=>{if(spinner.IsAttachedToWindow)choose(e.Position);};
    }
    private void BindOptions(Spinner spinner,string[] options,int position)
    {
        var adapter=new ArrayAdapter<string>(ui,global::Android.Resource.Layout.SimpleSpinnerItem,options);
        adapter.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem);spinner.Adapter=adapter;spinner.SetSelection(position);
    }
    private void Paint(HomeChanges counts,string fallback=null)=>totals.Update(HomeChanges.Categories.Select(x=>(x.Category,T(x.Label),counts?[x.Category].ToString()??fallback)).ToArray());
    private void Reload()
    {
        Cancel();day=DateTime.Today;var scope=Scope(shown).ToArray();
        if(scope.Any(p=>!p.HistoryReadable)){Paint(null,T(ClientKey.Unavailable));return;}
        reads=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);var token=reads.Token;
        Paint(null,T(ClientKey.HomeCounting));ui.Run(()=>ReadCounts(scope,token),token);
    }
    private async Task ReadCounts(PairInfo[] scope,CancellationToken token)
    {
        var host=new ScreenHost(token);var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var live=new List<(RunLines Query,long Cursor)>();var generation=ui.Snapshot.Generation;
        try {
            foreach(var p in scope){var pair=p.Definition.Id;
                var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since));
                foreach(var log in logs.Where(l=>l.PreviousUtc==null)){
                    var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
                    long end=await Accumulate(host,q,counts,token);if(log.Current)live.Add((q,end));
                }
            }
            token.ThrowIfCancellationRequested();Paint(counts);
            if(generation is {} g)await Task.WhenAll(live.Select(l=>Follow(l.Query,l.Cursor,g)));
        }catch when(!token.IsCancellationRequested){Cancel();Paint(null,T(ClientKey.Unavailable));throw;}
        async Task Follow(RunLines q,long cursor,long g){try {while(true){
            var wake=ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(SyncShark.Cli.Shared.CommandKeys.HostWatch),new Watch(g,q.Pair,q.Log,cursor)));token.ThrowIfCancellationRequested();
            if(!wake.Available)return;
            if(wake.Position is {} end && end>cursor){cursor=await Accumulate(host,q with {After=cursor,End=end},counts,token);Paint(counts);}g=wake.Generation;
        }} catch when(!token.IsCancellationRequested){Paint(null,T(ClientKey.Unavailable));Cancel();throw;} }
    }
    private static async Task<long> Accumulate(ScreenHost host,RunLines query,HomeChanges counts,CancellationToken token)
    {
        while(true){var page=ScreenHost.Value<LinePage>(await host.Call(ScreenHost.Method(nameof(RunLines)),query));token.ThrowIfCancellationRequested();
            foreach(var line in page.Items)counts.Add(new RunLine(0,query.Pair,query.Log,line.At,line.Event));
            if(page.Next is not {} next)return page.Position;query=query with {After=next,End=page.End??query.End};
        }
    }
}
