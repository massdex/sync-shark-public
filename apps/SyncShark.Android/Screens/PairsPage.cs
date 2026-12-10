using System;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Android.Screens;

/// <summary>Renders the pair snapshot and restores the user's place when returning to Pairs.</summary>
internal sealed class PairsPage(Main ui)
{
    private ListView list;
    private PairRows rows;
    private ProgressBar loading;
    private TextView empty, battery;
    private Button retry;
    private Bundle restore;

    internal void Open(Bundle state)
    {
        restore = state;
        ui.StartPage(ui.GetString(Resource.String.pairs_tab), false);
        list = new ListView(ui) { ItemsCanFocus = true, Divider = null };
        list.SetClipToPadding(false);
        var header = ui.LayoutInflater.Inflate(Resource.Layout.main_header, list, false);
        battery = header.FindViewById<TextView>(Resource.Id.battery_warning);
        battery.Visibility = BatterySetup.ShouldWarn(ui) ? ViewStates.Visible : ViewStates.Gone;
        loading = header.FindViewById<ProgressBar>(Resource.Id.pairs_loading);
        empty = header.FindViewById<TextView>(Resource.Id.empty_pairs);
        retry = header.FindViewById<Button>(Resource.Id.retry_pairs);
        retry.Click += (_, _) => { retry.Visibility = ViewStates.Gone; loading.Visibility = ViewStates.Visible; ui.Snapshot.Refresh(); };
        list.AddHeaderView(header, null, false);
        rows = new PairRows(ui); list.Adapter = rows; ui.Page.AddView(list);
        var fab = ui.FindViewById(Resource.Id.add_pair_fab);
        var gap = ui.Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        fab.Post(() => list.SetPadding(0, 0, 0, fab.Height + 2 * gap));
        if (ui.Snapshot.Items != null || ui.Snapshot.Failed) Update();
    }
    internal void Update()
    {
        battery.Visibility = BatterySetup.ShouldWarn(ui) ? ViewStates.Visible : ViewStates.Gone;
        rows.Update(ui.Pairs);
        loading.Visibility = ViewStates.Gone;
        retry.Visibility = ui.Snapshot.Items == null ? ViewStates.Visible : ViewStates.Gone;
        empty.Visibility = ui.Snapshot.Items?.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        if (restore == null || ui.Snapshot.Items == null) return;
        RestorePosition(restore); restore = null;
    }
    internal Bundle Store()
    {
        if (restore != null) return restore;
        var state = new Bundle();
        state.PutInt(nameof(list.FirstVisiblePosition), list.FirstVisiblePosition);
        state.PutInt(nameof(View.Top), list.GetChildAt(0)?.Top ?? 0);
        if (ui.CurrentFocus is {} focus) {
            var position = list.GetPositionForView(focus) - list.HeaderViewsCount;
            if (position >= 0 && position < ui.Pairs.Count) {
                state.PutString(nameof(PairId.Id), ui.Pairs[position].Definition.Id);
                state.PutInt(nameof(ui.CurrentFocus), focus.Id);
            }
        }
        return state;
    }
    private void RestorePosition(Bundle saved)
    {
        list.SetSelectionFromTop(saved.GetInt(nameof(list.FirstVisiblePosition)), saved.GetInt(nameof(View.Top)));
        if (saved.GetString(nameof(PairId.Id)) is not {} id) return;
        list.Post(() => {
            for (var i = 0; i < list.ChildCount; i++) {
                var position = list.FirstVisiblePosition + i - list.HeaderViewsCount;
                if (position >= 0 && position < ui.Pairs.Count && ui.Pairs[position].Definition.Id == id)
                    list.GetChildAt(i)?.FindViewById(saved.GetInt(nameof(ui.CurrentFocus)))?.RequestFocus();
            }
        });
    }

}
