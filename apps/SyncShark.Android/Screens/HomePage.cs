using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly Dictionary<string,PairHistory> histories=new();
    private IReadOnlyList<PairInfo> shown;
    private TextView status, recentState;
    private ImageButton picker, periodPicker;
    private Google.Android.Material.Button.MaterialButton pause;
    private ImageView mark;
    private StableRows<(HomeFactKind Kind,string Key),HomeFact> facts;
    private StableRows<(string,string,long),ActivityEntry> recent;
    private LinearLayout actions;
    private View banner;
    private (TrayState,Appearance.Mark)? paintedMark;
    private StableRows<int,(int Key,string Label,string Value)> totals;
    private DateTime day;
    private static readonly (string Value,ClientKey Label)[] Periods=[(ActivityFilter.Today,ClientKey.Today),(ActivityFilter.SevenDays,ClientKey.ActivityWeek),(ActivityFilter.ThirtyDays,ClientKey.ActivityMonth)];
    private static string T(ClientKey key)=>ClientText.Get(key);
    private PairInfo Pair=>selected==null?null:shown.FirstOrDefault(p=>p.Definition.Id==selected);
    private IEnumerable<PairInfo> Scope(IEnumerable<PairInfo> pairs)=>pairs.Where(p=>selected==null || p.Definition.Id==selected);
    internal Bundle Store(){var b=new Bundle();b.PutString(nameof(selected),selected);b.PutString(nameof(period),period);b.PutInt(nameof(top),Position);return b;}
    private int Position=>shown!=null && ui.Page?.Parent is ScrollView scroll?scroll.ScrollY:top;
    internal void Stop(){top=Position; Cancel();shown=null;}
    private void Cancel(){foreach(var read in histories.Values)read.Stop();histories.Clear();}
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
        else if(previous!=selected || day!=DateTime.Today) Reload();
        else SyncHistory();
        PaintStatus(); PaintBanner();
    }
    private void HealthBanner(){banner=ui.Button(ui.GetString(Resource.String.health_badge),()=>HealthActivity.Open(ui)); PaintBanner();}
    private void PaintBanner()=>banner.Visibility=HealthChecks.Read(ui).Any(r=>r.Level==Resource.String.health_problem)?ViewStates.Visible:ViewStates.Gone;
    private void Build()
    {
        ui.StartPage(ui.GetString(Resource.String.home_tab));
        int inset=Px(Resource.Dimension.shell_gutter);ui.Page.SetPadding(inset,0,inset,inset);
        paintedMark=null;BuildStatus(); BuildRecent(); BuildChanges(); HealthBanner();
        Reload();if(ui.Page.Parent is ScrollView scroll)scroll.Post(()=>scroll.ScrollTo(0,top));
    }
    private void Select(string id){if(selected==id)return;selected=id;Reload();PaintStatus();}
    private void NamePeriod()=>NamePicker(periodPicker,ClientKey.ActivityPeriod,T(Periods.First(p=>p.Value==period).Label));
    private void SelectPeriod(string value){if(period==value)return;period=value;NamePeriod();Reload();}
}
