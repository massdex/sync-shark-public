using System;
using System.Linq;
using Android.App;
using Android.Content;
using Google.Android.Material.AppBar;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.Core.View;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Task root showing the host's current pairs and their actions while Main is visible.</summary>
[Activity]
public sealed class Main : ScreenActivity
{
    private int peer;
    private HomePage home;
    private NavigationPager pager;
    private bool started;
    private int[] peers;
    private FrameLayout[] bodies;
    private Bundle pairPosition;
    private PairsPage pairsPage;
    private HistoryPage history;
    private Settings settings;
    private int settingsScroll;
    internal const int EditRequest = 1;
    internal const string PeerResult = nameof(peer);
    internal static Func<System.Threading.CancellationToken,System.Threading.Tasks.Task<long>> BinSize { get; set; }
    internal static int RetentionDays { get; set; }
    /// <summary>Passes a permission answer to the page that asked for it.</summary>
    public override void OnRequestPermissionsResult(int requestCode,string[] permissions,global::Android.Content.PM.Permission[] grants)
    {
        base.OnRequestPermissionsResult(requestCode,permissions,grants);
        BatterySetup.PermissionResult(this,requestCode,grants,true);
        if (peer==Resource.Id.tab_home) home.Update();
    }
    internal bool IsSettings => peer == Resource.Id.tab_settings;

    protected override void OnCreate(Bundle state)
    {
        base.OnCreate(state);
        home = new HomePage(this,state?.GetBundle(nameof(home)));
        history = new HistoryPage(this, state?.GetBundle(nameof(history)));
        settings = new Settings(this);
        pairPosition = state?.GetBundle(nameof(pairPosition));
        settingsScroll = state?.GetInt(nameof(settingsScroll)) ?? 0;
        FindViewById(Resource.Id.add_pair_fab).Click += (_, _) => PairActivity.Open(this);
        PaintLogo();
        peers=Enumerable.Range(0,Navigation.Menu.Size()).Select(i=>Navigation.Menu.GetItem(i).ItemId).ToArray();
        var initial = state?.GetInt(nameof(peer), Resource.Id.tab_home) ?? Resource.Id.tab_home;
        if (Navigation.Menu.FindItem(initial) == null) initial = Resource.Id.tab_home;
        Navigation.Menu.FindItem(initial).SetChecked(true);
        bodies = peers.Select(_ => new FrameLayout(this)).ToArray();
        pager = new NavigationPager(FindViewById<FrameLayout>(Resource.Id.peer_frame), bodies,
            Array.IndexOf(peers,initial), i => { if (peer != peers[i]) Navigation.SelectedItemId = peers[i]; },
            () => peer != Resource.Id.tab_activity || !history.HasDetail);
        PreparePeers(initial);
        BatterySetup.ShowFirstRun(this);
    }
    // Render the other destinations before the first gesture, then leave only the selected readers active.
    private void PreparePeers(int initial)
    {
        foreach (var id in peers.Where(id => id != initial))
        {
            UseBody(bodies[Array.IndexOf(peers, id)]);
            if (id == Resource.Id.tab_home) { StartPage(GetString(Resource.String.home_tab)); Label(GetString(Resource.String.loading_pairs)); }
            else if (id == Resource.Id.tab_activity) history.Preview();
            else if (id == Resource.Id.tab_settings) { StartPage(GetString(Resource.String.settings)); Label(GetString(Resource.String.dropbox_accounts)); }
            else OpenPairs();
        }
        SelectPeer(initial);
    }

    private void OpenPairs()
    {
        if (pairsPage != null) return;
        pairsPage = new PairsPage(this);
        pairsPage.Open(pairPosition);
    }

    internal override bool SelectPeer(int id)
    {
        if (peer == id) { if (id == Resource.Id.tab_activity && history.HasDetail) history.CloseDetail(); return true; }
        if (Page?.FindFocus() is {} outgoing) {
            WindowCompat.GetInsetsController(Window, outgoing).Hide(WindowInsetsCompat.Type.Ime());
            outgoing.ClearFocus();
        }
        Message(null);
        if (peer == Resource.Id.tab_activity) history.LeavePeer();
        if (peer == Resource.Id.tab_settings && Page?.Parent is ScrollView scroll) { settingsScroll = scroll.ScrollY; settings.Stop(); }
        if (peer == Resource.Id.tab_home) home.Stop();
        peer = id;
        var pos = Array.IndexOf(peers,id);
        UseBody(bodies[pos]);
        Title = Navigation.Menu.FindItem(id).TitleFormatted?.ToString();
        if (pager.CurrentItem != pos) pager.SetCurrentItem(pos,false);
        FindViewById(Resource.Id.add_pair_fab).Visibility = id == Resource.Id.tab_pairs ? ViewStates.Visible : ViewStates.Gone;
        if (id == Resource.Id.tab_home) home.Open();
        else if (id == Resource.Id.tab_pairs) OpenPairs();
        else if (id == Resource.Id.tab_activity) history.Open();
        else if (id == Resource.Id.tab_settings) { settings.Show(); RestoreSettingsPosition(); }
        UpdateNavigation();
        return true;
    }
    internal void UpdateNavigation()
    {
        bool detail = peer == Resource.Id.tab_activity && history.HasDetail;
        SupportActionBar.SetDisplayHomeAsUpEnabled(detail);
        Back.Enabled = peer != Resource.Id.tab_home;
        InvalidateOptionsMenu();
    }
    internal override void LeaveTask()
    {
        if (peer == Resource.Id.tab_activity && history.HasDetail) history.CloseDetail();
        else Navigation.SelectedItemId = Resource.Id.tab_home;
    }
    private void PaintLogo()
    {
        var state=Snapshot.Items is {} pairs ? PairStateMapper.Map(pairs) : Snapshot.Failed ? TrayState.Unreachable : TrayState.Starting;
        var bar=FindViewById<MaterialToolbar>(Resource.Id.screen_bar);
        var mark=ActivityIcon.Draw(this,state,Appearance.Badges,extent:Resource.Dimension.shell_icon_size);
        var gap=Resources.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        bool rtl=bar.LayoutDirection==LayoutDirection.Rtl;
        bar.Logo=new global::Android.Graphics.Drawables.InsetDrawable(mark,rtl?gap:0,0,rtl?0:gap,0);
        bar.LogoDescription=PairStateMapper.StateText(state);
    }
    internal override void PairsChanged()
    {
        base.PairsChanged(); PaintLogo(); pairsPage?.Update();
        if (started && peer==Resource.Id.tab_home) home.Update();
        if (peer == Resource.Id.tab_activity && Snapshot.Generation is {} generation) history.HostChanged(generation);
    }
    protected override void OnStop()
    {
        started=false; if(peer==Resource.Id.tab_home) home.Stop();
        if (peer == Resource.Id.tab_activity) history.Stop();
        if (peer == Resource.Id.tab_settings && Page.Parent is ScrollView s) { settingsScroll = s.ScrollY; settings.Stop(); }
        base.OnStop();
    }
    protected override void OnStart()
    {
        started=true; base.OnStart();
        if(peer==Resource.Id.tab_home) home.Update();
        if (peer == Resource.Id.tab_activity) history.Resume();
    }
    protected override void OnResume()
    {
        base.OnResume();
        if (peer == Resource.Id.tab_settings && settings.NeedsRefresh) { settings.Show(); RestoreSettingsPosition(); }
    }
    private void RestoreSettingsPosition()
    {
        if (Page.Parent is ScrollView s) s.Post(() => s.ScrollTo(0, settingsScroll));
    }
    protected override void OnSaveInstanceState(Bundle state)
    {
        base.OnSaveInstanceState(state);
        state.PutInt(nameof(peer),peer); state.PutBundle(nameof(home),home.Store());
        state.PutBundle(nameof(pairPosition),pairsPage?.Store() ?? pairPosition);
        state.PutBundle(nameof(history), history.Store());
        state.PutInt(nameof(settingsScroll), peer == Resource.Id.tab_settings && Page.Parent is ScrollView scroll ? scroll.ScrollY : settingsScroll);
    }
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == EditRequest && resultCode == Result.Ok && data != null)
        {
            if(data.GetStringExtra(nameof(PairId.Id)) is {} pair) history.Target(pair,data.GetStringExtra(nameof(HistoryPath.Path)),data.GetBooleanExtra(nameof(HistoryPath.Folder),false));
            Navigation.SelectedItemId = data.GetIntExtra(PeerResult, Resource.Id.tab_pairs);
        }
    }
    internal void PairHistory(string pair)
    {
        history.Target(pair,null,false); Navigation.SelectedItemId=Resource.Id.tab_activity;
    }
    internal void ShowChanges(string pair,string period,int category)
    {
        history.Target(pair,null,false); history.Period=period;
        history.Operations.Add(category switch {RunHistory.Upload=>nameof(ClientKey.FilterUpload),RunHistory.Download=>nameof(ClientKey.FilterDownload),
            RunHistory.Deletion=>nameof(ClientKey.FilterDelete),RunHistory.Move=>nameof(ClientKey.FilterMove),_=>throw new ArgumentOutOfRangeException(nameof(category))});
        if (category==RunHistory.Move) history.Operations.Add(nameof(ClientKey.Rename));
        Navigation.SelectedItemId=Resource.Id.tab_activity;
    }
    public override bool OnCreateOptionsMenu(IMenu menu)
    {
        base.OnCreateOptionsMenu(menu);
        if (peer == Resource.Id.tab_activity && !history.HasDetail) history.AddFilterItem(menu);
        return true;
    }
    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId != Resource.Id.activity_filter) return base.OnOptionsItemSelected(item);
        history.Filters(); return true;
    }
    internal void Command(PairInfo pair, bool sync, bool chooseDuration = true)
    {
        var pause = !pair.Definition.Rules.Paused;
        var action = GetString(sync ? pair.CanCancelRepair ? Resource.String.cancel : Resource.String.sync_now : pause ? Resource.String.pause : Resource.String.resume);
        if (!sync && pause && chooseDuration) {
            var choices = PauseChoice.All;
            DetailSheet.Confirmation(this).SetTitle(string.Format(GetString(Resource.String.pair_action), pair.Definition.Name, action))
                .SetItems(choices.Select(c => ClientText.Get(c.TextKey)).ToArray(), index => Submit(PauseChoice.ResumeAt(choices[index].Choice)))
                .SetNegativeButton(Resource.String.cancel, (_, _) => { }).Show();
        } else Submit(null);

        void Submit(DateTimeOffset? resumeAt) => Run(async () => {
            ApiResult result = null;
            try {
                result = sync ? await Host.Repair(pair.Definition.Id,pair.CanCancelRepair)
                    : await Host.Request(ScreenHost.Method(CommandKeys.Pause), new SetPaused(pause, pair.Definition.Id, resumeAt));
            } finally {
                if (!chooseDuration && result?.IsOk() != true && started && !IsFinishing && !IsDestroyed) Snapshot.Refresh();
            }
            if (IsFinishing || IsDestroyed) return;
            if (!sync && result is { Status: ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed }) {
                TryAgain(() => {
                    if (Pairs.FirstOrDefault(p => p.Definition.Id == pair.Definition.Id) is {} current && current.Definition.Rules.Paused != pause)
                        Command(current, false, chooseDuration);
                });
                return;
            }
            Message(result.Status == ApiResult.Cancelled ? ClientText.Get(ClientKey.RunOutcomeStopped) : ScreenHost.DisplayRefusal(result) ?? string.Format(GetString(result.IsOk() ? Resource.String.pair_command_done : Resource.String.pair_command_unknown), pair.Definition.Name, action));
        });
    }
}
