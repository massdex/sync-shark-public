using System;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Google.Android.Material.Color;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Activity's rows: one for each read row, or for several equal waits, with the heading of the next day below the last row of a day.</summary>
internal class ActivityRows(Main ui, HistoryPage history, Action<HistoryRow> detail) : ActivityTable<HistoryRow,(bool,string?,string?,long)>(ui,detail)
{
    // The rows as they were read, and at which of them each shown row starts.
    private HistoryRow[] read=[];
    private int[] starts=[];

    internal void Update(ListView list, HistoryRow[] rows, ActivityRequest? sent = null)
    {
        int first = list.FirstVisiblePosition, top = list.GetChildAt(0)?.Top ?? 0;
        var at=Enumerable.Range(0,rows.Length).Where(i=>i==0 || !Continues(rows[i-1],rows[i])).ToArray();
        var shown=at.Select(i=>rows[i]).ToArray();
        bool same=read.Length==rows.Length && starts.SequenceEqual(at) && items.Count==shown.Length && items.Zip(shown).All(x=>x.First==x.Second || x.First.Line.IsWorking &&
            (x.First with {Line=x.First.Line with {BytesDone=x.Second.Line.BytesDone}})==x.Second);
        (read,starts)=(rows,at);
        if(same) {
            for(int i=first;i<=list.LastVisiblePosition && i<shown.Length;i++)
                if(items[i]!=shown[i] && list.GetChildAt(i-first) is ViewGroup slot && slot.GetChildAt(0) is {} row) Metadata(row,shown[i]);
            items=shown;
            return;
        }
        (int Index,int Top)? place=null;
        if(items.Count==0 && history?.memory.Reading.First is {} key) {
            int index=Array.FindIndex(rows,row=>Key(row)==key);
            if(index>=0) place=(Shown(index),history.memory.Reading.Top);
            history.memory.Reading.First=null;
        } else if (sent is { Action: not ActivityRead.Open } && (sent.Prefix != null || sent.Move!=null || first > 0 || top < 0) && Kept(list,rows) is {} kept)
            // A row can meanwhile stand in the row of a newer, equal wait.
            place=(Shown(kept.Index),kept.Top);
        // Movement towards newer rows arrives at their end; every other window starts at its top.
        Show(list,shown,place ?? (shown.Length!=0 && sent is {Action:ActivityRead.Newer,Prefix:not null} or {Move:<0} ? shown.Length-1 : 0,0));
    }
    private int Shown(int index)=>Array.FindLastIndex(starts,start=>start<=index);

    /// <summary>For how many read rows the first or the last rows of the list stand.</summary>
    internal int Reads(int shown,bool first)=>shown>=starts.Length ? read.Length : first ? starts[shown] : read.Length-starts[^shown];

    internal static bool Waits(HistoryRow entry)=>entry.Run==null && entry.Line.Event.Kind==RunEventKind.Wait;
    private bool Continues(HistoryRow newer,HistoryRow older)=>Waits(newer) && Waits(older) && newer.Line.Pair==older.Line.Pair && Date(newer)==Date(older) && Title(newer)==Title(older);

    protected override (bool,string?,string?,long) Key(HistoryRow r)=>r.Line.DisplayKey;
    public override View GetView(int position,View? recycled,ViewGroup? parent)
    {
        var column=(LinearLayout)base.GetView(position,recycled,parent);
        var entry=items[position];
        // Older waits can join while the newest one, by which the table knows the row, stays the same. So a wait is bound here, each time.
        if(Waits(entry) && column.GetChildAt(0) is {} row) Bind(row,entry,Began(position));
        // Below the last row of a day, so that no row moves when a heading comes or goes above it.
        bool ends=position+1<items.Count && Date(items[position+1])!=Date(entry);
        if(column.GetChildAt(1) is not TextView heading) {
            if(!ends) return column;
            column.AddView(heading=Heading(ui));
        }
        heading.Visibility=ends ? ViewStates.Visible : ViewStates.Gone;
        if(ends) heading.Text=DayName(Date(items[position+1]));
        return column;
    }
    /// <summary>The line that names a day.</summary>
    internal static TextView Heading(Context ui)
    {
        var heading=new TextView(ui) {AccessibilityHeading=true};
        heading.SetTextAppearance(Resource.Style.RowText);
        heading.SetTypeface(heading.Typeface,TypefaceStyle.Bold);
        var resources=ui.Resources!;
        int gutter=resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter), gap=resources.GetDimensionPixelSize(Resource.Dimension.shell_gap);
        heading.SetPadding(gutter,gap,gutter,gap);
        return heading;
    }
    /// <summary>The day under which a row stands: that of its line, by which the list is ordered.</summary>
    internal static DateTime Date(HistoryRow entry)=>entry.Line.At?.LocalDateTime.Date ?? DateTime.Today;
    internal static string DayName(DateTime day)=>day==DateTime.Today ? ClientText.Get(ClientKey.Today) : (DateTime.Today-day).Days==1 ? ClientText.Get(ClientKey.Yesterday)
        : day.Year==DateTime.Today.Year ? day.ToString("dddd")+" "+DayText(day) : DayText(day);
    /// <summary>A day without its weekday; another year is named in the long form.</summary>
    internal static string DayText(DateTime day)=>day.ToString(day.Year==DateTime.Today.Year ? "M" : "D");

    /// <summary>The file, the kind of run, or why something waited.</summary>
    internal string Title(HistoryRow entry)=>Waits(entry) ? RunEventText.ActionText(entry.Line.Event,ui.Words.Device,ui.Words.Bin) : RunLineText.Title(entry.Line,entry.Run);
    private string? Detail(HistoryRow entry,string? began)
    {
        var item=entry.Line.Event;
        if(!Waits(entry)) return RunEventText.ShortReason(RunEventText.Reason(item)?.ToString(),ui.Words.Device) ??
            RunLineText.Subtitle(entry.Line,entry.Run,ui.Words.Device,ui.Words.Bin);
        if(began!=null) return began;
        var waited=ClientText.Get(ClientKey.ActivitySessionWait);
        return Title(entry)==waited ? null : waited;
    }
    /// <summary>How often a joined wait began; null for a single one.</summary>
    internal string? Began(HistoryRow entry)=>Began(Array.FindIndex(starts,start=>Key(read[start])==Key(entry)));
    private string? Began(int index)
    {
        if(index<0) return null;
        int end=index+1<starts.Length ? starts[index+1] : read.Length, times=end-starts[index];
        return times>1 ? ClientText.Format(ClientKey.WaitBegan,times,read[end-1].Line.At?.LocalDateTime.ToShortTimeString()) : null;
    }

    protected override void Bind(View row,HistoryRow entry)
    {
        if(!Waits(entry)) Bind(row,entry,null);
    }
    private void Bind(View row,HistoryRow entry,string? began)
    {
        var (line,run,_)=entry;
        bool waits=Waits(entry), failed=RunEventText.IsFailure(line.Event);
        var name=Title(entry);
        ListRow.Bind(row,Sign(),name,Detail(entry,began));
        row.FindViewById<ImageView>(Resource.Id.row_icon)!.ImageTintList=null;
        var title=row.FindViewById<TextView>(Resource.Id.row_title)!;
        if(waits) {
            title.Tag=null;
            title.SetSingleLine(false);
        } else PathLabel.Show(title,name);
        Reason(row,failed || run is {Failed:>0});
        Metadata(row,entry,began!=null);
        // Without a path or events, another device's row has nothing to offer.
        if(ui.Away!=null && run==null && !HasPath(entry)) row.FindViewById(Resource.Id.activity_menu)!.Visibility=ViewStates.Gone;

        global::Android.Graphics.Drawables.Drawable Sign() {
            if(RunLineText.Mark(run) is {} mark) return ActivityIcon.Mark(ui,mark,ui.Appearance.Badges);
            if(!waits) return ActivityIcon.Item(ui,line,failed);
            var clock=ActivityIcon.Sign(ui,GlyphPaths.Clock);
            clock.SetTintList(ColorStateList.ValueOf(new Color(ui.GetColor(Resource.Color.mark_waiting))));
            return clock;
        }
    }
    /// <summary>Shows the second line of a row in red when it says what failed.</summary>
    internal static void Reason(View row,bool failed)
    {
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!;
        detail.SetTextAppearance(Resource.Style.RowText);
        if(failed) detail.SetTextColor(new Color(MaterialColors.GetColor(detail,Resource.Attribute.colorError)));
    }
    internal static void Metadata(View row,HistoryRow entry,bool joined=false) {
        var line=entry.Line;
        bool working=line.IsWorking;
        ListRow.Facts(row,entry.PairName,Time(entry,joined),RunLineText.Size(line));
        var bar=row.FindViewById<ProgressBar>(Resource.Id.row_progress)!;
        row.FindViewById(Resource.Id.row_completed)!.Visibility=working?ViewStates.Gone:RunEventText.IsCompletedEffect(line.Event)?ViewStates.Visible:ViewStates.Invisible;
        var indicator=row.FindViewById<ImageView>(Resource.Id.row_working)!;
        if(working && indicator.Drawable==null)
            indicator.SetImageDrawable(ActivityIcon.Sign(row.Context!,GlyphPaths.For(TrayState.Working)));
        bar.Visibility=indicator.Visibility=working?ViewStates.Visible:ViewStates.Gone;
        bar.Indeterminate=line.Fraction==null;
        bar.Progress=(int)((line.Fraction??0)*bar.Max);
        row.Clickable=!working;
        row.FindViewById(Resource.Id.activity_menu)!.Visibility=working?ViewStates.Gone:ViewStates.Visible;
        if(working) row.ContentDescription=string.Join(row.Context!.GetString(Resource.String.row_separator),row.ContentDescription,ClientText.Get(ClientKey.Working));
    }
    // A run and a wait say when they began; what still watches says it in its own words.
    private static string? Time(HistoryRow entry,bool joined)
    {
        if(entry.Run is {Kind:RunHistory.AutoSync,Outcome:RunHistory.Running}) return null;
        if(entry.Run==null && !Waits(entry)) return entry.Line.At?.LocalDateTime.ToShortTimeString();
        var began=(entry.Run?.Start ?? entry.Line.At)?.LocalDateTime;
        return ClientText.Get(joined ? ClientKey.LastStart : ClientKey.RunStarted)+"\n"+(began?.Date==Date(entry) ? began?.ToShortTimeString() : began?.ToString("g"));
    }
    private static bool HasPath(HistoryRow entry)=>entry.Line.IsPerFile && !string.IsNullOrEmpty(entry.Line.Event.Path);
    protected override void Menu(View anchor,HistoryRow entry)
    {
        var popup=ChoiceMenu.Sheet(ui,Title(entry)); var still=ui.StillShown();
        if(HasPath(entry)) ChoiceMenu.Add(popup,ClientText.Get(ClientKey.CopyRelativePath),GlyphPaths.Copy,()=>{ if(still()) ui.Run(()=>{
            var clipboard=(global::Android.Content.ClipboardManager)ui.GetSystemService(Context.ClipboardService)!;
            clipboard.PrimaryClip=ClipData.NewPlainText(ClientText.Get(ClientKey.RelativePath),entry.Line.Event.Path);
            LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Ok);
            return Task.CompletedTask;
        }); });
        // A pair of another device is not opened here, even when a pair of this phone has the same ID.
        if(ui.Away==null) ChoiceMenu.Add(popup,ClientText.Get(ClientKey.OpenCurrentPair),GlyphPaths.Link,()=>PairActivity.Open(ui,entry.Line.Pair));
        if(entry.Run!=null) ChoiceMenu.Add(popup,ClientText.Get(ClientKey.RunEvents),GlyphPaths.Activity,()=>{ if(still()) history.DrillDown(entry.Line,entry.Run); });
        Light(popup,anchor);
        popup.Show();
    }
    /// <summary>Keeps the row of an open menu lit.</summary>
    internal static void Light(global::Android.App.Dialog menu,View anchor)
    {
        var row=anchor;
        while(row.FindViewById(Resource.Id.row_title)==null) row=(View)row.Parent!;
        row.Pressed=true;
        menu.DismissEvent+=(_,_)=>row.Pressed=false;
    }
}
