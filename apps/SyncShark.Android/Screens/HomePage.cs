using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Visible Home scope, its current facts, and completed changes for the selected period.</summary>
internal sealed partial class HomePage(Main ui,Bundle state)
{
    private string selected=state?.GetString(nameof(selected)),period=state?.GetString(nameof(period)) ?? ActivityFilter.Today;
    private int top=state?.GetInt(nameof(top)) ?? 0;
    private readonly Dictionary<string,HomeHistoryReader> histories=new();
    private IReadOnlyList<PairInfo> shown;
    private TextView status, recentState;
    private string recentFallback;
    private ImageButton picker, periodPicker;
    private Google.Android.Material.Button.MaterialButton pause,repair;
    private ImageView mark;
    private StableRows<(HomeFactKind Kind,string Key),HomeFact> facts;
    private StableRows<(bool,string,string,long),HistoryRow> recent;
    private CancellationTokenSource sampling;
    private HistoryRow[] recorded=[],display=[];
    private LinearLayout actions;
    private bool healthHidden=state?.GetBoolean(nameof(healthHidden)) ?? false;
    private StableRows<(HealthChecks.Check,string),HealthChecks.Row> health;
    private ImageButton toggleHealth;
    private LinearLayout healthBody;
    private (TrayState,Appearance.Mark)? paintedMark;
    private StableRows<int,(int Key,string Label,string Value)> totals;
    private string instance;
    private bool moreWork;
    private DateTime day;
    private static readonly (string Value,ClientKey Label)[] Periods=[(ActivityFilter.Today,ClientKey.Today),(ActivityFilter.SevenDays,ClientKey.ActivityWeek),(ActivityFilter.ThirtyDays,ClientKey.ActivityMonth)];
    private static string T(ClientKey key)=>ClientText.Get(key);
    private PairInfo Pair=>selected==null?null:shown.FirstOrDefault(p=>p.Definition.Id==selected);
    private void Reload(bool reset=true)
    {
        if(reset) {
            sampling?.Cancel();
            recorded=display=[];
            moreWork=false;
            HomeHistoryReader.Cancel(histories);
            instance=ui.Snapshot.Instance;
            day=DateTime.Today;
        }
        var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));
        var selection=new ActivityRequest(ActivityRead.Open,new(since,until,ActivityFilter.FileChanges,"",[],[]),Pair:selected);
        _=ActivityReader.FollowProgress(ref sampling,ui.Token,()=> (selection,shown,PreviewCapacity,0,PreviewCapacity,display,null,moreWork),
            (method,q,ct)=>new ScreenHost(ct).Request(method,q),ShowRows,()=>{
                recentState.Text=T(ClientKey.ActivityUnreadable);
                recentState.Visibility=ViewStates.Visible;
            });
        HomeHistoryReader.Sync(this,ui,histories,shown.Where(p=>selected==null || p.Definition.Id==selected),day,period,reset);
    }
    internal Bundle Store(){var b=new Bundle();b.PutString(nameof(selected),selected);b.PutString(nameof(period),period);b.PutInt(nameof(top),Position);b.PutBoolean(nameof(healthHidden),healthHidden);return b;}
    private int Position=>shown!=null && ui.Page?.Parent is ScrollView scroll?scroll.ScrollY:top;
    internal void Stop(){
        sampling?.Cancel();
        top=Position;
        HomeHistoryReader.Cancel(histories);
        shown=null;
    }
    internal void Open(){Stop();Update();}
    internal void Update()
    {
        var before=shown; var pairs=ui.Snapshot.Items;
        if(pairs==null){
            Stop();ui.StartPage(ui.GetString(Resource.String.home_tab)); BuildHealth(); PaintHealth();
            ui.Label(ui.Snapshot.Failed?T(ClientKey.Unavailable):ui.GetString(Resource.String.loading_pairs));
            if(ui.Snapshot.Failed)ui.Button(ui.GetString(Resource.String.refresh),ui.Snapshot.Refresh);return;
        }
        var previous=selected; shown=pairs; if(Pair==null) selected=null;
        if(before==null) Build();
        else Reload(instance!=ui.Snapshot.Instance || previous!=selected || day!=DateTime.Today);
        PaintStatus(); PaintHealth();
    }
    private void BuildHealth()
    {
        var card=Card(ui.GetString(Resource.String.health_title),Resource.Id.home_health_toggle,Resource.Drawable.ic_chevron,out toggleHealth);
        healthBody=Column(card);
        toggleHealth.Click+=(_,_)=>{healthHidden=!healthHidden;PaintHealth();};
        health=new(healthBody,c=>(c.Kind,c.PairId),_=>{
            var row=HomeRow(healthBody);
            row.FindViewById<TextView>(Resource.Id.row_detail).SetMaxLines(int.MaxValue);
            row.Focusable=true;
            row.Click+=(_,_)=>HealthActivity.Open(ui);
            return row;
        },(row,c)=>ListRow.Bind(row,Resource.Drawable.ic_activity,ui.GetString(c.Level),c.Text(ui)));
    }
    private void PaintHealth()
    {
        Name(toggleHealth,ui.GetString(healthHidden?Resource.String.health_show:Resource.String.health_hide));
        toggleHealth.Rotation=healthHidden?0:90; // Right when collapsed, down when expanded.
        healthBody.Visibility=healthHidden?ViewStates.Gone:ViewStates.Visible;
        if(!healthHidden)health.Update(HealthChecks.Read(ui));
    }
    private void Build()
    {
        ui.StartPage(ui.GetString(Resource.String.home_tab));
        int inset=Px(Resource.Dimension.shell_gutter);ui.Page.SetPadding(inset,0,inset,inset);
        paintedMark=null;BuildStatus(); BuildRecent(); BuildChanges(); BuildHealth();
        Reload();if(ui.Page.Parent is ScrollView scroll)scroll.Post(()=>scroll.ScrollTo(0,top));
    }
    private void Select(string id){if(selected==id)return;selected=id;Reload();PaintStatus();}
    private void NamePeriod()=>NamePicker(periodPicker,ClientKey.ActivityPeriod,T(Periods.First(p=>p.Value==period).Label));
    private void SelectPeriod(string value){if(period==value)return;period=value;NamePeriod();Reload();}
    internal void Publish((int Key,string Label,string Value)[] values,HistoryRow[] rows,string fallback)
    {
        totals.Update(values);
        recorded=rows;
        recentFallback=fallback??ui.GetString(Resource.String.no_recorded_activity);
        ShowRows(display,null,moreWork);
    }
    private void ShowRows(HistoryRow[] work,long? before,bool more) {
        moreWork=more;
        display=ActivityReader.Display(work,recorded,PreviewCapacity,more);
        recent.Update(display);
        recentState.Text=recentFallback;
        recentState.Visibility=display.Length==0?ViewStates.Visible:ViewStates.Gone;
    }
}
