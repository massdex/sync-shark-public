using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Task root showing the host's current pairs and their actions while Main is visible.</summary>
[Activity]
public sealed class Main : ScreenActivity
{
    private ListView list;
    private PairRows rows;
    private ProgressBar loading;
    private TextView empty, battery;
    private Button retry;
    private CancellationTokenSource visible;
    private bool hasNotices;
    private Bundle restore;
    internal IReadOnlyList<PairInfo> Pairs => rows.Pairs;
    /// <summary>Application composition supplies the same bin used by the file writer.</summary>
    public static PrivateBin Bin { internal get; set; }

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        StartPage(GetString(Resource.String.app_name), scrollable: false);
        var toolbar = FindViewById<Toolbar>(Resource.Id.screen_bar);
        toolbar.SetLogo(Resource.Drawable.shark_fin);
        list = new ListView(this) { ItemsCanFocus = true };
        var header = LayoutInflater.Inflate(Resource.Layout.main_header, list, false);
        header.FindViewById<Button>(Resource.Id.go_activity).Click += (_, _) => StartActivity(typeof(HistoryActivity));
        header.FindViewById<Button>(Resource.Id.go_settings).Click += (_, _) => StartActivity(typeof(SettingsActivity));
        header.FindViewById<Button>(Resource.Id.go_add).Click += (_, _) => PairActivity.Open(this);
        battery = header.FindViewById<TextView>(Resource.Id.battery_warning);
        loading = header.FindViewById<ProgressBar>(Resource.Id.pairs_loading);
        empty = header.FindViewById<TextView>(Resource.Id.empty_pairs);
        retry = header.FindViewById<Button>(Resource.Id.retry_pairs);
        retry.Click += (_, _) => Refresh();
        list.AddHeaderView(header, null, false);
        rows = new PairRows(this);
        list.Adapter = rows;
        Page.AddView(list);
        restore = state;
        BatterySetup.ShowFirstRun(this);
    }

    protected override void OnStart()
    {
        base.OnStart();
        battery.Visibility = BatterySetup.ShouldWarn(this) ? ViewStates.Visible : ViewStates.Gone;
        Refresh();
    }

    protected override void OnStop()
    {
        visible?.Cancel();
        visible?.Dispose();
        visible = null;
        base.OnStop();
    }

    private void Refresh()
    {
        if (IsFinishing || IsDestroyed) return;
        visible?.Cancel();
        visible?.Dispose();
        visible = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var token = visible.Token;
        loading.Visibility = ViewStates.Visible;
        empty.Visibility = retry.Visibility = ViewStates.Gone;
        Message(null);
        Run(() => Observe(token), token);
    }

    private async Task Observe(CancellationToken token)
    {
        var host = new ScreenHost(token);
        try {
            // Take the generation before the snapshot; a change during the read then wakes the watch immediately.
            var info = ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status), new Empty()));
            var generation = info.Generation;
            while (true) {
                var pairs = await host.Rows<PairInfo>(ScreenHost.Method(CommandKeys.PairsList), after => new PageFrom(after));
                token.ThrowIfCancellationRequested();
                rows.Update(pairs);
                SetNotices(pairs.Any(p => p.Notices > 0));
                empty.Visibility = pairs.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
                loading.Visibility = ViewStates.Gone;
                if (restore != null) {
                    RestorePosition(restore);
                    restore = null;
                }
                var wake = ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch), new Watch(generation)));
                generation = wake.Generation;
            }
        } finally {
            if (!token.IsCancellationRequested) {
                rows.Update([]);
                SetNotices(false);
                loading.Visibility = empty.Visibility = ViewStates.Gone;
                retry.Visibility = ViewStates.Visible;
            }
        }
    }

    protected override void OnSaveInstanceState(Bundle state)
    {
        base.OnSaveInstanceState(state);
        state.PutInt(nameof(list.FirstVisiblePosition), list.FirstVisiblePosition);
        state.PutInt(nameof(View.Top), list.GetChildAt(0)?.Top ?? 0);
        if (CurrentFocus is not {} focus) return;
        var position = list.GetPositionForView(focus) - list.HeaderViewsCount;
        if (position < 0 || position >= Pairs.Count) return;
        state.PutString(nameof(PairId.Id), Pairs[position].Definition.Id);
        state.PutInt(nameof(CurrentFocus), focus.Id);
    }

    private void RestorePosition(Bundle saved)
    {
        list.SetSelectionFromTop(saved.GetInt(nameof(list.FirstVisiblePosition)), saved.GetInt(nameof(View.Top)));
        if (saved.GetString(nameof(PairId.Id)) is not {} id) return;
        list.Post(() => {
            for (var i = 0; i < list.ChildCount; i++) {
                var position = list.FirstVisiblePosition + i - list.HeaderViewsCount;
                if (position >= 0 && position < Pairs.Count && Pairs[position].Definition.Id == id)
                    list.GetChildAt(i)?.FindViewById(saved.GetInt(nameof(CurrentFocus)))?.RequestFocus();
            }
        });
    }

    private void SetNotices(bool relevant)
    {
        if (hasNotices == relevant) return;
        hasNotices = relevant;
        InvalidateOptionsMenu();
    }

    public override bool OnCreateOptionsMenu(IMenu menu)
    {
        if (hasNotices) menu.Add(0, Resource.Id.notices_action, 0, Resource.String.notices)
            .SetIcon(Resource.Drawable.ic_notice).SetShowAsAction(ShowAsAction.Always);
        return base.OnCreateOptionsMenu(menu) || hasNotices;
    }

    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId != Resource.Id.notices_action) return base.OnOptionsItemSelected(item);
        Run(new Notices(this).Show);
        return true;
    }

    internal void Command(PairInfo pair, bool sync)
    {
        var pause = !pair.Definition.Rules.Paused;
        var action = GetString(sync ? Resource.String.sync_now : pause ? Resource.String.pause : Resource.String.resume);
        if (!sync && pause) {
            var choices = PauseChoice.All;
            new AlertDialog.Builder(this).SetTitle(string.Format(GetString(Resource.String.pair_action), pair.Definition.Name, action))
                .SetItems(choices.Select(c => ClientText.Get(c.TextKey)).ToArray(), (_, e) => Submit(PauseChoice.ResumeAt(choices[e.Which].Choice)))
                .SetNegativeButton(Resource.String.cancel, (_, _) => { }).Show();
        } else Submit(null);

        void Submit(DateTimeOffset? resumeAt) => Run(async () => {
            var result = sync ? await Host.Request(ScreenHost.Method(CommandKeys.Repair), new RepairPair(pair.Definition.Id))
                : await Host.Request(ScreenHost.Method(CommandKeys.Pause), new SetPaused(pause, pair.Definition.Id, resumeAt));
            if (IsFinishing || IsDestroyed) return;
            Message(ScreenHost.DisplayRefusal(result) ?? string.Format(GetString(result.IsOk() ? Resource.String.pair_command_done : Resource.String.pair_command_unknown), pair.Definition.Name, action));
        });
    }
}
