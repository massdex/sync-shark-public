using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed partial class HomePage
{
    private int Px(int dimension)=>ui.Resources.GetDimensionPixelSize(dimension);
    private View Card(string title)
    {
        var card=ui.LayoutInflater.Inflate(Resource.Layout.card,ui.Page,false);ui.Page.AddView(card);
        card.FindViewById<TextView>(Resource.Id.card_title).Text=title;
        return card;
    }
    // The sign and the name are the caller's.
    private ImageButton HeadAction(View card,int id)
    {
        var actions=card.FindViewById<LinearLayout>(Resource.Id.card_actions);
        var button=(ImageButton)ui.LayoutInflater.Inflate(Resource.Layout.row_overflow,actions,false);
        button.Id=id;actions.AddView(button);
        return button;
    }
    private TextView Picker(LinearLayout actions,int id,string sign)
    {
        var picker=(TextView)ui.LayoutInflater.Inflate(Resource.Layout.home_picker,actions,false);
        picker.Id=id;actions.AddView(picker);
        picker.SetCompoundDrawablesRelativeWithIntrinsicBounds(ActivityIcon.Sign(ui,sign),null,ActivityIcon.Sign(ui,GlyphPaths.Down),null);
        return picker;
    }
    private LinearLayout Column(ViewGroup parent){var column=new LinearLayout(ui){Orientation=Orientation.Vertical};parent.AddView(column);return column;}
    private static void Show(View view,bool shown)=>view.Visibility=shown?ViewStates.Visible:ViewStates.Gone;
    private static void Name(View action,string name){action.TooltipText=name;action.ContentDescription=name;}
    private void NamePicker(View picker,ClientKey purpose,string value)
    {
        picker.TooltipText=value;
        picker.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),T(purpose),value);
    }
    // The card brings the distance to the edge.
    private static View PlainRow(LinearLayout column)
    {
        var row=ListRow.Create(column);row.SetPadding(0,0,0,0);
        return row;
    }
    private void BuildChanges()
    {
        var card=Card(null);changesTitle=card.FindViewById<TextView>(Resource.Id.card_title);
        periodPicker=Picker(card.FindViewById<LinearLayout>(Resource.Id.card_actions),Resource.Id.home_period_picker,GlyphPaths.Clock);
        periodPicker.Click+=(_,_)=>ChoiceMenu.Show(periodPicker,Periods.Select(p=>(p.Value,T(p.Label))).ToArray(),period,SelectPeriod);
        var column=card.FindViewById<LinearLayout>(Resource.Id.card_body);
        totals=new(column,x=>x.Key,x=>{
            var row=PlainRow(column);Show(row.FindViewById(Resource.Id.row_detail),false);
            if(x.Key==RunHistory.Upload)row.Id=Resource.Id.home_uploads_row;
            // Wrap content: a match-parent TextView does not request layout when its text changes, so its slot kept a stale width.
            ListRow.Trailing(row).AddView(new TextView(ui),ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
            row.Focusable=true;row.Click+=(_,_)=>ui.ShowChanges(selected,period,x.Key);return row;
        },(row,x)=>{
            ListRow.Bind(row,ActivityIcon.Sign(ui,GlyphPaths.ForChange(x.Key)),x.Label,x.Value);
            ((TextView)ListRow.Trailing(row).GetChildAt(0)).Text=x.Value;
        });
    }
    // Reserve one third of the available window height for the history preview, with at least one row.
    internal int PreviewCapacity {
        get {
            int height=ui.Page.RootView.Height;
            if(height==0)height=ui.Resources.DisplayMetrics.HeightPixels;
            return Math.Max(ui.Resources.GetInteger(Resource.Integer.home_preview_min_rows),height/ui.Resources.GetInteger(Resource.Integer.home_preview_height_divisor)/Px(Resource.Dimension.row_height));
        }
    }
    private void BuildRecent()
    {
        var card=Card(T(ClientKey.ActivityTab));
        var open=HeadAction(card,Resource.Id.home_open_recent);open.SetImageDrawable(ActivityIcon.Sign(ui,GlyphPaths.Next));
        Name(open,T(ClientKey.ViewAllActivity));open.Click+=(_,_)=>ui.PairHistory(selected);
        var body=card.FindViewById<LinearLayout>(Resource.Id.card_body);
        recentEmpty=EmptyState.Show(body,T(ClientKey.EmptyFileChangesToday));
        // A card is no whole page.
        recentEmpty.SetPadding(0,0,0,Px(Resource.Dimension.shell_gap));Show(recentEmpty,false);
        var column=Column(body);
        recent=new(column,e=>e.Line.DisplayKey,_=>{
            var row=PlainRow(column);row.SetMinimumHeight(Px(Resource.Dimension.row_height));
            row.FindViewById<TextView>(Resource.Id.row_title).SetTextAppearance(Resource.Style.RowTitle);
            row.FindViewById<TextView>(Resource.Id.row_detail).SetMaxLines(int.MaxValue);
            row.FindViewById<ImageView>(Resource.Id.row_icon).ImageTintList=null;
            return row;
        },BindRecent);
    }
    // A row stands for one item in one state, so its signs stay while its bytes grow.
    private void BindRecent(View row,HistoryRow entry)
    {
        var line=entry.Line;
        var title=RunLineText.Title(line,entry.Run);
        var failed=line.Event.Kind==RunEventKind.Failed || line.Event.Outcome==nameof(RunEventKind.Failed);
        ListRow.Bind(row,row.FindViewById<ImageView>(Resource.Id.row_icon).Drawable ?? ActivityIcon.Item(ui,line,failed),title,
            RunLineText.Subtitle(line,entry.Run,DeviceWords.Device,DeviceWords.Bin));
        PathLabel.Show(row.FindViewById<TextView>(Resource.Id.row_title),title);
        ListRow.Facts(row,entry.PairName,When(line.At),RunLineText.Size(line),row.FindViewById<ImageView>(Resource.Id.row_state).Drawable ?? (
            line.IsWorking?Tinted(TrayState.Working,Resource.Color.mark_working):
            RunEventText.IsCompletedEffect(line.Event)?Tinted(TrayState.Watching,Resource.Color.shell_tick):null));
        ListRow.Progress(row,line.IsWorking?line.Fraction:null);
    }
    private global::Android.Graphics.Drawables.Drawable Tinted(TrayState state,int color)
    {
        var sign=ActivityIcon.Sign(ui,GlyphPaths.For(state));sign.SetTint(ui.GetColor(color));
        return sign;
    }
    // A row of another day says so.
    private static string When(DateTimeOffset? at)
    {
        if(at?.LocalDateTime is not {} local)return null;
        var time=local.ToShortTimeString();
        return local.Date==DateTime.Today?time:local.ToString("d MMM, ")+time;
    }
}
