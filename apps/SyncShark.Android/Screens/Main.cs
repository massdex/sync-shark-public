using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

/// <summary>Task root showing the host's current pairs and their actions while Main is visible, or another device in their place.</summary>
// One type: the one follow of another device ends with this screen and its token, and a choice changes every page and the bar at once.
[Activity]
public sealed class Main : ScreenActivity
{
    internal int peer;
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
    private ShownDevice viewed = null!;
    private FolderQuery following = null!;
    // The first day of what is followed and the host that was asked, also when that has failed: only the user tries again. Null while nothing was started.
    private (DateTime Since, string? Instance)? followed;
    private string? deviceName; // As the device button says it.
    internal const int EditRequest = 1;
    internal const string PeerResult = nameof(peer);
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
    /// <summary>The other device that was chosen, also while a page is in front that does not change with it; null for this phone.</summary>
    internal DeviceInfo? Chosen => viewed.Device;
    internal override ShownDevice? Away => viewed?.Device != null && ShowsDevice(peer) ? viewed : null;
    // Files and Settings do not change with the device, as they do not change with the account.
    internal static bool ShowsDevice(int id) => id == Resource.Id.tab_home || id == Resource.Id.tab_pairs || id == Resource.Id.tab_activity;

    /// <summary>Builds the tabs and opens the one that was in front when Android last closed this screen, otherwise Home.</summary>
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Shown = this;
        Token.Register(() => { if (Shown == this) Shown = null; });
        viewed = (ShownDevice)new AndroidX.Lifecycle.ViewModelProvider(this).Get(Java.Lang.Class.FromType(typeof(ShownDevice)));
        following = new(this);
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
        // The app was ended, and with it went the other device to which the kept places belong.
        if (state?.GetBoolean(nameof(Chosen)) == true && Chosen == null) { home.Forget(); history.Forget(); }
        PreparePeers(initial);
        if (Away == null) BatterySetup.ShowFirstRun(this);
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
        if (!ShowsDevice(id)) Unfollow();
        var pos = Array.IndexOf(peers,id);
        UseBody(bodies[pos]);
        Title = Navigation.Menu.FindItem(id)!.TitleFormatted?.ToString();
        if (pager.CurrentItem != pos) pager.SetCurrentItem(pos,false);
        if (id == Resource.Id.tab_home) home.Open();
        else if (id == Resource.Id.tab_pairs) { if (pairsPage == null) OpenPairs(); else pairsPage.Update(); }
        else if (id == Resource.Id.tab_activity) history.Open();
        else if (id == Resource.Id.tab_files) files.Open();
        else if (id == Resource.Id.tab_settings) { settings.Show(); RestoreSettingsPosition(); }
        if (ShowsDevice(id)) bodies[pos].Visibility = ViewStates.Visible;
        UpdateNavigation();
        TellUntold();
        return true;
    }
    internal void UpdateNavigation()
    {
        bool detail = peer == Resource.Id.tab_activity && history.HasDetail;
        SupportActionBar!.SetDisplayHomeAsUpEnabled(detail);
        Back.Enabled = peer != Resource.Id.tab_home;
        FindViewById(Resource.Id.add_pair_fab)!.Visibility = IsPairs && Away == null ? ViewStates.Visible : ViewStates.Gone;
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
        base.PairsChanged(); PaintLogo();
        if (Snapshot.Items == null) Unfollow();
        // A hidden page reads and shows another device only when it comes to the front.
        if (Chosen == null || IsPairs) pairsPage?.Update();
        if (started && peer==Resource.Id.tab_home) home.Update();
        if (Chosen == null || peer == Resource.Id.tab_activity) history.HostChanged();
        if (ShowsDevice(peer) && deviceName != DeviceName()) InvalidateOptionsMenu();
        if (Snapshot.Items != null) { files.PairsChanged(); settings.PairsChanged?.Invoke(); } // Without the pairs, what they named stays.
    }
    protected override void OnStop()
    {
        started=false; Unfollow(); if(peer==Resource.Id.tab_home) home.Stop();
        if (peer == Resource.Id.tab_activity) history.LeavePeer();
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
    /// <summary>Shows another device, or this phone for null: the only way to another source. What was kept of the one before goes at once, also on hidden pages.</summary>
    internal void Choose(DeviceInfo? device)
    {
        if (Same(device, Chosen)) return;
        Unfollow();
        if (ShowsDevice(peer)) {
            Message(null);
            CurrentNotices?.overlay.Dismiss();
        }
        // The pager already draws its neighbour during a drag. Reveal it only after SelectPeer refreshes it.
        for (int i = 0; i < peers.Length; i++)
            if (peers[i] != peer && ShowsDevice(peers[i])) bodies[i].Visibility = ViewStates.Invisible;
        viewed.Choose(device);
        home.Forget();
        history.Forget();
        if (started && peer == Resource.Id.tab_activity) history.Open();
        UpdateNavigation();
        PairsChanged(); // Home builds itself anew here.
        TellUntold();
    }
    /// <summary>An account was disconnected here: a device of it is not shown any more.</summary>
    internal void Disconnected(string account)
    {
        if (Chosen?.Account == account) Choose(null);
    }
    // The name of the device button. For another device it also says how new its report and its activity are, and which folder it has.
    private string DeviceName() => string.Format(GetString(Resource.String.pair_action), ClientText.Get(ClientKey.DeviceChoice),
        Chosen is not {} device ? ThisDevice : viewed.Newer ? device.Name : OtherDevices.Describe(DeviceNames([device])[0], device, viewed.News));
    internal static string ThisDevice => ClientText.Format(ClientKey.ThisDevice, global::SyncShark.Core.Contracts.DeviceWords.Device);
    // With more than one account each device names its own, by its ID until the Pairs page has read the names: no account is asked for this.
    internal string[] DeviceNames(DeviceInfo[] devices) =>
        OtherDevices.Names(devices, devices.Select(d => d.Account).Union(Pairs.Select(p => p.Definition.ConnectionId)).Skip(1).Any(), pairsPage?.accounts);
    /// <summary>For a sheet or menu when it opens: whether what it was opened over is still shown. While it is open only the return to this phone can happen, never another choice.</summary>
    internal Func<bool> StillShown() { var source = Chosen; return () => Same(source, Chosen); }
    internal static bool Same(DeviceInfo? one, DeviceInfo? other) => (one?.Account, one?.Id) == (other?.Account, other?.Id);
    /// <summary>Follows the shown device from the first day that the page in front needs. What is followed goes on until an earlier day is wanted.</summary>
    internal void Follow(DateTime since)
    {
        if (!started || Snapshot.Items == null || Away is not { Device: {} device } other) return;
        if (followed is {} now && now.Instance == Snapshot.Instance && since >= now.Since) return;
        followed = (since, Snapshot.Instance);
        var asked = new DeviceFollow(device.Account, device.Id, DateTime.SpecifyKind(since, DateTimeKind.Local), other.Ask && other.Problem == null);
        other.Begin(); // The host finishes a request that has begun.
        following.Start(token => Listen(asked, token));
    }
    private void Unfollow()
    {
        following.Cancel();
        followed = null;
        viewed.Loading = false;
    }
    /// <summary>Brings the shown device's activity again.</summary>
    internal override void FollowAgain()
    {
        Unfollow();
        viewed.Problem = null;
        PairsChanged();
    }
    /// <summary>Asks the shown device for what it has not sent, and brings it.</summary>
    internal void Refresh()
    {
        LogFiles.Result(LogFiles.Navigate, LogFiles.Requested, nameof(ClientKey.Refresh));
        viewed.Ask = true;
        FollowAgain();
    }
    private async Task Listen(DeviceFollow asked, CancellationToken token)
    {
        var page = TaskScheduler.FromCurrentSynchronizationContext();
        bool unasked = asked.Ask;
        string problem;
        try {
            // The host waits until the page has taken what arrived. What comes after the end is not taken: the token stops it on the page's own thread.
            var result = await Host.With(token).Request(ScreenHost.Method(nameof(DeviceFollow)), asked, part => {
                var news = ScreenHost.Value<DeviceActivity>(part);
                return Task.Factory.StartNew(() => Take(news, token), token, TaskCreationOptions.None, page).Unwrap();
            });
            token.ThrowIfCancellationRequested();
            if (result.Status == ApiResult.Absent) { Choose(null); return; } // Its account is not connected any more.
            unasked &= !result.IsOk() && result.Status != ApiResult.Partial || result.Refusal == TextKey.RequestFailed;
            problem = ScreenHost.DisplayRefusal(result) ?? ClientText.Get(ClientKey.ActivityUnreadable);
        } catch (Exception error) when (InlineFolderLoad.Expected(error)) {
            token.ThrowIfCancellationRequested();
            problem = LogFiles.Report(nameof(DeviceFollow), error);
        }
        (viewed.Loading, viewed.Problem) = (false, problem);
        viewed.Ask |= unasked;
        PairsChanged();
    }
    private async Task Take(DeviceActivity news, CancellationToken token)
    {
        viewed.Take(news);
        PairsChanged();
        try { await (peer == Resource.Id.tab_home ? home.Arriving : peer == Resource.Id.tab_activity ? history.Arriving : Task.CompletedTask); }
        catch (System.OperationCanceledException) when (!token.IsCancellationRequested) { } // The page was left; it reads again when it is shown.
    }
    /// <summary>Fills a page's place for what is to be said about the shown device: that it loads or has not reported, or why something is missing, with the way to try again.</summary>
    internal void Note(FrameLayout place)
    {
        var said = Snapshot.Items == null ? null : Away?.Said;
        if (place.Tag?.ToString() == said?.ToString()) return;
        place.Tag = said == null ? null : new Java.Lang.String(said.ToString()!);
        place.RemoveAllViews();
        if (said is not var (text, retry)) return;
        place.AddView(retry ? InlineFolderLoad.Failed(this, text, FollowAgain) : Away is { Awaited: true, News: not { Busy: true } } ? InlineFolderLoad.Loading(this) : new TextView(this) { Text = text });
    }
    /// <summary>The one status word of a pair that is shown.</summary>
    internal string Word(PairInfo pair) => Away == null ? PairStateMapper.Word(pair) : OtherDevices.Word(pair);
    /// <summary>Tells how a command of this phone ended. While another device is chosen only Files and Settings tell it, and only what began there; elsewhere a failure waits for the return, and a success is not told.</summary>
    internal override void Tell(string? text, bool failed = true, bool here = false)
    {
        if (Chosen == null || here && Away == null) Message(text);
        else if (failed && !string.IsNullOrEmpty(text)) viewed.Untold = text;
    }
    // The one place that brings what of this phone waited: at a change of page its open questions, and after the return what failed.
    private void TellUntold()
    {
        PhoneChoice.AskAgain(this);
        if (Chosen != null || !ShowsDevice(peer) || viewed.Untold is not {} text) return;
        viewed.Untold = null;
        Message(text);
    }
    private void RestoreSettingsPosition()
    {
        if (Page.Parent is ScrollView s) s.Post(() => s.ScrollTo(0, settingsScroll));
    }
    protected override void OnSaveInstanceState(Bundle state)
    {
        base.OnSaveInstanceState(state);
        state.PutBoolean(nameof(Chosen),Chosen!=null); // Never which.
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
            int page = data.GetIntExtra(PeerResult, Resource.Id.tab_pairs);
            if (ShowsDevice(page)) Choose(null); // The editor names a pair of this phone.
            if(data.GetStringExtra(nameof(PairId.Id)) is {} pair) history.Target(pair,data.GetStringExtra(nameof(HistoryPath.Path)),data.GetBooleanExtra(nameof(HistoryPath.Folder),false));
            Navigation.SelectedItemId = page;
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
    /// <summary>Adds the device button beside the bell on the pages that change with the device, and the filter while the Activity list is in front.</summary>
    public override bool OnCreateOptionsMenu(IMenu? menu)
    {
        base.OnCreateOptionsMenu(menu);
        if (ShowsDevice(peer)) {
            var item = menu!.Add(0, Resource.Id.device_action, 0, deviceName = DeviceName())!;
            item.SetIcon(ActivityIcon.Sign(this, GlyphPaths.Phone, chosen: Chosen != null));
            item.SetShowAsAction(ShowAsAction.Always);
        }
        if (peer == Resource.Id.tab_activity && !history.HasDetail) history.AddFilterItem(menu!);
        return true;
    }
    public override bool OnOptionsItemSelected(IMenuItem item)
    {
        if (item.ItemId == Resource.Id.device_action) { DeviceSheet.Show(this); return true; }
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
            if (!sync && Chosen == null && result is { Status: ApiResult.Failed, Refusal: global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed }) {
                TryAgain(() => {
                    if (Pairs.FirstOrDefault(p => p.Definition.Id == pair.Definition.Id) is {} current && current.Definition.Rules.Paused != pause)
                        Command(current, false, chooseDuration);
                });
                return;
            }
            Tell(result.Status == ApiResult.Cancelled ? ClientText.Get(ClientKey.RunOutcomeStopped) : ScreenHost.DisplayRefusal(result) ?? string.Format(GetString(result.IsOk() ? Resource.String.pair_command_done : Resource.String.pair_command_unknown), pair.Definition.Name, action), !result.IsOk());
        });
    }
}
