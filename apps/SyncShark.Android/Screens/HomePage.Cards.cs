using System;
using System.Linq;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

internal sealed partial class HomePage
{
    private int Px(int dimension)=>ui.Resources.GetDimensionPixelSize(dimension);
    private LinearLayout Card(string title,int id,int icon,out ImageButton button)
    {
        var card=ui.LayoutInflater.Inflate(Resource.Layout.home_card,ui.Page,false);ui.Page.AddView(card);
        card.FindViewById<TextView>(Resource.Id.home_heading).Text=title;
        button=card.FindViewById<ImageButton>(Resource.Id.home_header_action);button.Id=id;button.SetImageResource(icon);
        return card.FindViewById<LinearLayout>(Resource.Id.home_card_body);
    }
    private LinearLayout Column(LinearLayout parent){var column=new LinearLayout(ui){Orientation=Orientation.Vertical};parent.AddView(column);return column;}
    private static void Name(View action,string name){action.TooltipText=name;action.ContentDescription=name;}
    private void NamePicker(View picker,ClientKey purpose,string value)
    {
        picker.TooltipText=value;
        picker.ContentDescription=string.Format(ui.GetString(Resource.String.pair_action),T(purpose),value);
    }
    // Wrap content: a match-parent TextView does not request layout when its text changes, so its slot kept a stale width.
    private void TrailingText(View row)=>ListRow.Trailing(row).AddView(new TextView(ui),ViewGroup.LayoutParams.WrapContent,ViewGroup.LayoutParams.WrapContent);
    private void BuildChanges()
    {
        var body=Card(T(ClientKey.HomeChanges),Resource.Id.home_period_picker,Resource.Drawable.ic_clock,out periodPicker);
        periodPicker.Click+=(_,_)=>ChoiceMenu.Show(periodPicker,Periods.Select(p=>(p.Value,T(p.Label))).ToArray(),period,SelectPeriod);
        var column=Column(body);totals=new(column,x=>x.Key,x=>{
            var row=HomeRow(column);row.FindViewById(Resource.Id.row_detail).Visibility=ViewStates.Gone;
            if(x.Key==RunHistory.Upload)row.Id=Resource.Id.home_uploads_row;
            TrailingText(row);row.Focusable=true;row.Click+=(_,_)=>ui.ShowChanges(selected,period,x.Key);return row;
        },(row,x)=>{
            ListRow.Bind(row,ActivityIcon.Draw(ui,null,ui.Appearance.Badges,GlyphPaths.ForChange(x.Key)),x.Label,x.Value);
            ((TextView)ListRow.Trailing(row).GetChildAt(0)).Text=x.Value;
        });
    }
    private View HomeRow(LinearLayout column)
    {
        var row=ListRow.Create(column);row.SetPadding(0,0,0,0);
        row.FindViewById<TextView>(Resource.Id.row_title).SetTextAppearance(Resource.Style.HomeRowLabel);
        var detail=row.FindViewById<TextView>(Resource.Id.row_detail);detail.SetTextAppearance(Resource.Style.HomeRowDetail);
        detail.SetPadding(0,Px(Resource.Dimension.home_detail_gap),0,0);return row;
    }
    // Reserve one third of the available window height for the history preview, with at least one row.
    internal int PreviewCapacity {
        get {
            int height=ui.Page.RootView.Height;
            if(height==0)height=ui.Resources.DisplayMetrics.HeightPixels;
            return Math.Max(ui.Resources.GetInteger(Resource.Integer.home_preview_min_rows),height/ui.Resources.GetInteger(Resource.Integer.home_preview_height_divisor)/Px(Resource.Dimension.touch_target));
        }
    }
    private void BuildRecent()
    {
        var body=Card(T(ClientKey.ActivityTab),Resource.Id.home_open_recent,Resource.Drawable.ic_chevron,out var open);
        Name(open,T(ClientKey.ViewAllActivity));open.Click+=(_,_)=>ui.PairHistory(selected);
        recentState=ui.Label(string.Empty,body);var column=Column(body);
        recent=new(column,e=>e.Line.DisplayKey,e=>{
            var row=HomeRow(column);
            var info=(ViewGroup)row.FindViewById(Resource.Id.row_title).Parent;
            ui.LayoutInflater.Inflate(Resource.Layout.activity_pair,info,true);
            if(e.Line.IsWorking) ui.LayoutInflater.Inflate(Resource.Layout.activity_row,ListRow.Trailing(row),true);
            else TrailingText(row);
            return row;
        },(row,e)=>{
            if(e.Line.IsWorking && row.FindViewById<TextView>(Resource.Id.activity_pair).Text==e.PairName) {
                ActivityRows.Metadata(row,e);
                return;
            }
            var title=RunLineText.Title(e.Line,e.Run);
            var detail=RunLineText.Subtitle(e.Line,e.Run,DeviceWords.Device,DeviceWords.Bin);
            var icon=ActivityIcon.Draw(ui,null,ui.Appearance.Badges,ActivityIcon.ItemPath(e.Line));
            ListRow.Bind(row,icon,title,detail);row.FindViewById<TextView>(Resource.Id.row_detail).SetSingleLine(false);
            row.FindViewById<TextView>(Resource.Id.activity_pair).Text=e.PairName;
            if(e.Line.IsWorking) ActivityRows.Metadata(row,e);
            else ((TextView)ListRow.Trailing(row).GetChildAt(0)).Text=e.Line.At?.LocalDateTime.ToShortTimeString();
        });
    }
}
