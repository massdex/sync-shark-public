using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.OS;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using ColorStateList = Android.Content.Res.ColorStateList;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Visible Home scope, its current operations, and completed changes for the selected period.</summary>
internal sealed partial class HomePage(Main ui,Bundle? state)
{
    private string? selected=state?.GetString(nameof(selected));
    private string period=state?.GetString(nameof(period)) ?? ActivityFilter.Today;
    private int top=state?.GetInt(nameof(top)) ?? 0;
    private readonly Dictionary<string,HomeHistoryReader> histories=new();
    // Null while the page shows no pairs: before it opens, after it stops, and while the host gives no list.
    private IReadOnlyList<PairInfo>? shown;
    // The Build methods set every view and row list below before the page is painted.
    private TextView status=null!,periodPicker=null!,changesTitle=null!;
    private View recentEmpty=null!;
    private bool? paintedPause;
    private string? recentNote;
    private Google.Android.Material.Button.MaterialButton pause=null!,notices=null!,picker=null!;
    private ImageView mark=null!;
    private ScrollView viewport=null!;
    // Another device's page only: why something is missing.
    private FrameLayout? note;
    /// <summary>The read of what last arrived of another device.</summary>
    internal Task Arriving { get; private set; }=Task.CompletedTask;
    private Action? factAction;
    private Java.Lang.Runnable? nextSecond;
    // Null while Home is not on the screen, so that a visit asks anew and an answer to an earlier question counts for nothing.
    private Tuple<string?,long?>? asked;
    private ItemInfo? onlyNotice;
    private StableRows<(bool,string?,string?,long),HistoryRow> recent=null!;
    private CancellationTokenSource? sampling;
    private HistoryRow[] recorded=[],display=[];
    private bool healthHidden=state?.GetBoolean(nameof(healthHidden)) ?? false;
    private StableRows<(HealthChecks.Check?,string?),(HealthChecks.Check? Check,string? PairId,int Level,string Title,string? Detail)> health=null!;
    private ImageButton toggleHealth=null!;
    private LinearLayout healthBody=null!;
    private TextView healthSummary=null!;
    private (TrayState,StatusIconStyle)? paintedMark;
    private StableRows<int,(int Key,string Label,string Value)> totals=null!;
    private string? instance;
    // Null while the running files cannot be read.
    private bool? moreWork=false;
    private DateTime day;
    private static readonly (string Value,ClientKey Label)[] Periods=[(ActivityFilter.Today,ClientKey.Today),(ActivityFilter.SevenDays,ClientKey.ActivityWeek),(ActivityFilter.ThirtyDays,ClientKey.ActivityMonth)];
    private static string T(ClientKey key)=>ClientText.Get(key);
    // The only pair of the app is shown as if it were chosen.
    private PairInfo? Pair=>shown?.Count==1?shown[0]:shown?.FirstOrDefault(p=>p.Definition.Id==selected);
    private void Reload(bool reset=true)
    {
        if(shown==null)return;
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
        _=ActivityProgress.FollowProgress(ref sampling,ui.Token,()=> (selection,shown,PreviewCapacity,0,PreviewCapacity,moreWork==null?null:display,null,moreWork==true),
            (method,q,ct)=>ui.Host.With(ct).Request(method,q),
            (work,_,more)=>{ShowRows(work,more);PaintLines();},()=>{moreWork=null;PaintEmpty();PaintLines();});
        var read=HomeHistoryReader.Sync(this,ui,histories,shown.Where(p=>selected==null || p.Definition.Id==selected),day,period,reset);
        if(read.IsCompletedSuccessfully)return;
        Arriving=read;
        ui.Run(()=>read);
    }
    internal Bundle Store(){var b=new Bundle();b.PutString(nameof(selected),selected);b.PutString(nameof(period),period);b.PutInt(nameof(top),Position);b.PutBoolean(nameof(healthHidden),healthHidden);return b;}
    private int Position=>shown!=null && ui.Page?.Parent is ScrollView scroll?scroll.ScrollY:top;
    internal void Stop(){
        sampling?.Cancel();
        StopSeconds();
        top=Position;
        HomeHistoryReader.Cancel(histories);
        shown=null;asked=null;
    }
    /// <summary>Drops all that belongs to the source that was shown; the next update builds the page anew.</summary>
    internal void Forget(){Stop();selected=null;top=0;}
    internal void Open(){Stop();Update();}
    internal void Update()
    {
        var before=shown; var pairs=ui.Viewed;
        if(pairs==null){
            Stop();ui.StartPage(T(ClientKey.HomePage));
            if(ui.Snapshot.Items!=null){BuildNote();Follow();return;} // The device has not reported.
            if(ui.Away==null){BuildHealth(); PaintHealth();}
            ui.Label(Runtime.SyncService.StorageReason ?? (ui.Snapshot.Failed?T(ClientKey.Unavailable):ui.GetString(Resource.String.loading_pairs)));
            if(ui.Snapshot.Failed)ui.Button(T(ClientKey.Refresh),()=>{LogFiles.Result(LogFiles.Navigate,LogFiles.Requested,nameof(ClientKey.Refresh));Runtime.SyncService.Status.Refresh();});return;
        }
        var previous=selected; shown=pairs; if(shown.All(p=>p.Definition.Id!=selected)) selected=null;
        if(before==null) Build();
        else Reload(instance!=ui.Snapshot.Instance || previous!=selected || day!=DateTime.Today);
        PaintStatus(); if(ui.Away==null)PaintHealth();
        Follow();
    }
    private void Follow()=>ui.Follow(ActivityFilter.Bounds(DateTime.Today,ActivityFilter.Days(period)).Since);
    private void BuildNote()
    {
        ui.Page.AddView(note=new FrameLayout(ui));
        ui.Note(note);
    }
    private void BuildHealth()
    {
        var card=SettingsCard.Card(ui,ui.GetString(Resource.String.health_title));
        healthSummary=new TextView(ui){Id=Resource.Id.home_health_summary,Gravity=GravityFlags.End};
        healthSummary.SetTextAppearance(Resource.Style.RowText);
        // The title takes the width of its words; at large text the summary has more lines in what is left.
        var actions=card.FindViewById<LinearLayout>(Resource.Id.card_actions)!;
        card.FindViewById(Resource.Id.card_title)!.LayoutParameters=new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
        actions.LayoutParameters=new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1);
        actions.AddView(healthSummary,new LinearLayout.LayoutParams(0,ViewGroup.LayoutParams.WrapContent,1) {MarginStart=Px(Resource.Dimension.shell_gap)});
        toggleHealth=HeadAction(card,Resource.Id.home_health_toggle);toggleHealth.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Down));
        toggleHealth.Click+=(_,_)=>{healthHidden=!healthHidden;PaintHealth();};
        healthBody=Column(card.FindViewById<LinearLayout>(Resource.Id.card_body)!);
        ui.Label(T(ClientKey.AllPairs),healthBody).SetTextAppearance(Resource.Style.RowText);
        var column=Column(healthBody);
        health=new(column,c=>(c.Check,c.PairId),_=>{
            var row=PlainRow(column);
            row.FindViewById<TextView>(Resource.Id.row_detail)!.SetMaxLines(int.MaxValue);
            var opens=new ImageView(ui);opens.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Next));
            ListRow.Trailing(row).AddView(opens,ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
            row.Focusable=true;
            row.Click+=(_,_)=>HealthActivity.Open(ui);
            return row;
        },(row,c)=>{
            bool fine=c.Level==Resource.String.health_ok;
            ListRow.Bind(row,ActivityIcon.Sign(ui,fine?GlyphPaths.For(TrayState.Watching):GlyphPaths.Attention),c.Title,c.Detail);
            Show(row.FindViewById(Resource.Id.row_detail)!,c.Detail!=null);
            // The level is only a colour on the screen, so it is spoken first.
            if(!fine)row.ContentDescription=string.Join(ui.GetString(Resource.String.row_separator),ui.GetString(c.Level),row.ContentDescription);
            row.FindViewById<ImageView>(Resource.Id.row_icon)!.ImageTintList=ColorStateList.ValueOf(c.Level==Resource.String.health_problem?Danger:
                new global::Android.Graphics.Color(ui.GetColor(fine?Resource.Color.shell_tick:Resource.Color.mark_working)));
        });
    }
    private void PaintHealth()
    {
        Name(toggleHealth,ui.GetString(healthHidden?Resource.String.health_show:Resource.String.health_hide));
        toggleHealth.Rotation=healthHidden?0:180; // Down opens, up closes.
        Show(healthBody,!healthHidden);
        var checks=HealthChecks.Read(ui);
        bool Fine(HealthChecks.Row c)=>c.Level==Resource.String.health_ok;
        var (open,fine)=HealthChecks.Summary(ui,checks);
        Say(healthSummary,open);
        healthSummary.SetTextColor(checks.All(Fine)?new global::Android.Graphics.Color(MaterialColors.GetColor(ui,Resource.Attribute.colorOnSurfaceVariant,nameof(HomePage))):Danger);
        if(healthHidden)return;
        List<(HealthChecks.Check? Check,string? PairId,int Level,string Title,string? Detail)> rows=
            [..checks.Where(c=>!Fine(c)).Select(c=>((HealthChecks.Check?)c.Kind,c.PairId,c.Level,c.Subject(ui),c.Finding(ui)))];
        if(checks.Any(Fine))rows.Add((null,null,Resource.String.health_ok,fine,null));
        health.Update(rows);
    }
    private void Build()
    {
        ui.StartPage(T(ClientKey.HomePage));
        int inset=Px(Resource.Dimension.shell_gutter);ui.Page.SetPadding(inset,0,inset,inset);
        note=null;paintedMark=null;paintedPause=null;
        if(ui.Away!=null)BuildNote();
        BuildStatus(); BuildRecent(); BuildChanges(); if(ui.Away==null)BuildHealth();
        Reload();if(ui.Page.Parent is ScrollView scroll)scroll.Post(()=>scroll.ScrollTo(0,top));
    }
    private void Select(string? id){if(selected==id)return;selected=id;viewport.ScrollTo(0,0);Reload();PaintStatus();}
    private void NamePeriod()
    {
        var name=T(Periods.First(p=>p.Value==period).Label);
        NamePicker(periodPicker,ClientKey.ActivityPeriod,name);
        Say(changesTitle,period==ActivityFilter.Today?T(ClientKey.HomeChangesToday):ClientText.Format(ClientKey.HomeDetailPair,T(ClientKey.HomeChanges),name));
    }
    private void SelectPeriod(string value){if(period==value)return;period=value;NamePeriod();Reload();Follow();}
    internal void Publish((int Key,string Label,string Value)[] values,HistoryRow[] rows,string? fallback)
    {
        totals.Update(values);
        recorded=rows;
        recentNote=fallback;
        ShowRows(display,moreWork);
    }
    private void ShowRows(HistoryRow[] work,bool? more) {
        moreWork=more;
        display=ActivityReader.Display(work,recorded,PreviewCapacity,more==true);
        recent.Update(display);
        PaintEmpty();
    }
    private void PaintEmpty()
    {
        var text=moreWork==null?T(ClientKey.ActivityUnreadable):display.Length!=0?null:recentNote ?? (
            // Of another device only what was downloaded is known.
            ui.Away is {} away?away.Problem!=null?null:T(ClientKey.DeviceNoMatch):
            shown?.Any(p=>(selected==null || p.Definition.Id==selected) && FirstSyncRuns(p))==true?T(ClientKey.HomeFirstSyncRunning):
            period==ActivityFilter.Today?T(ClientKey.EmptyFileChangesToday):ui.GetString(Resource.String.no_recorded_activity));
        Say(recentEmpty.FindViewById<TextView>(Resource.Id.empty_text)!,text);
        Show(recentEmpty,text!=null);
    }
}
