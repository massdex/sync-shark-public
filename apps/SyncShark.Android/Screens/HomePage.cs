using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Selected pair at a glance. History is read only while visible and live changes append from the last host cursor.</summary>
internal sealed class HomePage(Main ui, Bundle state)
{
    private string selected=state?.GetString(nameof(selected)), period=state?.GetString(nameof(period)) ?? ActivityFilter.Today;
    private int top=state?.GetInt(nameof(top)) ?? 0;
    private CancellationTokenSource reads;
    private PairInfo displayed;
    private TextView status, noticeCount;
    private LinearLayout changes, notices;
    private Button pause, health;
    private string[] names, ids;
    private DateTime day;
    private static readonly (string Value,ClientKey Label)[] Periods=[(ActivityFilter.Today,ClientKey.Today),(ActivityFilter.SevenDays,ClientKey.ActivityWeek),(ActivityFilter.ThirtyDays,ClientKey.ActivityMonth)];
    internal Bundle Store() { var b=new Bundle(); b.PutString(nameof(selected),selected); b.PutString(nameof(period),period); b.PutInt(nameof(top),Position); return b; }
    private int Position => reads!=null && ui.Page?.Parent is ScrollView scroll ? scroll.ScrollY : top;
    internal void Stop() { top=Position; reads?.Cancel(); reads?.Dispose(); reads=null; }
    internal void Open() { Stop(); displayed=null; Update(); }
    internal void Update()
    {
        var pairs=ui.Snapshot.Items;
        var current=pairs?.FirstOrDefault(p=>p.Definition.Id==selected) ?? pairs?.FirstOrDefault();
        if (current==null) {
            Stop(); displayed=null; ui.StartPage(ui.GetString(Resource.String.home_tab));
            AddHealth(); PaintHealth();
            ui.Label(pairs==null ? ui.Snapshot.Failed ? T(ClientKey.Unavailable) : ui.GetString(Resource.String.loading_pairs) : ui.GetString(Resource.String.empty_pairs));
            if (pairs!=null) ui.Button(T(ClientKey.AddPair),()=>PairActivity.Open(ui));
            else if (ui.Snapshot.Failed) ui.Button(ui.GetString(Resource.String.refresh),ui.Snapshot.Refresh);
            return;
        }
        var before=displayed; displayed=current;
        if (reads==null || selected!=current.Definition.Id || !pairs.Select(p=>p.Definition.Id).SequenceEqual(ids ?? []) || !pairs.Select(p=>p.Definition.Name).SequenceEqual(names ?? [])) {
            selected=current.Definition.Id; ids=pairs.Select(p=>p.Definition.Id).ToArray(); names=pairs.Select(p=>p.Definition.Name).ToArray(); Build();
        } else if (before?.CurrentLog!=current.CurrentLog || before.HistoryReadable!=current.HistoryReadable || day!=DateTime.Today || before.Notices!=current.Notices) Reload();
        PaintHealth(); PaintStatus();
    }
    private void Build()
    {
        Stop(); ui.StartPage(ui.GetString(Resource.String.home_tab)); int gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        ui.Page.SetPadding(gap,gap,gap,gap);
        AddHealth();
        Choice(ui.Page,T(ClientKey.SelectedPairLabel),names,Array.IndexOf(ids,selected),i=>{if(selected!=ids[i]) {selected=ids[i]; Open();}});
        var now=Card(ui.GetString(Resource.String.home_status)); status=ui.Label(string.Empty,now);
        Button(now,ui.GetString(Resource.String.sync_now),()=>ui.Command(displayed,true)); pause=Button(now,string.Empty,()=>ui.Command(displayed,false));
        var counts=Card(T(ClientKey.HomeChanges));
        Choice(counts,T(ClientKey.ActivityPeriod),Periods.Select(p=>T(p.Label)).ToArray(),Array.FindIndex(Periods,p=>p.Value==period),i=>{if(period!=Periods[i].Value){period=Periods[i].Value;Reload();}});
        changes=Column(counts); var glance=Card(T(ClientKey.Notices)); noticeCount=ui.Label(string.Empty,glance); notices=Column(glance);
        Reload(); if (ui.Page.Parent is ScrollView scroll) scroll.Post(()=>scroll.ScrollTo(0,top));
    }
    private void AddHealth() { health=ui.Button(ui.GetString(Resource.String.health_badge),ui.OpenHealth); }
    private void PaintHealth() => health.Visibility=HealthChecks.Read(ui,ui.AccountHealth).Any(c=>c.Level==Resource.String.health_problem) ? ViewStates.Visible : ViewStates.Gone;
    private void PaintStatus()
    {
        var p=displayed; var card=PairStateMapper.ShowsActivity(p) && p.Activity is {} a ? HomeActivityCard.From(a,p,DateTimeOffset.UtcNow,ui.GetString(Resource.String.this_phone),ui.GetString(Resource.String.editor_phone)) : null;
        status.Text=string.Join(System.Environment.NewLine,new[]{p.Definition.Name,card?.Headline ?? PairStateMapper.StateText(PairStateMapper.Map([p]),p),card?.Read,card?.Write,card?.Note,card?.Batch,card?.Bytes}.Where(s=>!string.IsNullOrEmpty(s)));
        pause.SetText(p.Definition.Rules.Paused ? Resource.String.resume : Resource.String.home_pause);
        noticeCount.Text=p.Notices is {} n ? string.Format(ui.GetString(Resource.String.notices_count),n) : T(ClientKey.Unavailable);
    }
    private LinearLayout Column(ViewGroup parent) { var col=new LinearLayout(ui){Orientation=Orientation.Vertical}; parent.AddView(col); return col; }
    private LinearLayout Card(string heading)
    {
        var card=new MaterialCardView(ui); var gap=ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        var layout=new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.WrapContent); layout.BottomMargin=gap; ui.Page.AddView(card,layout);
        var body=Column(card); body.SetPadding(gap,gap,gap,gap); ui.Label(heading,body).SetTextAppearance(Resource.Style.SectionTitle); return body;
    }
    private Button Button(LinearLayout parent,string text,Action click) { var b=new MaterialButton(ui){Text=text}; parent.AddView(b); b.Click+=(_,_)=>click(); return b; }
    private void Choice(LinearLayout parent,string label,string[] options,int position,Action<int> choose)
    {
        var spinner=new Spinner(ui){ContentDescription=label}; var adapter=new ArrayAdapter<string>(ui,global::Android.Resource.Layout.SimpleSpinnerItem,options);
        adapter.SetDropDownViewResource(global::Android.Resource.Layout.SimpleSpinnerDropDownItem); spinner.Adapter=adapter; parent.AddView(spinner); spinner.SetSelection(position);
        spinner.ItemSelected+=(_,e)=>{if(spinner.IsAttachedToWindow)choose(e.Position);};
    }
    private static string T(ClientKey key)=>ClientText.Get(key);
    private void Reload()
    {
        Stop(); reads=CancellationTokenSource.CreateLinkedTokenSource(ui.Token); var token=reads.Token; var host=new ScreenHost(token); day=DateTime.Today;
        changes.RemoveAllViews(); ui.Label(T(displayed.HistoryReadable ? ClientKey.HomeCounting : ClientKey.Unavailable),changes);
        notices.RemoveAllViews(); if (displayed.Notices>0) ui.Run(()=>ReadNotices(host,selected,token),token);
        if (displayed.HistoryReadable) ui.Run(()=>ReadCounts(host,selected,period,day,token),token);
    }
    private async Task ReadNotices(ScreenHost host,string pair,CancellationToken token)
    {
        var result=await host.Request(ScreenHost.Method(nameof(ItemList)),new ItemList(pair,ItemList.Notices)); token.ThrowIfCancellationRequested();
        if (!result.IsOk()) {ui.Label(T(ClientKey.Unavailable),notices);return;}
        foreach(var item in ScreenHost.Value<Page<ItemInfo>>(result.Value).Items.Take(ui.Resources.GetInteger(Resource.Integer.home_notice_preview)))
            ui.Label(string.Join(System.Environment.NewLine,new[]{item.Path,item.Text}.Where(s=>!string.IsNullOrEmpty(s))),notices);
    }
    private async Task ReadCounts(ScreenHost host,string pair,string span,DateTime date,CancellationToken token)
    {
        bool complete=false;
        try {
            var (since,until)=ActivityFilter.Bounds(date,ActivityFilter.Days(span)); var counts=new HomeChanges(since,until);
            var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since));
            RunLines current=null; long cursor=0;
            foreach(var log in logs.Where(l=>l.PreviousUtc==null)) {
                var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
                long end=await Accumulate(host,q,counts,token); if (log.Current){current=q;cursor=end;}
            }
            token.ThrowIfCancellationRequested(); PaintCounts(counts); complete=true;
            var generation=ui.Snapshot.Generation;
            while(current!=null && generation.HasValue) {
                complete=false;
                var wake=ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch),new Watch(generation.Value,pair,current.Log,cursor))); token.ThrowIfCancellationRequested();
                if (!wake.Available) return;
                if (wake.Position is {} end && end>cursor) {complete=false;cursor=await Accumulate(host,current with {After=cursor,End=end},counts,token);PaintCounts(counts);complete=true;}
                generation=wake.Generation; complete=true;
            }
        } finally {if(!complete && !token.IsCancellationRequested){changes.RemoveAllViews();ui.Label(T(ClientKey.Unavailable),changes);}}
    }
    private static async Task<long> Accumulate(ScreenHost host,RunLines query,HomeChanges counts,CancellationToken token)
    {
        while(true) {
            var page=ScreenHost.Value<LinePage>(await host.Call(ScreenHost.Method(nameof(RunLines)),query)); token.ThrowIfCancellationRequested();
            foreach(var line in page.Items) counts.Add(new RunLine(0,query.Pair,query.Log,line.At,line.Event));
            if(page.Next is not {} next) return page.Position;
            query=query with {After=next,End=page.End ?? query.End};
        }
    }
    private void PaintCounts(HomeChanges counts)
    {
        changes.RemoveAllViews(); foreach(var (category,label) in HomeChanges.Categories)
            Button(changes,string.Format(ui.GetString(Resource.String.home_count),T(label),counts[category]),()=>ui.ShowChanges(selected,period,category));
    }
}
