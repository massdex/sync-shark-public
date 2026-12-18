using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using DeviceWords = SyncShark.Core.Contracts.DeviceWords;

namespace SyncShark.Android.Screens;

/// <summary>Builds the native Activity list, its status and footer, and the selected row's detail sheet.</summary>
internal abstract class ActivityView
{
    protected ActivityRows adapter;
    protected ListView list;
    protected Button more, previous;
    private TextView status;
    private LinearLayout statusPanel;

    protected void Build(Main ui, HistoryPage queryState, CancellationToken token, EventHandler retry)
    {
        ui.StartPage(ui.GetString(Resource.String.activity),false);
        statusPanel=new LinearLayout(ui){Orientation=Orientation.Vertical};
        statusPanel.SetGravity(GravityFlags.Center);
        ui.Page.AddView(statusPanel);
        status=ui.Label(ClientText.Get(ClientKey.ActivityReading),statusPanel);
        list=new ListView(ui); ui.Page.AddView(list,new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,0,1));
        more = new Google.Android.Material.Button.MaterialButton(ui) { Text = ClientText.Get(ClientKey.CheckAgain), Visibility = ViewStates.Gone };
        previous = new Google.Android.Material.Button.MaterialButton(ui) { Visibility = ViewStates.Gone };
        var footer = new LinearLayout(ui);
        footer.AddView(more);
        footer.AddView(previous);
        list.AddFooterView(footer,null,false);
        previous.Click += (_,_) => {
            if (token.IsCancellationRequested || previous.Tag is not Java.Lang.Long day) return;
            queryState.LastDay = new DateTime(day.LongValue());
            queryState.Changed();
        };
        more.Click += retry;
        adapter = new ActivityRows(ui, queryState, row => Detail(ui, queryState, row));
        list.Adapter = adapter;
    }

    protected void ShowStatus(ActivityPage page, ActivityRequest retryRequest,
        Dictionary<(string Pair, string Log), CancellationTokenSource> watches, Dictionary<string, string> names)
    {
        if (page != null) {
            previous.Text = page.Next.PreviousDay?.ToShortDateString();
            if (page.Next.PreviousDay is {} day) previous.Tag = Java.Lang.Long.ValueOf(day.Ticks);
            previous.Visibility = page.Next.PreviousDay != null ? ViewStates.Visible : ViewStates.Gone;
        }
        bool empty = retryRequest == null && page is { Rows.Length: 0, OlderAvailable: false };
        status.Text = retryRequest != null ? ClientText.Get(ClientKey.ActivityUnreadable)
            : page == null ? ClientText.Get(ClientKey.ActivityReading)
            : empty ? ClientText.Get(ClientKey.ActivityNoMatch)
            : watches.Count == 0 ? ClientText.Get(ClientKey.ActivitySnapshot)
            : ClientText.Format("ActivityFollowing", string.Join(", ", watches.Keys.Select(k => k.Pair).Distinct().Select(id => names[id])));
        status.Visibility=status.Text.Length==0?ViewStates.Gone:ViewStates.Visible;
        if ((status.Gravity == GravityFlags.Center) != empty) EmptyState(empty);
        more.Visibility = retryRequest == null ? ViewStates.Gone : ViewStates.Visible;
    }

    private void EmptyState(bool empty)
    {
        status.Gravity=empty?GravityFlags.Center:GravityFlags.Start;
        status.SetCompoundDrawablesWithIntrinsicBounds(0,empty?Resource.Drawable.shark_fin:0,0,0);
        // Leave the previous-day footer reachable, even when this day has no rows.
        statusPanel.LayoutParameters=new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
            empty?0:ViewGroup.LayoutParams.WrapContent,empty?1:0);
        list.LayoutParameters=new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent,
            empty?ViewGroup.LayoutParams.WrapContent:0,empty?0:1);
    }

    private static void Detail(Main ui, HistoryPage queryState, HistoryRow row)
    {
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
