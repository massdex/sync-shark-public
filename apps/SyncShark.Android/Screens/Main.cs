using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Android.App;
using Android.Content;
using Google.Android.Material.AppBar;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.Activity.Result.Contract;
using AndroidX.Core.View;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Task root showing the host's current pairs and their actions while Main is visible.</summary>
[Activity]
public sealed class Main : ScreenActivity
{
    private int peer;
    // Set in OnCreate, like the frame's own parts.
    private HomePage home = null!;
    private NavigationPager pager = null!;
    private bool started;
    private int[] peers = [];
    private FrameLayout[] bodies = [];
    private Bundle? pairPosition;
    private PairsPage? pairsPage;
    private HistoryPage history = null!;
    internal FilesPage files = null!;
    private Settings settings = null!;
    private int settingsScroll;
    internal const int EditRequest = 1;
    internal const string PeerResult = nameof(peer);
    internal static Func<System.Threading.CancellationToken,System.Threading.Tasks.Task<long>>? BinSize { get; set; }
    internal static int RetentionDays { get; set; }
    /// <summary>Passes a permission answer to the page that asked for it.</summary>
    public override void OnRequestPermissionsResult(int requestCode,string[] permissions,global::Android.Content.PM.Permission[] grants)
    {
        base.OnRequestPermissionsResult(requestCode,permissions,grants);
        BatterySetup.PermissionResult(this,requestCode,grants,true);
        if (peer==Resource.Id.tab_home) home.Update();
        else if (peer==Resource.Id.tab_settings) {
            if (Page.Parent is ScrollView scroll) settingsScroll = scroll.ScrollY;
            settings.Show(); RestoreSettingsPosition();
        }
    }
    /// <summary>The Main that Android built last, until it is destroyed. What outlives a page, such as an open question, goes on with this one.</summary>
    internal static Main? Shown { get; private set; }
    /// <summary>Android's windows behind <see cref="SystemWindow.Files"/> and <see cref="SystemWindow.Folder"/>.</summary>
    internal SystemWindow FileWindow { get; private set; } = null!;
    internal SystemWindow FolderWindow { get; private set; } = null!;
    internal bool IsPairs => peer == Resource.Id.tab_pairs;
    internal bool IsSettings => peer == Resource.Id.tab_settings;

    /// <summary>Builds the tabs and opens the one that was in front when Android last closed this screen, otherwise Home.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Shown = this;
        Token.Register(() => { if (Shown == this) Shown = null; });
        FileWindow = new(this, nameof(ClientKey.ChooseFileTitle), new ActivityResultContracts.OpenMultipleDocuments(), SystemWindow.Answer);
        FolderWindow = new(this, nameof(ClientKey.ChooseFolderTitle), new ActivityResultContracts.OpenDocumentTree(), SystemWindow.Answer);
        home = new HomePage(this,state?.GetBundle(nameof(home)));
        history = new HistoryPage(this, state?.GetBundle(nameof(history)));
        files = new FilesPage(this, state?.GetBundle(nameof(files)));
        settings = new Settings(this);
        pairPosition = state?.GetBundle(nameof(pairPosition));
        settingsScroll = state?.GetInt(nameof(settingsScroll)) ?? 0;
        var add = FindViewById(Resource.Id.add_pair_fab)!;
        add.ContentDescription = add.TooltipText = ClientText.Get(ClientKey.AddPair);
        add.Click += (_, _) => PairActivity.Open(this);
        PaintLogo();
        peers=Enumerable.Range(0,Navigation.Menu.Size()).Select(i=>Navigation.Menu.GetItem(i)!.ItemId).ToArray();
        var initial = state?.GetInt(nameof(peer), Resource.Id.tab_home) ?? Resource.Id.tab_home;
        if (Navigation.Menu.FindItem(initial) == null) initial = Resource.Id.tab_home;
        Navigation.Menu.FindItem(initial)!.SetChecked(true);
        bodies = peers.Select(_ => new FrameLayout(this)).ToArray();
        pager = new NavigationPager(FindViewById<FrameLayout>(Resource.Id.peer_frame)!, bodies,
            Array.IndexOf(peers,initial), i => { if (peer != peers[i]) Navigation.SelectedItemId = peers[i]; },
            () => peer != Resource.Id.tab_activity || !history.HasDetail);
        PreparePeers(initial);
        BatterySetup.ShowFirstRun(this);
        PhoneChoice.AskAgain(this);
    }
    // Render the other destinations before the first gesture, then leave only the selected readers active.
    private void PreparePeers(int initial)
    {
        foreach (var id in peers.Where(id => id != initial))
        {
            UseBody(bodies[Array.IndexOf(peers, id)]);
            if (id == Resource.Id.tab_home) { StartPage(ClientText.Get(ClientKey.HomePage)); Label(GetString(Resource.String.loading_pairs)); }
            else if (id == Resource.Id.tab_activity) history.Preview();
            else if (id == Resource.Id.tab_files) StartPage(ClientText.Get(ClientKey.FilesTab));
            else if (id == Resource.Id.tab_settings) { StartPage(ClientText.Get(ClientKey.SettingsPage)); Label(GetString(Resource.String.dropbox_accounts)); }
            else OpenPairs();
        }
        SelectPeer(initial);
    }

    [MemberNotNull(nameof(pairsPage))]
    private void OpenPairs()
    {
        if (pairsPage != null) return;
        pairsPage = new PairsPage(this);
        pairsPage.Open(pairPosition);
    }

    internal override bool SelectPeer(int id)
    {
        if (peer == id)
        {
            if (id == Resource.Id.tab_activity)
            {
                if (history.HasDetail) history.CloseDetail();
                else history.Resume(); // A target from the editor stops the previous list without changing tabs.
            }
            return true;
        }
        if (Page?.FindFocus() is {} outgoing) {
            WindowCompat.GetInsetsController(Window, outgoing)!.Hide(WindowInsetsCompat.Type.Ime());
            outgoing.ClearFocus();
        }
        // Not for the page that the app opens with.
        if (peer != 0) LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, Resources!.GetResourceEntryName(id)!);
        Message(null);
        if (peer == Resource.Id.tab_activity) history.LeavePeer();
        if (peer == Resource.Id.tab_files) files.Stop();
        if (peer == Resource.Id.tab_settings && Page?.Parent is ScrollView scroll) { settingsScroll = scroll.ScrollY; settings.Stop(); }
        if (peer == Resource.Id.tab_home) home.Stop();
        peer = id;
        var pos = Array.IndexOf(peers,id);
        UseBody(bodies[pos]);
        Title = Navigation.Menu.FindItem(id)!.TitleFormatted?.ToString();
        if (pager.CurrentItem != pos) pager.SetCurrentItem(pos,false);
        FindViewById(Resource.Id.add_pair_fab)!.Visibility = id == Resource.Id.tab_pairs ? ViewStates.Visible : ViewStates.Gone;
        if (id == Resource.Id.tab_home) home.Open();
        else if (id == Resource.Id.tab_pairs) { if (pairsPage == null) OpenPairs(); else pairsPage.Update(); }
        else if (id == Resource.Id.tab_activity) history.Open();
        else if (id == Resource.Id.tab_files) files.Open();
        else if (id == Resource.Id.tab_settings) { settings.Show(); RestoreSettingsPosition(); }
        UpdateNavigation();
        return true;
    }
    internal void UpdateNavigation()
    {
        bool detail = peer == Resource.Id.tab_activity && history.HasDetail;
        SupportActionBar!.SetDisplayHomeAsUpEnabled(detail);
        Back.Enabled = peer != Resource.Id.tab_home;
        InvalidateOptionsMenu();
    }
    internal override void LeaveTask()
    {
        if (peer == Resource.Id.tab_activity && history.HasDetail) history.CloseDetail();
        else if (peer != Resource.Id.tab_files || !files.Back()) Navigation.SelectedItemId = Resource.Id.tab_home;
    }
    private void PaintLogo()
    {
        var state = Snapshot.State;
        var bar=FindViewById<MaterialToolbar>(Resource.Id.screen_bar)!;
        var mark=ActivityIcon.Mark(this,state,Appearance.Badges,Resource.Dimension.shell_icon_size);
        var gap=Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        bool rtl=bar.LayoutDirection==LayoutDirection.Rtl;
        bar.Logo=new global::Android.Graphics.Drawables.InsetDrawable(mark,rtl?gap:0,0,rtl?0:gap,0);
        bar.LogoDescription=PairStateMapper.StateText(state);
    }
    internal override void PairsChanged()
    {
        base.PairsChanged(); PaintLogo(); pairsPage?.Update();
        if (started && peer==Resource.Id.tab_home) home.Update();
        history.HostChanged();
        if (Snapshot.Items != null) { files.PairsChanged(); settings.PairsChanged?.Invoke(); } // Without the pairs, what they named stays.
    }
    protected override void OnStop()
    {
        started=false; if(peer==Resource.Id.tab_home) home.Stop();
        if (peer == Resource.Id.tab_activity) history.Stop();
        if (peer == Resource.Id.tab_files) files.Stop();
        if (peer == Resource.Id.tab_settings && Page.Parent is ScrollView s) { settingsScroll = s.ScrollY; settings.Stop(); }
        base.OnStop();
    }
    protected override void OnStart()
    {
        started=true; base.OnStart();
        if(peer==Resource.Id.tab_home) home.Update();
        if (peer == Resource.Id.tab_activity) history.Resume();
        if (peer == Resource.Id.tab_files) files.Resume();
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
        state.PutBundle(nameof(files), files.Store());
        state.PutInt(nameof(settingsScroll), peer == Resource.Id.tab_settings && Page.Parent is ScrollView scroll ? scroll.ScrollY : settingsScroll);
    }
    /// <summary>Opens the tab that the pair editor asks for; Activity then shows the pair or item that the editor names.</summary>
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == EditRequest && resultCode == Result.Ok && data != null)
        {
            if(data.GetStringExtra(nameof(PairId.Id)) is {} pair) history.Target(pair,data.GetStringExtra(nameof(HistoryPath.Path)),data.GetBooleanExtra(nameof(HistoryPath.Folder),false));
            Navigation.SelectedItemId = data.GetIntExtra(PeerResult, Resource.Id.tab_pairs);
        }
    }
    internal void PairHistory(string? pair)
    {
        history.Target(pair,null,false); Navigation.SelectedItemId=Resource.Id.tab_activity;
    }
    internal void ShowChanges(string? pair,string period,int category)
    {
        history.Target(pair,null,false); history.Period=period;
        history.Operations.Add(category switch {RunHistory.Upload=>nameof(ClientKey.FilterUpload),RunHistory.Download=>nameof(ClientKey.FilterDownload),
            RunHistory.Deletion=>nameof(ClientKey.FilterDelete),RunHistory.Move=>nameof(ClientKey.FilterMove),_=>throw new ArgumentOutOfRangeException(nameof(category))});
        if (category==RunHistory.Move) history.Operations.Add(nameof(ClientKey.Rename));
        Navigation.SelectedItemId=Resource.Id.tab_activity;
    }
    /// <summary>Adds the filter beside the bell while the Activity list is in front.</summary>
    public override bool OnCreateOptionsMenu(IMenu? menu)
    {
        base.OnCreateOptionsMenu(menu);
        if (peer == Resource.Id.tab_activity && !history.HasDetail) history.AddFilterItem(menu!);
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
        var action = sync ? ClientText.Get(pair.CanCancelRepair ? ClientKey.CancelRepair : ClientKey.RepairNow) : ClientText.Get(pause ? ClientKey.PauseSync : ClientKey.ResumeSync);
        if (!sync && pause && chooseDuration) {
            // The end that a choice names is the end it sends, however long the question stays open.
            var choices = PauseChoice.All.Select(c => (c.Choice, c.TextKey, End: PauseChoice.ResumeAt(c.Choice))).ToArray();
            DetailSheet.Confirmation(this).SetTitle(ClientText.Format(ClientKey.PauseQuestion, pair.Definition.Name)).SetMessage(ClientText.Get(ClientKey.PauseChanges))
                .SetItems(choices.Select(c => Ending(c.Choice, ClientText.Get(c.TextKey), c.End)).ToArray(), index => Submit(choices[index].End))
                .SetNegativeButton(ClientText.Get(ClientKey.Cancel), (_, _) => { }).Show();
        } else Submit(null);

        // Each choice says when it ends.
        static string Ending(string choice, string label, DateTimeOffset? resumeAt) => resumeAt is {} end
            ? ClientText.Format(choice == PauseChoice.Tomorrow ? ClientKey.PauseEndsTomorrow : ClientKey.PauseEnds, label, end.LocalDateTime.ToShortTimeString()) : label;
        void Submit(DateTimeOffset? resumeAt) => Run(async () => {
            ApiResult? result = null;
            try {
                result = sync ? await Host.Repair(pair.Definition.Id,pair.CanCancelRepair)
                    : await Host.Request(ScreenHost.Method(CommandKeys.Pause), new SetPaused(pause, pair.Definition.Id, resumeAt));
            } finally {
                if (!chooseDuration && result?.IsOk() != true && started && !IsFinishing && !IsDestroyed) SyncService.Status.Refresh();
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
